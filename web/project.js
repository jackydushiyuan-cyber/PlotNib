// Read-only comparisons reuse the model canvas and AI handoff of a single drawing.
// Keep object lineage independent of handles. A copied object can receive a new handle.
function reviewEqual(a,b){
  if(a===b)return true;
  if(typeof a==='number'&&typeof b==='number')return Math.abs(a-b)<1e-6;
  if(Array.isArray(a)&&Array.isArray(b))return a.length===b.length&&a.every((x,i)=>reviewEqual(x,b[i]));
  return false;
}
function reviewKey(row){
  const id=row.origin||'#'+row.h;
  must(typeof id==='string'&&/^(?:[a-f0-9]{32}|#[0-9A-F]{1,16})$/.test(id),'对象来源信息异常。');
  return id;
}
function reviewRows(a,b){
  const changes=[],old=new Map(),seen=new Set();
  for(const row of a.rows){
    const k=reviewKey(row);must(!old.has(k),'对照版存在重复图元来源。');old.set(k,row);
  }
  for(const row of b.rows){
    const id=reviewKey(row);
    must(!seen.has(id),'当前版本存在重复图元来源。');seen.add(id);
    const before=old.get(id);
    if(!before)changes.push({old:null,row,kind:'新增'});
    else if(['layer','block','type','text','measure','parts','locked','partial'].some(k=>!reviewEqual(before[k],row[k])))
      changes.push({old:before,row,kind:'修改'});
    old.delete(id);
  }
  for(const row of old.values())changes.push({old:row,row:null,kind:'删除'});
  return changes;
}
function readBook(value){
  must(value&&value.format==='plotnib/project-view/1'&&Array.isArray(value.sheets)&&value.sheets.length>0&&value.sheets.length<=500&&
    ['leftLabel','rightLabel','leftNote','rightNote'].every(k=>typeof value[k]==='string'&&value[k].length<=200),'项目对照页格式错误。');
  for(const pair of value.sheets){
    const a=validateContext(pair.left),b=pair.right?validateContext(pair.right):a;
    must(a.name===b.name&&typeof pair.related==='boolean','两版的图纸名称或来源不同。');
    if(!pair.right)pair.right=a;
    pair.related=pair.related&&a.unit===b.unit;
    for(const r of a.rows)bounds(r);
    if(a!==b)for(const r of b.rows)bounds(r);
    pair.items=pair.related&&a!==b?reviewRows(a,b):[];
    pair.layers=pair.related&&!reviewEqual(a.layers.map(layerSignature),b.layers.map(layerSignature));
  }
  return value;
}
function layerSignature(l){return [l.name,l.style,l.color,l.off,l.locked,l.dash]}
function translatedParts(a,b,dx,dy){
  if(a.partial||b.partial||a.type!==b.type||a.block!==b.block||a.locked!==b.locked||
     !reviewEqual(a.measure,b.measure)||!a.parts.length||a.parts.length!==b.parts.length)return false;
  return a.parts.every((part,i)=>{
    const to=b.parts[i];
    if(part.length!==to.length||part[0]!==to[0])return false;
    // Paths store all points. For arcs, circles and text only the origin moves.
    const end=part[0]===0||part[0]===3?part.length:3;
    for(let j=1;j<end;j+=2){
      if(!reviewEqual(to[j]-part[j],dx)||!reviewEqual(to[j+1]-part[j+1],dy))return false;
    }
    for(let j=end;j<part.length;j++)if(!reviewEqual(part[j],to[j]))return false;
    return true;
  });
}
function moveSummary(before,row,unit){
  if(!before||!row)return '';
  if(before.layer!==row.layer)return before.layer+' → '+row.layer;
  if(before.text!==row.text)return clean(before.text)+' → '+clean(row.text);
  if(!valid(before.box)||!valid(row.box))return '回到 CAD 核对';
  const delta=row.box.map((x,i)=>round(x-before.box[i]));
  if((delta[0]||delta[1])&&translatedParts(before,row,row.box[0]-before.box[0],row.box[1]-before.box[1])){
    return [delta[0]?(delta[0]>0?'右移 ':'左移 ')+Math.abs(delta[0]):'',delta[1]?(delta[1]>0?'上移 ':'下移 ')+Math.abs(delta[1]):''].filter(Boolean).join('，')+' '+unit;
  }
  return '轮廓或属性变化';
}
class ProjectReview{
  constructor(app,input){
    this.app=app;this.book=readBook(input);
    this.index=0;this.showing=true;this.source=false;this.synced=false;
  }
  install(){
    const {root,$}=this.app;
    $('work').classList.add('book');
    this.heading=root.querySelector('h1');this.previous=this.heading.textContent;this.heading.textContent='项目对照';
    this.documentTitle=document.title;
    document.title='图纸对照 · '+this.book.leftLabel+' / '+this.book.rightLabel;
    const bar=this.bar=document.createElement('div');bar.className='reviewbar';
    bar.innerHTML='<div class="reviewmodes">'+action('bookOld','对照版')+action('bookNew','当前版')+'</div><div class="reviewnote" id="bookNote"></div>'+
      '<div class="reviewactions">'+action('bookGhost','叠加对照','Eye','light')+action('bookFocus','定位变化','Crosshair','light')+'</div>';
    root.querySelector('.grid').before(bar);
    root.querySelector('.tabs').insertAdjacentHTML('afterbegin',action('changes','变化','','tab'));
    const panel=this.panel=document.createElement('div');
    panel.id='changes';panel.className='side';
    panel.innerHTML='<div id="changeTitle" aria-live="polite"></div><div id="changeSearch"><input id="changeQuery" maxlength="90" placeholder="查名称、图层、图元号" aria-label="搜索图纸变化"></div>'+
      '<div id="changedRows"></div><p class="hint" id="bookHint"></p>';
    $('compose').before(panel);
    $('changeQuery').addEventListener('input',()=>this.renderList());
    this.jump(Math.max(0,this.book.sheets.findIndex(s=>s.items.length)));
  }
  detach(){
    const p=this.app;
    this.bar.remove();this.panel.remove();p.button('changes').remove();p.$('work').classList.remove('book');
    this.heading.textContent=this.previous;document.title=this.documentTitle;p.book=null;
    p.view.review=null;p.$('legend').innerHTML='<i></i>原位置<i></i>拟修改';
  }
  sheets(){
    const p=this.app,total=this.book.sheets.length;
    p.$('sheet').innerHTML=tool('bookPrev','上一张','ChevronRight')+
      '<select id="bookPage" aria-label="切换项目图纸">'+options(this.book.sheets.map((s,i)=>[i,(i+1)+'. '+s.left.name+
        (s.related?(s.items.length?'　'+s.items.length+' 处':''):'　需复核')]),this.index)+'</select>'+
      tool('bookNext','下一张','ChevronRight')+'<span class="sheetcount">'+(this.index+1)+' / '+total+'</span>';
    p.button('bookPrev').disabled=this.index===0;p.button('bookNext').disabled=this.index+1===total;
  }
  jump(index,side=false,preserve=false){
    if(index<0||index>=this.book.sheets.length)return;
    const p=this.app,b=this.book,v=p.view;
    const item=this.item=b.sheets[index];this.index=index;this.source=side;
    const prev=[v.x,v.y,v.s,v.autoFit,v.focused];
    this.synced=true;
    try{p.load(side?item.left:item.right)}finally{this.synced=false}
    this.current=side?item.left:item.right;
    this.old=side?item.right:item.left;
    this.items=side?item.items.map(c=>({old:c.row,row:c.old,kind:c.kind==='新增'?'删除':c.kind==='删除'?'新增':'修改'})):item.items;
    for(const [k,label,on] of [['bookOld',b.leftLabel,side],['bookNew',b.rightLabel,!side]]){
      const button=p.button(k);button.querySelector('span').textContent=label;
      button.title=label;button.setAttribute('aria-label',label);button.setAttribute('aria-pressed',String(on));
    }
    const note=side?b.leftNote:b.rightNote;
    p.$('bookNote').textContent=note;p.$('bookNote').title=note;
    p.button('bookFocus').disabled=p.button('bookGhost').disabled=this.items.length===0;
    const total=this.items.length;
    const counts=['新增','修改','删除'].map(kind=>[kind,this.items.filter(c=>c.kind===kind).length]);
    const title=item.related?(total?total+' 处模型变化':(item.left.sha===item.right.sha?'两版文件内容相同':'可见模型未发现差异')):'需在 CAD 核对';
    p.$('changeTitle').innerHTML='<h3>'+html(title)+'</h3>'+(total?'<p>'+counts.map(([k,n])=>k+' '+n).join('　')+'</p>':'');
    p.$('changeSearch').hidden=total<6;p.$('changeQuery').value='';
    const tips=[];
    if(!item.related)tips.push('图纸标识或单位不一致，可切换查看。已停用叠加。');
    if(item.layers)tips.push('图层表有差异，请在 CAD 核对显示和打印设置。');
    if(item.left.incomplete||item.right.incomplete)tips.push('有对象投影不完整。');
    if(total)tips.push('点击变化定位。虚线表示另一版，实线表示正在查看的版本。');
    tips.push('仅比较二维模型投影。布局、标注关联和天正对象请回 CAD 核对。');
    p.$('bookHint').textContent=tips.join('');
    this.renderList();p.tab('changes');this.update();
    if(preserve&&item.related){[v.x,v.y,v.s,v.autoFit,v.focused]=prev;v.request()}
    else if(total)this.focus();else v.fit();
  }
  renderList(){
    const p=this.app,q=p.$('changeQuery').value.toLowerCase().trim();
    const rows=[];
    let hits=0;
    this.items.forEach(({old,row,kind},i)=>{
      const r=row||old,label=labelOf(r),desc=moveSummary(old,row,this.current.unit);
      if(q&&![kind,label,r.layer,'#'+r.h,desc,old?.h].join(' ').toLowerCase().includes(q))return;
      if(++hits>300)return;
      const inside='<span class="changeLine"><b>'+kind+'</b><span>'+html(label)+'</span></span>'+
        '<small>'+html(r.layer)+'　#'+html(r.h)+'</small>'+(desc?'<small class="direction">'+html(desc)+'</small>':'');
      rows.push('<button type="button" data-do="bookRow" data-index="'+i+'" class="changeRow">'+inside+'</button>');
    });
    p.$('changedRows').innerHTML=(hits>300?'<p class="hint">仅列出前 300 项，可搜索其余变化。</p>':'')+
       (rows.join('')||(!this.items.length?'':'<p>未找到匹配的变化。</p>'));
  }
  focus(index){
    const p=this.app,v=p.view;
    const list=index==null?this.items:[this.items[index]];
    const rows=list.flatMap(r=>[r.old,r.row]).filter(r=>r&&valid(r.box));
    if(rows.length===0){p.say('该对象没有可显示的投影，请用 CAD 查看。');return}
    if(!rows.some(r=>v.visible(r))){p.say('图层已隐藏，请先显示对应图层。');return}
    if(index!=null){
      const target=this.items[index].row;
      if(!this.showing){this.showing=true;this.update()}
      v.select(target&&v.visible(target)?[target.h]:[]);
      for(const button of p.root.querySelectorAll('.changeRow'))button.classList.toggle('current',Number(button.dataset.index)===index);
      if(window.innerWidth<=760)p.$('drawing').scrollIntoView({block:'nearest'});
    }
    v.focus(rows);
  }
  update(){
    if(!this.item||this.synced)return;
    const p=this.app,v=p.view,enabled=this.showing&&this.items.length>0&&!p.plan;
    v.review=enabled?{ghosts:this.items.map(x=>x.old).filter(Boolean),changed:new Set(this.items.filter(x=>x.row).map(x=>x.row.h))}:null;
    const b=p.button('bookGhost');b.setAttribute('aria-pressed',String(enabled));
    b.disabled=!this.items.length||!!p.plan;p.button('bookFocus').disabled=!this.items.length||!!p.plan;
    const legend=p.$('legend');
    if(p.plan){legend.innerHTML='<i></i>原位置<i></i>拟修改';legend.hidden=false}
    else{
      legend.hidden=!enabled;
      const a=this.source?this.book.rightLabel:this.book.leftLabel,to=this.source?this.book.leftLabel:this.book.rightLabel;
      legend.innerHTML='<i></i><span>'+html(a)+'</span><i></i><span>'+html(to)+'</span>';
    }
    v.request();
  }
  command(k,b){
    const p=this.app;
    if(k==='changes'){p.clearPlan();p.tab('changes');return}
    if(k==='bookNext'||k==='bookPrev'){this.jump(this.index+(k==='bookPrev'?-1:1),this.source);return}
    if(k==='bookOld'||k==='bookNew'){const left=k==='bookOld';if(left!==this.source)this.jump(this.index,left,true);return}
    if(k==='bookFocus'){if(!this.showing){this.showing=true;this.update()}this.focus();return}
    if(k==='bookRow'){this.focus(Number(b.dataset.index));return}
    if(k==='bookGhost'){this.showing=!this.showing;this.update()}
  }
}
