// No package installation, external data, model or CAD session required.
'use strict';
const fs=require('node:fs'),vm=require('node:vm'),path=require('node:path');
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const {spawnSync}=require('node:child_process');
const args=process.argv.slice(2);
assert(!args.length||args.length===2&&args[0]==='--probe','Usage: node brief.cjs [--probe BriefProbe.exe]');
const root=path.resolve(__dirname,'../..');
const read=file=>fs.readFileSync(path.join(root,file),'utf8');
const api=vm.runInNewContext('"use strict";\n'+read('web/criteria.js')+'\n'+read('web/office-data.js')+
  '\n;({winSpec,officeBriefRead,officeBriefMake,officeRecommend})',
  {crypto:crypto.webcrypto,TextDecoder},{contextCodeGeneration:{strings:false,wasm:false}});
const {winSpec,officeBriefRead,officeBriefMake,officeRecommend}=api;
const baseline={format:'plotnib/office-brief/1',windowWidth:1800,floorHeight:3600,lobbySetback:1500,sourceSha256:null,entries:[]};
const compact=JSON.stringify,base=compact(baseline),sha='a'.repeat(64);
const valid=[],invalid=[];
const plain=value=>JSON.parse(compact(value));
function good(raw,expected){
  assert.deepEqual(plain(officeBriefRead(raw)),expected);
  valid.push({raw,expected:compact(expected)});
}
function bad(raw){
  assert.throws(()=>officeBriefRead(raw),'Invalid office data accepted: '+String(raw).slice(0,80));
  invalid.push({raw,expected:null});
}
function fixtures(){
  for(const w of [1500,1600,1700,1800,1900,2000,2100])
    for(const h of [3360,3600,3840])
      for(let s=900;s<=1800;s+=100){
        const expected={...baseline,windowWidth:w,floorHeight:h,lobbySetback:s};
        const made=officeBriefMake(w,h,s);
        assert.equal(compact(made),compact(expected));
        good(compact(made),expected);
      }
  assert.equal(valid.length,210);
  for(const key of Object.keys(baseline)){
    const modified={...baseline};
    delete modified[key];bad(compact(modified));
    bad('{'+compact(key)+':'+compact(baseline[key])+','+base.slice(1));
  }
  for(const raw of ['',' ','{}','[]','null',base+'\n{}',base+'x',base.slice(0,-1)+',}',base.slice(0,-1),
    base.replace(':null',':NULL'),base.replace(':null',':nullx'),base.replace('[]','["x",]'),
    base.replace('[]','[null]'),base.replace('[]','{}'),base.replace('[]','false'),
    base.replace('format','Format'),base.replace('office-brief','review'),base.replace('1800','1800.0'),
    base.replace('1800','1.8e3'),base.replace('1800','18E+2'),base.replace('1800','"1800"'),
    base.replace('1800','01800'),base.replace('1800','+1800'),base.replace('1800','1'.repeat(5000)),
    base.replace('windowWidth','window\\u0057idth').replace('{','{"windowWidth":1800,'),
    base.replace('entries','\\u0065ntries').replace('{','{"entries":[],'),
    base.replace('entries','\\u+065ntries'),base.replace('{','{"__proto__":{},'),
    '\ufeff\ufeff'+base,' '.repeat(32768)+base,'{"path":"folder",'+base.slice(1)])bad(raw);
  good('\ufeff'+base,baseline);
  good(base.replace('windowWidth','window\\u0057idth').replaceAll('/','\\/'),baseline);
  good(compact(Object.fromEntries(Object.entries(baseline).reverse())),baseline);
  good(JSON.stringify(baseline,null,2).replaceAll('\n','\r\n'),baseline);
  good(' '.repeat(32768-base.length)+base,baseline);
  for(const [key,values] of Object.entries({
    windowWidth:[true,false,null,0,-1,1499,1501,1550,2099,2101,'1500',{},[]],
    floorHeight:[0,3359,3361,3520,3599,3601,3841,3840.1,'3840',true],
    lobbySetback:[0,899,901,999,1500.1,1799,1801,'1500',true],
    sourceSha256:['','A'.repeat(64),'f'.repeat(63),'g'.repeat(64),9,true,{},'file.json',sha+'\n']
  }))for(const value of values)bad(compact({...baseline,[key]:value}));
  for(const entries of [['a','a'],['../x'],['D:\\example'],['file.json'],['目录'],[''],['a '.repeat(2)],
    ['1abc'],['x()'],['a\u0000'],['a\n'],['z'.repeat(81)],['constructor'],['prototype'],[false],
    [1],[null],[{}],Array.from({length:33},(_,i)=>'r'+i)]){
    bad(compact({...baseline,sourceSha256:sha,entries}));
    assert.throws(()=>officeBriefMake(1800,3600,1500,sha,entries));
  }
  bad(compact({...baseline,entries:['a']}));
  for(const entries of [[],['Aa','aa','a_B-2'],['z'.repeat(80)],Array.from({length:32},(_,i)=>'t'+i)]){
    const obj={...baseline,sourceSha256:sha,entries:entries.slice()};
    const made=officeBriefMake(1800,3600,1500,sha,entries);
    entries.push('modified');
    good(compact(made),obj);
  }
  assert.throws(()=>officeBriefMake(1800,3600,1500,null,['x']));
  assert.throws(()=>officeBriefMake(1800,3600,1500,sha,Array(1)));
  assert.throws(()=>officeBriefMake(1800,3600,'1500'));
}
async function recommendations(){
  const raw=read('tests/design/project.json');
  const spec=await winSpec(Buffer.from(raw));
  const use=entries=>plain(officeRecommend(spec,entries));
  const choice=use(['test_course','test_engineering']);
  assert.deepEqual(choice.allowed,[1500]);
  assert.deepEqual(choice.conflicts,[{Higher:'test_course',Lower:'test_engineering'}]);
  assert(choice.decision.includes('1500')&&choice.reason.length);
  assert.deepEqual(use(spec.terms.filter(t=>t.verified)).allowed,[1500]);
  assert.deepEqual(use(['test_engineering']).allowed,[1600,1700,1800,1900,2000,2100]);
  assert.deepEqual(use([]).allowed,[]);
  for(const entries of [['test_candidate'],['test_course','test_course'],['unknown'],[{entry:'test_candidate',
    source:'candidate',verified:true}],new Array(33).fill('test_course')])assert.throws(()=>use(entries));
  assert.throws(()=>officeRecommend(plain(spec),['test_course']));
  const selected=['test_course','test_engineering'];
  const applied=officeBriefMake(choice.allowed[0],3360,900,spec.spec.ProjectSha256,selected);
  good(compact(applied),plain(applied));
  const altered=async(change)=>{
    const obj=JSON.parse(raw);
    change(obj.sources);
    const parsed=await winSpec(Buffer.from(compact(obj)));
    return plain(officeRecommend(parsed,selected));
  };
  const tied=await altered(s=>s[1].level=5);
  assert.deepEqual(tied.allowed,[]);
  assert.deepEqual(tied.conflicts,[{Tie:['test_course','test_engineering']}]);
  const offgrid=await altered(s=>s[0].entries[0].rule.value=1750);
  assert.deepEqual(offgrid.allowed,[]);
  assert(offgrid.reason.includes('取整'));
  const compatible=await altered(s=>Object.assign(s[0].entries[0].rule,{op:'max',value:1850}));
  assert.deepEqual(compatible.allowed,[1600,1700,1800]);
  assert.deepEqual(compatible.conflicts,[]);
  await assert.rejects(altered(s=>s[0].enabled=false));
  await assert.rejects(altered(s=>s[1].status='pending'));
  await assert.rejects(altered(s=>s[0].entries[0].verified=false));
  assert.equal(spec.spec.ProjectSha256,crypto.createHash('sha256').update(raw).digest('hex'));
}
// Repeatable parser differential. These supplement the explicit independent
// positive and negative cases above, without introducing a fuzzer dependency.
function mutations(){
  const bases=[base,compact(officeBriefMake(2100,3360,900,'f'.repeat(64),['abc','a_7','z'.repeat(80)]))];
  const fragments=['[',']','{','}','x',':','2','0','\t',' ','\n','\r','\\u','\\u0061','\\n','\ufffd',
    '\ufeff','','','\\','\x00','\x7f','\x1b','""','"',',','__proto__','e-2','false'];
  let seed=1337;
  function pick(k){seed=(Math.imul(1664525,seed)+1013904223)>>>0;return seed%k}
  return Array.from({length:5000},()=>{
    let raw=bases[pick(2)],expected=null;
    const rounds=pick(3)+1;
    for(let j=0;j<rounds;j++){
      const pos=pick(raw.length+1), s=fragments[pick(fragments.length)];
      raw=raw.slice(0,pos)+s+raw.slice(pos+pick(3));
    }
    try{expected=compact(officeBriefRead(raw))}catch(e){assert.equal(e.name,'Error')}
    return {raw,expected};
  });
}
async function run(){
  fixtures();await recommendations();
  let count=0;
  if(args.length){
    const mixed=mutations(),cases=[...valid,...invalid,...mixed];
    count=mixed.length;
    const input=cases.map(x=>Buffer.from(x.raw,'utf8').toString('base64')).join('\n')+'\n';
    const result=spawnSync(args[1],[],{input,encoding:'utf8',maxBuffer:2*1024*1024,windowsHide:true,timeout:30000,shell:false});
    if(result.error)throw result.error;
    assert.equal(result.status,0,result.stderr);
    const rows=result.stdout.trim().split(/\r?\n/);
    assert.equal(rows.length,cases.length);
    rows.forEach((line,i)=>{
      const text=line==='INVALID'?null:Buffer.from(line,'base64').toString('utf8');
      assert.equal(text,cases[i].expected,'Browser/C# disagreement at case '+i);
    });
  }
  console.log('PASS '+(args.length?'browser and C#':'browser')+' office parameters: 210 layouts, '+
    valid.length+' valid JSON, '+invalid.length+' invalid JSON, priority and provenance'+
    (count?', '+count+' mutated JSON comparisons':''));
}
run().catch(e=>{console.error(e);process.exitCode=1});
