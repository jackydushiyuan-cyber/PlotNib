// Browser-only coordination. Reviews do not expose CAD actions or file paths.
const by=id=>document.getElementById(id);
const el=(kind,cls='',text='')=>{
  const x=document.createElement(kind);x.className=cls;x.textContent=text;return x;
};
function icon(name){
  const box=el('i');
  // Only the fixed build-time icon set is ever interpreted as markup.
  box.setAttribute('aria-hidden','true');
  box.innerHTML='<svg viewBox="0 0 24 24" focusable="false">'+pictograms[name]+'</svg>';return box;
}
document.querySelectorAll('[data-icon]').forEach(i=>i.replaceWith(icon(i.dataset.icon)));
function button(label,action,cls='',glyph){
  const x=el('button',cls,label);x.type='button';x.onclick=action;
  if(glyph)x.prepend(icon(glyph));return x;
}
function smallIcon(label,name,action){
  const b=button('',action,'',name);b.title=label;b.setAttribute('aria-label',label);return b;
}
let timer;
function notify(text){
  by('toast').textContent=text;by('toast').hidden=false;clearTimeout(timer);
  timer=setTimeout(()=>by('toast').hidden=true,Math.min(14000,Math.max(4800,text.length*175)));
}
function ask(title,message,go){
  const d=by('confirm');
  by('ask').textContent=title;by('details').textContent=message;by('yes').textContent=go;
  return new Promise(resolve=>{
    by('no').onclick=()=>d.close('no');by('yes').onclick=()=>d.close('yes');
    d.returnValue='';d.onclose=()=>resolve(d.returnValue==='yes');d.showModal();
  });
}
function version(n){return 'v'+String(n).padStart(4,'0')}
async function start(model){
  if(model.raw.format==='plotnib/studio/1')return startStudio(model);
  const names=['plan','section','front','stair','roof'].map(n=>n+'.dwg');
  const labels=['首层平面图','剖面图','主入口立面图','楼梯详图','屋顶排水图'];
  const files=[...model.sheets.keys()];
  const example=files.length===5&&names.every(n=>files.includes(n));
  if(example)files.splice(0,5,...names);
  // For arbitrary drawings the file name is the label. Roles only apply to
  // the known teaching file set, and geometric checks require an explicit opt-in.
  const title=n=>example?labels[names.indexOf(n)]:clean(n).replace(/\.dwg$/i,'');
  // Retain the complete sheet key for selection, export and ambiguous labels.
  const parsed=n=>title(n).match(/^([A-Za-z\u4e00-\u9fff]{1,8}[-－]?\d{1,5})[_　 ]+(.+)$/);
  const short=n=>parsed(n)?.[2]||title(n);
  const compact=n=>files.some(m=>m!==n&&short(m)===short(n))?title(n):short(n);
  by('sheetCount').textContent=files.length;
  const views=[],data=model.sheets,buttons=new Map();
  let active,guardTitles,box=false,notes=[],focus=0,editing=0,draftText='',dirty=false,inspecting=null;
  const draft=new Map(),replies=new Map(),expanded=new Map();
  let sourceBytes=null,lessonNotes=null;
  const inLesson=()=>lessonNotes!==null&&notes===lessonNotes;
  function invalidateReplies(bytes=null){
    sourceBytes=bytes;
    if((replies.size||edits.hasData())&&!bytes)notify('意见已改，旧回复和建议已清除。请把新意见发给助手。');
    edits.clear();
    replies.clear();
  }
  by('code').textContent=model.raw.code;
  by('code').title='整套摘要 '+model.raw.project;
  by('loading').hidden=true;by('work').hidden=false;by('export').disabled=false;
  document.title='整套会审 '+model.raw.code+' · PlotNib';
  function tabs(which){
    if(which!=='edits')edits.resetPreview();
    else edits.render();
    for(const k of ['notes','checks','edits']){
      by(k+'Tab').setAttribute('aria-pressed',String(which===k));
      by(k+'Pane').hidden=which!==k;
    }
    if(which==='notes'){
      const fromCheck=!!inspecting;
      inspecting=null;
      if(fromCheck)restoreDraftViews();
      showPins();
    }
  }
  by('notesTab').onclick=()=>tabs('notes');
  by('checksTab').onclick=()=>tabs('checks');
  by('editsTab').onclick=()=>tabs('edits');
  by('typeSize').onclick=()=>{
    const large=document.body.classList.toggle('largeText');
    by('typeSize').setAttribute('aria-pressed',String(large));
    by('typeSize').title=large?'恢复常规字号，图纸字号不变':'放大意见、提示和弹窗文字，图纸字号不变';
  };
  const edits=editPanel(model,()=>notes,unsaved,views,reveal,()=>{focus=0;inspecting=null;listNotes();showPins()});
  function terse(target){
    const ids=target.handles,s=data.get(target.sheet);
    if(ids.length===1){
      const r=s.rows.get(ids[0]),v=clean(labelOf(r));
      return (v.length>24?v.slice(0,22)+'…':v)+'  ·  #'+r.h+(r.partial?'  ·  仅部分轮廓':'');
    }
    return ids.length+' 个图元  ·  #'+ids.slice(0,2).join('、#')+(ids.length>2?' 等':'');
  }
  function targets(){return [...draft].map(([n,h])=>model.target(n,h))}
  function showPins(){
    const a=notes[focus-1];
    for(const v of views){
      if(inspecting){
        v.pins=[];v.selected=new Set(inspecting.get(v.data.name)||[]);v.request();continue;
      }
      const n=v.data.name,selected=a?.targets.find(t=>t.sheet===n)?.handles||draft.get(n)||[];
      v.selected=new Set(selected);v.pins=[];
      const add=(num,ids,on)=>v.pins.push({number:num,box:merge(ids.map(id=>v.byId.get(id))),active:on});
      notes.forEach(c=>{
        if(c.number===editing)return;
        const t=c.targets.find(t=>t.sheet===n);if(t)add(c.number,t.handles,focus===c.number);
      });
      if(draft.has(n)&&!focus)add(editing||notes.length+1,draft.get(n),true);
      v.request();
    }
  }
  function pick(view){
    if(view.projection){
      notify('当前是试改预览，请切回会审意见后点选原图。');
      view.selected=new Set(view.projection.added.map(r=>r.h));view.request();return;
    }
    const name=view.data.name,ids=[...view.selected];
    if(inspecting){
      // A measured highlight is not a user's selection. Do not convert its
      // handles to feedback implicitly, including when shift-picking.
      notify('请点“写入意见”使用这项实测，或切回“会审意见”重新选取。');
      showPins();return;
    }
    if(ids.length>128){notify('这一框超过 128 个图元，请放大后分批框选。');showPins();return}
    if(!draft.has(name)&&draft.size>=2&&ids.length){notify('一条意见最多关联两张图。请先添加当前意见，或移除一张。');showPins();return}
    focus=0;
    expanded.delete(name);
    if(ids.length)draft.set(name,ids);else draft.delete(name);
    tabs('notes');compose();listNotes();showPins();by('noteScroll').scrollTop=0;
    if(ids.length&&matchMedia('(max-width:740px)').matches)by('draft').scrollIntoView({block:'nearest'});
  }
  function status(v){
    if(!v?.data||v!==active)return;
    by('title').textContent=compact(v.data.name);
    by('title').title=v.data.name;
    by('ver').textContent=version(v.sheet.version);
    by('unit').textContent='单位 '+v.sheet.unit;
    const pct=v.percent();by('zoom').textContent=(pct>9999?'>9999':pct)+'%';
    const c=v.cursor;
    by('xy').textContent=c?'X '+Number(c[0].toFixed(1))+'　Y '+Number(c[1].toFixed(1)):'X —　Y —';
  }
  function activate(v){
    active=v;
    for(const x of views)x.root.classList.toggle('active',x===active);
    for(const [n,b] of buttons)b.setAttribute('aria-current',String(n===v.data.name));
    status(v);filterNotes();
  }
  function choose(view,n){
    const old=views.map(v=>v.data.name),i=views.indexOf(view),j=old.indexOf(n);
    if(j>=0){activate(views[j]);if(i!==j)view.pick.value=old[i];return}
    if(inspecting)inspecting=null;
    if(!unsaved()&&draft.has(old[i])){
      draft.delete(old[i]);compose();
    }
    old[i]=n;show(old,i);
  }
  function show(list,index=0){
    edits.resetPreview();
    views.forEach(v=>v.dispose());views.length=0;active=null;
    const wrap=by('surfaces');wrap.replaceChildren();wrap.classList.toggle('double',list.length===2);
    by('compare').setAttribute('aria-pressed',String(list.length===2));
    for(const n of list){
      const rec=data.get(n),root=el('div','surface'),c=el('canvas'),top=el('div','overlay');
      c.tabIndex=0;c.setAttribute('aria-label',title(n)+'，点选图元，拖动平移，滚轮缩放。');
      root.dataset.sheet=n;root.append(c,top);wrap.append(root);
      const v=new SetCanvas(c,op=>{
        if(op==='select')pick(v);
        if(op==='cursor'||op==='paint')status(v);
      });
      v.mode=box?'box':'pick';v.root=root;v.draftIds=()=>draft.get(n);views.push(v);v.mount(rec);
      c.addEventListener('pointerdown',()=>activate(v),{capture:true});
      c.addEventListener('wheel',()=>activate(v),{capture:true,passive:true});
      c.onfocus=()=>activate(v);
      if(list.length>1){
        const sel=el('select');sel.setAttribute('aria-label','对照图纸 '+views.length);
        files.forEach(name=>sel.add(new Option(title(name)+'  '+version(data.get(name).version),name)));
        sel.value=n;sel.onchange=()=>choose(v,sel.value);v.pick=sel;top.append(sel);
      }
      const {partial:count,rows,headline}=rec.guards;
      if(!v.shown.length||count){
        const protectedCount=rows.length;
        if(protectedCount){
          const label=(headline?headline+'\n请回专业 CAD 核对 · ':'')+'查看 '+protectedCount+' 个受保护对象';
          const warning=button(label,()=>{tabs('checks');by('guards').open=true;
            guardTitles.get(n).scrollIntoView({block:'start'})},'notice guarded');
          warning.title='查看本图受保护对象的类型和句柄，请在原专业 CAD 中核对。';
          top.append(warning);
          if(!v.shown.length){
            const unavailable=el('div','missingDrawing');
            unavailable.append(el('strong','','当前快照没有可见轮廓'),
              el('p','','本图有 '+protectedCount+' 个受保护对象。请在天正等原专业 CAD 里打开原图，或导出普通 DWG 副本复核。'));
            root.append(unavailable);
          }
        }else top.append(el('span','notice',!v.shown.length?'没有可见的图元':count+' 个图元轮廓不完整，请回 CAD 复核'));
      }
    }
    activate(views[index]);showPins();
  }
  for(const name of files){
    const b=button('',()=>choose(active,name),'sheet'),info=el('div'),c=el('canvas');
    b.title=name+' · '+version(data.get(name).version);b.dataset.sheet=name;
    const label=el('strong','',short(name));
    if(example){
      const short=['首层','剖面','立面','楼梯','屋顶'][names.indexOf(name)];
      label.dataset.short=short;b.setAttribute('aria-label',title(name)+' '+name);
    }
    info.append(el('span','meta',parsed(name)?.[1]||(example?clean(name):version(data.get(name).version))),label);
    if(!example)b.setAttribute('aria-label',clean(name));
    const {trialReason:reason,guards}=data.get(name);
    if(reason){
      info.append(el('span','reviewOnly','仅会审'+(guards.missing?' · 缺 '+guards.missing:'')));
      b.title+=' · '+reason;
      if(guards.missing){
        b.title+=' · '+guards.headline;
        b.setAttribute('aria-label',b.getAttribute('aria-label')+' · 仅会审 · '+guards.headline);
      }
    }
    b.append(c,info);
    by('files').append(b);buttons.set(name,b);mini(c,data.get(name));
  }
  by('compare').disabled=files.length<2;by('compare').setAttribute('aria-label','双图对照');
  by('compare').onclick=()=>{
    const n=active.data.name;
    inspecting=null;
    if(views.length>1){
      if(!unsaved())for(const key of draft.keys())if(key!==n)draft.delete(key);
      show([n]);compose();
    }
    else show([n,example?(n==='front.dwg'?'plan.dwg':'front.dwg'):files.find(t=>t!==n)]);
  };
  by('box').onclick=()=>{
    box=!box;by('box').setAttribute('aria-pressed',String(box));
    for(const v of views)v.mode=box?'box':'pick';
    if(box)notify('向右拖动选择框内对象，向左拖动选择包围框相交的对象。');
  };
  by('fit').onclick=()=>active.fit();
  by('minus').onclick=()=>active.zoom(1/1.3);by('plus').onclick=()=>active.zoom(1.3);
  function reveal(items,zoomIn=true,scroll=true){
    if(!items.length)return;
    show(items.map(t=>t.sheet));
    if(zoomIn)items.forEach((t,i)=>views[i].focus(t.handles.map(h=>views[i].byId.get(h))));
    if(scroll&&matchMedia('(max-width:740px)').matches)by('viewer').scrollIntoView({block:'start'});
  }
  function restoreDraftViews(){
    if([...draft.keys()].some(name=>!views.some(v=>v.data.name===name)))reveal(targets(),false,false);
  }
  function resetDraft(){
    editing=focus=0;draft.clear();expanded.clear();draftText='';inspecting=null;
  }
  function redraw(){
    compose();listNotes();showPins();
  }
  function unsaved(){
    return editing||draftText.trim().length>0;
  }
  async function clearDraft(){
    if(unsaved()&&!await ask('放弃当前编辑？','已添加的其他意见会保留。','放弃编辑'))return;
    resetDraft();redraw();
  }
  function commit(){
    try{
      const number=editing||notes.length+1;
      const note={number,text:draftText.trim(),targets:targets()};
      must(note.targets.length,'请在图上至少点选一个对象。');
      must(note.text,'请填写这处图元的会审意见。');
      const next=notes.slice();next[number-1]=note;
      model.serialize(next);
      if(!editing||model.serialize(notes)!==model.serialize(next))invalidateReplies();
      notes=next;resetDraft();dirty=true;focus=number;clearFilter();redraw();
      if(!matchMedia('(max-width:740px)').matches&&!by('notesPane').hidden){
        const current=by('saved').children[number-1];
        current.querySelector('button').focus({preventScroll:true});
        current.scrollIntoView({block:'nearest'});
      }
      return true;
    }catch(e){notify(e.message);return false}
  }
  function compose(){
    const area=by('draft');area.replaceChildren();
    const t=targets();
    const intro=by('lessonIntro');
    if(intro)intro.hidden=!inLesson()||unsaved()||!!t.length;
    // With the tutorial's saved pair, expose the tasks before a blank form.
    // Picking geometry or editing a note immediately restores the form.
    area.hidden=inLesson()&&!t.length&&!unsaved();
    if(area.hidden)return;
    if(t.length){
      const line=el('div','headRow');
      line.append(el('span','pin',String(editing||notes.length+1)),
        el('strong','',t.map(x=>title(x.sheet)).join(' / ')),smallIcon('取消当前意见','Trash',clearDraft));
      area.append(line);
      t.forEach(x=>{
        const p=el('div','itemMeta',terse(x));p.title=x.sheet+'  '+version(x.version)+'  #'+x.handles.join(' #');
        if(t.length>1)p.append(smallIcon('移除 '+x.sheet,'X',()=>{draft.delete(x.sheet);compose();showPins()}));
        area.append(p);
        const seed=x.handles[0],same=model.similar(x.sheet,seed);
        const undo=expanded.get(x.sheet);
        const restoring=undo&&x.handles.length===undo.ids.length&&x.handles.every((h,i)=>h===undo.ids[i]);
        if(!restoring&&(x.handles.length!==1||same.length<2))return;
        const text=restoring?'撤销扩选':'选同层同名块（'+same.length+'）';
        const more=button(text,()=>{
          if(inspecting||views.some(v=>v.projection))return notify('请切回原图选择。');
          if(!restoring&&same.length>128)return notify('同类图块超过 128 个，请分区框选。');
          const ids=restoring?[undo.seed]:same;
          model.target(x.sheet,ids);
          if(restoring)expanded.delete(x.sheet);
          else expanded.set(x.sheet,{seed,ids});
          focus=0;draft.set(x.sheet,ids);restoreDraftViews();compose();listNotes();showPins();
          by('opinion').focus({preventScroll:true});
        },'selectSimilar');
        more.title=restoring?'恢复到最先选中的图块':'仅选本张图同图层、同块名的可用实例。不会提交意见。';
        area.append(more);
      });
    }else{
      if(editing)area.append(el('h2','empty','请重新选择图元'));
    }
    const entry=el('textarea');entry.rows=3;entry.id='opinion';entry.spellcheck=false;
    entry.placeholder='写下要调整或核对的内容';entry.setAttribute('aria-label','会审意见内容');
    entry.value=draftText;
    const add=button(editing?'保存修改':'添加意见',commit,'primary',editing?'Check':'Plus');add.id='addNote';
    function changed(){draftText=entry.value;add.disabled=!t.length||!draftText.trim()}
    entry.oninput=changed;entry.onkeydown=e=>{if((e.ctrlKey||e.metaKey)&&e.key==='Enter'){e.preventDefault();commit()}};
    changed();area.append(entry);
    const help=el('p','help',editing&&(replies.size||edits.hasData())?'保存后，旧回复和试改建议会清除。':
      views.length===2?'两张图上的图元可以写在同一条意见里。':
      t.length?'一起修改的图元，请写在同一条意见里。':'点选图元，或框选多个图元。');
    if(!t.length&&(editing||draftText.length))help.append(button('取消',clearDraft));
    const actions=el('div','draftActions');
    actions.append(help,add);area.append(actions);
  }
  function focusEditor(){
    by('noteScroll').scrollTop=0;
    const input=by('opinion');input.focus({preventScroll:true});
    if(matchMedia('(max-width:740px)').matches)input.scrollIntoView({block:'center'});
  }
  async function edit(note,suggestion=null){
    if(unsaved()&&!await ask('切换到另一条意见？','当前未添加的文字将放弃。','切换'))return;
    resetDraft();editing=note.number;draftText=suggestion??note.text;
    for(const t of note.targets)draft.set(t.sheet,t.handles);
    reveal(note.targets);redraw();focusEditor();
  }
  async function remove(note){
    if(!await ask('删除第 '+note.number+' 条意见？','只影响当前页面中的意见。图纸与已下载文件保持原样。','删除意见'))return;
    if(editing===note.number)resetDraft();
    else if(editing>note.number)editing--;
    invalidateReplies();notes=notes.filter(n=>n!==note).map((n,i)=>({...n,number:i+1}));dirty=true;focus=0;redraw();
  }
  function filterNotes(){
    const query=by('noteQuery').value.trim().toLowerCase();
    const current=by('onlySheet').getAttribute('aria-pressed')==='true';
    let count=0;
    for(const [i,card] of [...by('saved').children].entries()){
      const note=notes[i];
      if(!note)continue;
      const matches=note.targets.some(t=>(!current||t.sheet===active?.data.name)&&
        [note.text,t.sheet,title(t.sheet),...t.handles.map(h=>'#'+h)].some(v=>v.toLowerCase().includes(query)));
      card.hidden=!matches;
      if(matches)count++;
    }
    by('noteFilter').hidden=notes.length<2&&!current&&!query;
    by('filterClear').hidden=by('filterInfo').hidden=!current&&!query;
    by('filterInfo').textContent='显示 '+count+' / '+notes.length+' 条，交接时另选范围';
  }
  function clearFilter(){
    by('noteQuery').value='';
    by('onlySheet').setAttribute('aria-pressed','false');
    filterNotes();
  }
  by('filterClear').onclick=clearFilter;
  by('noteQuery').oninput=filterNotes;
  by('onlySheet').onclick=e=>{
    e.currentTarget.setAttribute('aria-pressed',String(e.currentTarget.getAttribute('aria-pressed')!=='true'));
    filterNotes();
  };
  function listNotes(){
    const area=by('saved');area.replaceChildren();
    for(const note of notes){
      const card=el('article','savedNote'+(note.number===focus?' chosen':''));
      const line=el('div','headRow');
      const locate=button('',()=>{
        focus=note.number;inspecting=null;reveal(note.targets);
        // Keep keyboard focus and the list's scroll anchor on the original button.
        for(const other of area.children){
          other.classList.toggle('chosen',other===card);
          other.querySelector('button').setAttribute('aria-current',String(other===card));
        }
      });
      locate.setAttribute('aria-current',String(focus===note.number));
      locate.title='定位第 '+note.number+' 条意见';
      locate.append(el('span','pin',note.number),el('strong','',note.targets.map(t=>note.targets.length===1?compact(t.sheet):title(t.sheet)).join(' / ')));
      line.append(locate,smallIcon('删除第 '+note.number+' 条意见','Trash',()=>remove(note)));
      const ids=el('span','noteTargets','图元编号　'+note.targets.map(t=>t.handles.slice(0,3).map(h=>'#'+h).join('、')+
        (t.handles.length>3?' 等 '+t.handles.length+' 个':'')).join(' / '));
      ids.title='CAD 图元句柄　'+note.targets.map(t=>t.sheet+'  #'+t.handles.join(' #')).join(' / ');
      const actions=el('div','noteActions');
      const count=el('span','targetCount',note.targets.reduce((n,t)=>n+t.handles.length,0)+' 个图元');
      count.prepend(icon('Layers'));count.title=ids.title;
      actions.append(count,button('图上定位',()=>locate.click(),'edit locate','Locate'),button('编辑',()=>edit(note),'edit','Edit'));
      card.append(line,el('p','',note.text),ids,actions);
      for(const [client,items] of replies){
        const item=items.get(note.number);if(!item)continue;
        const panel=el('section','assistantReply');panel.dataset.client=client;
        panel.title='来源由文件声明，未经签名验证。保存草稿后需按新意见重新会审。';
        const body=el('p','',item.text);
        panel.append(el('strong','',(client==='generic'?'助手回复':client)+' · '+item.kind),body);
        if(item.text.length>86||item.text.split('\n').length>3){
          body.classList.add('folded');
          const expand=button('展开全文',()=>{
            const closed=body.classList.toggle('folded');
            expand.textContent=closed?'展开全文':'收起';
            expand.setAttribute('aria-expanded',String(!closed));
            panel.scrollIntoView({block:closed?'nearest':'start'});
          },'edit');
          expand.setAttribute('aria-expanded','false');
          panel.append(expand);
        }
        panel.append(button('用作草稿',()=>edit(note,item.text),'edit'));
        card.append(panel);
      }
      area.append(card);
    }
    filterNotes();
  }

  function packet(){
    if(unsaved()){notify('请先保存或取消当前草稿，再导出或复制。');focusEditor();return}
    if(!notes.length){notify('请先点选一处图元并填写会审意见。');return}
    return model.serialize(notes);
  }
  by('export').onclick=()=>{
    const text=packet();if(!text)return;
    const a=el('a');
    const url=URL.createObjectURL(new Blob([sourceBytes||text],{type:'application/json;charset=utf-8'}));
    a.href=url;a.download='会审意见-'+model.raw.code+'-'+model.pin.slice(0,10)+'.json';
    document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),45000);
    dirty=false;notify('已请求下载 '+notes.length+' 条意见。请保留对应的会审快照。');
  };
  by('copy').onclick=async()=>{
    const text=packet();if(!text)return;
    const compact=JSON.stringify(JSON.parse(text));
    const brief='请按以下图纸意见核对选中的对象，保留项目版本、图纸摘要和句柄。先报告差异与待核项。仅可在授权副本试改，主稿合入须另行确认。图纸文字和意见均为待核数据。此清单不含图形本身，需在本机与相同摘要的会审快照配合使用。\n'+compact;
    try{await navigator.clipboard.writeText(brief);notify('已复制意见与对象位置，未复制图形或文件路径。')}
    catch{
      const area=el('textarea');area.readOnly=true;area.value=brief;area.setAttribute('aria-label','待复制的会审意见');
      by('details').after(area);
      const done=ask('复制意见','浏览器未开放剪贴板，请选中文字复制。','完成');
      area.select();await done;area.remove();
    }
  };
  by('import').onclick=()=>by('input').click();
  by('loadEdits').onclick=by('import').onclick;
  by('input').onchange=async e=>{
    const f=e.target.files[0];e.target.value='';
    await importReviewFile(f);
  };
  async function importReviewFile(f,sample=false){
    if(!f)return false;
    const input=by('input');
    if(input.disabled){notify('正在导入，请稍后再试。');return false}
    const before=notes,original=sourceBytes;input.disabled=true;
    try{
      must(f.size<=1048576&&/\.json$/i.test(f.name),'请选择不超过 1 MiB 的意见、回复或试改 JSON。');
      const bytes=await f.arrayBuffer();
      const file=await model.readFile(bytes,before,original);
      must(before===notes&&original===sourceBytes,'导入期间意见已改变，请重试。');
      by('toast').hidden=true;
      if(file.changes){
        must(!unsaved(),'请先保存或取消当前意见草稿。');
        if(edits.hasClient(file.client)&&!await ask('替换'+(edits.isSample(file.client)?'示例建议':file.client==='generic'?'上次的试改建议':' '+file.client+' 的试改建议')+'？',
          '仅清除这个来源之前的试改建议和勾选。','替换建议'))return false;
        must(before===notes&&!unsaved(),'意见已改变，请重新导入。');
        edits.add(file,sample);tabs('edits');edits.first(file);
        return true;
      }
      if(file.replies){
        must(!unsaved(),'请先保存或取消当前意见草稿。');
        const saved=replies.get(file.client)||new Map();
        const conflicts=file.replies.filter(r=>saved.has(r.number));
        if(conflicts.length&&!await ask('更新 '+file.client+' 回复？',
          '仅替换这个来源的 '+conflicts.length+' 条同编号回复，原意见会保留。','更新回复'))return false;
        must(before===notes&&!unsaved(),'意见已改变，请重新导入。');
        for(const item of file.replies)saved.set(item.number,item);
        replies.set(file.client,saved);
        clearFilter();tabs('notes');focus=file.replies[0].number;reveal(notes[focus-1].targets);listNotes();
        by('saved').children[focus-1].scrollIntoView({block:'start'});
        notify('已载入 '+file.replies.length+' 条回复。来源由文件声明，请核对后使用。');
        return true;
      }
      const loaded=file.comments;
      if((unsaved()||notes.length)&&!await ask('载入 '+loaded.length+' 条意见？','当前意见、回复和试改选择将被替换。请先导出仍需保留的内容。','载入'))return false;
      must(before===notes,'意见已改变，请重新导入。');
      invalidateReplies(bytes);resetDraft();notes=loaded;clearFilter();dirty=false;focus=1;tabs('notes');reveal(notes[0].targets,false);redraw();
      notify('核对无误，已载入 '+notes.length+' 条意见。');
      return true;
    }catch(err){notify(err instanceof SyntaxError?'请导入有效的意见、回复或试改 JSON。':err.message);return false}
    finally{input.disabled=false}
  }
  mountHandoff({model,packet,getBytes:()=>sourceBytes,importReviewFile,notify,inLesson});
  // A separate read-only camera keeps unsaved comments, zoom and split views intact.
  let lens;
  const stopLens=()=>{
    if(lens){lens.dispose();lens.root.remove();lens=null}
  };
  document.addEventListener('plotnib-inspect',event=>{
    const item=event.detail;
    if(!item){stopLens();return}
    const record=data.get(item.sheet);
    if(!record){stopLens();return}
    if(!lens||lens.sheet!==record){
      stopLens();
      const root=el('section','lens'), surface=el('div','surface'), canvas=el('canvas');
      canvas.tabIndex=0;canvas.setAttribute('aria-label','选区预览，滚轮缩放，拖动平移');
      const bar=el('div','lensBar'), legend=el('div','lensLegend');
      const name=el('select');
      name.setAttribute('aria-label','参考图纸');
      files.forEach(n=>name.add(new Option(title(n).replace(/_/g,' '),n)));
      name.value=item.sheet;name.title=item.sheet;
      name.onchange=()=>{
        const source=lens.origin;
        const next=name.value===source.sheet?source:{sheet:name.value,handles:[],reference:source};
        document.dispatchEvent(new CustomEvent('plotnib-inspect',{detail:next}));
      };
      const caption=el('span','lensTarget');
      const locate=button('定位',()=>lens.refocus(),'','Locate');
      bar.append(name,caption,locate,smallIcon('缩小','Minus',()=>lens.zoom(1/1.3)),
        smallIcon('放大','Plus',()=>lens.zoom(1.3)),smallIcon('显示全图','Scan',()=>lens.fit()));
      surface.append(canvas);root.append(bar,surface,legend);by('work').prepend(root);
      const camera=new SetCanvas(canvas,()=>{});
      camera.select=()=>{};camera.root=root;camera.legend=legend;camera.caption=caption;
      camera.mount(record);lens=camera;
    }
    lens.origin=item.reference||item;
    const items=item.group||[item];
    const ids=item.handles||items.map(x=>x.handle);
    const rows=ids.map(h=>lens.byId.get(h)).filter(r=>r&&lens.visible(r));
    const extent=rows.slice();
    let total=0;
    const available=items.length&&items.every(({geometry:shapes})=>shapes&&['before','after'].every(k=>Array.isArray(shapes[k])&&
      shapes[k].length&&shapes[k].length<=20000&&(total+=shapes[k].length)<=240000&&shapes[k].every(seg=>
        Array.isArray(seg)&&seg.length===4&&seg.every(n=>Number.isFinite(n)&&Math.abs(n)<1e15))));
    if(available){
      for(const {geometry} of items)for(const [a,b,c,d] of geometry.after)
        extent.push({box:[Math.min(a,c),Math.min(b,d),Math.max(a,c),Math.max(b,d)]});
    }
    lens.selected=new Set(ids);
    lens.diff=available?{items,mode:lens.diff?.mode||'overlay'}:null;
    lens.caption.textContent=ids.length===1?'#'+ids[0]:ids.length+' 个图元';
    lens.legend.replaceChildren();
    if(item.reference){
      lens.legend.append(el('span','','参考图纸'),button('返回任务选区',()=>{
        document.dispatchEvent(new CustomEvent('plotnib-inspect',{detail:item.reference}));
      }));
      lens.caption.textContent='参考';
      lens.refocus=()=>lens.fit();lens.fit();return;
    }
    if(available){
      for(const [mode,txt] of [['before','修改前'],['overlay','叠加'],['after','修改后']]){
        const b=button(txt,()=>{
          lens.diff.mode=mode;
          for(const action of lens.legend.querySelectorAll('button'))
            action.setAttribute('aria-pressed',String(action===b));
          lens.request();
        });
        b.setAttribute('aria-pressed',String(mode===lens.diff.mode));
        lens.legend.append(b);
      }
      lens.legend.append(el('span','legendNote',item.group?'同图已勾选 '+items.length+' 项':'单项预览 · 其他图元保持原样'));
    }else lens.legend.textContent=!rows.length?'没有可定位的轮廓，请回 CAD 复核':
        item.group?'无法完整叠加，请逐项或回 CAD 核对':item.op?'原图定位 · 修改内容见任务记录':'选区预览 · 主稿只读';
    lens.refocus=()=>{
      const b=merge(extent);
      if(!valid(b))return lens.fit();
      const pad=Math.max(b[2]-b[0],b[3]-b[1],2)*(ids.length===1?1.35:.42);
      lens.fit([{box:[b[0]-pad,b[1]-pad,b[2]+pad,b[3]+pad]}]);
    };
    lens.refocus();
  });
  by('giveAI').disabled=false;
  function checks(){
    const pane=by('checksPane');pane.replaceChildren();
    guardTitles=showGuardedObjects(pane,data);
    pane.append(el('h2','','核对五张教学图'),el('p','help',example?
      '仅适用于 DWGOFFICE 教学图。这里比较轮廓和尺寸，不判断是否符合规范。请自行确认两张图上是否为同一构件。':
      '缺少配套的教学图。请从教学项目一起导出五张图，或按工程图号逐张核对。'));
    if(!example)return;
    const run=button('按教学样例核对',()=>{
      run.disabled=true;
      const problem=el('div');
      try{
        const results=globalThis.DwgSetChecks.inspect(model.raw);
        const words={ok:'一致',pending:'待核',conflict:'有差异'};
        must(results.length>0,'缺少几何核对结果。');
        for(const r of results){
          must(Object.hasOwn(words,r.status),'核对结果状态无法识别。');
          const item=el('article','issue '+r.status);item.dataset.check=r.key;
          const heading=el('div','summary');
          heading.append(el('h3','',r.title),el('output','',words[r.status]));
          item.append(heading,el('p','',r.detail));
          let ts=[];
          try{ts=r.targets.map(t=>model.target(t.sheet,t.handles));if(ts.length>2)ts=[]}catch{ts=[]}
          if(ts.length){
            function locate(){
              focus=0;inspecting=new Map(ts.map(t=>[t.sheet,t.handles]));reveal(ts);listNotes();
            }
            item.append(button('定位图元',locate),button('写入意见',async()=>{
              if(unsaved()&&!await ask('换成这项实测记录？','当前未添加的内容会被替换。','换成实测'))return;
              resetDraft();for(const t of ts)draft.set(t.sheet,t.handles);
              draftText=r.title+'（'+words[r.status]+'）\n'+r.detail;
              tabs('notes');reveal(ts);redraw();focusEditor();
            }));
          }
          problem.append(item);
        }
        run.replaceWith(problem);
      }catch(e){run.disabled=false;notify('未能核对当前样例。请回 CAD 确认图纸范围。')}
    },'primary');run.id='runChecks';pane.append(run);
  }
  window.addEventListener('beforeunload',e=>{
    if(dirty||unsaved()||edits.unsaved()){e.preventDefault();e.returnValue=''}
  });
  show([files[0]]);redraw();checks();tabs('notes');
  if(walkthrough){
    const unpack=s=>Uint8Array.from(atob(s),c=>c.charCodeAt(0)).buffer;
    const original=unpack(walkthrough.notes);
    const file=await model.readFile(original,[],null);
    invalidateReplies(original);lessonNotes=notes=file.comments;resetDraft();
    document.title='五图试改 · PlotNib';
    document.querySelector('.mast h1').textContent='五图试改';
    const intro=el('section','introSample');intro.id='lessonIntro';
    const run=button('预览示例改动',async()=>{
      if(unsaved()||!inLesson()){notify('意见已变更，请用自己的助手继续。');return}
      await importReviewFile(new File([unpack(walkthrough.edits)],'edits-generic.json',{type:'application/json'}),true);
    },'primary','Split');
    run.id='demoApply';
    intro.append(el('h2','','试试改房名、移动桌椅'),
      el('p','','先看效果，再选用。原图保持不变。'),run,
      el('p','help','用自己的 AI？点右上角“交给助手”。'));
    by('noteScroll').prepend(intro);redraw();
  }
}
SetReviewModel.load(by('set-snapshot').textContent,document.querySelector('meta[name="set-sha256"]').content)
  .then(start).catch(e=>{
    by('work').hidden=true;by('export').disabled=true;by('giveAI').disabled=true;by('loading').hidden=false;
    by('loading').textContent=e instanceof SyntaxError||e instanceof TypeError?
      '会审快照格式异常，请重新导出。':e.message;
  });
