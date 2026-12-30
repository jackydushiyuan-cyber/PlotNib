// Public drawing context. Coordinates are always WCS XY in model units. Positive Y is up.
const TAU=Math.PI*2,rad=x=>x*Math.PI/180,round=x=>Math.round(x*1e5)/1e5;
const must=(ok,msg)=>{if(!ok)throw new Error(msg)};
const copy=x=>JSON.parse(JSON.stringify(x));
const clean=x=>String(x??'').replace(/[\x00-\x1f\x7f-\x9f\u202a-\u202e\u2066-\u2069]/g,' ');
const html=x=>clean(x).replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const finite=x=>Number.isFinite(x)&&Math.abs(x)<=1e14;
const labelOf=r=>r.text||r.block||({LINE:'直线',CIRCLE:'圆',ARC:'圆弧',LWPOLYLINE:'多段线',INSERT:'图块',SOLID:'实填',TEXT:'文字',TCH_WALL:'天正墙',TCH_OPENING:'天正门窗',DIMENSION:'标注'+(r.measure!=null?' '+round(r.measure):'')})[r.type]||r.type;
const emptyContext=()=>({format:'dwg-context/1',name:'新建图纸',unit:'毫米',sha:'NEW',layers:[{name:'0',color:7}],rows:[],selected:[],incomplete:0});
const colors=['#eaf0f5','#ff7773','#ffd971','#5edda8','#63ddec','#8aaaff','#e28cf2','#edf4fb','#a3b2c0','#c4cad2'];
const colorOf=l=>colors[l?.color]||colors[7];
const handles=/^[1-9a-f][0-9a-f]{0,15}$/i;
const professionalGuard=/^(nested-)?(?:native|proxy):([A-Z0-9_-]{1,64})$/;
function validateContext(c){
  const bad='文件不是有效的 CAD 协作快照。请打开 DWG 或 DWGCONTEXT 导出的 JSON。';
  must(c&&c.format==='dwg-context/1'&&typeof c.sha==='string'&&/^[0-9a-f]{64}$/.test(c.sha)&&typeof c.name==='string'&&Array.isArray(c.layers)&&Array.isArray(c.rows)&&c.rows.length<=100000&&c.layers.length<=10000,bad);
  must(c.selected==null||(Array.isArray(c.selected)&&c.selected.length<=100000&&c.selected.every(v=>typeof v==='string'&&handles.test(v))),bad);
  must((c.incomplete==null||(Number.isInteger(c.incomplete)&&c.incomplete>=0))&&(c.unit==null||typeof c.unit==='string'),bad);
  const keys=new Set();
  let left=4000000;
  for(const l of c.layers)must(typeof l.name==='string'&&l.name.length<=1024&&(!l.dash||(Array.isArray(l.dash)&&l.dash.length<=128&&l.dash.every(n=>finite(n)&&n>=0))),bad);
  for(const r of c.rows){
    if(r&&Object.hasOwn(r,'guard')){
      must(typeof r.guard==='string'&&(r.guard==='unverified'||professionalGuard.test(r.guard))&&
        r.locked===true&&r.partial===true&&r.placement==null,'专业对象保护状态不完整，请重新导出快照。');
    }
    must(typeof r.h==='string'&&handles.test(r.h)&&!keys.has(r.h)&&typeof r.type==='string'&&typeof r.layer==='string'&&Array.isArray(r.parts),bad);
    must((r.block==null||typeof r.block==='string')&&(r.text==null||typeof r.text==='string')&&(r.measure==null||finite(r.measure)),bad);
    if(r.placement!=null)must(r.type==='INSERT'&&!!r.block&&r.parts.length>0&&Array.isArray(r.placement)&&
      r.placement.length===4&&r.placement.every(finite)&&r.placement[2]>=.0001&&r.placement[2]<=10000&&
      Math.abs(r.placement[3])<=360.000001,bad);
    r.h=r.h.toUpperCase();must(!keys.has(r.h),bad);keys.add(r.h);
    for(const p of r.parts){
      must(Array.isArray(p)&&Number.isInteger(p[0])&&p[0]>=0&&p[0]<=4&&(left-=p.length)>=0,bad);
      must(p[0]===4?p.length===9&&typeof p[5]==='string':p[0]===1?p.length===4&&p[3]>=0:p[0]===2?p.length===6&&p[3]>=0:p.length>=5&&p.length%2===1,bad);
      must(p.every((v,i)=>p[0]===4&&i===5||finite(v)),bad);
    }
  }
  c.unit=({Millimeters:'毫米',Centimeters:'厘米',Meters:'米',Inches:'英寸',Feet:'英尺',Undefined:'图纸单位'})[c.unit]||clean(c.unit||'图纸单位');
  return c;
}
// Count snapshot rows, not inferred DWG entities. A nested guard records only
// the first protected member; a partial outline is not an absent outline.
function guardSummary(doc){
  const labels={TCH_WALL:'墙',TCH_OPENING:'洞口',TDBGROUPOPENING:'组合洞口',TCH_SYMB_SECTION:'剖切符号',
    TCH_DIMENSION2:'标注',TCH_ELEVATION:'标高',UNKNOWN:'类型未知'};
  const rows=[],counts=new Map();
  let partial=0,empty=0,missing=0,nested=0,other=0;
  for(const r of doc.rows){
    if(r.partial)partial++;
    if(!r.guard)continue;
    rows.push(r);
    if(r.parts.length)continue;
    empty++;
    const match=professionalGuard.exec(r.guard);
    if(!match)continue;
    missing++;
    if(match[1])nested++;
    const code=match[2];
    if(counts.size<4||counts.has(code))counts.set(code,(counts.get(code)||0)+1);
    else other++;
  }
  const types=[...counts].sort((a,b)=>b[1]-a[1]).map(([code,n])=>
    (labels[code]||(code.length>16?code.slice(0,15)+'…':code))+' '+n);
  if(other)types.push('其他 '+other);
  const headline=missing?'未显示的专业对象：'+missing+'（'+types.join('、')+'）'+
    (nested?'，其中 '+nested+' 个按块计，仅列首个专业类型':''):'';
  return {rows,partial:Math.max(doc.incomplete||0,partial),empty,missing,headline};
}
const rect=()=>[Infinity,Infinity,-Infinity,-Infinity];
function grow(b,x,y){b[0]=Math.min(b[0],x);b[2]=Math.max(b[2],x);b[1]=Math.min(b[1],y);b[3]=Math.max(b[3],y)}
function merge(rows){
  const b=rect();for(const r of rows)if(valid(r.box)){grow(b,r.box[0],r.box[1]);grow(b,r.box[2],r.box[3])}return b;
}
const valid=b=>b&&b.every(Number.isFinite)&&b[0]<=b[2]&&b[1]<=b[3];
const intersects=(a,b)=>a[2]>=b[0]&&a[3]>=b[1]&&a[0]<=b[2]&&a[1]<=b[3];
function onArc(p,a){
  const sweep=p[5]-p[4],delta=(a-p[4])*Math.sign(sweep);
  return ((delta%TAU)+TAU)%TAU<=Math.abs(sweep)+1e-8;
}
function textBounds(p){
  const [,x,y,h,a,s,ha,va,sc]=p;
  const width=Math.max(.3,...s.split('\n').slice(0,500).map(t=>[...t].reduce((m,v)=>m+(v.charCodeAt(0)<255?.62:1.15),0)))*h*sc;
  const height=h*Math.min(s.split('\n').length,500)*1.24;
  const x1=ha===1||ha===4?-width/2:ha===2?-width:0,y1=va===2?-height/2:va===3?-height:va===1?0:-.15*h;
  const b=rect();
  for(const dx of [x1,x1+width])for(const dy of [y1,y1+height])grow(b,x+Math.cos(a)*dx-Math.sin(a)*dy,y+Math.sin(a)*dx+Math.cos(a)*dy);
  return b;
}
function bounds(r){
  const b=rect();
  for(const p of r.parts){
    if(p[0]===0||p[0]===3){for(let i=1;i<p.length;i+=2)grow(b,p[i],p[i+1])}
    else if(p[0]===4){const q=textBounds(p);grow(b,q[0],q[1]);grow(b,q[2],q[3])}
    else if(p[0]===1){grow(b,p[1]-p[3],p[2]-p[3]);grow(b,p[1]+p[3],p[2]+p[3])}
    else if(p[0]===2){
      for(const a of [p[4],p[5],0,Math.PI/2,Math.PI,Math.PI*1.5]){
        if(a===p[4]||a===p[5]||onArc(p,a))grow(b,p[1]+p[3]*Math.cos(a),p[2]+p[3]*Math.sin(a));
      }
    }
  }
  r.box=b;return r;
}
function distance(r,x,y){
  let best=Infinity;
  for(const p of r.parts){
    const [k,a,b,d]=p;
    if(k===4){
      const q=textBounds(p);
      best=Math.min(best,Math.hypot(Math.max(q[0]-x,0,x-q[2]),Math.max(q[1]-y,0,y-q[3])));
    }else if(k===1||k===2){
      if(k===2&&!onArc(p,Math.atan2(y-b,x-a)))continue;
      best=Math.min(best,Math.abs(Math.hypot(x-a,y-b)-d));
    }else{
      let inside=false;
      for(let i=1,prev=p.length-2;i<p.length;prev=i,i+=2){
        if(i===1&&k!==3)continue;
        const x1=p[prev],y1=p[prev+1],dx=p[i]-x1,dy=p[i+1]-y1;
        const t=Math.max(0,Math.min(1,((x-x1)*dx+(y-y1)*dy)/(dx*dx+dy*dy||1)));
        best=Math.min(best,Math.hypot(x-x1-t*dx,y-y1-t*dy));
        if(k===3&&(y1>y)!==(y1+dy>y)&&x<x1+(y-y1)*dx/dy)inside=!inside;
      }
      if(inside)best=0;
    }
  }
  return best;
}
function shifted(p,dx,dy){
  const q=p.slice(),last=[0,3].includes(p[0])?p.length:3;
  for(let i=1;i<last;i+=2){q[i]+=dx;q[i+1]+=dy}return q;
}
function drawRow(ctx,r,s,style,dash){
  ctx.strokeStyle=ctx.fillStyle=style;ctx.setLineDash(dash||[]);
  for(const p of r.parts){
    const [k,x,y,z,a,v,ha,va,w]=p;
    if(k===4){
      if(z*s<1.55||!v)continue;
      ctx.save();ctx.translate(x,y);ctx.rotate(a);ctx.scale(z*w/64,-z/64);
      ctx.textAlign=ha===1||ha===4?'center':ha===2?'right':'left';
      ctx.textBaseline=va===2?'middle':va===3?'top':va===1?'bottom':'alphabetic';
      ctx.font='74px FangSong, "Noto Sans SC","Noto Sans CJK SC","Source Han Sans SC","思源黑体","Microsoft YaHei", sans-serif';
      const lines=v.split('\n').slice(0,500);
      for(let i=0;i<lines.length;i++)ctx.fillText(lines[i],0,80*(i-(va===2?(lines.length-1)*.5:va===1?lines.length-1:0)));
      ctx.restore();continue;
    }
    ctx.beginPath();
    if(k===1)ctx.arc(x,y,z||1/s,0,TAU);
    else if(k===2)ctx.arc(x,y,z,a,v,v<a);
    else {ctx.moveTo(x,y);for(let i=3;i<p.length;i+=2)ctx.lineTo(p[i],p[i+1]);}
    if(k===3){ctx.closePath();ctx.fill()}else ctx.stroke();
  }
}
function validateOperation(o){
  const known={line:'a b layer',polyline:'points closed layer',circle:'center radius layer',arc:'center radius start end layer',text:'at height rotation text layer',insert:'at rotation scale block layer',move:'handle by',copy:'handle by',setText:'handle text',setLayer:'handle layer'};
  must(o&&typeof o==='object'&&typeof o.op==='string'&&Object.prototype.hasOwnProperty.call(known,o.op),'操作类型不支持。');
  const keys=['op',...known[o.op].split(' ')];
  must(keys.length===Object.keys(o).length&&keys.every(k=>Object.prototype.hasOwnProperty.call(o,k)),'操作中缺少字段或含有额外信息。');
  const point=p=>Array.isArray(p)&&p.length===2&&p.every(n=>finite(n)&&Math.abs(n)<=1e9);
  const diff=(a,b)=>a[0]!==b[0]||a[1]!==b[1];
  const str=(s,n)=>typeof s==='string'&&s&&s.length<=n&&s===s.trim()&&s===clean(s);
  for(const key of ['a','b','at','center','by'])if(key in o)must(point(o[key]),'请使用二维数值坐标。');
  if(o.by)must(diff(o.by,[0,0]),'请给出非零位移。');
  if(o.b)must(diff(o.a,o.b),'不接受零长度直线。');
  if('handle'in o)must(typeof o.handle==='string'&&handles.test(o.handle),'句柄无效。');
  for(const key of ['layer','block'])if(key in o)must(str(o[key],120)&&!/[\\/:;*?"<>|,=\x60]/.test(o[key])&&!/^defpoints$/i.test(o[key]),'图层或块名称无效。');
  if('text'in o)must(str(o.text,240)&&!/(%<|>%|%%|[{}\\])/.test(o.text),'仅支持普通单行文字。');
  if(o.op==='polyline'){
    must(typeof o.closed==='boolean'&&Array.isArray(o.points)&&o.points.length>=(o.closed?3:2)&&o.points.length<=2000&&o.points.every(point),'多段线点集或闭合标记无效。');
    must(o.points.every((v,i)=>i===0||diff(v,o.points[i-1]))&&(!o.closed||diff(o.points[0],o.points[o.points.length-1])),'多段线端点重复。');
  }
  for(const [k,min,max] of [['radius',1e-6,1e8],['height',1e-5,1e6],['start',0,360],['end',0,360],['rotation',-360,360],['scale',.0001,10000]]){
    if(k in o)must(finite(o[k])&&o[k]>=min&&o[k]<=max,'数值超限 '+k);
  }
  if(o.op==='arc')must(o.start%360!==o.end%360,'圆弧角度重合。');
}
// Context parts already use WCS. Move relative to the real insertion point,
// undo the old rotation/scale, and apply the proposed ones. A bounding-box
// corner is not a block base point, especially for chairs and mirrored desks.
function relocateSymbol(source,o){
  const [bx,by,scale,degrees]=source.placement,k=o.scale/scale,a=rad(o.rotation-degrees);
  const c=Math.cos(a)*k,s=Math.sin(a)*k;
  return source.parts.map(p=>{
    const q=p.slice(),kind=q[0];
    for(let i=1;i<(kind===0||kind===3?q.length:3);i+=2){
      const x=p[i]-bx,y=p[i+1]-by;
      q[i]=o.at[0]+c*x-s*y;q[i+1]=o.at[1]+s*x+c*y;
    }
    if(kind===1||kind===2||kind===4)q[3]*=k;
    if(kind===2){q[4]+=a;q[5]+=a}
    if(kind===4)q[4]+=a;
    must(q.every((v,i)=>kind===4&&i===5||finite(v)),'图块变换后超出预览范围，请在 CAD 中核对。');
    return q;
  });
}
function proposal(plan,ctx,selected){
  must(plan&&Object.keys(plan).sort().join(',')==='base,format,operations,title'&&plan.format==='plotnib/1','仅接受 plotnib/1 修改清单。');
  must(ctx.sha===plan.base,'底图与 AI 清单版本不符，请重新交接。');
  must(typeof plan.title==='string'&&plan.title&&plan.title===clean(plan.title).trim()&&plan.title.length<=100&&Array.isArray(plan.operations)&&plan.operations.length>0&&plan.operations.length<=500,'请检查标题与操作数，单次最多 500 项。');
  const old=new Map(ctx.rows.map(r=>[r.h,r])),layers=new Map(ctx.layers.map(l=>[l.name.toLowerCase(),l]));
  const before=new Set(),after=[],changes=[];
  // AutoCAD accepts variations of ASCII capitalization. Retain exact names
  // first and never guess between distinct definitions or fold non-ASCII.
  const fold=name=>name.replace(/[A-Z]/g,c=>c.toLowerCase());
  const symbols=new Map(),spellings=new Map();
  for(const r of ctx.rows){
    if(r.type!=='INSERT'||!r.block||r.block.length>120)continue;
    const key=fold(r.block);
    if(!spellings.has(key))spellings.set(key,r.block);
    else if(spellings.get(key)!==r.block)spellings.set(key,null);
    const layer=layers.get(r.layer.toLowerCase());
    if(r.placement&&!r.locked&&!r.partial&&layer&&!layer.off&&!layer.locked&&
       (!symbols.has(r.block)||selected.has(r.h)))symbols.set(r.block,r);
  }
  // Bound accumulation as well as the size of the input drawing. A small
  // JSON plan could otherwise make hundreds of copies of a very large block.
  let budget=4000000;
  function reserve(parts){
    for(const p of parts)must((budget-=p.length)>=0,'预览几何过多，请分批核对。');
  }
  let total=0;
  for(const o of plan.operations){
    validateOperation(o);total+=o.points?.length||0;must(total<=20000,'多段线总点数超限。');
    const h=o.handle?.toUpperCase(),r=old.get(h);
    for(const name of [r?.layer,o.layer])if(name){const l=layers.get(name.toLowerCase());must(!l?.locked&&!l?.off,'不允许操作锁定或隐藏的图层 '+name)}
    const row={h:'+'+(after.length+1),layer:o.layer||r?.layer,type:o.op.toUpperCase(),parts:[],new:true};
    if(h){
      must(r&&ctx.sha!=='NEW'&&!r.locked&&!r.partial&&['INSERT','LINE','ARC','CIRCLE','TEXT','LWPOLYLINE'].includes(r.type),'图元不存在或需要在专业软件中处理 #'+h);
      must(selected.has(h),'修改超出选定对象范围，请先选择 #'+h);
      must(!before.has(h),'同一图元已修改，复制须放在修改之前。');
      if(o.op!=='copy')before.add(h);
    }
    switch(o.op){
      case 'line': row.parts=[[0,...o.a,...o.b]];break;
      case 'polyline':row.parts=[[0,...o.points.flat(),...(o.closed?o.points[0]:[])]];break;
      case 'circle':row.parts=[[1,...o.center,o.radius]];break;
      case 'arc':row.parts=[[2,...o.center,o.radius,rad(o.start),rad(o.end<=o.start?o.end+360:o.end)]];break;
      case 'text':row.parts=[[4,...o.at,o.height,rad(o.rotation),o.text,0,0,1]];break;
      case 'move':case 'copy':reserve(r.parts);row.parts=r.parts.map(p=>shifted(p,...o.by));break;
      case 'setText':must(r.type==='TEXT','仅可替换普通单行文字。');row.parts=r.parts.map(p=>{const q=p.slice();if(q[0]===4)q[5]=o.text;return q});break;
      case 'setLayer':row.parts=r.parts;break;
      case 'insert':{
        const src=symbols.get(o.block)||symbols.get(spellings.get(fold(o.block)));
        row.block=o.block;
        if(src){
          reserve(src.parts);
          row.parts=relocateSymbol(src,o);
          row.placement=[...o.at,o.scale,o.rotation];
        }else row.parts=[[1,...o.at,0]];
        break;
      }
    }
    after.push(bounds(row));
    const kind={move:'移动',copy:'复制',setText:'改文字',setLayer:'换图层',insert:'插入图块',line:'直线',circle:'圆',arc:'圆弧',polyline:'多段线',text:'单行文字'}[o.op];
    changes.push(kind+(h?' #'+h:'')+'　'+(o.text||(o.by?'位移 '+o.by.join(', '):o.block?
      o.block+(row.placement?'（轮廓预览）':'（仅标插入点）')+'　比例 '+o.scale+'　'+o.rotation+'°':o.layer)));
  }
  return {before,after,changes,plan};
}
