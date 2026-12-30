// node tests/trial/web.cjs [--python path/to/python] [--probe path/to/Probe.exe]
// The default run has no filesystem output, Python, browser or CAD dependency.
'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs'),os=require('node:os');
const path=require('node:path'),vm=require('node:vm'),{spawnSync}=require('node:child_process');
const root=path.resolve(__dirname,'../..');
const source=['geometry','criteria','trial'].map(f=>fs.readFileSync(path.join(root,'web',f+'.js'),'utf8')).join('\n');
const all=vm.runInNewContext('"use strict";Object.hasOwn=undefined;Array.prototype.at=undefined;\n'+source+
  '\n;trialData',{TextEncoder},{contextCodeGeneration:{strings:false,wasm:false}});
const {readBase,readPlan,readTrial,pack}=all;
const encode=JSON.stringify,plain=v=>JSON.parse(encode(v)),limit=1<<20;
assert.deepEqual(Object.keys(all),['readBase','readPlan','pack','readTrial']);
const args=process.argv.slice(2),options=new Map();
for(let i=0;i<args.length;i+=2){
  assert(['--python','--probe'].includes(args[i])&&args[i+1]&&!options.has(args[i]),'Invalid test arguments');
  options.set(args[i],args[i+1]);
}
let rejects=0,cli=0,host=0;
function refuse(run){assert.throws(run);rejects++;}
const A='a'.repeat(64),B='b'.repeat(64),project='c'.repeat(64);
const catalog={format:'plotnib/trial-base/1',project,code:'p0001',drawings:[
  {sheet:'Plan-首层.dwg',base:A},{sheet:'立面𠀀.DWG',base:B},{sheet:'unused-private.dwg',base:A}
]};
const title='平立面试改 𠀀',baseText=encode(catalog),base=readBase('\ufeff'+baseText);
const ops=[
  {op:'line',a:[0,0],b:[300,1500],layer:'外墙'},
  {op:'circle',center:[110,0],radius:1e-6,layer:'轴号'},
  {op:'arc',center:[10,20],start:90,end:360,radius:1e8,layer:'门'},
  {op:'polyline',points:[[1,1],[4,1],[4,8]],closed:true,layer:'墙'},
  {op:'text',text:'测试 "甲" 1e-999',at:[-1,0],rotation:-360,height:1e-5,layer:'注释'},
  {op:'insert',block:'窗表🙂',at:[1e9,-1e9],rotation:360,scale:1e-4,layer:'门窗'},
  {op:'copy',handle:'ab',by:[1,0]},{op:'move',handle:'AB',by:[-2,5]},
  {op:'setText',handle:'F2',text:'门厅'},{op:'setLayer',handle:'FFFFFFFFFFFFFFFF',layer:'文字'}
];
const [line,circle,arc,poly,text,insert,copy,move,setText,setLayer]=ops;
const plan=(base=A,operations=[line])=>({format:'plotnib/1',base,title:'逐图方案',operations});
const p=plan(A,[...ops.slice(0,7),copy,...ops.slice(7)]),q=plan(B,[move]);
const row=(sheet,plan)=>({sheet,plan}),batch=(drawings,title='平立面试改 𠀀')=>
  ({format:'plotnib/trial/1',project,title,drawings});
