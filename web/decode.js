// Runs in a disposable, local worker. Only numeric geometry and plain labels leave it.
// The optional decoder is linked at build time. Never resolve drawings, fonts or URLs from the input.
class DwgLimit extends RangeError{
  constructor(code,reason){
    super(reason+'请在 CAD 中用 WBLOCK 拆分，或运行 DWGCONTEXT 后打开导出的 JSON。');
    this.code=code;
  }
}
function projectDwg(db,stats,progress=()=>{}){
  const records=k=>db.tables?.[k]?.entries||[], byName=k=>new Map(records(k).map(b=>[b.name,b]));
  // convertEx filters entities and recovers orphans. Raw object/owned counts and
  // file length cannot predict the model count used by this projection.
  progress('preflight');
  const model=records('BLOCK_RECORD').find(b=>b.name.toLowerCase()==='*model_space');
  let entities=model?.entities,total=entities?.length||0;
  if(!total){
    entities=[];
    for(const e of db.entities){
      if(e.isInPaperSpace||e.type==='VIEWPORT'||(model&&e.ownerBlockRecordSoftId&&e.ownerBlockRecordSoftId!==model.handle))continue;
      if(++total<=100000)entities.push(e);
    }
  }
  if(total>100000)throw new DwgLimit('MODEL_LIMIT','模型图元共 '+total+' 个，单次最多读取 10 万个。');
  if(records('LAYER').length>10000)throw new DwgLimit('LAYER_LIMIT','图层超过 10000 个。');
  progress('project',0,total);
  const blocks=byName('BLOCK_RECORD'),table=byName('LAYER'),patterns=byName('LTYPE');
  const layers=records('LAYER').map(l=>({
    name:l.name,color:l.colorIndex,off:!!(l.off||l.frozen),locked:!!l.locked,style:l.lineType,
    dash:(patterns.get(l.lineType)?.pattern||[]).map(p=>Math.abs(p.elementLength*(db.header?.LTSCALE||1)))
  }));
  const rows=[],id=[1,0,0,1,0,0],TAU=2*Math.PI;
  const xy=(m,x,y)=>[m[0]*x+m[2]*y+m[4],m[1]*x+m[3]*y+m[5]];
  const pt=(m,p)=>xy(m,p.x,p.y);
  const matrix=(m,x,y,a=0,sx=1,sy=1,base={x:0,y:0})=>{
    const c=Math.cos(a),s=Math.sin(a),b=[(m[0]*c+m[2]*s)*sx,(m[1]*c+m[3]*s)*sx,(m[2]*c-m[0]*s)*sy,(m[3]*c-m[1]*s)*sy];
    const [tx,ty]=xy(m,x,y);
    return [...b,tx-b[0]*base.x-b[2]*base.y,ty-b[1]*base.x-b[3]*base.y];
  };
  const text=s=>String(s??'').replace(/\\P/g,'\n').replace(/\\[ACFHQTWfcptwa][^;]*;/g,'').replace(/[{}]/g,'')
    .replace(/\\U\+([0-9a-f]{4})/ig,(_,h)=>String.fromCharCode(parseInt(h,16))).replace(/%%[dD]/g,'°').replace(/%%[pP]/g,'±').replace(/%%[cC]/g,'Ø');
  const handle=h=>/^[1-9a-f][0-9a-f]{0,15}$/i.test(h)?'#'+String(h).toUpperCase():'句柄未知';
  let remaining=500000,segments=4000000;
  function trace(row,e,m,depth){
    if(!e||e.isVisible===false)return;
    const limit=(code,reason)=>{
      const where=handle(e.handle)+(depth?'（顶层 '+handle(row.h)+'）':'');
      throw new DwgLimit(code,where+'：'+reason+'。');
    };
    if(--remaining<0)limit('ENTITY_LIMIT','展开后图元超过 50 万个');
    if(depth>12)limit('DEPTH_LIMIT','图块嵌套超过 12 层');
    if(segments<=0)limit('GEOMETRY_LIMIT','全图几何数据已达 400 万项上限');
    const add=part=>{
      if(!part.slice(1).every((n,i)=>part[0]===4&&i===4?typeof n==='string':Number.isFinite(n)&&Math.abs(n)<=1e14)){row.partial=true;return}
      if(row.parts.length>=30000)limit('PART_LIMIT','单个模型图元展开超过 30000 个图形片段');
      if(part.length>segments)limit('GEOMETRY_LIMIT','全图几何数据超过 400 万项');
      segments-=part.length;row.parts.push(part);
    };
    if(e.extrusionDirection?.z<-.99&&!['LINE','DIMENSION'].includes(e.type))m=matrix(m,0,0,0,-1,1);
    else if(Math.abs(e.extrusionDirection?.x||0)>1e-6||Math.abs(e.extrusionDirection?.y||0)>1e-6)row.partial=true;
    const curve=(center,r,start,sweep)=>{
      const [cx,cy]=pt(m,center),sx=Math.hypot(m[0],m[1]),sy=Math.hypot(m[2],m[3]);
      if(Math.abs(sx-sy)<1e-7){
        if(Math.abs(sweep)>=TAU-1e-7)return add([1,cx,cy,r*sx]);
        const sign=m[0]*m[3]-m[1]*m[2]<0?-1:1,a=Math.atan2(m[1],m[0])+sign*start;
        return add([2,cx,cy,r*sx,a,a+sign*sweep]);
      }
      const p=[0];for(let k=0;k<=72;k++){const a=start+sweep*k/72;p.push(...xy(m,center.x+r*Math.cos(a),center.y+r*Math.sin(a)))}
      add(p);
    };
    const poly=(v,closed,fill=false)=>{
      if(!v?.length){row.partial=true;return}
      const tooLong=()=>limit('POLYLINE_LIMIT',e.type+' 多段线过长，'+v.length+' 个顶点展开后超过 200000 项上限（含圆弧细分和闭合点）');
      if(1+2*v.length+(closed?2:0)>200000)tooLong();
      const vertex=p=>e.type==='HATCH'?p:p.location||p.position||p;
      const out=[fill?3:0];
      for(let i=0;i<v.length;i++){
        const a=vertex(v[i]),b=vertex(v[(i+1)%v.length]);out.push(...pt(m,a));
        if(a.bulge&&(i+1<v.length||closed)){
          const t=a.bulge,dx=b.x-a.x,dy=b.y-a.y,f=(1-t*t)/(4*t);
          const x=(a.x+b.x)/2-dy*f,y=(a.y+b.y)/2+dx*f,r=Math.hypot(a.x-x,a.y-y);
          const start=Math.atan2(a.y-y,a.x-x),sweep=4*Math.atan(t),n=Math.max(3,Math.ceil(Math.abs(sweep)*18));
          for(let k=1;k<n;k++)out.push(...xy(m,x+r*Math.cos(start+sweep*k/n),y+r*Math.sin(start+sweep*k/n)));
        }
        if(out.length+(closed?2:0)>200000)tooLong();
      }
      if(closed)out.push(out[1],out[2]);add(out);
    };
    switch(e.type){
      case 'LINE':return add([0,...pt(m,e.startPoint),...pt(m,e.endPoint)]);
      case 'LWPOLYLINE':case 'POLYLINE':case 'POLYLINE2D':case 'POLYLINE3D':
        // DWG's LWPOLYLINE closed bit is 512. The DXF group-70 bit is different.
        return poly(e.vertices,!!((e.flag||e.flags||0)&(e.type==='LWPOLYLINE'?512:1)||e.isClosed||e.closed));
      case 'CIRCLE':return curve(e.center,e.radius,0,TAU);
      case 'ARC':return curve(e.center,e.radius,e.startAngle,((e.endAngle-e.startAngle)%TAU+TAU)%TAU);
      case 'ELLIPSE':{
        const a=e.majorAxisEndPoint,s=e.startAngle||0,range=(e.endAngle-s+TAU)%TAU||TAU,p=[0];
        for(let i=0;i<=96;i++){
          const t=s+range*i/96,c=Math.cos(t),r=Math.sin(t)*e.axisRatio;
          p.push(...xy(m,e.center.x+a.x*c-a.y*r,e.center.y+a.y*c+a.x*r));
        }
        return add(p);
      }
      case 'SOLID':case 'TRACE':return add([3,...[e.corner1,e.corner2,e.corner4,e.corner3].flatMap(p=>pt(m,p))]);
      case 'TEXT':case 'ATTRIB':case 'MTEXT':{
        const multi=e.type==='MTEXT',at=multi?e.insertionPoint:((e.halign||e.valign)&&e.endPoint?e.endPoint:e.startPoint||e.insertionPoint);
        const k=Math.max(0,(e.attachmentPoint||1)-1);
        const rot=multi&&e.direction?Math.atan2(e.direction.y,e.direction.x):e.rotation||0;
        const h=e.textHeight||e.height||2.5,sy=Math.hypot(m[2],m[3]),value=text(e.text??e.value);
        if(!depth)row.text=value;
        return add([4,...pt(m,at),h*sy,rot+Math.atan2(m[1],m[0]),value,multi?k%3:e.halign||0,multi?3-Math.floor(k/3):e.valign||0,(e.xScale||1)*Math.hypot(m[0],m[1])/sy]);
      }
      case 'POINT':if(!depth&&e.position)add([1,...pt(m,e.position),0]);return;
      case 'ATTDEF':case 'VIEWPORT':case 'SEQEND':return;
      case 'HATCH':
        for(const p of e.boundaryPaths||[]){
          if(p.vertices)poly(p.vertices,p.isClosed,!!e.solidFill&&e.boundaryPaths.length===1);
          else for(const ed of p.edges||[]){
            if(ed.type===1)add([0,...pt(m,ed.start),...pt(m,ed.end)]);
            else if(ed.type===2)curve(ed.center,ed.radius,ed.startAngle,((ed.endAngle-ed.startAngle+TAU)%TAU||TAU));
            else row.partial=true;
          }
        }
        if(!e.solidFill||e.boundaryPaths?.length!==1||!e.boundaryPaths[0]?.vertices)row.partial=true;
        return;
      case 'INSERT':case 'MINSERT':case 'DIMENSION':{
        const def=blocks.get(e.name),dim=e.type==='DIMENSION';
        if(!depth&&!dim)row.block=e.name;
        if(!def?.entities?.length||def.flags&12){row.partial=true;return}
        if(!depth&&dim){
          const p=e.subDefinitionPoint1,q=e.subDefinitionPoint2;
          if(p&&q&&[0,1].includes(e.dimensionType&7)){
            const a=e.rotationAngle||0;
            row.measure=(e.dimensionType&7)===1?Math.hypot(q.x-p.x,q.y-p.y):Math.abs((q.x-p.x)*Math.cos(a)+(q.y-p.y)*Math.sin(a));
          }
        }
        const n=dim?1:e.rowCount||1,t=dim?1:e.columnCount||1;
        if(n*t>20000)limit('ARRAY_LIMIT','阵列过大，超过 20000 个实例');
        for(let i=0;i<n;i++)for(let j=0;j<t;j++){
          let u=m;
          if(!dim){
            const p=e.insertionPoint;
            const b=matrix(m,p.x,p.y,e.rotation||0);
            u=matrix(b,j*(e.columnSpacing||0),i*(e.rowSpacing||0),0,e.xScale??1,e.yScale??1,def.basePoint);
          }
          for(const child of def.entities)trace(row,child,u,depth+1);
        }
        for(const child of e.attribs||[])trace(row,child,m,depth+1);
        return;
      }
      default:row.partial=true;
    }
  }
  for(let i=0;i<total;i++){
    if(i&&i%5000===0)progress('project',i,total);
    const e=entities[i];
    if(e.isVisible===false||e.type==='VIEWPORT')continue;
    const row={h:String(e.handle||'').toUpperCase(),type:e.type,layer:e.layer||'0',parts:[],locked:!!table.get(e.layer)?.locked||!!e.attribs?.length};
    try{trace(row,e,id,0)}catch(err){if(err instanceof RangeError)throw err;row.partial=true}
    if(!row.parts.length)row.partial=true;rows.push(row);
  }
  return {format:'dwg-context/1',rows,layers,selected:[],unit:({1:'英寸',2:'英尺',4:'毫米',5:'厘米',6:'米'})[db.header?.INSUNITS]||'图纸单位',
    incomplete:(stats?.unknownEntityCount||0)+rows.filter(r=>r.partial).length,unknown:stats?.unknownEntityCount||0,
    native:!!stats?.unknownEntityCount&&!!db.classes?.some(c=>/^TCH_|^TDB/i.test(c.dxfName)&&c.instanceCount>0)};
}
self.onmessage=async({data:{binary,bytes,progress:requested}})=>{
  const progress=(stage,done,total)=>{
    if(requested===true)postMessage({progress:stage,done,total});
  };
  let ptr,lib;
  try{
    let issue=false;
    console.warn=()=>{issue=true};
    progress('init');
    const mod=await createModule({wasmBinary:binary,locateFile:x=>x,print:()=>{},printErr:()=>{}});
    lib=new LibreDwg(mod);
    progress('read');
    ptr=lib.dwg_read_data(bytes,Dwg_File_Type.DWG);
    if(!ptr)throw Error('DWG');
    progress('convert');
    const decoded=lib.convertEx(ptr);
    const context=projectDwg(decoded.database,decoded.stats,progress);
    progress('send');
    context.issue=issue;postMessage({context});
  }catch(e){postMessage(e instanceof DwgLimit?{error:e.message,code:e.code}:{error:'这张图无法完整解码。请在 CAD 中运行 DWGCONTEXT 后打开其 JSON。'});}
  finally{if(ptr&&lib)lib.dwg_free(ptr)}
};
