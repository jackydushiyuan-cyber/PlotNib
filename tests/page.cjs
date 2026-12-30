// Offline tests. Node.js 20+; no external packages or user drawings are used.
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm'),assert=require('node:assert/strict');
const get=n=>fs.readFileSync(path.join(__dirname,'..',n),'utf8');
const env=vm.createContext({TextEncoder});
const api=vm.runInContext(
  get('web/geometry.js')+'\n'+get('web/tasks.js')+'\n'+get('web/project.js')+
  '\n;({bounds,validateContext,proposal,merge,taskText,emptyContext,parseReply,distance,readBook,reviewRows,moveSummary})',env);
const example=api.parseReply(get('examples/study.json'));
const r=api.proposal(example,api.emptyContext(),new Set());
assert.equal(r.changes.length,4);
assert.deepEqual(Array.from(api.merge(r.after)),[0,0,4200,6600]);
const base='c'.repeat(64);
const ctx=api.validateContext({
  format:'dwg-context/1',name:'test',sha:base,unit:'Millimeters',
  layers:[{name:'room',color:7},{name:'review',locked:true},{name:'walls',off:true}],
  rows:[{h:'A1',type:'LINE',layer:'room',parts:[[0,10,20,10,80]]},
        {h:'A2',type:'ARC',layer:'room',parts:[[2,0,0,10,0,Math.PI/2]]},
        {h:'A3',type:'TEXT',layer:'review',text:'Private value',parts:[[4,200,100,5,0,'Private value',0,0,1]]},
        {h:'A4',type:'TCH_WALL',layer:'room',parts:[[0,0,20,30,20]]}]
});
ctx.rows.forEach(api.bounds);
const picked=new Set(['A1','A2','A3','A4']);
const move={op:'move',handle:'A1',by:[300,-10]},copy={...move,op:'copy'};
const plan=ops=>({format:'plotnib/1',title:'test',base,operations:ops});
const apply=(ops,selected=picked)=>api.proposal(plan(ops),ctx,selected);
const brief=api.taskText(ctx,[ctx.rows[0]],'move 300','keep seats');
assert.ok(brief.includes('A1')&&!brief.includes('Private value')&&brief.includes(base));
assert.equal(ctx.unit,'毫米');
assert.deepEqual(Array.from(apply([move]).after[0].box),[310,10,310,70]);
assert.deepEqual(Array.from(ctx.rows[0].box),[10,20,10,80]);
assert.equal(api.distance(ctx.rows[0],15,30),5);
assert.equal(apply([copy,move]).before.size,1);
assert.equal(apply([copy]).before.size,0);
// Non-zero base, prior 90-degree rotation and 2x scaling. The reference
// geometry intentionally starts away from the insertion point.
{
  const desk={type:'INSERT',h:'DD',layer:'room',block:'办公桌',placement:[100,200,2,90],
    parts:[[0,100,204,96,208],[1,96,208,4],[2,100,200,8,Math.PI/2,Math.PI],
           [3,100,204,96,208,100,208],[4,100,204,8,Math.PI/2,'M',0,0,1]]};
  const symbol={op:'insert',layer:'room',at:[50,100],rotation:0,scale:.5,block:'办公桌'};
  const p=plan([symbol]);
  function simulate(item){
    const db=api.validateContext({...ctx,rows:[structuredClone(item)]});
    return api.proposal(p,db,new Set());
  }
  const draw=simulate(desk);
  const parts=draw.after[0].parts;
  assert.match(draw.changes[0],/轮廓预览/);
  const approx=(p,values)=>assert.deepEqual(Array.from(p,v=>typeof v==='number'?+v.toFixed(7):v),values);
  approx(parts[0],[0,51,100,52,101]);approx(parts[1],[1,52,101,1]);
  approx(parts[2],[2,50,100,2,0,1.5707963]);approx(parts[3],[3,51,100,52,101,52,100]);
  approx(parts[4],[4,51,100,2,0,'M',0,0,1]);approx(desk.parts[0],[0,100,204,96,208]);
  const request=api.taskText(ctx,[api.bounds(desk)],'复制办公桌','');
  assert(request.includes('"placement"')&&request.includes('"rotation": 90'));
  assert(!brief.includes('办公桌'));
  const alias=(block,rows,selected=[])=>api.proposal(plan([{...symbol,block}]),
    api.validateContext({...ctx,rows:structuredClone(rows)}),new Set(selected)).after[0];
  const first={...desk,block:'桌Desk'},second={...desk,h:'DE',block:'桌DESK',parts:[[1,100,200,12]]};
  approx(alias('桌desk',[first]).parts[0],[0,51,100,52,101]);
  approx(alias('桌DESK',[first,second]).parts[0],[1,50,100,3]); // Exact wins.
  approx(alias('桌desk',[first,second]).parts[0],[1,50,100,0]); // Ambiguous.
  approx(alias('桌DESK',[first,{...second,locked:true}]).parts[0],[1,50,100,0]);
  approx(alias('桌desk',[first,{...second,block:first.block}],['DE']).parts[0],[1,50,100,3]);
  approx(alias('桌DESK',[{...first,block:'桌DESK'}]).parts[0],[1,50,100,0]); // Kelvin sign.
  approx(alias('卓DESK',[first]).parts[0],[1,50,100,0]);
  for(const change of [{locked:true},{partial:true},{placement:null},{layer:'walls'},{block:'窗'}]){
    const preview=simulate({...desk,...change});
    assert.match(preview.changes[0],/仅标插入点/);
    approx(preview.after[0].parts[0],[1,50,100,0]);
  }
  for(const change of [{type:'TEXT'},{block:null},{placement:[1,2,0,90]},{placement:[1,2,-1,90]},
      {placement:[1,2,1,NaN]},{placement:[1,2,1]},{placement:[1,2,'1',0]},{placement:[1,2,1,450]}])
    assert.throws(()=>simulate({...desk,...change}));
}
assert.ok(api.parseReply(JSON.stringify(plan([move]))).base===base);
assert.throws(()=>apply([move],new Set()));
assert.throws(()=>apply([move],new Set(['A2'])));
assert.throws(()=>apply([move,copy]));
assert.throws(()=>api.proposal({...plan([move]),base:'d'.repeat(64)},ctx,picked));
assert.throws(()=>api.proposal({...plan([move]),extra:{}},ctx,picked));
assert.throws(()=>api.validateContext({...ctx,rows:[ctx.rows[0],{...ctx.rows[0],h:'a1'}]}));
assert.throws(()=>api.validateContext({...ctx,rows:[{...ctx.rows[0],parts:[[1,0,0,-1]]}]}));
const denied=[
  {...move,handle:'A3'},{...move,handle:'A4'},{...move,by:[0,0]},
  {...move,op:'erase'},{...move,code:'no'},{...move,by:[NaN,7]},{...move,by:[0,1e12]},
  {op:'line',layer:'review',a:[0,0],b:[20,20]},{op:'line',layer:'walls',a:[0,0],b:[20,20]},
  {op:'setText',handle:'A1',text:'x'},{op:'setLayer',handle:'A2',layer:'../path'},
  {op:'arc',layer:'0',center:[2,3],radius:0,start:0,end:90},
  {op:'polyline',layer:'room',points:[[1,2],[0,1],[1,2]],closed:true},
  {op:'text',layer:'room',at:[1,2],height:1,rotation:0,text:'%<field>%'}
];
for(const op of denied)assert.throws(()=>apply([op]),undefined,op.op);
assert.equal(apply([{op:'arc',layer:'room',center:[0,0],radius:2,start:315,end:45}]).after[0].box[2],2);
console.log('PASS: NEW example, scope, units, geometry, version and '+denied.length+' rejected edits');
const basic=structuredClone(ctx);
const pageData=(left,right,related=true)=>({format:'plotnib/project-view/1',leftLabel:'p1',rightLabel:'p2',leftNote:'a',rightNote:'b',
    sheets:[{left:structuredClone(left),right:structuredClone(right),related}]});
