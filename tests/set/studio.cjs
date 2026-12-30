const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict');
const code=fs.readFileSync(require.resolve('../../web/studio.js'),'utf8');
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
  assert.equal(tools.size,6);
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
