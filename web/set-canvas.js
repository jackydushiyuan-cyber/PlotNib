// Use the same picking, pan, zoom, WCS and text primitives as DWGTASK.
function plotLines(ctx,rows,s,clip,pick,small=false,omit=null){
  const strong=[],gap=1/s;
  for(const row of rows){
    if(omit?.has(row.h)||!valid(row.box)||!intersects(row.box,clip))continue;
    if(pick?.has(row.h)){strong.push(row);continue}
    const layer=row.layer;
    const dark=/^(A-CUT|墙体|柱|粗轮廓|图框)$/i.test(layer);
    const light=/^(A-GRID|A-NOTE|A-DIM|标注|轴线)$/i.test(layer);
    ctx.lineWidth=(small?(dark?1.1:.55):(dark?1.7:light?.76:1.03))*gap;
    const style=row.lineStyle||'';
    const dash=/axis|center/i.test(style)?[13*gap,4*gap,2*gap,4*gap]:/hidden|dash/i.test(style)?[6*gap,4*gap]:null;
    if(!small&&row.type==='TEXT'&&row.layer==='A-NOTE'&&row.parts.length===1){
      // A modest minimum text height in the overview. The original cap height,
      // geometry and hit boxes remain unchanged for selection and export.
      const p=row.parts[0],h=p[3]*s;
      if(h>=4&&h<10&&p[0]===4){
        const q=p.slice();q[3]=Math.min(10/s,p[3]*1.36);
        drawRow(ctx,{parts:[q]},s,'#142f3b');continue;
      }
    }
    drawRow(ctx,row,s,dark?'#0a222f':light?'#394f5b':'#193341',dash);
  }
  for(const row of strong){
    const [a,b,c,d]=row.box;
    if(strong.length<18){
      ctx.fillStyle='#1954ed26';ctx.fillRect(a-gap*3,b-gap*3,c-a+6*gap,d-b+6*gap);
    }
    ctx.lineWidth=2.35*gap;drawRow(ctx,row,s,'#1954ed');
  }
}
function mini(canvas,sheet){
  const rows=sheet.doc.rows.filter(sheet.visible),b=merge(rows);
  canvas.width=322;canvas.height=228;
  const ctx=canvas.getContext('2d');
  if(!valid(b))return;
  const scale=Math.min(300/Math.max(.001,b[2]-b[0]),208/Math.max(.001,b[3]-b[1]));
  ctx.setTransform(scale,0,0,-scale,161-scale*(b[0]+b[2])/2,114+scale*(b[1]+b[3])/2);
  ctx.lineJoin='round';ctx.lineCap='round';
  plotLines(ctx,rows,scale/2.4,b,null,true);
}
class SetCanvas extends DrawingView {
  select(ids,extend=false){
    // A located note is a highlight, not the source of a new selection.
    if(extend)this.selected=new Set(this.draftIds?.()||[]);
    super.select(ids,extend);
  }
  percent(){
    const b=this.extents;
    if(!valid(b))return 100;
    const fit=.926*Math.min(this.w/Math.max(1e-6,b[2]-b[0]),this.h/Math.max(1e-6,b[3]-b[1]));
    return Math.max(1,Math.round(100*this.s/(fit||this.baseScale)));
  }
  paint(){
    const {ctx:c,w,h,x,y,d,s}=this;
    if(!w||!h||!this.data)return;
    c.setTransform(d,0,0,d,0,0);c.clearRect(0,0,w,h);c.lineJoin='round';c.lineCap='round';
    const clip=[...this.world(0,h),...this.world(w,0)];
    c.setTransform(s*d,0,0,-s*d,x*d,y*d);
    if(valid(this.extents)){
      const [a,b,z,t]=this.extents;
      c.save();c.fillStyle='white';c.shadowColor='#162f531f';c.shadowBlur=9*d;
      c.fillRect(a-9/s,b-9/s,z-a+18/s,t-b+18/s);c.restore();
    }
    if(this.diff){
      const {items,mode}=this.diff;
      const omit=new Set(items.map(x=>x.handle));
      plotLines(c,this.shown,s,clip,null,false,omit);
      const outline=(lines,color,dashed)=>{
        c.save();c.strokeStyle=color;c.lineWidth=(dashed?2.55:1.85)/s;
        c.setLineDash(dashed?[6/s,4/s]:[]);c.beginPath();
        for(const [x1,y1,x2,y2] of lines){c.moveTo(x1,y1);c.lineTo(x2,y2)}
        c.stroke();c.restore();
      };
      for(const {geometry,op} of items)if(mode!=='after'||op==='copy')
        outline(geometry.before,mode==='after'?'#263143':'#be5123',mode==='overlay');
      if(mode!=='before')for(const {geometry} of items)outline(geometry.after,'#1954ed',false);
    }else if(this.projection&&this.projection.after){
      const {rows,added}=this.projection;
      plotLines(c,rows,s,clip,null);
      c.lineWidth=1.9/s;
      for(const r of added)drawRow(c,r,s,'#006a5c');
    }else plotLines(c,this.shown||[],s,clip,this.selected);
    c.setTransform(d,0,0,d,0,0);c.setLineDash([]);
    for(const pin of (this.pins||[]).slice().sort((a,b)=>Number(a.active)-Number(b.active))){
      const b=pin.box;
      if(!valid(b)||!intersects(clip,b))continue;
      const a=x+s*(b[0]+b[2])/2,t=y-s*b[3]-6;
      if(a<-14||a>w+14||t<-12||t>h+40)continue;
      const factor=w<480?.73:1;
      c.save();c.translate(Math.min(w-15*factor,Math.max(15*factor,a)),Math.max(t,36*factor));
      c.scale(factor,factor);
      c.fillStyle=pin.active?'#1954ed':'#395892';c.strokeStyle='#fff';c.lineWidth=1.65;
      c.beginPath();c.moveTo(0,0);c.lineTo(-10,-11);c.arc(0,-20,13,2.45,Math.PI*2+.69);
      c.closePath();c.fill();c.stroke();
      c.fillStyle='white';c.font='bold 14px "Segoe UI",sans-serif';c.textAlign='center';c.textBaseline='middle';
      c.fillText(String(pin.number),0,-20);c.restore();
    }
    if(this.drag?.box){
      const {start:[a,b],end:[u,v]}=this.drag;
      c.setLineDash(u<a?[5,3]:[]);c.lineWidth=1.5;c.strokeStyle=u<a?'#067849':'#1954ed';c.fillStyle=u<a?'#14945922':'#1954ed1c';
      c.fillRect(a,b,u-a,v-b);c.strokeRect(a,b,u-a,v-b);
    }
    this.change('paint');
  }
  mount(sheet){
    this.sheet=sheet;this.load(sheet.doc);
    this.shown=this.rows.filter(r=>this.visible(r));
    this.extents=merge(this.shown);
    this.shown.forEach(r=>{r.lineStyle=this.layers.get(r.layer)?.style});
    this.request();
  }
}
