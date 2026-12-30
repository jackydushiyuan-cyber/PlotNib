// The diagram is a projection of the same primitive table used by OfficeDraft.
// All coordinates stay in model-space mm. Text rendering uses the browser's font.
class OfficeView {
  constructor(data) {
    this.data=data;
    this.tabs=document.querySelector('#tabs');
    this.canvas=document.querySelector('#drawing');
    this.area=document.querySelector('#paper');
    this.title=document.querySelector('#sheet-title');
    this.minus=document.querySelector('#minus');
    this.plus=document.querySelector('#plus');
    this.names=['首层平面图','A-A 剖面图','主入口立面图','楼梯间平面详图','屋顶排水图'];
    this.active=2;
    this.current=-1;
    this.buttons=['首层平面','剖面','主立面','楼梯','屋顶排水'].map((title,i)=>{
      const button=document.createElement('button');
      button.id='view-'+i;
      button.type='button';button.textContent=title;
      button.setAttribute('role','tab');
      button.setAttribute('aria-controls','paper');
      button.onclick=()=>this.show(i);
      this.tabs.append(button);
      return button;
    });
    this.tabs.onkeydown=e=>{
      const next={ArrowLeft:(this.active+4)%5,ArrowRight:(this.active+1)%5,Home:0,End:4}[e.key];
      if(Number.isInteger(next)){e.preventDefault();this.buttons[next].focus();this.show(next);}
    };
    this.minus.onclick=()=>this.zoom(1/1.5);
    this.plus.onclick=()=>this.zoom(1.5);
    document.querySelector('#fit').onclick=()=>this.fit();
    this.area.addEventListener('wheel',e=>{
      if(e.ctrlKey||e.metaKey||!e.deltaY)return;
      if(this.scale===1&&e.deltaY>0)return;
      e.preventDefault();this.zoom(e.deltaY<0?1.25:.8,e);
    },{passive:false});
    this.area.onpointerdown=e=>{
      if(e.button!==0||this.scale===1||this.drag)return;
      this.area.setPointerCapture(e.pointerId);
      this.drag={id:e.pointerId,x:e.clientX,y:e.clientY,cx:this.cx,cy:this.cy};
    };
    this.area.onpointermove=e=>{
      if(e.pointerId!==this.drag?.id)return;
      const units=this.units();
      this.pan(this.drag.cx+(this.drag.x-e.clientX)*units,this.drag.cy+(this.drag.y-e.clientY)*units);
    };
    this.area.onlostpointercapture=()=>{this.drag=null;};
    this.area.onkeydown=e=>{
      const step=this.full.w/(this.scale*9);
      const actions={'+':()=>this.zoom(1.5),'=':()=>this.zoom(1.5),'-':()=>this.zoom(1/1.5),'0':()=>this.fit(),
        ArrowLeft:()=>this.pan(this.cx-step,this.cy), ArrowRight:()=>this.pan(this.cx+step,this.cy),
        ArrowUp:()=>this.pan(this.cx,this.cy-step), ArrowDown:()=>this.pan(this.cx,this.cy+step)};
      if(Object.prototype.hasOwnProperty.call(actions,e.key)){e.preventDefault();actions[e.key]();}
    };
  }
  set(w,h,s){
    const views=this.data.cases[[w,h,s].join('/')];
    if(!views)throw Error('示例库中没有这组参数。');
    this.views=views;
    this.show(this.active);
  }
  show(index){
    this.active=index;
    this.buttons.forEach((button,i)=>{
      button.setAttribute('aria-selected',i===index?'true':'false');
      button.tabIndex=i===index?0:-1;
    });
    const tab=this.buttons[index];
    if(tab.offsetLeft<this.tabs.scrollLeft||tab.offsetLeft+tab.offsetWidth>this.tabs.scrollLeft+this.tabs.clientWidth)
      this.tabs.scrollLeft=tab.offsetLeft-(this.tabs.clientWidth-tab.offsetWidth)/2;
    this.area.setAttribute('aria-labelledby',tab.id);
    this.title.textContent=this.names[index];
    this.canvas.setAttribute('aria-label',this.title.textContent+'，草图预览');
    const view=this.views[index];
    if(view===this.current)return;
    this.current=view;
    const [slot,members,entities]=this.data.sheets[view];
    // The input is the embedded drawing resource. Imported text never reaches SVG markup.
    const shape=(id,inside=false)=>{
      const [type,layer,x,y,a,b,c]=this.data.items[id];
      const css=' class="l'+(inside?3:layer)+'"';
      if(type===1)return '<line'+css+' x1="'+x+'" y1="'+y+'" x2="'+a+'" y2="'+b+'"/>';
      if(type===2)return '<rect'+css+' x="'+x+'" y="'+y+'" width="'+(a-x)+'" height="'+(b-y)+'"/>';
      if(type===3)return '<circle'+css+' cx="'+x+'" cy="'+y+'" r="'+a+'"/>';
      if(type===4){
        const point=t=>(x+a*Math.cos(t))+' '+(y+a*Math.sin(t));
        const large=(c-b+2*Math.PI)%(2*Math.PI)>Math.PI?1:0;
        return '<path'+css+' d="M'+point(b)+' A'+a+' '+a+' 0 '+large+' 1 '+point(c)+'"/>';
      }
      if(type===5){
        const transform='translate('+x+' '+y+') rotate('+(b*180/Math.PI)+') scale(1 -1)';
        // Enlarge only sparse elevation dimension labels on screen.
        // Their positions, measurements and the DWG text height are unchanged.
        const factor=slot===2&&/^[0-9.+-]+$/.test(c)?1.86:1.36;
        return '<text transform="'+transform+'" font-size="'+(a*factor)+'">'+c+'</text>';
      }
      if(type===6)return '<g class="window" transform="translate('+x+' '+y+')">'+members.map(i=>shape(i,true)).join('')+'</g>';
      throw Error('图元类型异常。');
    };
    this.canvas.innerHTML='<g transform="scale(1 -1)" class="model">'+entities.map(i=>shape(i)).join('')+'</g>';
    this.canvas.dataset.sheet=String(slot);
    const r=this.canvas.getBBox(),pad=Math.max(r.width,r.height)*.033;
    this.full={x:r.x-pad,y:r.y-pad,w:r.width+2*pad,h:r.height+2*pad};
    this.fit();
  }
  fit(){
    this.drag=null;this.scale=1;
    this.pan(this.full.x+this.full.w/2,this.full.y+this.full.h/2);
  }
  units(){
    return Math.max(this.full.w/this.area.clientWidth,this.full.h/this.area.clientHeight)/this.scale;
  }
  pan(x,y){
    const f=this.full,w=f.w/this.scale,h=f.h/this.scale;
    this.cx=Math.max(f.x+w/2,Math.min(x,f.x+f.w-w/2));
    this.cy=Math.max(f.y+h/2,Math.min(y,f.y+f.h-h/2));
    this.canvas.setAttribute('viewBox',[this.cx-w/2,this.cy-h/2,w,h].join(' '));
    this.area.classList.toggle('zoomed',this.scale>1);
    this.minus.disabled=this.scale===1;
    this.plus.disabled=this.scale===12;
  }
  zoom(factor,event){
    const before=this.units();
    this.scale=Math.min(12,Math.max(1,this.scale*factor));
    const delta=before-this.units(),r=this.area.getBoundingClientRect();
    this.pan(this.cx+(event?event.clientX-r.left-r.width/2:0)*delta,
             this.cy+(event?event.clientY-r.top-r.height/2:0)*delta);
  }
}
