'use strict';
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict');
const web=path.join(__dirname,'../../web');
const files=['geometry','criteria','trial','set-model','set-handoff'];
const source=files.map(name=>fs.readFileSync(path.join(web,name+'.js'),'utf8')).join('\n');
const {api,model}=vm.runInNewContext(source+'\n({api:SetHandoff,model:SetReviewModel})',{
  crypto:require('node:crypto').webcrypto,TextEncoder,TextDecoder,
  handoffGuide:JSON.parse(fs.readFileSync(path.join(web,'../tools/set-comments/handoff.json')))
});
const {cases,invalid}=JSON.parse(fs.readFileSync(0,'utf8'));
(async()=>{
  for(const [i,{raw,notes,expected,client}] of cases.entries()){
    const loaded=await model.load(raw,JSON.parse(notes).snapshot),bytes=Buffer.from(notes);
    const selection=await api.selection(loaded,bytes);
    const data=api.pack(selection,client);
    assert.deepStrictEqual(JSON.parse(api.json(data)),expected,'browser vs desktop case '+i);
    assert.deepEqual(JSON.parse(JSON.stringify(loaded.raw)),JSON.parse(raw));
    const packet=JSON.parse(JSON.stringify(data.templates.reply));
    for(const kind of ['reply','edits']){
      const task=api.prompt(data,kind);
      assert(task.includes('templates.'+kind)&&task.endsWith(api.json(data)));
    }
    packet.replies=[{number:1,kind:'待核',text:'请确认标高'}];
    const comments=loaded.readComments(bytes),result=Buffer.from(JSON.stringify(packet));
    assert.equal((await loaded.readFile(result,comments,bytes)).client,client);
    await assert.rejects(()=>loaded.readFile(result,comments,Buffer.from(notes+'\n')));
    if(!i){
      assert.equal(api.pack(selection).client,'generic');
      for(const bad of invalid)assert.throws(()=>api.pack(selection,bad));
      const stale=JSON.parse(notes);stale.snapshot='0'.repeat(64);
      await assert.rejects(()=>api.selection(loaded,Buffer.from(JSON.stringify(stale))));
    }
  }
  console.log('PASS browser / CLI handoffs',cases.length,'invalid source labels',invalid.length);
})().catch(e=>{console.error(String(e.stack).slice(0,1400));process.exitCode=1});