const first=catalog.drawings[0].sheet,second=catalog.drawings[1].sheet;
const selected=[row('pLAN-首层.DWG',p),row('立面𠀀.dwg',q)];
const expected=batch([row(first,p),row(second,q)]);
const packed=pack(base,title,selected);
assert(!/[^\x00-\x7f]/.test(packed));
assert.deepEqual(plain(base),catalog);
assert.deepEqual(plain(readPlan(encode(p),base,'pLAN-首层.DWG')),p);
assert.deepEqual(JSON.parse(packed),expected);
assert(!packed.includes('unused-private'));
assert.deepEqual(plain(readTrial(packed,base)),expected);
assert.deepEqual(plain(readTrial(encode(batch(selected)),base)),batch(selected));
assert.equal(encode(base),baseText);
assert.equal(selected[0].sheet,'pLAN-首层.DWG');
assert.equal(readBase(baseText.replace('"code"','"\\u0063ode"')).code,'p0001');
assert.equal(readTrial(packed.replace('"op"','"\\u006fp"'),base).drawings.length,2);
const padded=packed+' '.repeat(limit-Buffer.byteLength(packed));
assert.equal(readTrial(padded,base).title,title);
for(const value of [padded+' ','\ufeff'+padded,'\ufeff\ufeff'+packed,packed+'{}',null,42,'', '{',
    '['.repeat(34)+']'.repeat(34),packed.replace('"op":','"\\u006fp":"line","op":'),
    packed.replace('"plan":','"plan":null,"plan":'),packed.replace('"format":','"format":null,"format":'),
    packed.replace('300,1500','1e-999,1500'),packed.replace('300,1500','1e999,1500'),
    packed.replace('300,1500','1.'+'1'.repeat(80)+',1500'),packed.replace('300,1500','NaN,1500')])
  refuse(()=>readTrial(value,base));
for(const bad of [null,{},[],{...catalog,format:'plotnib/1'},{...catalog,project:'NEW'},
    {...catalog,code:'p0000'},{...catalog,code:'p00001'},{...catalog,code:'P0001'},
    {...catalog,project:A.toUpperCase()},{...catalog,drawings:[]},{...catalog,extra:0},
    {...catalog,drawings:[...catalog.drawings,{sheet:'plan-首层.DWG',base:B}]}])
  refuse(()=>readBase(encode(bad)));
refuse(()=>readBase(baseText.replace('"base":','"ba\\u0073e":"NEW","base":')));
for(const bad of ['../A.dwg','path\\A.dwg','C:A.dwg','x.DWG:stream','NUL.dwg','LPT².foo.dwg',
    ' .dwg','名字 ','x\u061c.dwg','x\ufeff\u202e.dwg','x\ud800.dwg','x.dwg\n','\u0001.dwg','.dwg','𠀀'.repeat(89)+'.dwg']){
  refuse(()=>readBase(encode({...catalog,drawings:[{sheet:bad,base:A}]})));
  refuse(()=>readPlan(encode(p),base,bad));
}
for(const [name,other] of [['ß','SS'],['ı','I'],['ſ','S'],['σ','Σ'],['σ','ς'],['É','é'],
    ['é','e\u0301'],['\u10d0','\u1c90'],['\u{10428}','\u{10400}']]){
  const doc=readBase(encode({...catalog,drawings:[{sheet:name+'.DWG',base:A}]}));
  assert.equal(readPlan(encode(p),doc,name+'.dwg').base,A);
  refuse(()=>readPlan(encode(p),doc,other+'.dwg'));
  refuse(()=>pack(doc,title,[row(other+'.DWG',p)]));
  refuse(()=>readTrial(encode(batch([row(other+'.dwg',p)])),doc));
}
for(const bad of [' ',' left','right ','\u0000','A\u200e','B\u2029','C\u2069','D\uffff','\udfff','𠀀'.repeat(71)]){
  refuse(()=>pack(base,bad,selected));
  refuse(()=>readTrial(encode({...expected,title:bad}),base));
}
assert.equal(readTrial(pack(base,'𠀀'.repeat(70),selected),base).title.length,140);
for(const bad of [null,{},[],{...expected,format:catalog.format},{...expected,project:B},{...expected,path:'x'},
    batch([]),batch([selected[0],row(first,p)]),batch([row(first,q)]),batch([row('absent.dwg',p)]),
    batch([{...selected[0],grant:true}]),batch([row(first,{...p,base:'NEW'})])])
  refuse(()=>readTrial(encode(bad),base));
