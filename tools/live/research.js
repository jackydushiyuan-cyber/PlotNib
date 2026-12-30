// The picker is deliberately separate from the project prompt. No network on page load.
let canFind=false,refRev=null,pickedRefs=[];
const referenceIds=()=>pickedRefs.length?{references:pickedRefs.map(r=>r.id)}:{};
const excerpt=text=>Array.from(text).slice(0,90).join('');
const refText=r=>excerpt(r.title)+(r.note?' · '+excerpt(r.note):'');
const referenceNotice=()=>pickedRefs.length?'\n仅本次附带以下未核参考，不附原文或链接。\n'+pickedRefs.map(refText).join('\n')+'\n':'';
function refLink(row){
  const link=node('a',row.title),url=new URL(row.url);
  if(url.protocol!=='https:'||url.username||url.password)return node('span',row.title);
  link.href=url.href;link.target='_blank';link.rel='noopener noreferrer';link.title=url.hostname;
  return link;
}
function referenceHistory(rows){
  const history=node('details','','card refHistory');
  history.append(node('summary','本版使用的参考资料 · 待核实'));
  for(const r of new Map(rows.map(v=>[v.id,v])).values()){
    const line=div('refLine');
    line.append(refLink(r),small([r.via,r.note].filter(Boolean).join(' · ')));history.append(line);
  }
  return history;
}
function syncReferences(s){
  const reset=refRev!==s.revision;
  if(reset){refRev=s.revision;pickedRefs=[]}
  $('refOpen').hidden=!canFind||!!s.course||!!s.demo||s.stage>1;
  const info=$('refNotice');
  info.hidden=!pickedRefs.length;
  info.replaceChildren();
  if(pickedRefs.length){
    const label=small('下次请求附带 '+pickedRefs.length+' 条待核参考，只发标题和简述。');
    info.append(label,btn('查看',()=>$('refOpen').click()),btn('移除',()=>selectRefs([])));
  }
  $('explore')?.dispatchEvent(new Event('refchange'));
}
function selectRefs(rows){
  pickedRefs=rows;
  consent.checked=false;
  syncReferences(state);
}
(function(){
  const dlg=$('lookupDialog'),form=$('refForm'),source=$('refEngine'),site=$('refSite');
  const msg=$('refMessage'),query=$('refQuery'),box=$('refRows'),use=$('refApply');
  let active=new Map(),engines=[],recent=[],pending=false,revision=-1;
  const chosen=()=>lookup(source.value,engines);
  const message=text=>{msg.textContent=text;msg.hidden=!text};
  const count=()=>{
    $('refCount').textContent='已选 '+active.size+' / 3 · 仅作参考';
    for(const c of box.querySelectorAll('input'))c.disabled=!c.checked&&active.size>=3;
    use.textContent=active.size?'用于下一次请求':pickedRefs.length?'移除已选参考':'完成';
  };
  function setSource(){
    const src=chosen(),index=src?.kind==='index';
    if(!src)return;
    $('refSiteBox').hidden=index;site.disabled=index;form.classList.toggle('web',!index);
    $('refHint').textContent=index?'只向 Crossref 查询题名和出版信息，不调用模型。':
      '网站留空，由助手自行选站。域名用于筛选结果，实际搜索范围由服务决定。可能计费。';
    $('refFind').textContent=index?'查题录':'让 AI 查网页';
  }
  function render(hit,filter=''){
    box.replaceChildren();
    const terms=filter.toLowerCase().split(/\s+/).filter(Boolean);
    const seen=new Set(),batches=hit?[hit,...recent]:recent;
    for(const [i,batch] of batches.entries()){
      const distinct=batch.items.filter(r=>{
        if(seen.has(r.id))return false;
        const haystack=[batch.query,r.id,r.title,r.note,new URL(r.url).hostname].join(' ').toLowerCase();
        return active.has(r.id)||terms.every(t=>haystack.includes(t));
      });
      if(!distinct.length)continue;
      const list=node('details','','refBatch');
      const title=node('summary',batch.query+(batch.site?' · '+batch.site:''));
      title.append(small(batch.via+' · '+new Date(batch.stamp*1000).toLocaleDateString()+' · 待核'));
      list.open=!box.children.length||distinct.some(r=>active.has(r.id));list.append(title);
      for(const item of distinct){
        seen.add(item.id);
        const line=div('refOption'),check=node('input'),info=div('refLine');
        check.type='checkbox';check.checked=active.has(item.id);check.setAttribute('aria-label','选用 '+item.title);
        check.onchange=()=>{if(check.checked)active.set(item.id,item);else active.delete(item.id);count()};
        info.append(refLink(item),small([new URL(item.url).hostname,item.note].filter(Boolean).join(' · ')));
        line.append(check,info);list.append(line);
      }
      box.append(list);
    }
    if(!box.children.length)box.append(small(terms.length?'暂无本地匹配。确认检索后才会联网。':
        '尚无本地记录。检索结果会留在当前工程，默认不发送给设计助手。'));
    count();
  }
  query.oninput=()=>{
    if(pending)return;
    message('');render(null,query.value);
  };
  function lock(value){
    pending=value;
    use.disabled=value;
    for(const el of form.elements)el.disabled=value;
    if(!value)setSource();
    $('refCancel').disabled=value;
  }
  dlg.oncancel=e=>{if(pending)e.preventDefault()};
  $('refCancel').onclick=()=>dlg.close();
  source.onchange=setSource;
  $('refOpen').onclick=async()=>{
    if(busy||pending||!state||dlg.open)return;
    revision=state.revision;
    active=new Map(pickedRefs.map(r=>[r.id,r]));
    const prev=source.value;
    dlg.showModal();lock(true);message('读取项目中的参考记录…');
    box.replaceChildren();$('refFresh').checked=false;
    try{
      const data=await request(null,'design-refs');
      engines=data.engines;recent=data.recent;
      source.replaceChildren(...engines.map(e=>new Option((e.kind==='web'?'网页 · ':'')+e.label,e.id)));
      if(lookup(prev,engines))source.value=prev;
      message('');render(null,query.value);
    }catch(e){message(e.message)}
    finally{lock(false);query.focus()}
  };
  form.onsubmit=async e=>{
    e.preventDefault();
    if(pending||busy||!chosen())return;
    const q=query.value.trim(),src=chosen(),host=site.disabled?'':site.value.trim();
    if(!q)return query.focus();
    const fresh=$('refFresh').checked;
    const terms=src.kind==='web'?'该助手可能调用外部搜索并产生费用。':'仅查询公开题录。';
    if(!confirm('向 '+src.label+(src.host?' ('+src.host+')':'')+' 查询以下公开关键词？\n'+q+
        (host?'\n限定结果域名 '+host:'')+'\n'+terms+(fresh?' 忽略本地缓存。':' 缓存有效时直接复用。')+'\n不附项目名、图纸或简述。'))return;
    lock(true);message('正在查找资料…');
    try{
      const result=await request({query:q,site:host,engine:src.id,refresh:fresh,send:true},'design-find');
      $('refFresh').checked=false;
      const data=await request(null,'design-refs');
      recent=data.recent;
      const available=new Set(recent.flatMap(b=>b.items.map(r=>r.id)));
      for(const id of active.keys())if(!available.has(id))active.delete(id);
      render(result);
      message(!result.items.length?'没有找到可用的公开链接。请调整关键词或来源。':
          (result.cached?'本地缓存命中，未对外请求。':'已收录 '+result.items.length+' 条待核参考。'));
      box.scrollTop=0;
    }catch(err){message('检索未完成。'+err.message)}
    finally{lock(false)}
  };
  use.onclick=()=>{
    if(pending)return;
    if(state.revision!==revision){message('项目已更新，请取消后重新选择。');return}
    selectRefs([...active.values()]);dlg.close();
    if(pickedRefs.length&&state.stage===0&&hasClients)ask.open=true;
    if(pickedRefs.length&&state.stage===1&&$('explore')?.querySelector('.ideaForm'))
      $('explore').querySelector('.ideaForm').open=true;
  };
})();