basic.rows[0].origin='c'.repeat(32);
const moved=structuredClone(basic);
moved.sha='a'.repeat(64);
moved.rows[0].h='FF1';
moved.rows[0].parts[0]=[0,30,20,30,80];
moved.rows[1].parts[0][1]+=1e-10;
moved.rows.pop();moved.rows.push({type:'LINE',h:'AA',parts:[[0,10,10,20,20]],layer:'room'});
const pair=api.readBook(pageData(basic,moved)).sheets[0];
assert.deepEqual(Array.from(pair.items,x=>x.kind),['修改','新增','删除']);
assert.equal(api.moveSummary(pair.items[0].old,pair.items[0].row,'毫米'),'右移 20 毫米');
const diagonal={parts:[[0,0,0,10,10]],box:[0,0,10,10]};
const mirror={parts:[[0,30,0,20,10]],box:[20,0,30,10]};
assert.equal(api.moveSummary(diagonal,mirror,'毫米'),'轮廓或属性变化');
const offset={parts:[[0,20,0,30,10]],box:mirror.box};
assert.equal(api.moveSummary(diagonal,offset,'毫米'),'右移 20 毫米');
assert.equal(api.moveSummary(diagonal,{...offset,partial:true},'毫米'),'轮廓或属性变化');
const circle={parts:[[1,0,0,3]],box:[-3,-3,3,3]};
assert.equal(api.moveSummary(circle,{parts:[[1,0,12,3]],box:[-3,9,3,15]},'毫米'),'上移 12 毫米');
assert.equal(api.moveSummary(circle,{parts:[[1,0,12,5]],box:[-5,7,5,17]},'毫米'),'轮廓或属性变化');
assert.equal(api.readBook(pageData(basic,null)).sheets[0].items.length,0);
assert.equal(api.readBook(pageData(basic,moved,false)).sheets[0].items.length,0);
assert.equal(api.readBook(pageData(basic,{...moved,unit:'Inches'})).sheets[0].related,false);
const collision=structuredClone(basic);
collision.rows[1].origin=collision.rows[0].origin;
assert.throws(()=>api.readBook(pageData(basic,collision)));
collision.rows[1].origin='bad';
assert.throws(()=>api.readBook(pageData(basic,collision)));
assert.throws(()=>api.readBook(pageData(basic,{...moved,name:'unrelated'})));
const renamed=structuredClone(basic);
renamed.rows[0].h='FF2';
assert.equal(api.readBook(pageData(basic,renamed)).sheets[0].items.length,0);
console.log('PASS: offline project review, stable IDs, geometry tolerance, additions, removals and unrelated drawings');
