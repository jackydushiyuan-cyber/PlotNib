const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const code=fs.readFileSync(require.resolve('../../web/studio.js'),'utf8');
// A four-sided outline and just its first edge can each be one entity.
// Verify actual canvas strokes, including the last edge and repeated segments.
const read=name=>fs.readFileSync(require.resolve('../../web/'+name),'utf8');
const draw=vm.runInNewContext(read('geometry.js')+'\n'+read('set-canvas.js')+'\n;({bounds,plotLines})',{DrawingView:class{}});
const plan=JSON.parse(read('lesson/view.json')).drawings.find(s=>s.drawing.name==='plan.dwg').drawing;
const segment=(layer,a,b)=>JSON.stringify([layer,...[a,b].map(q=>q.map(n=>Math.round(n*1e4))).sort()]);
function expected(source){
  const lines=[];
  for(const r of source.rows)for(const p of r.parts)if(p[0]===0){
    for(let i=1;i+3<p.length;i+=2)lines.push(segment(r.layer,p.slice(i,i+2),p.slice(i+2,i+4)));
  }
  return lines;
}
function painted(source){
  const lines=[];let layer,at,arcs=0,labels=0,closed=0;
  const brush=new Proxy({
    moveTo(x,y){at=[x,y];},
    lineTo(x,y){lines.push(segment(layer,at,[x,y]));at=[x,y];},
    arc(){arcs++;},fillText(){labels++;}
  },{get:(t,k)=>t[k]??(()=>{})});
  for(const row of source.rows){
    layer=row.layer;
    draw.plotLines(brush,[draw.bounds(row)],1,[-1e8,-1e8,1e8,1e8],null);
    for(const p of row.parts)if(p[0]===0&&p.length>=9&&p[1]===p.at(-2)&&p[2]===p.at(-1))closed++;
  }
  return {lines:lines.sort(),arcs,labels,closed};
}
const all=expected(plan);
assert.equal(all.length,678);
const rendered=painted(plan);
assert.deepEqual(rendered,{lines:[...all].sort(),arcs:143,labels:38,closed:54});
const damaged=structuredClone(plan);
for(const r of damaged.rows)r.parts=r.parts.map(p=>p[0]===0?p.slice(0,5):p);
assert.equal(damaged.rows.length,plan.rows.length);
assert.equal(all.length-painted(damaged).lines.length,162);
// Optional independent readback of the flattened Studio demo. Its two extra
// entities are an intentional duplicate line and a repeated MEETING label.
if(process.argv[2]){
  const actual=JSON.parse(fs.readFileSync(process.argv[2],'utf8').replace(/^\uFEFF/,''));
  assert.equal(actual.format,'plotnib/studio/1');
  const sheet=actual.drawings[0].drawing;
  assert.equal(sheet.rows.length,699);
  assert.deepEqual(painted(sheet),{lines:[...all,all[0]].sort(),arcs:143,labels:39,closed:54});
  console.log('Reopened CAD projection matches all expected edges');
}
const rows=[
  ['A','LINE','wall',[[0,2,1,3,4]]],['B','LINE','wall',[[0,3,4,2,1]]],
  ['C','LINE','detail',[[0,2,1,3,4]]],['D','LINE','wall',[[0,1,1,1,1]]],
  ['E','TEXT','label',[],'Office',[0,0,1,1]],['F','TEXT','label',[],'Office',[1,1,2,2]],
  ['11','TEXT','label',[],'Hall',[0,0,1,1]],['12','TEXT','label',[],'Hall',[0,0,1,1]],
  ['13','LINE','wall',[[0,2,1,3,4]],null,null,true],
  ['14','LINE','wall',[[0,2,1,3,4]]]
].map(([h,type,layer,parts,text,box,partial])=>({h,type,layer,parts,text,box,partial}));
async function check(kind){
  const tools=new Map(),badge={},host={registerTool(t){tools.set(t.name,t)}};
  const env={document:{},window:{},navigator:{}};
  if(kind==='new')env.window.toolManager=host;
  if(kind==='old')env.navigator.modelContext=host;
  if(kind==='sidebar')env.document.modelContext=host;
  const api=vm.runInNewContext(code+'\n;({studioIndex,studioTools})',env);
  const index=api.studioIndex({rows:new Map(rows.map(r=>[r.h,r])),visible:r=>r.h!=='14'});
  assert.equal(index.issues.length,4);
  assert.equal(index.issues.at(-1).kind,'同名文字');
  assert.equal(index.issues.find(i=>i.id==='line-A').handles.join(','),'A,B');
  assert.equal(index.issues.find(i=>i.id==='label-11').kind,'文字投影重合');
  assert.equal(index.search('#a')[0].h,'A');
  assert.equal(index.search('office').length,2);
  assert.equal(index.search('#14').length,0);
  await api.studioTools({object:args=>({chosen:args.handle})},badge);
  if(kind==='none'){assert.equal(tools.size,0);return;}
  assert.equal(tools.size,7);
  assert.ok(tools.has('show_cad_view'));
  assert.equal(badge.textContent,'WebMCP 已就绪');
  const run=async input=>{
    const result=await tools.get('focus_object').execute(input);
    return kind==='new'?result:JSON.parse(result.content[0].text);
  };
  assert.equal((await run({handle:'A'})).chosen,'A');
  assert.equal((await run({handle:'A',command:'save'})).code,'invalid_input');
  assert.equal((await run({})).code,'invalid_input');
}
Promise.all(['sidebar','old','new','none'].map(check)).then(()=>console.log('Studio checks passed'));
