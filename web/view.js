class DrawingView{
  constructor(canvas,change){
    this.el=canvas;this.change=change;this.ctx=canvas.getContext('2d');
    this.s=1;this.x=0;this.y=0;this.w=0;this.h=0;this.selected=new Set();this.hide=new Set();
    this.mode='pick';this.pointers=new Map();this.suppress=false;
    this.observer=new ResizeObserver(()=>this.resize());this.observer.observe(canvas);
    canvas.addEventListener('pointerdown',e=>this.down(e));
    canvas.addEventListener('pointermove',e=>this.move(e));
    canvas.addEventListener('pointerup',e=>this.up(e));
    canvas.addEventListener('pointercancel',()=>this.cancel());
    canvas.addEventListener('dblclick',()=>this.fit());
    canvas.addEventListener('wheel',e=>{
      e.preventDefault();this.zoom(Math.exp(-Math.max(-200,Math.min(200,e.deltaY*(e.deltaMode?20:1)))*.0017),...this.pos(e));
    },{passive:false});
    canvas.addEventListener('keydown',e=>{
      if(e.key==='Escape'){this.cancel();this.select([])}
      if(e.key.toLowerCase()==='f')this.fit();
      if(e.key==='+'||e.key==='=')this.zoom(1.4);
      if(e.key==='-')this.zoom(1/1.4);
      const by={ArrowLeft:[50,0],ArrowRight:[-50,0],ArrowUp:[0,-50],ArrowDown:[0,50]}[e.key];
      if(by){e.preventDefault();this.x+=by[0];this.y+=by[1];this.request()}
    });
  }
  dispose(){this.observer.disconnect();cancelAnimationFrame(this.frame)}
  load(data){
    this.cancel();this.data=data;this.layers=new Map(data.layers.map(l=>[l.name,l]));
    this.hide=new Set(data.layers.filter(x=>x.off).map(x=>x.name));
    this.rows=data.rows.map(bounds);this.byId=new Map(this.rows.map(r=>[r.h,r]));this.patch=null;this.review=null;
    this.selected=new Set((data.selected||[]).filter(h=>this.byId.has(h)));
    this.resize();this.fit();
  }
  resize(){
    const w=this.el.clientWidth,h=this.el.clientHeight;
    if(!w||!h)return;
    const d=Math.min(2,window.devicePixelRatio||1,Math.sqrt(9500000/(w*h)));
    if(w===this.w&&h===this.h&&d===this.d)return;
    const ratio=this.w&&this.h?Math.min(w/this.w,h/this.h):0;
    this.x=w/2+(this.x-this.w/2)*ratio;this.y=h/2+(this.y-this.h/2)*ratio;
    this.s*=ratio||1;this.w=w;this.h=h;this.d=d;
    this.el.width=Math.round(w*d);this.el.height=Math.round(h*d);
    if(this.data&&(!ratio||this.autoFit))this.fit();
    else if(this.data&&this.focused)this.fit(this.focused);
    this.request();
  }
  pos(e){const box=this.el.getBoundingClientRect();return [e.clientX-box.left,e.clientY-box.top]}
  world(x,y){return [(x-this.x)/this.s,(this.y-y)/this.s]}
  visible(r){return !this.hide.has(r.layer)&&valid(r.box)}
  setPatch(p){this.patch=p;this.request()}
  fit(rows){
    this.autoFit=!rows;this.focused=rows;
    const b=merge(rows||[...(this.rows||[]).filter(r=>this.visible(r)),...(this.patch?.after||[]),...(this.projection?.added||[]),...(this.review?.ghosts||[]).filter(r=>this.visible(r))]);
    if(!valid(b))b.splice(0,4,-1000,-1000,10000,7000);
    const [a,y,c,d]=b;
    this.s=Math.min(1e6,Math.max(1e-10,.926*Math.min((this.w||700)/Math.max(1e-6,c-a),(this.h||500)/Math.max(1e-6,d-y))));
    if(c===a&&d===y)this.s=1;
    if(!rows)this.baseScale=this.s;
    this.x=(this.w-(c+a)*this.s)/2;this.y=(this.h+(d+y)*this.s)/2;this.request();
  }
  focus(rows){
    const b=merge(rows);if(!valid(b))return;
    const [x,y,u,v]=b,d=Math.max(u-x,v-y,2)*.28;
    this.fit([{box:[x-d,y-d,u+d,v+d]}]);
  }
  zoom(k,x=this.w/2,y=this.h/2){
    this.autoFit=false;this.focused=null;
    const s=Math.max(1e-10,Math.min(1e6,this.s*k));k=s/this.s;
    this.s=s;this.x=x+(this.x-x)*k;this.y=y+(this.y-y)*k;this.request();
  }
  select(ids,extend=false){
    if(!extend)this.selected.clear();
    for(const h of ids){if(!this.byId?.has(h))continue;if(extend&&this.selected.has(h))this.selected.delete(h);else this.selected.add(h)}
    this.request();this.change('select');
  }
  selectedRows(){return [...this.selected].map(h=>this.byId.get(h)).filter(Boolean)}
  cancel(){this.pointers.clear();this.gesture=null;this.drag=null;this.request()}
  down(e){
    if(!this.data||e.button>1)return;
    const p=this.pos(e);this.el.focus({preventScroll:true});this.el.setPointerCapture(e.pointerId);
    this.pointers.set(e.pointerId,p);
    if(this.pointers.size===2){
      this.drag=null;this.gesture=this.pinch();return;
    }
    if(this.pointers.size>2)return;
    this.drag={start:p,end:p,x:this.x,y:this.y,box:this.mode==='box'&&e.button===0,add:e.ctrlKey||e.shiftKey||e.metaKey};
    this.el.classList.add('dragging');
  }
  pinch(){
    const [a,b]=this.pointers.values();
    return [(a[0]+b[0])/2,(a[1]+b[1])/2,Math.max(3,Math.hypot(a[0]-b[0],a[1]-b[1]))];
  }
  move(e){
    const p=this.pos(e);this.cursor=this.world(...p);
    if(!this.pointers.has(e.pointerId)){this.change('cursor');return}
    this.pointers.set(e.pointerId,p);
    if(this.gesture&&this.pointers.size===2){
      const prev=this.gesture,n=this.pinch();
      this.zoom(n[2]/prev[2],prev[0],prev[1]);this.x+=n[0]-prev[0];this.y+=n[1]-prev[1];this.gesture=n;
    }else if(this.drag){
      const g=this.drag;g.end=p;
      if(!g.box){this.autoFit=false;this.focused=null;this.x=g.x+p[0]-g.start[0];this.y=g.y+p[1]-g.start[1]}
    }
    this.request();
  }
  up(e){
    this.el.classList.remove('dragging');
    if(!this.pointers.delete(e.pointerId))return;
    if(this.pointers.size<2)this.gesture=null;
    if(!this.drag)return;
    const g=this.drag;this.drag=null;
    const [u,v]=this.pos(e),moved=Math.hypot(u-g.start[0],v-g.start[1])>4;
    const [x,y]=this.world(u,v);
    if(moved&&g.box){
      const [a,b]=this.world(...g.start);
      const box=[Math.min(x,a),Math.min(y,b),Math.max(x,a),Math.max(y,b)];
      const any=x<a;
      this.select(this.rows.filter(r=>this.visible(r)&&(any?intersects(box,r.box):r.box[0]>=box[0]&&r.box[1]>=box[1]&&r.box[2]<=box[2]&&r.box[3]<=box[3])).map(r=>r.h),g.add);
      this.change('box',box);
    }else if(!moved){
      const tol=(e.pointerType==='touch'?11:6)/this.s;
      let picked=null,min=tol;
      const nearby=[x-tol,y-tol,x+tol,y+tol];
      for(const r of this.rows)if(this.visible(r)&&intersects(r.box,nearby)){
        const d=distance(r,x,y);if(d<=min){picked=r.h;min=d}
      }
      this.select(picked?[picked]:[],g.add);
    }
    this.request();
  }
  request(){if(!this.frame)this.frame=requestAnimationFrame(()=>{this.frame=null;this.paint()})}
  paint(){
    const {ctx:c,w,h,x,y,d,s}=this;if(!w||!h||!this.data)return;
    c.setTransform(d,0,0,d,0,0);c.clearRect(0,0,w,h);c.lineJoin='round';c.lineCap='round';
    const clip=[...this.world(0,h),...this.world(w,0)];
    c.setTransform(s*d,0,0,-s*d,x*d,y*d);
    const highlight=[],patch=this.patch,review=!patch&&this.review;
    if(review)for(const old of review.ghosts)if(this.visible(old)&&intersects(old.box,clip))highlight.push([old,'#ff887f',true]);
    for(const row of this.rows){
      if(!this.visible(row)||!intersects(row.box,clip))continue;
      if(patch?.before.has(row.h)){highlight.push([row,'#ff887f',true]);continue}
      if(review&&review.changed.has(row.h)){highlight.push([row,'#54fbad',false]);continue}
      if(this.selected.has(row.h)){highlight.push([row,'#ffd068',false]);continue}
      const l=this.layers.get(row.layer);
      c.lineWidth=(['墙体','柱','图框','粗轮廓'].includes(row.layer)?1.3:.9)/s;
      const dash=l?.dash?.length&&l.dash[0]*s>1?l.dash:/axis|center/i.test(l?.style)?[14/s,4/s,2/s,4/s]:/dash|hidden/i.test(l?.style)?[6/s,4/s]:null;
      drawRow(c,row,s,colorOf(l),dash);
    }
    for(const [r,color,old] of highlight){
      c.lineWidth=2.4/s;drawRow(c,r,s,color,old?[6/s,3/s]:[]);
      if(!old&&this.selected.has(r.h)&&highlight.length<=24){
        const b=r.box;c.strokeStyle='#ffc35ba8';c.setLineDash([4/s,4/s]);c.lineWidth=1/s;c.strokeRect(b[0]-4/s,b[1]-4/s,b[2]-b[0]+8/s,b[3]-b[1]+8/s);
      }
    }
    if(patch)for(const r of patch.after){c.lineWidth=2.3/s;drawRow(c,r,s,'#54fbad')}
    c.setTransform(d,0,0,d,0,0);
    if(this.drag?.box){
      const {start:[a,b],end:[u,v]}=this.drag;c.setLineDash(u<a?[5,3]:[]);c.lineWidth=1;c.strokeStyle='#79efe2';c.fillStyle='#14d6be23';
      c.fillRect(a,b,u-a,v-b);c.strokeRect(a,b,u-a,v-b);
    }
    this.change('paint');
  }
}