refuse(()=>readTrial(packed,{...catalog,project:A}));
refuse(()=>readPlan(encode(q),base,first));
refuse(()=>readPlan(encode(p).replace('"base":','"base":"NEW","base":'),base,first));
for(const bad of [{...p,title:'x'.repeat(101)},{...p,base:'NEW'},{...p,grant:true},{...p,format:catalog.format},
    plan(A,[]),plan(A,[move,copy]),plan(A,[move,move]),plan(A,[move,{...setLayer,handle:'ab'}])]){
  refuse(()=>readPlan(encode(bad),base,first));
  refuse(()=>pack(base,title,[row(first,bad)]));
}
for(const invalid of [null,{},true,{op:'erase'},{op:'constructor'},{...line,foo:true},{...line,b:line.a},
    {...line,a:[1e9+1,0]},{...line,a:[1,true]},{...line,a:[1]},{...line,layer:'Defpoints'},
    {...line,layer:'层\u200f'},{...circle,radius:1e-7},{...arc,end:90},{...arc,start:-1},
    {...poly,closed:1},{...poly,points:[[0,0],[1,1],[0,0]]},{...poly,points:[[0,0],[0,0],[1,1]]},
    {...text,height:0},{...text,rotation:361},{...text,text:'%<field>%'},{...text,text:'x\u2028y'},
    {...insert,block:'a\\b'},{...insert,scale:0},{...insert,block:'z\ufffe'},
    {...copy,by:[0,0]},{...move,handle:'0ab'},{...setText,text:'%%c'},{...setText,text:'x'.repeat(241)},
    {...setLayer,handle:'1'.repeat(17)},...ops.flatMap(o=>Object.keys(o).map(k=>{const r={...o};delete r[k];return r}))]){
  const bad=plan(A,[invalid]);
  refuse(()=>readPlan(encode(bad),base,first));
  refuse(()=>pack(base,title,[row(first,bad)]));
}
let executed=false;
const withGetter={...p};
Object.defineProperty(withGetter,'operations',{enumerable:true,get(){executed=true;return [line]}});
refuse(()=>pack(base,title,[row(first,withGetter)]));
refuse(()=>pack(base,title,[row(first,{...p,toJSON(){executed=true;return p}})]));
refuse(()=>pack(base,title,[row(first,plan(A,[{...line,a:new Array(2)}]))]));
assert.equal(executed,false);
const many=n=>({...catalog,drawings:Array.from({length:n},(_,i)=>({sheet:'test'+i+'.dwg',base:A}))});
const allSheets=readBase(encode(many(500)));
refuse(()=>readBase(encode(many(501))));
const choose=(n,item)=>allSheets.drawings.slice(0,n).map(r=>row(r.sheet,item));
assert.equal(readTrial(pack(allSheets,title,choose(32,p)),allSheets).drawings.length,32);
refuse(()=>pack(allSheets,title,choose(33,p)));
assert.equal(readTrial(pack(base,title,[row(first,plan(A,Array(499).fill(line))),row(second,q)]),base).drawings.length,2);
refuse(()=>pack(base,title,[row(first,plan(A,Array(500).fill(line))),row(second,q)]));
const points=Array.from({length:2000},(_,i)=>[100000000+i,0]);
const longPlan=n=>plan(A,Array(n).fill({...poly,points}));
assert.equal(readPlan(encode(longPlan(10)),base,first).operations.length,10);
refuse(()=>readPlan(encode(longPlan(11)),base,first));
refuse(()=>readPlan(encode(plan(A,[{...poly,points:[...points,[1,1]]}])),base,first));
refuse(()=>pack(allSheets,title,choose(4,longPlan(10))));

// Construct a full-size wire document from real operations, with no padding.
// Each replacement of one ASCII letter by a Chinese glyph adds five bytes.
function sized(target){
  const items=Array.from({length:500},()=>({...text,layer:'墙'.repeat(120),text:'t'.repeat(240),at:[1,2],height:300,rotation:0}));
  const rows=[row(first,plan(A,items))];
  const extra=target-encode(batch(rows)).replace(/[^\x00-\x7f]/g,'xxxxxx').length;
  const trim=(5-extra%5)%5;
  items[0].text=items[0].text.slice(trim);
  let count=(extra+trim)/5;
  for(const item of items){
    const n=Math.min(count,item.text.length);
    item.text='甲'.repeat(n)+item.text.slice(n);
    count-=n;
  }
  assert.equal(count,0);
  return rows;
}
const exact=sized(limit),over=sized(limit+1),full=pack(base,title,exact);
assert.equal(Buffer.byteLength(full),limit);
assert.deepEqual(plain(readTrial(full,base)),batch(exact));
refuse(()=>pack(base,title,over));

