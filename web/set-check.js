// Explicit opt-in checks for the five-view teaching model. All distances are
// WCS millimetres. File names select slots only. Labels, block names, handles
// and editable placement hints never supply a measured value.
;(function (host) {
  'use strict';
  const CUT='A-CUT', EDGE='A-EDGE', OPEN='A-OPEN', ITEM='A-ITEM', NOTE='A-NOTE';
  const names=['plan','front','section','stair','roof'];
  const eq=(a,b)=>Math.abs(a-b)<=0.01;
  const fmt=v=>String(Math.round(v*1000)/1000);
  const byX=(a,b)=>a.x-b.x, byY=(a,b)=>a.y-b.y;
  const same=(a,b)=>a.length===b.length&&a.every((v,i)=>eq(v,b[i]));
  const distinct=(arr,field)=>arr.every((r,i)=>!i||r[field]-arr[i-1][field]>0.01);
  const width=r=>r.u-r.x, height=r=>r.v-r.y, mid=r=>(r.x+r.u)/2;
  const horizontal=r=>eq(r.y,r.v), vertical=r=>eq(r.x,r.u);
  const sha=s=>typeof s==='string'&&/^[0-9a-f]{64}$/.test(s);
  const bad='需要完整的五张教学图快照及其版本信息。';
  function targets(refs) {
    const groups=new Map();
    for(const r of refs){
      if(!r||!r.sheet||!r.h)continue;
      if(!groups.has(r.sheet)&&groups.size<2)groups.set(r.sheet,new Set());
      const hs=groups.get(r.sheet);
      if(hs&&hs.size<128)hs.add(r.h);
    }
    return Array.from(groups,([sheet,hs])=>({sheet,handles:Array.from(hs)}));
  }
  function result(status,detail,refs=[]){return {status,detail,targets:targets(refs)};}
  function need(test,detail,refs){if(!test)throw result('pending',detail,refs);}
  function compare(test,detail,refs){if(!test)throw result('conflict',detail,refs);}
  function count(rows,n,what){
    need(rows.length===n,what+'应能唯一识别 '+n+' 项，当前识别到 '+rows.length+' 项。',rows);
    return rows;
  }
  function one(rows,what){return count(rows,1,what)[0];}
  function array(p,k,n){return Array.isArray(p)&&p.length===n&&p[0]===k&&p.every(v=>Number.isFinite(v)&&Math.abs(v)<1e8);}
  // Normalise the two endpoints without treating the storage direction as an arrow.
  function segment(p,r){
    need(array(p,0,5),'线段没有完整的平面坐标。',[r]);
    let [,x,y,u,v]=p;
    if(eq(x,u)?y>v:x>u)[x,y,u,v]=[u,v,x,y];
    need(!eq(x,u)||!eq(y,v),'检测到退化线段。',[r]);
    return {sheet:r.sheet,h:r.h,x,y,u,v};
  }
  function rectangle(p,r){
    need(array(p,0,11)&&eq(p[1],p[9])&&eq(p[2],p[10]),'需要闭合的四边轮廓。',[r]);
    const xs=[p[1],p[3],p[5],p[7]],ys=[p[2],p[4],p[6],p[8]];
    const x=Math.min(...xs),u=Math.max(...xs),y=Math.min(...ys),v=Math.max(...ys);
    const corners=new Set();
    for(let i=0;i<4;i++){
      const j=(i+1)%4;
      need((eq(xs[i],x)||eq(xs[i],u))&&(eq(ys[i],y)||eq(ys[i],v))&&
        (eq(xs[i],xs[j])!==eq(ys[i],ys[j])),'轮廓不是可量取的正交矩形。',[r]);
      corners.add(2*Number(eq(xs[i],u))+Number(eq(ys[i],v)));
    }
    need(corners.size===4,'矩形顶点重复。',[r]);
    return {sheet:r.sheet,h:r.h,x,y,u,v};
  }
  // Current plans have continuous trimmed wall faces. Scan the actual cut
  // edges in horizontal bands; the old rectangular teaching walls still work.
  function wallCells(strokes,slot){
    need(strokes.length<=480,'墙线数量超过教学图核验范围。');
    const heads=strokes.filter(l=>!horizontal(l)&&!vertical(l));
    const shafts=strokes.filter(l=>horizontal(l)&&heads.some(t=>eq(l.u,t.u)&&eq(l.v,t.v)));
    const walls=strokes.filter(l=>!heads.includes(l)&&!shafts.includes(l)&&
      !shafts.some(t=>vertical(l)&&eq(l.x,t.x)&&l.y<t.y&&t.y<l.v));
    need(slot==='plan'?heads.length===4&&shafts.length===2:heads.length===0,'墙边与剖切符号无法分离。');
    const points=new Map(),levels=new Set(),faces=walls.filter(vertical);
    for(const l of walls){
      for(const [x,y] of [[l.x,l.y],[l.u,l.v]]){
        const key=x+','+y;
        if(!points.has(key))points.set(key,[]);
        points.get(key).push(l);
        levels.add(y);
      }
    }
    for(const join of points.values()){
      need(join.length===2&&vertical(join[0])!==vertical(join[1]),'墙体轮廓在交点处未闭合或有重线。',join);
    }
    const stops=[...levels].sort((a,b)=>a-b),bands=[];
    for(let i=1;i<stops.length;i++){
      const y=stops[i-1],v=stops[i];
      const row=faces.filter(l=>l.y<=y&&v<=l.v).sort(byX);
      need(row.length%2===0&&distinct(row,'x'),'墙体内外皮无法配对。',row);
      const spans=new Map();
      for(let k=0;k<row.length;k+=2)spans.set(row[k].x+','+row[k+1].x,[row[k],row[k+1]]);
      bands.push(spans);
    }
    let prior=new Map();
    const cells=[];
    for(const [i,band] of bands.entries()){
      // A perpendicular wall passing through this strip retains its side faces.
      // Split only where the same solid interval exists immediately on both sides.
      const through=i&&i+1<bands.length?[...bands[i-1]].filter(([key])=>bands[i+1].has(key)).flatMap(([,pair])=>pair):[];
      const next=new Map();
      for(const [a,b] of band.values()){
        const edges=[a,...through.filter(t=>a.x<t.x&&t.x<b.x),b];
        for(let k=1;k<edges.length;k++){
          const left=edges[k-1],right=edges[k],key=left.x+','+right.x;
          const cell=prior.get(key)||{sheet:left.sheet,h:left.h,x:left.x,u:right.x,y:stops[i]};
          if(!prior.has(key))cells.push(cell);
          cell.v=stops[i+1];next.set(key,cell);
        }
      }
      prior=next;
    }
    return cells;
  }
  function scene(entry,slot){
    const c=entry.drawing,sheet=c.name;
    need(Number.isSafeInteger(entry.version)&&entry.version>0&&entry.version<=2147483647&&c.format==='dwg-context/1'&&sha(c.sha)&&!c.library,bad);
    need(c.unit==='Millimeters'||c.unit==='毫米',sheet+' 缺少毫米单位。');
    need(c.incomplete===0&&Array.isArray(c.rows)&&c.rows.length<=4096&&Array.isArray(c.layers)&&c.layers.length<=256,
      sheet+' 的投影不全或超过教学样例范围。');
    const layers=new Map(),seen=new Set(),raw=[];
    for(const l of c.layers){
      need(l&&typeof l.name==='string'&&!layers.has(l.name),sheet+' 图层定义缺失或重复。');
      layers.set(l.name,l);
    }
    for(const r of c.rows){
      need(r&&typeof r.h==='string'&&/^[1-9a-f][0-9a-f]{0,15}$/i.test(r.h)&&!seen.has(r.h.toUpperCase())&&
        typeof r.type==='string'&&layers.has(r.layer)&&!r.partial&&Array.isArray(r.parts)&&r.parts.length,
        sheet+' 存在重复句柄或不完整图元。');
      seen.add(r.h.toUpperCase());
      const row={sheet,h:r.h.toUpperCase(),type:r.type,layer:r.layer,parts:r.parts};
      // Unpack door and outlet parts in WCS for measurement only. Selecting any
      // part must point back to its real, single block reference in the DWG.
      const tags=r.parts.map(p=>p?.[0]);
      const door=(slot==='plan'||slot==='stair')&&tags.includes(2);
      const outlet=slot==='roof'&&tags.includes(1);
      if(r.layer===OPEN&&r.type==='INSERT'&&(door||outlet)){
        need(layers.get('0')?.off===false,'门窗或雨水口的块内图层不可见。',[row]);
        const lines=tags.filter(t=>t===0).length;
        need(door?(lines===1||lines===2)&&tags.filter(t=>t===2).length===lines&&tags.length===2*lines:
          tags.length===3&&lines===2,'门扇或雨水口的图块构造不完整。',[row]);
        for(const part of r.parts)raw.push({...row,type:['LINE','CIRCLE','ARC'][part[0]],parts:[part]});
      }else raw.push(row);
    }
    const rows=(l,t)=>raw.filter(r=>r.layer===l&&r.type===t);
    const visible=(...ls)=>ls.forEach(l=>need(layers.get(l)?.off===false,sheet+' 的 '+l+' 层缺失、冻结或关闭。'));
    function shapes(l,t,read){
      visible(l);
      return rows(l,t).map(r=>{
        need(r.parts.length===1,sheet+' 图元分解后不能唯一量取。',[r]);
        return read(r.parts[0],r);
      });
    }
    const lines=l=>shapes(l,'LINE',segment), boxes=l=>shapes(l,'LWPOLYLINE',rectangle);
    // A light applicability gate, independent of text and insertion names.
    const cuts=boxes(CUT);
    if(!cuts.length&&(slot==='plan'||slot==='stair'))cuts.push(...wallCells(lines(CUT),slot));
    const wide=cuts.filter(b=>width(b)>9000);
    const signature=slot==='plan'?cuts.length>=25&&cuts.filter(b=>height(b)>15000).length===2:
      slot==='front'?lines(CUT).filter(l=>vertical(l)&&height(l)>14000).length===2&&rows(OPEN,'INSERT').length>=20:
      slot==='section'?wide.length>=4&&cuts.length>=20:
      slot==='stair'?cuts.filter(b=>height(b)>5000).length>=5&&rows(EDGE,'LINE').length>=50:
      wide.length===1&&height(wide[0])>15000&&rows(OPEN,'CIRCLE').length>=5;
    need(signature,sheet+' 缺少相应教学视图的主要几何特征。');
    return {sheet,cuts,visible,rows,lines,boxes,shapes};
  }
  function read(snapshot){
    need(snapshot&&snapshot.format==='plotnib/set-view/1'&&sha(snapshot.project)&&typeof snapshot.code==='string'&&
      /^p[0-9]{4,10}$/.test(snapshot.code)&&+snapshot.code.slice(1)>0&&Array.isArray(snapshot.drawings)&&snapshot.drawings.length===5,bad);
    const model={};
    for(const slot of names){
      const list=snapshot.drawings.filter(e=>e&&e.drawing&&typeof e.drawing.name==='string'&&e.drawing.name.toLowerCase()===slot+'.dwg');
      need(list.length===1,bad);
      model[slot]=scene(list[0],slot);
    }
    return model;
  }
  function planFrame(r){
    need(r.parts.length===5,'平面窗四线及中梃不完整。',[r]);
    const strokes=r.parts.map(p=>segment(p,r)),bars=count(strokes.filter(horizontal),4,'窗框横线').sort(byY);
    const mullion=one(strokes.filter(vertical),'平面窗中梃'),a=bars[0],b=bars[3];
    need(bars.every(l=>eq(l.x,a.x)&&eq(l.u,a.u))&&distinct(bars,'y')&&eq(mullion.y,a.y)&&eq(mullion.v,b.y)&&
      a.x<mullion.x&&mullion.x<a.u,'平面窗边界或分格不明确。',[r]);
    return {...a,v:b.y,division:mullion.x};
  }
  function frontFrame(r){
    need(r.parts.length===8,'立面窗框及分格线不完整。',[r]);
    const boxes=count(r.parts.filter(p=>p?.length===11).map(p=>rectangle(p,r)),2,'立面窗内外框').sort(byX);
    const [a,b]=boxes;
    need(a.x<b.x&&a.y<b.y&&a.u>b.u&&a.v>b.v,'立面窗内外框无法区分。',[r]);
    const lines=r.parts.filter(p=>p?.length!==11).map(p=>segment(p,r));
    const bars=count(lines.filter(vertical),2,'立面窗中梃').sort(byX);
    const rails=lines.filter(horizontal).sort(byX);
    need(bars[0].x>b.x&&bars[1].x<b.u&&distinct(bars,'x')&&bars.every(l=>same([l.y,l.v],[b.y,b.v]))&&
      rails.length===4,'立面窗的双线中梃不完整。',[r]);
    const left=rails.slice(0,2).sort(byY),right=rails.slice(2).sort(byY);
    const joined=distinct(left,'y')&&left.every((line,i)=>line.y>b.y&&line.y<b.v&&
      same([line.x,line.u,right[i].x,right[i].u,line.y],[b.x,bars[0].x,bars[1].x,b.u,right[i].y]));
    return {...a,division:(bars[0].x+bars[1].x)/2,joined,rails:left.map(l=>l.y-a.y)};
  }
  function frontRows(front){
    front.visible(OPEN,'0');
    const all=count(front.rows(OPEN,'INSERT'),30,'立面五排窗').map(frontFrame).sort(byY);
    const rows=[];
    for(let i=0;i<5;i++){
      const row=all.slice(i*6,i*6+6).sort(byX);
      need(row.every((w,k)=>!k||row[k-1].u<w.x)&&(!i||Math.max(...rows[i-1].map(w=>w.v))<all[i*6].y),
        '立面窗存在重叠，无法按层和开间唯一配对。',row);
      rows.push(row);
    }
    return rows;
  }
  function south({plan,front}){
    plan.visible(OPEN,'0');
    const walls=plan.cuts.filter(b=>height(b)>15000);
    const split=(walls[0].y+walls[0].v)/2;
    const low=count(plan.rows(OPEN,'INSERT'),12,'首层南北窗').map(planFrame).filter(w=>w.v<split);
    const windows=count(low,6,'首层南窗').sort(byX),elevation=frontRows(front)[0];
    need(windows.every((w,i)=>!i||windows[i-1].u<w.x),'首层南窗位置重叠，无法唯一配对。',windows);
    const jambs=plan.cuts.filter(b=>b.y<split/2&&width(b)>height(b));
    for(const [i,w] of windows.entries()){
      const f=elevation[i],pair=[w,f],name='从西向东第 '+(i+1)+' 樘窗';
      compare(same([w.x,w.u,w.division],[f.x,f.u,f.division]),name+'的左缘、右缘和中梃 X 坐标，平面 '+
        [w.x,w.u,w.division].map(fmt).join(' / ')+'，立面 '+[f.x,f.u,f.division].map(fmt).join(' / ')+' mm。',pair);
      const left=one(jambs.filter(b=>eq(b.u,w.x)),name+'左侧墙垛'),right=one(jambs.filter(b=>eq(b.x,w.u)),name+'右侧墙垛');
      compare([left,right].every(b=>eq(b.y,w.y)&&eq(b.v,w.v)),name+'窗线起点 Y 为 '+fmt(w.y)+
        ' mm，左右墙垛起点为 '+fmt(left.y)+' / '+fmt(right.y)+' mm，墙厚范围未对齐。',[w,f,left,right]);
    }
    const widths=Array.from(new Set(windows.map(w=>fmt(width(w)))));
    const y=windows.map(w=>w.y);
    return result('ok','首层六对窗的两侧边、中梃与墙垛对齐。窗宽 '+widths.join(' / ')+' mm，窗线进退差 '+fmt(Math.max(...y)-Math.min(...y))+' mm。',[...windows,...elevation]);
  }
  function slabs(section){
    const floors=count(section.cuts.filter(b=>width(b)>9000),6,'剖面地板、楼板及屋面板').sort((a,b)=>a.v-b.v);
    need(distinct(floors,'v')&&floors.every(b=>height(b)<500)&&eq(floors[0].v,0)&&eq(floors[0].x,0),
      '剖面没有清晰的零标高和进深基准。',floors);
    return floors;
  }
  function levels({section,front}){
    const floors=slabs(section),rows=frontRows(front),depth=floors[0].u;
    const south=count(section.lines(OPEN).filter(l=>vertical(l)&&l.x>depth/2),20,'剖面南窗四线').sort(byY);
    const strip=one(section.cuts.filter(b=>eq(b.y,0)&&eq(b.u,depth)&&width(b)<500),'剖面首层窗台墙');
    const ref=south[0].y,steps=[];
    for(let i=0;i<5;i++){
      const four=south.slice(4*i,4*i+4).sort(byX),floor=floors[i],h=floors[i+1].v-floor.v;
      need(distinct(four,'x')&&(!i||south[i*4-1].v<south[i*4].y),'剖面窗线重叠或层次不明确。',four);
      const bad=four.find(w=>!eq(w.y,four[0].y)||!eq(w.v,four[0].v));
      compare(!bad,'第 '+(i+1)+' 层剖面四条窗线的上下端没有对齐。',[...four,rows[i][0]]);
      const window=four[0];
      for(const [k,line] of four.entries()){
        const station=strip.x+k*width(strip)/3;
        compare(eq(line.x,station),'第 '+(i+1)+' 层第 '+(k+1)+' 条窗线相对沿墙厚均布的位置偏移 '+fmt(line.x-station)+' mm。',[line,strip,rows[i][0]]);
      }
      for(const [bay,f] of rows[i].entries()){
        const refWindow=rows[0][bay],name='第 '+(i+1)+' 层第 '+(bay+1)+' 樘窗';
        compare(f.joined,name+'横档接缝与中梃或内框未对齐。',[f,...four]);
        compare(same([f.x,f.u,f.division,...f.rails],[refWindow.x,refWindow.u,refWindow.division,...refWindow.rails]),
          name+'相对首层同开间的左右边及中梃偏差 '+
          [f.x-refWindow.x,f.u-refWindow.u,f.division-refWindow.division].map(fmt).join(' / ')+
          ' mm，横档相对窗底偏差 '+f.rails.map((value,k)=>fmt(value-refWindow.rails[k])).join(' / ')+' mm。',[f,refWindow,...four]);
        compare(eq(f.y,window.y)&&eq(f.v,window.v),'第 '+(i+1)+' 层窗底及窗顶，立面 '+fmt(f.y)+' / '+fmt(f.v)+
          ' mm，剖面 '+fmt(window.y)+' / '+fmt(window.v)+' mm。',[f,...four]);
      }
      compare(eq(window.y-floor.v,ref),'第 '+(i+1)+' 层窗台高 '+fmt(window.y-floor.v)+' mm，首层 '+fmt(ref)+' mm。',[floor,window,rows[i][0],south[0]]);
      steps.push(fmt(h));
    }
    const eaves=count(front.lines(EDGE).filter(l=>horizontal(l)&&width(l)>25000),2,'立面屋面及压顶边线').sort(byY);
    compare(eq(eaves[0].y,floors[5].v),'剖面屋面 '+fmt(floors[5].v)+' mm，立面 '+fmt(eaves[0].y)+' mm。',[floors[5],eaves[0]]);
    const parapet=one(front.lines(CUT).filter(l=>horizontal(l)&&l.y>eaves[0].y&&width(l)>25000),'立面女儿墙顶');
    const ends=count(section.cuts.filter(b=>b.v>floors[5].v&&width(b)<500),2,'剖面两端女儿墙');
    for(const end of ends)compare(eq(end.y,floors[5].v)&&eq(end.v,parapet.y),'剖面女儿墙底、顶为 '+fmt(end.y)+' / '+fmt(end.v)+
      ' mm，立面屋面至墙顶为 '+fmt(eaves[0].y)+' / '+fmt(parapet.y)+' mm。',[end,parapet,eaves[0]]);
    return result('ok','五层层高 '+Array.from(new Set(steps)).join(' / ')+' mm，窗台 '+fmt(ref)+' mm。各开间上下层窗对齐，窗上下缘及屋面线与剖面对应。',
      [...floors,...south,...rows.flat(),eaves[0],parapet,...ends]);
  }
  // Paired quarter-arcs and leaves register separate plan/detail views without
  // assuming that their drawing origins, door handles or panel spacing coincide.
  function swings(s){
    return s.shapes(OPEN,'ARC',(p,r)=>{
      need(array(p,2,6)&&p[3]>0,'门扇圆弧投影不完整。',[r]);
      return {...r,x:p[1],y:p[2],radius:p[3],angle:p[4],sweep:p[5]-p[4]};
    });
  }
  const quarter=(r,q)=>Math.abs(Math.sin(r.angle-q*Math.PI/2))<1e-6&&Math.cos(r.angle-q*Math.PI/2)>0&&Math.abs(r.sweep-Math.PI/2)<1e-6;
  function entrances(s,n,outside=false){
    const arcs=swings(s),leaves=s.lines(OPEN).filter(vertical),doors=[];
    for(const a of arcs.filter(r=>quarter(r,outside?3:0))){
      const pairs=arcs.filter(b=>quarter(b,outside?2:1)&&eq(a.y,b.y)&&eq(a.radius,b.radius)&&eq(a.x+2*a.radius,b.x));
      if(!pairs.length)continue;
      const b=one(pairs,'双扇门右门扇');
      const low=outside?a.y-a.radius:a.y,high=outside?a.y:a.y+a.radius;
      const panels=[a,b].map(d=>one(leaves.filter(l=>same([l.x,l.y,l.v],[d.x,low,high])),'双扇门门边线'));
      doors.push({...a,u:b.x,other:b,leaves:panels});
    }
    count(doors,n,outside?'主入口双扇门':'楼梯间双扇门').sort(byX);
    need(distinct(doors,'x'),'双扇门重叠。',doors);
    return doors;
  }
  function flight(s,door,top=false){
    const center=mid(door);
    const lines=s.lines(EDGE).filter(l=>horizontal(l)&&width(l)>1200&&l.y>door.y&&Math.abs(mid(l)-center)<2600);
    const left=count(lines.filter(l=>mid(l)<center),top?12:11,'左跑可见踏步线').sort(byY);
    const right=count(lines.filter(l=>mid(l)>center),12,'右跑踏步线').sort(byY);
    need(distinct(left,'y')&&distinct(right,'y'),'楼梯踏步线重叠，级数不明确。',[...left,...right]);
    return {door,left,right,center};
  }
  function stairs({plan,stair}){
    const pair=entrances(plan,2).map(d=>flight(plan,d));
    const panels=entrances(stair,3).map((d,i)=>flight(stair,d,i===2));
    const ref=pair[0],first=ref.right[0],pitch=(ref.right[11].y-first.y)/11;
    for(const [i,run] of [...pair,...panels].entries()){
      const {door,left,right,center}=run;
      const name=['首层西梯','首层东梯','首层详图','标准层详图','顶层详图'][i];
      const context=i<2?panels[0].right[0]:first;
      const walls=(i<2?plan:stair).cuts.filter(b=>height(b)>4500&&b.y<=right[0].y&&b.v>=right[11].y&&Math.abs(mid(b)-center)<3100);
      const sides=count(walls,2,name+'两侧梯墙').sort(byX);
      compare(eq(width(door),width(ref.door)),name+'门洞 '+fmt(width(door))+' mm，首层西梯 '+fmt(width(ref.door))+' mm。',[door,ref.door,context]);
      for(const [j,l] of right.entries()){
        const offset=l.y-door.y,expected=first.y-ref.door.y+j*pitch;
        compare(eq(offset,expected),name+'第 '+(j+1)+' 道线距门轴 '+fmt(offset)+' mm，对位值 '+fmt(expected)+' mm。',[l,ref.right[j],context,door,first,ref.right[11]]);
        compare(same([l.x-center,l.u-center,l.u],[first.x-ref.center,first.u-ref.center,sides[1].x]),
          name+'右跑宽 '+fmt(width(l))+' mm，靠墙偏差 '+fmt(l.u-sides[1].x)+' mm，梯井侧相对门中 '+fmt(l.x-center)+' mm。',[l,sides[1],ref.right[j],context]);
      }
      for(const [j,l] of left.entries()){
        // The broken ascending flight omits the middle line in two panels.
        const r=right[j+(left.length===11&&j>=6?1:0)];
        compare(same([l.y,width(l),l.x,center-l.u],[r.y,width(r),sides[0].u,r.x-center]),
          name+'左右梯段宽 '+fmt(width(l))+' / '+fmt(width(r))+' mm，踏步错位 '+fmt(l.y-r.y)+' mm，左墙偏差 '+fmt(l.x-sides[0].u)+' mm。',[l,r,sides[0],context]);
      }
    }
    const refs=[...pair,...panels].flatMap(g=>[g.door,g.door.other,...g.left,...g.right]);
    return result('ok','首层两梯与三幅详图对位。双跑各宽 '+fmt(width(first))+' mm，梯井 '+fmt(first.x-ref.left[0].u)+
      ' mm，踏步进深 '+fmt(pitch)+' mm，首跑前平台 '+fmt(first.y-ref.door.y)+' mm。',refs);
  }
  function cut(plan,run){
    const north=Math.max(...plan.cuts.map(b=>b.v)),south=Math.min(...plan.cuts.map(b=>b.y));
    const lines=plan.lines(CUT),arrows=count(lines.filter(l=>horizontal(l)&&(l.y<south||l.y>north)),2,'首层剖切方向箭杆').sort(byY);
    need(arrows[0].y<south&&arrows[1].y>north&&eq(arrows[0].x,arrows[1].x)&&eq(arrows[0].u,arrows[1].u),
      '两端剖切线无法确定同一剖切方向。',arrows);
    for(const a of arrows){
      const heads=lines.filter(l=>eq(l.u,a.u)&&eq(l.v,a.y)&&l.x<a.u&&!horizontal(l));
      need(heads.length===2&&(heads[0].y-a.y)*(heads[1].y-a.y)<0,'不能确认剖切朝东。',[a,...heads]);
    }
    const x=arrows[0].x;
    need(x>run.left[0].x&&x<run.left[0].u&&x>run.door.x&&x<run.door.u,'剖切线不同时经过西梯上行段与门洞。',[...arrows,run.door,run.left[0]]);
    return {north,south,arrows};
  }
  function profile({plan,section}){
    const run=flight(plan,entrances(plan,2)[0]),axis=cut(plan,run);
    const floors=slabs(section),depth=floors[0].u;
    need(eq(axis.north-axis.south,depth),'首层进深和剖面基准不一致，需确认坐标系。',[floors[0],...axis.arrows]);
    const stations=run.right.map(l=>axis.north-l.y),x0=stations[0],xt=stations[11];
    const riser=l=>vertical(l)&&height(l)>50&&height(l)<350&&l.y>=0&&l.x>xt-110&&l.x<x0+110;
    const outline=section.lines(CUT),up=count(outline.filter(riser),48,'近跑踢面').sort(byY);
    // On each return the 12th riser is the visible slab edge, not a second line.
    const back=count(section.lines(EDGE).filter(l=>riser(l)&&l.x<x0-110),44,'回跑可见踢面').sort(byY);
    need(distinct(up,'y')&&distinct(back,'y'),'踢面标高存在重复，无法定位。',[...up,...back]);
    const treads=count(outline.filter(l=>horizontal(l)&&width(l)>100&&width(l)<500&&l.y>=0),44,'近跑踏面').sort(byY);
    need(distinct(treads,'y'),'剖面踏面标高重叠。',treads);
    const rise=[];
    for(let i=0;i<4;i++){
      const z=floors[i].v,next=floors[i+1],step=(next.v-z)/24,half=(next.v+z)/2;
      rise.push(fmt(step));
      const landing=one(outline.filter(l=>horizontal(l)&&width(l)>900&&Math.abs(l.y-half)<step/2),'半层平台顶线');
      compare(eq(landing.y,half)&&eq(landing.u,xt)&&eq(next.x,x0),'第 '+(i+1)+' 层半平台标高 '+fmt(landing.y)+
        ' mm，楼层中点 '+fmt(half)+' mm，平台及楼板边水平偏差 '+fmt(landing.u-xt)+' / '+fmt(next.x-x0)+' mm。',[landing,next,run.right[0],run.right[11]]);
      for(let j=0;j<23;j++){
        const going=j<12,k=going?j:23-j,l=going?up[12*i+j]:back[11*i+j-12],y=z+j*step;
        compare(same([l.x,l.y,l.v],[stations[k],y,y+step]),'第 '+(i+1)+' 层'+(going?'上行':'回跑')+'第 '+(going?j+1:j-11)+
          ' 级横向偏差 '+fmt(l.x-stations[k])+' mm，起步标高偏差 '+fmt(l.y-y)+' mm，级高 '+fmt(height(l))+' / '+fmt(step)+' mm。',[l,run.right[k],floors[i],next]);
        if(j<11){
          const tread=treads[11*i+j];
          compare(same([tread.x,tread.u,tread.y],[stations[j+1],stations[j],y+step]),
            '第 '+(i+1)+' 层第 '+(j+1)+' 个踏面进深 '+fmt(width(tread))+' mm，平面 '+fmt(stations[j]-stations[j+1])+
            ' mm，踏面标高偏差 '+fmt(tread.y-y-step)+' mm。',[tread,run.right[j],run.right[j+1],l]);
        }
      }
    }
    return result('ok','四段层间楼梯的近跑各 12 级，回跑各 11 道可见踢面及楼板边。实测级高 '+Array.from(new Set(rise)).join(' / ')+
      ' mm，半平台与首层踏步投影相符。',[...axis.arrows,...run.right,...floors,...up,...back]);
  }
  function roofAxes(roof){
    const outline=one(roof.cuts.filter(b=>width(b)>20000),'屋面外轮廓');
    const axes=count(roof.lines(EDGE).filter(l=>horizontal(l)&&width(l)>width(outline)/2),3,'檐沟与屋脊').sort(byY);
    need(distinct(axes,'y')&&axes[0].y>outline.y&&axes[2].y<outline.v,'檐沟和屋脊不能唯一定位。',axes);
    return {outline,axes};
  }
  function drain({roof,section}){
    const {outline,axes}=roofAxes(roof),slab=slabs(section)[5];
    compare(eq(height(outline),width(slab)),'屋面进深 '+fmt(height(outline))+' mm，剖面顶板进深 '+fmt(width(slab))+' mm。',[outline,slab]);
    const falls=count(section.lines(EDGE).filter(l=>width(l)>width(slab)/4&&!horizontal(l)&&Math.min(l.y,l.v)>slab.v),2,'剖面坡线').sort(byX);
    const notes=roof.lines(NOTE),refs=[...axes,...falls];
    const measured=[];
    for(let i=0;i<2;i++){
      const slope=falls[1-i],ridge=axes[1],gutter=axes[2*i];
      // North is left in the east-facing section. X in the section maps to
      // northing in the roof view using the outside face, not the title frame.
      const a=outline.v-(slope.u-slab.x),b=outline.v-(slope.x-slab.x);
      compare(eq(a,axes[i].y)&&eq(b,axes[i+1].y),'第 '+(i+1)+' 坡端点 Y 换算为 '+fmt(a)+' / '+fmt(b)+
        ' mm，屋面图为 '+fmt(axes[i].y)+' / '+fmt(axes[i+1].y)+' mm。',[slope,ridge,gutter]);
      const high=i?slope.v:slope.y,low=i?slope.y:slope.v;
      measured.push(fmt(100*(high-low)/width(slope)));
      const arrows=count(notes.filter(l=>vertical(l)&&l.x>gutter.x&&l.x<gutter.u&&l.y>a&&l.v<b&&height(l)>0.35*(b-a)),3,'坡向箭杆');
      for(const arrow of arrows){
        const heads=[];
        for(const end of [arrow.y,arrow.v]){
          const left=notes.filter(l=>l.x<arrow.x&&eq(l.u,arrow.x)&&eq(l.v,end)&&l.y>arrow.y&&l.y<arrow.v);
          const right=notes.filter(l=>l.u>arrow.x&&eq(l.x,arrow.x)&&eq(l.y,end)&&l.v>arrow.y&&l.v<arrow.v);
          if(left.length===1&&right.length===1&&eq(left[0].y,right[0].v))heads.push({end,refs:[left[0],right[0]]});
        }
        const tip=one(heads,'坡向箭头');
        compare((tip.end===arrow.y)===(slope.y>slope.v),'第 '+(i+1)+' 坡箭头方向与剖面高差 '+fmt(high-low)+' mm 不一致。',[arrow,slope,...tip.refs]);
        refs.push(arrow,...tip.refs);
      }
      need(high>low,'未识别出从屋脊向两侧檐沟下降的教学屋面。',[ridge,gutter,slope]);
    }
    compare(eq(falls[0].u,falls[1].x)&&eq(falls[0].v,falls[1].y),'剖面两坡在屋脊处相差 '+fmt(falls[0].v-falls[1].y)+' mm。',[...falls,axes[1]]);
    return result('ok','两条檐沟和屋脊投影对齐。剖面实测南、北坡度 '+measured.join('% / ')+'%，六个箭头均指向低侧。',refs);
  }
  function pipes({roof,front}){
    const {axes}=roofAxes(roof);
    const outlets=count(roof.shapes(OPEN,'CIRCLE',(p,r)=>{
      need(array(p,1,4)&&p[3]>0,'雨水口轮廓不能量取。',[r]);
      return {...r,x:p[1],y:p[2],radius:p[3]};
    }),8,'屋面雨水口');
    const south=count(outlets.filter(r=>r.y+r.radius<axes[0].y),4,'南侧雨水口').sort(byX);
    const north=count(outlets.filter(r=>r.y-r.radius>axes[2].y),4,'北侧雨水口').sort(byX);
    const edges=count(front.lines(EDGE).filter(l=>vertical(l)&&height(l)>10000),8,'立面雨水管边线').sort(byX);
    need([edges,south,north].every(list=>distinct(list,'x')),'雨水管或雨水口在 X 方向重叠。',[...edges,...outlets]);
    const centers=[];
    for(let i=0;i<4;i++){
      const l=edges[2*i],r=edges[2*i+1],x=(l.x+r.x)/2;
      need(r.x-l.x<400&&same([l.y,l.v],[r.y,r.v])&&(!i||l.x-edges[2*i-1].x>400),'立面管线不能成对识别。',[l,r]);
      compare(eq(x,south[i].x)&&eq(x,north[i].x),'第 '+(i+1)+' 组雨水口南北 X 为 '+fmt(south[i].x)+' / '+fmt(north[i].x)+
        ' mm，立面管轴 X 为 '+fmt(x)+' mm。',[south[i],north[i],l,r]);
      centers.push(fmt(x));
    }
    return result('ok','教学图南北各四个雨水口与四条立面管轴的 X 坐标相同，实测 '+centers.join(' / ')+' mm。',[...outlets,...edges]);
  }
  function hatch({plan,stair,roof}){
    const west=flight(plan,entrances(plan,2)[0]),top=flight(stair,entrances(stair,3)[2],true);
    cut(plan,west);
    const dx=west.door.x-top.door.x,dy=west.door.y-top.door.y;
    const frame=s=>one(s.boxes(EDGE).filter(b=>width(b)<3000&&height(b)<3000),'上人孔边框');
    const seam=s=>one(s.lines(ITEM).filter(horizontal),'上人孔盖板缝');
    const r=frame(roof),t=frame(stair),a=seam(roof),b=seam(stair);
    const refs=[r,t,a,b];
    need(eq(width(west.door),width(top.door))&&eq(west.right[0].y-top.right[0].y,dy)&&eq(west.right[0].u-top.right[0].u,dx),
      '楼梯门和平台无法建立同一平移基准。',[west.door,top.door,west.right[0],top.right[0]]);
    compare(same([t.x+dx,t.y+dy,t.u+dx,t.v+dy],[r.x,r.y,r.u,r.v]),'上人孔左下角位置差 '+fmt(r.x-t.x-dx)+' / '+fmt(r.y-t.y-dy)+
      ' mm，宽高差 '+fmt(width(r)-width(t))+' / '+fmt(height(r)-height(t))+' mm。',refs);
    compare(same([b.x+dx,b.y+dy,b.u+dx],[a.x,a.y,a.u])&&eq(a.x,r.x)&&eq(a.u,r.u)&&a.y>r.y&&a.y<r.v,
      '盖板缝位置差 '+fmt(a.x-b.x-dx)+' / '+fmt(a.y-b.y-dy)+' mm，请核对盖板缝及孔边。',[a,b,r,t]);
    compare(r.x>west.door.u&&r.y>west.door.y&&r.u<west.right[0].u&&r.v<west.right[0].y,
      '上人孔已越过楼梯平台可用边界。孔顶 Y 为 '+fmt(r.v)+' mm，首道踏步 Y 为 '+fmt(west.right[0].y)+' mm。',refs);
    return result('ok','顶层详图与屋面图上人孔同位，实测 '+fmt(width(r))+' × '+fmt(height(r))+' mm，盖板缝 Y 为 '+fmt(a.y)+' mm。',refs);
  }
  // Locate jambs from the hinge and opening ends. Do not use the layer
  // names alone to infer that a horizontal line represents a ceiling.
  function jambs(plan,door,label){
    const sides=plan.cuts.filter(b=>eq(b.y,door.y)||eq(b.v,door.y));
    const a=one(sides.filter(b=>eq(b.u,door.x)),label+'左门垛');
    const b=one(sides.filter(b=>eq(b.x,door.u)),label+'右门垛');
    compare(same([a.y,a.v],[b.y,b.v]),label+'两侧门垛墙厚范围不一致。',[a,b,door]);
    const blocked=plan.cuts.filter(r=>Math.min(r.u,door.u)>Math.max(r.x,door.x)+.01&&Math.min(r.v,a.v)>Math.max(r.y,a.y)+.01);
    compare(!blocked.length,label+'洞口内存在墙体轮廓。',[door,a,b,...blocked]);
    return [a,b];
  }
  function corridor({plan,section}){
    const run=flight(plan,entrances(plan,2)[0]),axis=cut(plan,run),x=axis.arrows[0].x;
    const floors=slabs(section),depth=floors[0].u;
    need(eq(axis.north-axis.south,depth),'走廊剖面与平面的进深基准不符。',[floors[0],...axis.arrows]);
    const office=one(swings(plan).filter(d=>quarter(d,3)&&d.x<x&&x<d.x+d.radius),'剖切线经过的办公室门');
    const officeLeaf=one(plan.lines(OPEN).filter(l=>vertical(l)&&same([l.x,l.y,l.v],[office.x,office.y-office.radius,office.y])),'办公室门扇线');
    const refs=[...axis.arrows,office,officeLeaf,run.door,run.door.other,...run.door.leaves,...floors];
    const sides=[run.door,{...office,u:office.x+office.radius}].map((door,i)=>{
      const label=i?'办公室门':'楼梯间门',[a,b]=jambs(plan,door,label);
      refs.push(a,b);
      return {x:axis.north-a.v,u:axis.north-a.y,a,b,label};
    });
    const left=sides[0].u,right=sides[1].x;
    need(right>left&&left>0&&right<depth,'两侧墙内皮不能确定正的走廊净宽。',refs);
    const panels=count(section.boxes(OPEN),10,'剖面两侧门板').sort(byY);
    const ceilings=count(section.lines(ITEM),5,'剖面走廊吊顶线').sort(byY);
    const edges=section.lines(EDGE),gap=[],heights=[];
    for(let i=0;i<5;i++){
      const [floor,next]=floors.slice(i,i+2),c=ceilings[i],z=floor.v,label='第 '+(i+1)+' 层';
      const pair=panels.slice(i*2,i*2+2).sort(byX);
      need(pair[0].u<pair[1].x&&c.y>z&&c.y<next.v,label+'门板或吊顶不能唯一归层。',[...pair,c,floor,next]);
      compare(same([c.x,c.u,c.y],[left,right,c.v]),label+'吊顶与两侧走廊墙面的水平偏差 '+
        fmt(c.x-left)+' / '+fmt(c.u-right)+' mm，两端高差 '+fmt(c.v-c.y)+' mm。',[c,...refs]);
      heights.push(c.y-z);refs.push(c);
      for(const [j,side] of sides.entries()){
        const p=pair[j],tag=label+side.label;
        compare(eq(p.y,z)&&eq(mid(p),mid(side))&&p.x>=side.x&&p.u<=side.u,tag+'门板中心与平面门墙中心偏差 '+
          fmt(mid(p)-mid(side))+' mm，门底距楼面 '+fmt(p.y-z)+' mm。',[p,side.a,side.b,floor]);
        const lintel=one(section.cuts.filter(b=>eq(b.x,side.x)&&eq(b.u,side.u)&&b.y>z&&b.y<next.v),tag+'上方墙体');
        compare(eq(p.v,lintel.y)&&eq(lintel.v,next.y),tag+'门顶与门上墙、墙顶与板底未接齐。',[p,lintel,next,side.a]);
        const beam=one(edges.filter(b=>horizontal(b)&&eq(b.x,side.x)&&eq(b.u,side.u)&&b.y>z&&b.y<next.v),tag+'梁底');
        compare(p.v<c.y&&c.y<beam.y&&beam.y<next.y,tag+'门顶、吊顶、梁底、板底距楼面分别为 '+
          [p.v,c.y,beam.y,next.y].map(v=>fmt(v-z)).join(' / ')+' mm，竖向次序异常。',[p,c,beam,next,side.a]);
        gap.push(beam.y-c.y);refs.push(p,lintel,beam);
      }
    }
    if(!heights.every(h=>eq(h,heights[0]))){
      // A single outlier can be located without highlighting the whole
      // section. The two door panels supply the measured floor datum.
      const median=[...heights].sort((a,b)=>a-b)[2];
      const others=heights.map((h,i)=>eq(h,median)?-1:i).filter(i=>i>=0);
      const selected=[office,run.door,...sides.flatMap(s=>[s.a,s.b])];
      const addFloor=i=>selected.push(ceilings[i],...panels.slice(i*2,i*2+2));
      if(others.length===1){
        const i=others[0],delta=heights[i]-median;
        addFloor(i);addFloor(i===0?1:i-1);
        return result('conflict','第 '+(i+1)+' 层吊顶净高 '+fmt(heights[i])+' mm，比其余四层的 '+fmt(median)+
          ' mm '+(delta>0?'高 ':'低 ')+fmt(Math.abs(delta))+' mm。请确认是否有意调整。',selected);
      }
      heights.forEach((_,i)=>addFloor(i));
      return result('conflict','各层吊顶距楼面为 '+heights.map(fmt).join(' / ')+' mm，层间有变化，请确认是否有意调整。',selected);
    }
    return result('ok','两侧门洞和墙内皮与剖面对应。走廊净宽 '+fmt(right-left)+' mm，五层吊顶净高 '+
      fmt(heights[0])+' mm，吊顶至梁底最小间距 '+fmt(Math.min(...gap))+' mm。',refs);
  }
  function lobby({plan,front}){
    const door=entrances(plan,1,true)[0],a=door.x,b=door.u,center=mid(door);
    const posts=jambs(plan,door,'主入口'),refs=[door,door.other,...door.leaves,...posts];
    const frame=one(front.boxes(OPEN),'主入口立面外框');
    const opening=front.lines(OPEN),bar=one(opening.filter(horizontal),'入口亮窗横档');
    const join=one(opening.filter(vertical),'入口双扇门中缝');
    compare(same([frame.x,frame.y,frame.u],[a,0,b]),'主入口门洞左、右缘平面 '+fmt(a)+' / '+fmt(b)+
      ' mm，立面 '+fmt(frame.x)+' / '+fmt(frame.u)+' mm，门底 '+fmt(frame.y)+' mm。',[door,door.other,frame]);
    compare(same([bar.x,bar.u,join.x,join.y,join.v],[a,b,center,0,bar.y])&&bar.y>0&&bar.y<frame.v,
      '主入口双扇门中缝偏心 '+fmt(join.x-center)+' mm，请核对门框和横档端点。',[door,door.other,bar,join,frame]);
    refs.push(frame,bar,join);
    const wall=count(plan.cuts.filter(w=>eq(w.y,door.y)&&eq(w.v,posts[0].v)),4,'门厅两窗和门洞间的墙段').sort(byX);
    const outer=Math.min(...plan.cuts.map(w=>w.y)),recess=door.y-outer;
    const west=Math.min(...plan.cuts.map(w=>w.x)),east=Math.max(...plan.cuts.map(w=>w.u));
    const x=wall[0].x,u=wall[3].u,edge=front.lines(EDGE);
    const reveal=count(edge.filter(l=>vertical(l)&&eq(l.y,0)&&l.v>frame.v),2,'立面门厅内退侧边').sort(byX);
    const head=one(edge.filter(l=>horizontal(l)&&l.y>frame.v&&l.x>west&&l.x<center&&l.u>center&&l.u<east),'立面门厅内退顶边');
    compare(recess>0&&same([reveal[0].x,reveal[1].x,head.x,head.u,reveal[0].v,reveal[1].v],[x,u,x,u,head.y,head.y]),
      '门厅内退范围平面 '+fmt(x)+' / '+fmt(u)+' mm，立面 '+fmt(reveal[0].x)+' / '+fmt(reveal[1].x)+' mm，请核对内退侧边与顶边。',[...wall,...reveal,head]);
    plan.visible(OPEN,'0');
    const lights=count(plan.rows(OPEN,'INSERT').map(planFrame).filter(w=>eq(w.y,door.y)),2,'门厅内退窗').sort(byX);
    compare(lights[0].u<a&&lights[1].x>b&&lights.every((w,i)=>eq(w.x,wall[2*i].u)&&eq(w.u,wall[2*i+1].x)),
      '主入口门洞与两侧内退窗、墙垛范围不对应。',[...lights,...wall,door,frame]);
    refs.push(...wall,...reveal,head,...lights);
    const platform=plan.lines(EDGE);
    const sides=count(platform.filter(l=>vertical(l)&&l.y<door.y&&l.x>x&&l.x<u),2,'平面入口平台侧边').sort(byX);
    const left=sides[0].x,right=sides[1].x;
    const across=l=>horizontal(l)&&l.x<center&&l.u>center&&width(l)<2*(right-left);
    const noses=count(platform.filter(l=>across(l)&&l.y<door.y),3,'平面入口踏步').sort(byY);
    const treads=count(edge.filter(l=>across(l)&&l.y<0),2,'立面中间两级踏步').sort(byY);
    const grade=one(front.lines(CUT).filter(l=>horizontal(l)&&l.y<0),'立面室外地坪');
    const ends=count(edge.filter(l=>vertical(l)&&l.y<0),2,'立面台阶侧边').sort(byX);
    const lip=count(edge.filter(l=>horizontal(l)&&eq(l.y,0)&&l.x>x&&l.u<u),2,'立面入口平台两侧补线').sort(byX);
    const rise=(frame.y-grade.y)/(treads.length+1),going=(noses[2].y-noses[0].y)/2,landing=door.y-noses[2].y;
    const steps=[...sides,...noses,...treads,...ends,grade,...lip,door,frame];
    compare(left<a&&b<right&&eq((left+right)/2,center)&&ends.every((e,i)=>same([e.x,e.y,e.v],[sides[i].x,grade.y,0]))&&
      same([lip[0].x,lip[0].u,lip[1].x,lip[1].u],[left,a,b,right])&&[...noses,...treads].every(t=>eq(t.x,left)&&eq(t.u,right)),
      '入口平台平面边界 '+fmt(left)+' / '+fmt(right)+' mm，立面边界 '+fmt(ends[0].x)+' / '+fmt(ends[1].x)+' mm，请复核踏步端点及居中位置。',steps);
    compare(sides.every(e=>eq(e.y,noses[0].y)&&eq(e.v,door.y))&&landing>door.radius&&going>0&&eq(noses[1].y-noses[0].y,going)&&
      treads.every((r,i)=>eq(r.y-grade.y,rise*(i+1))),'入口台阶的端点、等分或门扇开启空间不一致。平面踏步 Y 为 '+
      noses.map(t=>fmt(t.y)).join(' / ')+' mm，立面室外地坪至门底 '+fmt(frame.y-grade.y)+' mm。',steps);
    return result('ok','入口双扇门洞宽 '+fmt(width(door))+' mm，门厅内退 '+fmt(recess)+' mm。平台宽 '+fmt(right-left)+
      ' mm，进深 '+fmt(landing)+' mm，三级台阶踏面 '+fmt(going)+' mm、级高 '+fmt(rise)+' mm。',[...refs,...steps]);
  }
  const checks=[
    ['south','首层南窗',south],['levels','层高与窗台',levels],['stairs','楼梯平面与详图',stairs],
    ['profile','剖面梯段与层高',profile],['drain','屋脊与排水坡向',drain],['pipes','雨水口与立管',pipes],['hatch','屋面上人孔',hatch],
    ['corridor','走廊吊顶与门洞',corridor],['lobby','主入口与台阶',lobby]
  ];
  function attempt(fn){
    try{return fn();}catch(e){return e&&e.status&&Array.isArray(e.targets)?e:result('pending',bad);}
  }
  function inspect(snapshot){
    const set=attempt(()=>read(snapshot));
    return checks.map(([key,title,fn])=>({key,title,...(set.status?result(set.status,set.detail):attempt(()=>fn(set)))}));
  }
  host.DwgSetChecks=Object.freeze({inspect});
})(globalThis);
