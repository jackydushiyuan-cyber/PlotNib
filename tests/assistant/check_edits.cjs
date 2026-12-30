'use strict';
// Run actual unmodified browser input and packing code against the Python cases.
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict');
const sources=['geometry','criteria','trial','set-model'].map(file=>
  fs.readFileSync(path.join(__dirname,'../../web',file+'.js'),'utf8'));
const model=vm.runInNewContext(sources.join('\n')+'\nSetReviewModel;',
  {crypto:require('node:crypto').webcrypto,TextDecoder,TextEncoder});
const cases=JSON.parse(fs.readFileSync(0,'utf8'));
(async()=>{
 for(const {id,raw,notes,packet,expected} of cases){
   let out=null;
   try{
     const m=await model.load(raw,JSON.parse(notes).snapshot);
     const clean=m.readComments(Buffer.from(notes));
     const input=await m.readFile(Buffer.from(packet),clean,Buffer.from(notes));
     out=m.trial(input.changes,clean);
   }catch(err){if(expected)throw Error(id+' '+err.message)}
   assert.equal(out,expected,id);
 }
 console.log('Browser and command-line trial parity:',cases.length);
})().catch(e=>{console.error(e);process.exitCode=1});
