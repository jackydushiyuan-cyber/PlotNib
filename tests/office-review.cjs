// Cross-check a synthetic workbench export against the real CAD-linked report
// created by tests/office_workflow.py, using an isolated offline browser.
// node tests/office-review.cjs <dt-office-...> <synthetic spec-project.json> <python>
'use strict';
const path=require('node:path'),fs=require('node:fs'),os=require('node:os');
const {pathToFileURL}=require('node:url'),assert=require('node:assert/strict');
const {createHash}=require('node:crypto'),{spawnSync}=require('node:child_process');
const {chromium}=require('playwright');
const [root,project,python='python']=process.argv.slice(2);
if(!root||!project)throw Error('Pass the office_workflow result folder, matching synthetic project and Python path.');
const read=p=>fs.readFileSync(p);
const doc=p=>JSON.parse(read(p).toString('utf8'));
const hash=p=>createHash('sha256').update(read(p)).digest('hex');
const only=arr=>{assert.equal(arr.length,1);return arr[0]};
const summary=doc(path.join(root,'result.json'));
assert(summary.nativeStart&&summary.confirmed===1&&summary.restoredDrawingReopens===10);
const folder=path.join(root,'team'),reviews=path.join(folder,'.plotnib/project/reviews');
const all=fs.readdirSync(reviews).filter(s=>s.startsWith('windows-')).map(s=>path.join(reviews,s));
const locate=(code,mode,status)=>only(all.filter(s=>s.endsWith('.json')&&doc(s).Mode===mode&&doc(s).Code===code&&
  (!status||doc(s).Rows[0].Status===status)));
const links=locate('p0001','links','current');
const spec=doc(path.join(folder,'office-brief.json'));
assert.equal(spec.sourceSha256,hash(project));assert.equal(spec.windowWidth,1500);
assert.deepEqual(spec.entries,['test_course','test_engineering']);
const raw=read(links).toString('utf8').replaceAll('<','\\u003c').replaceAll('>','\\u003e').replaceAll('&','\\u0026');
const page=read(path.join(folder,'collaborate.html')).toString('utf8')
  .replace('dwg-report-sha256" content=""','dwg-report-sha256" content="'+hash(links)+'"')
  .replace('id="dwg-session">null</script>',()=>'id="dwg-session">'+raw+'</script>');
const html=only(all.filter(s=>s.endsWith('.html')&&read(s).equals(Buffer.from(page,'utf8'))));
const out=fs.mkdtempSync(path.join(os.tmpdir(),'dt-witness-'));
console.log(out);
function cli(report,scope,expected,source=project){
  const result=spawnSync(python,['-I','-B','-X','utf8',path.join(__dirname,'../tools/design-review/review.py'),
    '--project',source,'--report',report,'check','--scope',scope],{encoding:'utf8',timeout:30000,windowsHide:true});
  assert.equal(result.status,expected,(result.error||result.stderr||result.stdout||'').toString().slice(0,350));
  return JSON.parse(result.stdout);
}
async function exercise(browser,width,height){
  const ctx=await browser.newContext({viewport:{width,height},offline:true,acceptDownloads:true});
  const p=await ctx.newPage();p.setDefaultTimeout(7000);
  const errors=[],external=[];
  p.on('pageerror',e=>errors.push(e.message));
  p.on('console',m=>{if(m.type()==='error')errors.push(m.text())});
  p.on('request',r=>{if(!/^(?:file:|blob:|data:)/.test(r.url()))external.push(r.url())});
  const l=s=>p.locator(s);
  try{
    await p.goto(pathToFileURL(html).href);
    await l('h1').waitFor();await l('.rules summary').click();
    assert.equal(await l('.rules .sample').count(),0);
    await l('.rules input[type=file]').setInputFiles(path.resolve(project));
    await l('.terms-list label').first().waitFor();
    assert.equal(await l('.terms-list label').count(),3);
    const select=s=>l('.terms-list label').filter({hasText:s}).locator('input').check();
    await select('course');await select('engineering');
    assert.equal(await l('.assessment .save').count(),0);
    await l('.consent input').check();
    const verdict=(await l('.verdict').innerText()).replace(/\s/g,'');
    assert(verdict.includes('课设要求通过工程规范未通过'),verdict);
    assert.equal(await p.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
    await p.screenshot({path:path.join(out,'review-'+width+'.png'),fullPage:true});
    const [download]=await Promise.all([p.waitForEvent('download'),l('.assessment .save').click()]);
    const scope=path.join(out,'scope-'+width+'.json');
    await download.saveAs(scope);
    const result=cli(links,scope,4);
    assert.equal(result.Spec.Project,'pSynthetic');assert.equal(result.Spec.ProjectSha256,spec.sourceSha256);
    assert.equal(result.Cad.ReportSha256,hash(links));assert.equal(result.ScopeSha256,hash(scope));
    assert.equal(result.Course.Status,'pass');assert.equal(result.Code.Status,'fail');
    assert.equal(result.Design.length,1);
    assert.deepEqual(Object.values(result.Design[0].Widths),[1500,1500]);
    if(width===1440){
      const different=path.join(out,'different.json');
      fs.writeFileSync(different,Buffer.concat([read(project),Buffer.from('\n')]));
      const reports={current:result,changedSpec:cli(links,scope,3,different),
        beforeRecheck:cli(locate('p0002','links','recheck'),scope,3),
        newlyConfirmed:cli(locate('p0002','links','current'),scope,3),
        restored:cli(locate('p0003','links','recheck'),scope,3),
        redone:cli(locate('p0004','links','current'),scope,3),
        candidatesOnly:cli(locate('p0001','suggestions'),scope,3)};
      for(const key of Object.keys(reports).filter(k=>k!=='current')){
        const value=reports[key];assert.equal(value.State,'stale');assert.equal(value.Selected,0);
        assert.deepEqual(value.Issues,[key==='changedSpec'?'spec_changed':'cad_changed']);
      }
      fs.writeFileSync(path.join(out,'comparison.json'),JSON.stringify(reports,null,2)+'\n');
    }
    await select('candidate');
    assert.equal(await l('.consent input').isChecked(),false);
    assert.equal(await l('.assessment .save').count(),0);
    assert.deepEqual(errors,[]);assert.deepEqual(external,[]);
    console.log('PASS',width,'browser and CLI agree, candidate requires confirmation');
  }finally{await ctx.close()}
}
(async()=>{
  const b=await chromium.launch({headless:true});
  try{
    for(const [w,h] of [[1440,900],[768,920],[390,844],[320,720]])await exercise(b,w,h);
    const fingerprints=[1440,768,390,320].map(w=>hash(path.join(out,'scope-'+w+'.json')));
    assert.equal(new Set(fingerprints).size,1);
    console.log('PASS identical scope files and six stale-scope checks');
  }finally{await b.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
