'use strict';
// Run with checks.py, or pass one or more known-clean local teaching snapshots.
const assert=require('node:assert/strict'),fs=require('node:fs'),readline=require('node:readline');
require('../../web/set-check.js');
const inspect=globalThis.DwgSetChecks.inspect;
const keys=['south','levels','stairs','profile','drain','pipes','hatch','corridor','lobby'];
const sheet=(set,name)=>set.drawings.find(d=>d.drawing.name===name+'.dwg').drawing;
const copy=x=>JSON.parse(JSON.stringify(x));
const line=(l,x,y)=>r=>r.type==='LINE'&&r.layer===l&&r.parts[0][1]===x&&r.parts[0][2]===y;
const type=(kind,l)=>r=>r.type===kind&&r.layer===l;
const first=r=>type('INSERT','A-OPEN')(r)&&[5,8].includes(r.parts.length)&&r.parts[0][1]<4000&&r.parts[0][2]<1000;
const outlet=r=>r.layer==='A-OPEN'&&r.parts.some(p=>p[0]===1);
const slope=r=>type('LINE','A-EDGE')(r)&&r.parts[0][1]===17400&&r.parts[0][3]===9000;
const move=(dx,dy)=>r=>{
  for(const p of r.parts){
    assert.equal(p[0],0);
    for(let i=1;i<p.length;i+=2){p[i]+=dx;p[i+1]+=dy;}
  }
};
const find=(model,key)=>inspect(model).find(r=>r.key===key);
let tests=0;
function pass(model){
  const before=JSON.stringify(model),out=inspect(model);
  assert.equal(JSON.stringify(model),before,'modified input');
  assert.deepEqual(out.map(r=>r.key),keys);
  for(const r of out){
    assert.equal(r.status,'ok',r.key+' '+r.detail);
    assert.equal(r.targets.length,2);
    for(const t of r.targets){
      const rows=model.drawings.find(d=>d.drawing.name===t.sheet).drawing.rows;
      const handles=new Set(rows.map(v=>v.h.toUpperCase()));
      assert(t.handles.length&&t.handles.length<=128&&t.handles.length===new Set(t.handles).size);
      assert(t.handles.every(h=>handles.has(h)),r.key+' stale handles');
    }
  }
  return out;
}
function faults(input){
  function test(key,name,predicate,op,expect='conflict'){
    const model=copy(input),drawing=sheet(model,name),row=drawing.rows.find(predicate);
    assert(row,key+' '+name+' test selector');
    op(row,drawing);
    const check=find(model,key);
    assert.equal(check.status,expect,key+' '+name+' #'+row.h+' '+check.detail);
    if(expect==='conflict'){
      assert(check.targets.some(t=>t.sheet===drawing.name&&t.handles.includes(row.h)),key+' missed changed handle '+row.h);
    }else{
      const known=new Set(drawing.rows.map(v=>v.h));
      assert(check.targets.filter(t=>t.sheet===drawing.name).every(t=>t.handles.every(h=>known.has(h))));
    }
    tests++;
  }
  test('south','plan',first,move(45,0));
  test('south','plan',first,move(0,40));
  test('south','front',first,move(-50,0));
  test('south','front',first,r=>{r.parts[2][1]+=8;r.parts[2][3]+=8;});
  test('levels','section',line('A-OPEN',17760,900),move(0,50));
  test('levels','section',line('A-OPEN',17840,900),move(30,0));
  test('levels','section',r=>type('LWPOLYLINE','A-CUT')(r)&&r.parts[0][1]===5500,move(0,35));
  test('levels','front',r=>type('INSERT','A-OPEN')(r)&&r.parts[0][2]>5000,move(0,50));
  const upper=r=>type('INSERT','A-OPEN')(r)&&r.parts[0][2]>7000;
  test('levels','front',upper,move(50,0));
  test('levels','front',upper,r=>{r.parts[4][3]-=25;});
  test('levels','front',upper,r=>{for(const line of r.parts.slice(4)){line[2]+=30;line[4]+=30;}});
  test('levels','front',upper,r=>{for(const line of r.parts.slice(2,4)){line[1]+=20;line[3]+=20;}});
  test('levels','front',r=>type('LINE','A-CUT')(r)&&r.parts[0][2]>0&&r.parts[0][4]>0,move(0,30));
  test('profile','section',line('A-CUT',5500,0),move(20,0));
  test('profile','section',r=>type('LINE','A-CUT')(r)&&r.parts[0][1]===5500&&r.parts[0][3]===5220,r=>{r.parts[0][3]+=25;});
  test('profile','section',r=>type('LINE','A-EDGE')(r)&&r.parts[0][1]===2420&&r.parts[0][3]===2420&&r.parts[0][4]-r.parts[0][2]<200,move(20,0));
  test('stairs','stair',line('A-EDGE',120,2300),move(20,0));
  test('stairs','stair',line('A-EDGE',10100,2580),move(0,20));
  test('stairs','plan',line('A-EDGE',24120,13060),move(0,55));
  test('stairs','plan',line('A-EDGE',2500,13060),r=>{r.parts[0][3]-=40;});
  test('hatch','stair',type('LWPOLYLINE','A-EDGE'),move(0,60));
  test('hatch','roof',type('LINE','A-ITEM'),move(0,60));
  test('drain','section',slope,r=>{r.parts[0][4]+=25;});
  test('drain','roof',line('A-EDGE',120,9000),move(0,40));
  test('drain','roof',line('A-NOTE',5700,1740),(r,d)=>{
    const heads=d.rows.filter(line('A-NOTE',5700,1740));
    assert.equal(heads.length,2);
    for(const p of heads.map(v=>v.parts[0])){p[2]=9800-p[2];p[4]=9800-p[4];}
  });
  test('pipes','roof',outlet,r=>{r.parts.find(p=>p[0]===1)[1]+=100;});
  test('pipes','front',line('A-EDGE',545,120),move(20,0));
  const ceiling=line('A-ITEM',10080,2700), doorPanel=type('LWPOLYLINE','A-OPEN');
  const middleNose=r=>type('LINE','A-EDGE')(r)&&r.parts[0][1]===12600&&r.parts[0][3]===16200;
  const beam=r=>type('LINE','A-EDGE')(r)&&r.parts[0][1]===10320&&r.parts[0][3]===10080;
  const entryArc=r=>r.layer==='A-OPEN'&&r.parts.some(p=>p[0]===2&&p[1]===13350);
  const post=r=>(type('LWPOLYLINE','A-CUT')(r)&&r.parts[0][3]===13350)||
    (type('LINE','A-CUT')(r)&&r.parts[0][1]===13350&&r.parts[0][3]===13350);
  test('corridor','section',ceiling,move(0,100));
  for(const [i,delta] of [[0,100],[2,-100],[4,100]]){
    const selection=copy(input),lines=sheet(selection,'section').rows.filter(type('LINE','A-ITEM')).sort((a,b)=>a.parts[0][2]-b.parts[0][2]);
    move(0,delta)(lines[i]);
    const hit=find(selection,'corridor');
    assert.equal(hit.status,'conflict');
    assert(hit.detail.includes('第 '+(i+1)+' 层')&&hit.detail.includes((delta>0?'高':'低')+' 100 mm'));
    const group=hit.targets.find(t=>t.sheet==='section.dwg');
    assert(group.handles.includes(lines[i].h.toUpperCase())&&group.handles.length===6);
    move(0,-delta)(lines[i===0?2:0]);
    const mixed=find(selection,'corridor');
    assert(mixed.status==='conflict'&&mixed.detail.includes('各层吊顶'));
    tests+=2;
  }
  test('corridor','section',ceiling,r=>{r.parts[0][3]+=25;});
  test('corridor','section',ceiling,r=>{r.parts[0][4]+=30;});
  test('corridor','section',ceiling,move(0,-600));
  test('corridor','section',beam,r=>{r.parts[0][2]=r.parts[0][4]=2700;});
  test('corridor','section',doorPanel,move(50,0));
  test('corridor','section',doorPanel,move(0,50));
  const officeLeaf=p=>p[0]===0&&p[1]===1150&&p[2]===7680;
  test('corridor','plan',r=>r.layer==='A-OPEN'&&r.parts.some(officeLeaf),
    r=>move(20,0)({parts:[r.parts.find(officeLeaf)]}),'pending');
  test('lobby','front',doorPanel,move(0,15));
  test('lobby','front',line('A-OPEN',14400,0),move(30,0));
  test('lobby','front',line('A-OPEN',13350,2100),move(0,-60));
  test('lobby','plan',middleNose,move(0,-30));
  test('lobby','plan',middleNose,move(30,0));
  test('lobby','front',middleNose,move(0,25));
  test('lobby','front',line('A-EDGE',9720,0),move(20,0));
  test('lobby','plan',entryArc,r=>{r.parts.find(p=>p[0]===2&&p[1]===13350)[3]+=50;},'pending');
  test('lobby','plan',post,move(50,0),'pending');
  if(!sheet(input,'plan').rows.some(type('LWPOLYLINE','A-CUT'))){
    test('lobby','plan',post,(r,d)=>d.rows.splice(d.rows.indexOf(r),1),'pending');
    test('lobby','plan',post,(r,d)=>d.rows.push({...r,h:'ABFE0010'}),'pending');
  }
  for(const [key,name,selector] of [
    ['south','plan',first],['levels','section',line('A-OPEN',17760,900)],
    ['stairs','stair',line('A-EDGE',120,2300)],['profile','section',line('A-CUT',5500,0)],
    ['hatch','stair',type('LINE','A-ITEM')],['drain','section',slope],['pipes','roof',outlet],
    ['corridor','section',ceiling],['corridor','section',beam],['lobby','plan',entryArc],['lobby','front',doorPanel]
  ]){
    test(key,name,selector,(r,d)=>{d.rows.splice(d.rows.indexOf(r),1);},'pending');
    test(key,name,selector,(r,d)=>d.rows.push({...r,h:'ABFE0000'}),'pending');
    test(key,name,selector,(r,d)=>{d.layers.find(l=>l.name===r.layer).off=true;},'pending');
  }
  test('south','plan',first,r=>{r.partial=true;},'pending');
  test('south','front',first,r=>{r.parts[0][1]=NaN;},'pending');
  test('south','plan',first,r=>{r.parts[0][1]+=10;},'pending');
  test('south','front',first,r=>{r.parts[0][1]+=10;},'pending');
  test('profile','plan',line('A-CUT',1800,-840),r=>{r.parts[0][3]-=840;},'pending');
  test('south','plan',first,(r,d)=>{d.layers.find(l=>l.name==='0').off=true;},'pending');
  const pending=m=>{assert.deepEqual(inspect(m).map(r=>r.status),keys.map(()=>'pending'));tests++;};
  pending(null);pending({});pending({...input,format:'other'});pending({...input,drawings:input.drawings.slice(1)});
  pending({...input,code:'p0000'});pending({...input,project:null});
  for(const change of [
    d=>{d.name='notes.dwg';},d=>{d.name='roof.dwg';},d=>{d.rows=[];},
    d=>{d.unit='Meters';},d=>{d.sha='NEW';},d=>{d.library=true;},d=>{d.incomplete=1;},
    d=>{d.rows[0].h=d.rows[1].h.toLowerCase();},d=>{d.rows=sheet(input,'front').rows;}
  ]){
    const model=copy(input);
    change(sheet(model,'plan'));pending(model);
  }
  const altered=copy(input);
  for(const {drawing:d} of altered.drawings.reverse()){
    d.unit='毫米';d.selected=[];d.name=d.name.toUpperCase();
    for(const row of d.rows.reverse()){
      row.h=row.h.toLowerCase();
      if(row.type==='TEXT'){row.text='NOT A LEVEL';row.parts[0][5]='NOT A LEVEL';}
      if(row.type==='INSERT'){row.block='unknown';row.placement=[0,0,1,0];}
      if(row.type==='LINE'){
        const [t,x,y,u,v]=row.parts[0];
        row.parts[0]=[t,u,v,x,y];
      }
    }
  }
  pass(altered);tests++;
  const furniture=copy(input);
  const plan=sheet(furniture,'plan');
  plan.rows.push({...copy(plan.rows.find(first)),h:'ABFE0000',layer:'A-ITEM',block:'C1'});
  pass(furniture);tests++;
  const section=sheet(furniture,'section');
  section.rows=section.rows.filter(r=>r.layer!=='A-ITEM');
  assert.deepEqual(inspect(furniture).filter(r=>r.status!=='ok').map(r=>[r.key,r.status]),[['corridor','pending']]);tests++;
}
// Same WCS measurements, but door leaves and swings, stair windows and roof
// outlets are picked as units with a common CAD handle. Never key on a name.
function references(input){
  const model=copy(input);
  for(const key of ['plan','stair','roof']){
    const drawing=sheet(model,key),rows=drawing.rows,merged=[];
    for(let i=0;i<rows.length;){
      const row=rows[i],p=row.parts[0];
      let n=1;
      if(row.layer==='A-OPEN'){
        if(key==='roof'&&p[0]===1)n=3;
        if(key==='stair'&&p[0]===0&&p[2]===p[4])n=5;
        if(p[0]===0&&rows[i+1].type==='ARC')n=[750,1050].includes(rows[i+1].parts[0][3])?4:2;
      }
      const group=rows.slice(i,i+n);
      assert(group.every(r=>r.layer===row.layer));
      merged.push(n===1?row:{...row,type:'INSERT',block:'unknown',parts:group.flatMap(r=>r.parts)});
      i+=n;
    }
    drawing.rows=merged;
    assert(merged.length<rows.length);
  }
  return model;
}
// Re-measure five independent DWGSETVIEW exports from office_workflow.py.
// Compare the embedded source to this checkout before using it. Never execute
// code supplied by the report itself.
function workflow(file,phase){
  const raw=fs.readFileSync(file),page=fs.readFileSync(file.slice(0,-5)+'.html','utf8');
  const sha=require('node:crypto').createHash('sha256').update(raw).digest('hex');
  assert(page.includes('<meta name="set-sha256" content="'+sha+'">'));
  assert(page.includes('<script type="application/json" id="set-snapshot">'+raw.toString('utf8')+'</script>'));
  const source=fs.readFileSync(require.resolve('../../web/set-check.js'),'utf8').trim().replace(/\r\n/g,'\n');
  assert(page.replace(/\r\n/g,'\n').includes(source),'Stale check implementation in CAD viewer');
  const data=JSON.parse(raw),checks=inspect(data);
  assert.deepEqual(checks.map(r=>r.key),keys);
  const anomalies=checks.filter(c=>c.status!=='ok').map(c=>c.key+':'+c.status);
  const changed=['corridor:conflict'];
  const expected={initial:[], 'branch-roof':['hatch:conflict',...changed],recheck:changed,'back-plan':[],'redo-plan':changed};
  assert.deepEqual(anomalies,expected[phase]);
  if(anomalies.length){
    const item=checks.find(c=>c.key==='corridor');
    assert(item.detail.includes('第 1 层吊顶净高 2800 mm')&&item.detail.includes('高 100 mm'));
    const ceiling=sheet(data,'section').rows.find(line('A-ITEM',10080,2800));
    assert(ceiling&&item.targets.some(t=>t.sheet==='section.dwg'&&t.handles.includes(ceiling.h)));
  }
  process.stdout.write(JSON.stringify({code:data.code,sha,checks:checks.length,anomalies}));
}
async function main(){
  const paths=process.argv.slice(2);let count=0;
  if(paths.length===3&&paths[0]==='--workflow')return workflow(paths[1],paths[2]);
  if(paths.length){
    for(const path of paths){
      const set=JSON.parse(fs.readFileSync(path,'utf8'));
      pass(set);faults(set);count++;
    }
  }else{
    const lines=readline.createInterface({input:process.stdin,crlfDelay:Infinity});
    for await (const line of lines){
      const {window,storey,setback,model}=JSON.parse(line);
      const detail=Object.fromEntries(pass(model).map(r=>[r.key,r.detail]));
      assert(detail.south.includes(String(window))&&detail.south.includes(String(setback)));
      assert(detail.levels.includes(String(storey))&&detail.profile.includes(String(storey/24)));
      assert(detail.lobby.includes('内退 '+setback+' mm')&&detail.lobby.includes('2100 mm'));
      assert(detail.corridor.includes('2700 mm')&&detail.corridor.includes('间距 '+(storey-480-2700)+' mm'));
      if((window===1500&&storey===3360&&setback===900)||(window===1800&&storey===3600&&setback===1500)||
        (window===2100&&storey===3840&&setback===1800)){
        faults(model);
        const inserted=references(model);
        pass(inserted);faults(inserted);
      }
      count++;
    }
    assert.equal(count,210);
  }
  console.log('PASS',count,'five-view sets,',tests,'fault and invariance checks');
}
main().catch(error=>{console.error(error);process.exitCode=1;});