// Optional real adapters operate on synthetic, isolated files, never drawings.
function cross(folder){
  const temp=name=>path.join(folder,name);
  const file=(name,value)=>{fs.writeFileSync(temp(name),value);return temp(name)};
  const basis=file('base.json',baseText),out=file('trial.json',packed);
  function invoke(program,args,expectedCode){
    const result=spawnSync(program,args,{encoding:'utf8',windowsHide:true,shell:false,timeout:60000,maxBuffer:8*limit});
    if(result.error)throw result.error;
    assert.equal(result.status,expectedCode,(result.stderr||result.stdout).slice(0,300));
    return result.stdout;
  }
  if(options.has('--python')){
    const cmd=['-I','-B','-X','utf8',path.join(root,'tools/trial/trial.py'),'make','--base',basis,'--title',title];
    const cases=[
      [selected,true],[ [row(first,longPlan(10))],true ],
      [exact,true],[over,false],
      [ [row(first,plan(A,Array(499).fill(line))),row(second,q)],true ],
      [ [row(first,q)],false ],[ [row(first,p),selected[0]],false ],[ [row(first,plan(A,[move,copy]))],false ],
      [ [row(first,{...p,base:'NEW'})],false ],[ [row(first,plan(A,[{...text,text:'%%c'}]))],false ],
      [ [row(first,plan(A,Array(500).fill(line))),row(second,q)],false ]
    ];
    for(const [rows,ok] of cases){
      const chosen=rows.flatMap((r,i)=>['--drawing',r.sheet,file('plan'+i+'.json',encode(r.plan))]);
      const data=invoke(options.get('--python'),cmd.concat(chosen),ok?0:2);
      if(ok)assert.deepEqual(plain(readTrial(data,base)),JSON.parse(pack(base,title,rows)));
      else {assert.equal(JSON.parse(data).format,'plotnib/trial-error/1');refuse(()=>pack(base,title,rows));}
      cli++;
    }
  }
  if(options.has('--probe')){
    for(const [data,ok] of [[packed,true],[padded,true],[full,true],[padded+' ',false],[encode({...expected,project:A}),false],
        [encode(batch([row(first,q)])),false],[encode(batch([row(first,plan(A,[move,copy]))])),false]]){
      fs.writeFileSync(out,data);
      const value=invoke(options.get('--probe'),[basis,out],ok?0:2);
      if(ok){
        const parsed=JSON.parse(value);
        assert.equal(parsed.Project,project);assert.equal(parsed.Title,title);
        if(data===full){
          assert.equal(parsed.Items.length,1);
          assert.equal(parsed.Items[0].Plan.Ops.length,500);
          assert.equal(parsed.Items[0].Plan.Ops[0].Text,exact[0].plan.operations[0].text);
        }else{
          assert.deepEqual(parsed.Items.map(v=>v.Sheet),[first,second]);
          assert.deepEqual(parsed.Items[0].Plan.Ops.map(o=>o.Kind),p.operations.map(o=>o.op));
          assert.equal(parsed.Items[0].Plan.Ops[5].Block,insert.block);
          assert.equal(parsed.Items[0].Plan.Ops[4].Text,text.text);
        }
      }else refuse(()=>readTrial(data,base));
      host++;
    }
  }
}
if(options.size){
  const dir=fs.mkdtempSync(path.join(os.tmpdir(),'dwg-trial-web-'));
  try{cross(dir)}finally{
    for(const name of ['base.json','trial.json','plan0.json','plan1.json']){
      const file=path.join(dir,name);if(fs.existsSync(file))fs.unlinkSync(file);
    }
    fs.rmdirSync(dir);
  }
}
console.log('PASS offline trial data, 10 operation types, '+rejects+' rejection checks, '+cli+' CLI and '+host+' C# comparisons');
