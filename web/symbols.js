// Group visible, already inserted instances from this drawing only. Choosing one
// selects an existing reference; it never inserts an object or exports a library.
// Width/depth are a quick screen only. Recheck actual geometry and units in CAD.
function officeFit(row,role){
  if(!row.placement||row.partial||row.locked||!row.parts.every(p=>p[0]<3))return null;
  try{validateOperation({op:'insert',layer:'0',block:row.block,at:[0,0],rotation:0,scale:1})}catch{return null}
  const desk=role==='desk',w=row.box[2]-row.box[0],d=row.box[3]-row.box[1];
  if(!(w>0&&d>0))return null;
  const k=Math.min((desk?1440:450)/w,(desk?660:450)/d);
  return w*k+1e-5>=(desk?1000:300)&&d*k+1e-5>=(desk?500:300)?[w*k,d*k]:null;
}
function browseSymbols(app){
  const $=app.$,v=app.view,source=app.data;
  const instances=source.rows.filter(r=>r.type==='INSERT'&&r.block&&v.visible(r));
  const groups=new Map(),indices=new Map(),size=12;
  let offset=0,shown=[];
  const library=source.library===true&&source.unit==='毫米'&&source.sha!=='NEW';
  const seats=library?(app.seatChoice??={desk:null,chair:null}):null;
  if(library)for(const type of ['desk','chair'])if(seats[type]&&!v.visible(seats[type]))seats[type]=null;
  let role=library&&!seats.desk?'desk':library?'chair':'';
  const named=(row,key)=>key==='desk'?/桌|工作台|写字台|desk|table/i.test(row.block):/椅|凳|chair|stool/i.test(row.block);
  const suggested=key=>instances.some(row=>named(row,key)&&officeFit(row,key));
  let namesOnly=role&&suggested(role);
  app.dialog(library?'选择办公桌椅':'图中已有块',
    (library?'<div id="seatSlots"></div><p class="hint" id="seatHint"></p>'+
      '<label id="seatFilter"><input id="onlyNames" type="checkbox">优先只看名称匹配的图块</label>':'')+
    '<div class="symbolSearch"><input id="symbolQuery" type="search" placeholder="查找块名、图层或 #句柄" aria-label="查找本图中的图块">'+
    '<span id="symbolCount" role="status"></span></div>'+
    '<div id="symbolGrid"></div><div id="symbolPages"></div>',
    library?'<span class="hint" id="seatNote" role="status"></span><button class="primary" id="seatExport">'+icon('Download')+'导出选型</button>':
      '<span class="hint">仅列出可见实例。选入任务会保留原选区。</span>'+action('close','完成','','light'));
  const query=$('symbolQuery'),grid=$('symbolGrid'),pages=$('symbolPages');
  function syncSeats(){
    $('seatFilter').hidden=!role;
    $('onlyNames').checked=!!namesOnly;
    const seatButton=(key,name)=>'<button data-role="'+key+'" aria-pressed="'+(key===role)+'"><b>'+name+
      '</b><span>'+html(seats[key]?.block||'待选')+'</span></button>';
    $('seatSlots').innerHTML=seatButton('desk','办公桌')+seatButton('chair','办公椅')+
      '<button data-role="" aria-pressed="'+!role+'">看全部</button>';
    $('seatHint').textContent=role?'按外形初筛，需自行确认用途。尺寸为适配后的预计宽深，实际以 CAD 复核为准。':
      '浏览图中全部可见实例。切回办公桌或办公椅可按尺寸筛选。';
    $('seatExport').disabled=!seats.desk||!seats.chair;
    $('seatNote').textContent=$('seatExport').disabled?'分别选定办公桌和办公椅。':'在 DWGOFFICE 中选“使用图库创建”，再核对原图库。';
  }
  if(library){
    $('onlyNames').onchange=()=>{namesOnly=$('onlyNames').checked;search()};
    $('seatSlots').onclick=e=>{
      const button=e.target.closest('[data-role]');if(!button)return;
      role=button.dataset.role;namesOnly=role&&suggested(role);
      query.value='';search();$('seatSlots').querySelector('[aria-pressed=true]').focus();
    };
    $('seatExport').onclick=()=>app.run(()=>{
      const pick=r=>({name:r.block,handle:r.h});
      must(app.data===source&&seats.desk&&seats.chair&&seats.desk.block!==seats.chair.block&&
        [seats.desk,seats.chair].every(r=>v.byId.get(r.h)===r&&v.visible(r)),'图纸或可见图层已切换，请重新选取。');
      download('办公桌椅-'+source.sha.slice(0,8)+'.json',JSON.stringify({format:'plotnib/office-furniture/1',
        library:source.sha,desk:pick(seats.desk),chair:pick(seats.chair)},null,2),'application/json');
    });
  }
  function thumbnail(canvas,r){
    const c=canvas.getContext('2d'),[x,y,u,w]=r.box;
    const s=Math.min(32,(canvas.width-36)/Math.max(1e-6,u-x),(canvas.height-24)/Math.max(1e-6,w-y));
    if(!c||!Number.isFinite(s)||s<=0)return;
    c.setTransform(s,0,0,-s,canvas.width/2-s*(x+u)/2,canvas.height/2+s*(y+w)/2);
    c.lineWidth=1.9/s;c.lineCap='round';c.lineJoin='round';
    drawRow(c,r,s,'#ccece9');
    if(r.placement){
      const [a,b]=r.placement,d=7/s;
      c.strokeStyle='#f5b54a';c.lineWidth=2.8/s;c.setLineDash([]);
      c.beginPath();c.moveTo(a-d,b);c.lineTo(a+d,b);c.moveTo(a,b-d);c.lineTo(a,b+d);c.stroke();
    }
  }
  function emit(card,list){
    const name=list[0].block,i=indices.get(name)||0,r=list[i],chosen=v.selected.has(r.h);
    const fitting=role&&officeFit(r,role);
    const label=fitting?fitting.map(Math.round).join(' × ')+' mm':r.locked||r.partial?'只读参考':r.placement?'基点已知':'仅有轮廓';
    const same=role&&seats[role==='desk'?'chair':'desk']?.block===r.block;
    const use=library?(role?'<button class="light" data-symbol="use" aria-pressed="'+(seats[role]?.h===r.h)+'"'+
      (same?' disabled':'')+'>'+(same?'另一项已用':seats[role]?.h===r.h?'已选':role==='desk'?'用作桌':'用作椅')+'</button>':''):
      '<button class="light" data-symbol="pick" aria-pressed="'+chosen+'">'+(chosen?'移出选区':'选入任务')+'</button>';
    card.innerHTML='<canvas width="340" height="142" aria-hidden="true"></canvas>'+
      '<strong title="'+html(name)+'">'+html(name)+'</strong>'+
      '<div class="symMeta">'+html(r.layer)+'　#'+html(r.h)+'</div>'+
      '<div class="symTools"><span>'+label+'</span>'+(list.length>1?
      '<button class="link" data-symbol="cycle" aria-label="下一实例 '+html(name)+'">'+(i+1)+' / '+list.length+' ›</button>':'')+'</div>'+
      '<div class="symTools"><button class="link" data-symbol="locate">定位</button>'+
      use+'</div>';
    thumbnail(card.querySelector('canvas'),r);
  }
  function render(){
    if(library)syncSeats();
    grid.replaceChildren();
    $('symbolCount').textContent=groups.size+' 种，'+shown.reduce((s,g)=>s+g.length,0)+' 个实例';
    for(const [i,list] of shown.slice(offset,offset+size).entries()){
      const card=document.createElement('article');
      card.dataset.index=String(offset+i);grid.append(card);emit(card,list);
    }
    if(!shown.length)grid.textContent='没有匹配的可见图块。可以换个关键词或检查图层。';
    pages.innerHTML=shown.length<=size?'':'<button class="light" data-symbol="prev"'+
      (offset===0?' disabled':'')+'>上一页</button><span>'+String(1+offset/size)+' / '+Math.ceil(shown.length/size)+
      '</span><button class="light" data-symbol="next"'+(offset+size>=shown.length?' disabled':'')+'>下一页</button>';
    $('info').scrollTop=0;
  }
  function search(){
    groups.clear();indices.clear();offset=0;
    const term=query.value.trim().toLowerCase();
    for(const r of instances){
      if(role&&((namesOnly&&!named(r,role))||!officeFit(r,role)))continue;
      if(term&&(term.startsWith('#')?r.h.toLowerCase()!==term.slice(1):
        !(r.block+' '+r.layer).toLowerCase().includes(term)))continue;
      if(!groups.has(r.block))groups.set(r.block,[]);
      const list=groups.get(r.block);
      if(!indices.has(r.block)&&v.selected.has(r.h))indices.set(r.block,list.length);
      list.push(r);
    }
    shown=[...groups.values()].sort((a,b)=>b.length-a.length||a[0].block.localeCompare(b[0].block,'zh-CN'));
    render();
  }
  query.oninput=search;
  pages.onclick=e=>{
    const dir=e.target.closest('[data-symbol]')?.dataset.symbol;
    if(dir){offset+=dir==='prev'?-size:size;render();query.focus()}
  };
  grid.onclick=e=>{
    const button=e.target.closest('[data-symbol]');if(!button)return;
    const card=button.closest('article'),list=shown[+card.dataset.index],name=list[0].block;
    const i=indices.get(name)||0,r=list[i];
    if(button.dataset.symbol==='cycle'){
      indices.set(name,(i+1)%list.length);emit(card,list);card.querySelector('[data-symbol=cycle]').focus();return;
    }
    if(button.dataset.symbol==='use'&&role&&officeFit(r,role)&&!button.disabled){
      seats[role]=r;
      if(!seats.desk||!seats.chair){role=seats.desk?'chair':'desk';namesOnly=suggested(role);query.value='';search()}
      else render();
      if(seats.desk&&seats.chair)$('seatExport').focus();
      return;
    }
    $('dialog').close();
    if(app.data!==source||v.byId.get(r.h)!==r||!v.visible(r))return;
    if(button.dataset.symbol==='pick')v.select([r.h],true);
    v.focus([r]);$('model').focus({preventScroll:true});
  };
  search();query.focus();
}
