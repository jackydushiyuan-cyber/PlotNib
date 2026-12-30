// Suggestions are untrusted data. All previews use new rows, never the source
// canvas hit-test index or the snapshot. No client gets a CAD write tool.
function editPanel(model,getNotes,hasDraft,views,reveal,clearFocus){
  const clients=new Map(),picked=new Map(),cards=new Map(),samples=new Set();
  const source=c=>samples.has(c)?'示例建议':c==='generic'?'助手建议':c;
  const area=by('editGroups'),count=by('editCount'),download=by('exportEdits');
  const viewer=by('viewer'),jump=by('jumpEdit'),caption=by('previewNote');
  const narrow=matchMedia('(max-width:740px)');
  let active=null,changed=false;

  function resetPreview(){
    if(!active)return;
    viewer.classList.remove('previewing');
    viewer.querySelector('.switchEdit')?.remove();caption.textContent='';
    for(const v of views){
      if(v.projection)v.mode=v.projection.mode;
      v.projection=null;v.request();
    }
    cards.get(active)?.classList.remove('viewing');
    active=null;
  }
  function selection(map=picked){
    return [...map].flatMap(([n,c])=>clients.get(c).get(n));
  }
  function previewLabel(){
    const card=cards.get(active);
    if(!card)return '预览已选改动';
    const n=active[0].number,c=card.dataset.client;
    return '试改 '+n+' · '+(picked.get(n)===c?'已选用':'未选用')+(clients.size>1?' · '+source(c):'');
  }
  function add(f,sample=false){
    resetPreview();
    if(sample)samples.add(f.client);else samples.delete(f.client);
    by('cadNext').hidden=true;
    const groups=new Map();
    for(const x of f.changes){
      if(!groups.has(x.number))groups.set(x.number,[]);
      groups.get(x.number).push(x);
    }
    for(const [n,c] of picked)if(c===f.client){
      picked.delete(n);changed=picked.size>0;
    }
    clients.set(f.client,groups);
  }
  jump.onclick=()=>{
    const card=cards.get(active);
    (card||by('editFoot')).scrollIntoView({block:card?'center':'end'});
    (card?.querySelector('.seeEdit')||download).focus({preventScroll:true});
  };
  function preview(items,combined=false,scroll=true){
    const perSheet=new Map();
    for(const x of items){
      if(!perSheet.has(x.sheet))perSheet.set(x.sheet,[]);
      perSheet.get(x.sheet).push(x);
    }
    clearFocus();
    reveal([...perSheet].map(([sheet,group])=>({sheet,handles:group.map(x=>x.handle)})),false,false);
    active=items;
    cards.get(items)?.classList.add('viewing');
    const toggle=after=>{
      a.setAttribute('aria-pressed',String(!after));
      b.setAttribute('aria-pressed',String(after));
      for(const v of views){v.projection.after=after;v.request()}
    };
    // Both views share a single switch, outside the drawing and its hit area.
    const bar=el('div','switchEdit'),a=button('原图',()=>toggle(false));
    const b=button(combined?'预览已选改动':previewLabel(),()=>toggle(true));
    bar.setAttribute('role','group');bar.setAttribute('aria-label','同时切换各图预览');
    b.title=b.textContent;
    bar.append(a,b);viewer.querySelector('.status').prepend(bar);
    jump.textContent=combined?'看清单 ↓':'看建议 ↓';
    jump.setAttribute('aria-controls',combined?'editFoot':'editGroups');
    caption.textContent=combined?count.textContent:getNotes()[items[0].number-1].text;
    viewer.classList.add('previewing');
    for(const v of views){
      v.resize();
      const ops=perSheet.get(v.data.name);
      const originals=ops.map(x=>v.byId.get(x.handle));
      const hidden=new Set(ops.filter(x=>x.op!=='copy').map(x=>x.handle));
      const added=ops.map((x,i)=>{
        const old=originals[i];
        const parts=old.parts.map(p=>{
          if(x.op!=='setText')return shifted(p,...x.by);
          const q=p.slice();if(q[0]===4)q[5]=x.text;return q;
        });
        return bounds({...old,parts});
      });
      v.selected=new Set(originals.map(x=>x.h));v.pins=[];
      v.projection={mode:v.mode,added,rows:v.shown.filter(r=>!hidden.has(r.h))};v.mode='pick';
      // Leave adjacent desks, walls and floor lines visible around small edits.
      const [x,y,u,w]=merge(originals.concat(added));
      const labels=ops.every(x=>x.op==='setText');
      let pad=labels?Math.max(2820,Math.max(u-x,w-y)*.4):Math.max(1200,Math.max(u-x,w-y)*.55);
      if(labels&&ops.length===1){
        // Reduce surrounding whitespace if a two-view layout would make the
        // changed word tiny. Never change the entity, text height or hit box.
        const height=originals[0].parts.find(p=>p[0]===4)?.[3];
        if(height>0)pad=Math.min(pad,Math.max(height,.5*(.926*v.h*height/14-(w-y))));
      }
      v.fit([{box:[x-pad,y-pad,u+pad,w+pad]}]);
    }
    toggle(true);
    if(scroll&&narrow.matches)viewer.scrollIntoView({block:'start'});
  }
  function update(){
    for(const [items,card] of cards){
      const chosen=picked.get(items[0].number)===card.dataset.client;
      const b=card.querySelector('.acceptEdit');
      b.textContent=chosen?'撤销选用':'选用此组';
      b.setAttribute('aria-label','意见 '+items[0].number+'，'+source(card.dataset.client)+'，'+b.textContent);
      card.querySelector('.chosenFlag').hidden=!chosen;
      b.setAttribute('aria-pressed',String(chosen));
      card.classList.toggle('accepted',chosen);
    }
    const items=selection();
    const sheets=[...new Set(items.map(x=>x.sheet))];
    const total=new Set([...cards.keys()].map(list=>list[0].number)).size;
    count.textContent=items.length?'已选 '+picked.size+' / '+total+' 组 · '+sheets.length+' 张图 · '+items.length+' 项改动':
      total?'共 '+total+' 组，选用后可导出':'当前没有可选建议';
    by('nextEdit').hidden=total<2||picked.size===total;
    by('nextEdit').textContent=picked.size===total-1?'查看剩下的一组':'看下一组';
    const choice=by('editSheet'),old=choice.value;
    choice.replaceChildren();
    for(const sheet of sheets)choice.add(new Option(sheet,sheet));
    if(sheets.includes(old))choice.value=old;
    by('combined').hidden=picked.size<2;
    by('exportLabel').textContent=items.length?'下载已选改动清单 · '+sheets.length+' 张图':'下载已选改动清单';
    download.disabled=!items.length;
  }
  by('previewSet').onclick=()=>preview(selection().filter(x=>x.sheet===by('editSheet').value),true);
  by('editSheet').onchange=by('previewSet').onclick;
  by('nextEdit').onclick=()=>{
    const remaining=[...cards.keys()].filter(g=>!picked.has(g[0].number));
    if(!remaining.length)return;
    const next=remaining.find(g=>g[0].number>(active?.[0].number||0))||remaining[0];
    preview(next);
    const card=cards.get(next);
    card.querySelector('.seeEdit').focus({preventScroll:true});
    if(!narrow.matches)card.scrollIntoView({block:'nearest'});
  };
  function choose(n,c){
    try{
      must(!hasDraft(),'请先保存或取消意见草稿。');
      const next=new Map(picked);
      if(next.get(n)===c)next.delete(n);else next.set(n,c);
      if(next.size)model.trial(selection(next),getNotes());
      picked.clear();for(const [k,v] of next)picked.set(k,v);
      changed=picked.size>0;by('cadNext').hidden=true;update();
      if(next.get(n)===c)preview(clients.get(c).get(n),false,false);
      else resetPreview();
      const action=cards.get(clients.get(c).get(n)).querySelector('.acceptEdit');
      action.scrollIntoView({block:'nearest'});
    }catch(e){notify(e.message)}
  }
  function describe(x){
    const r=model.sheets.get(x.sheet).rows.get(x.handle);
    if(x.op==='setText')return clean(r.text)+' → '+x.text;
    const dx=x.by[0],dy=x.by[1];
    const move=x.op==='copy'?'复制':'移动';
    return clean(labelOf(r))+' · '+
      [dx?(dx>0?'向右':'向左')+move+' '+Math.abs(dx)+'\u00a0mm':'',dy?(dy>0?'向上':'向下')+move+' '+Math.abs(dy)+'\u00a0mm':''].filter(Boolean).join('、');
  }
  function signature(items){
    return JSON.stringify(items.map(x=>JSON.stringify([x.sheet,x.handle,x.op,x.by??x.text])).sort());
  }
  function render(){
    const notes=getNotes();
    by('editIntro').textContent=clients.size?
      (clients.size===1?'点图下方的“原图”对比，再逐组选用。':
        '建议来自 '+clients.size+' 个来源。请核对来源，每条意见选一个方案。'):
      notes.length?'已有 '+notes.length+' 条意见。让助手给出方案，或导入已有建议。':
      '先到“会审意见”选图元、写意见。已保存过意见，可以直接导入。';
    by('loadEdits').querySelector('span').textContent=notes.length?'导入建议':'导入原意见';
    by('startEdits').hidden=!notes.length||clients.size>0;
    by('startEdits').onclick=()=>by('giveAI').click();
    by('editFoot').hidden=!clients.size;
    area.replaceChildren();cards.clear();
    // One blocked sheet must not prevent another one from being proposed.
    // Keep the restriction visible even before a client file is imported.
    const groupsByReason=new Map();
    for(const [sheet,s] of model.sheets){
      if(!s.trialReason)continue;
      if(!groupsByReason.has(s.trialReason))groupsByReason.set(s.trialReason,[]);
      groupsByReason.get(s.trialReason).push(clean(sheet));
    }
    if(groupsByReason.size){
      const info=el('details','protectedList trialLimits');
      info.open=!clients.size;
      info.append(el('summary','','仅会审的图纸及原因'));
      for(const [reason,names] of groupsByReason){
        info.append(el('strong','',names.join('、')),el('p','help',reason));
      }
      area.append(info);
    }
    for(const note of notes){
      const n=note.number,groups=[];
      for(const [client,items] of clients)if(items.has(n))groups.push([client,items.get(n)]);
      if(!groups.length)continue;
      const section=el('section','editNote'),heading=el('div','headRow');
      heading.append(el('span','pin',n),el('strong','','意见 '+n));
      const variants=new Map(),labels=new Map();
      if(groups.length>1){
        for(const [client,items] of groups){
          const key=signature(items);
          if(!variants.has(key))variants.set(key,variants.size+1);
          labels.set(client,variants.get(key));
        }
        const same=variants.size===1;
        heading.append(el('span',same?'same':'diff',same?'建议相同':
          groups.length===2?'建议不同':variants.size+' 种建议'));
      }
      section.append(heading,el('p','noteText',note.text));
      const total=note.targets.reduce((a,t)=>a+t.handles.length,0);
      for(const [c,group] of groups){
        const card=el('article','editCard');
        cards.set(group,card);card.dataset.client=c;
        if(active===group)card.classList.add('viewing');
        const variant=groups.length>2&&variants.size>1?' · 方案 '+labels.get(c):'';
        const author=el('strong','',source(c)+variant+' · '+group.length+' 项');
        author.title='来源代号 '+c+'，由文件声明';
        const flag=el('span','chosenFlag','已选用');flag.hidden=true;
        card.append(author,flag);
        if(group.length<total)card.append(el('p','partialEdit','仅涉及所选 '+total+' 个图元中的 '+group.length+' 个'));
        for(const x of group)card.append(el('div','objectID',x.sheet+'  #'+x.handle),el('p','',describe(x)));
        const actions=el('div','editActions');
        actions.append(button('图上查看',()=>preview(group),'seeEdit'),button('',()=>choose(n,c),'acceptEdit'));
        card.append(actions);section.append(card);
      }
      area.append(section);
    }
    update();
  }
  function first(f){
    const g=clients.get(f.client).get(f.changes[0].number);
    preview(g);
    area.scrollTop=0;
    if(!narrow.matches)cards.get(g).scrollIntoView({block:'nearest'});
  }
  download.onclick=async()=>{
    try{
      must(!hasDraft(),'请先保存或取消意见草稿。');
      const original=getNotes(),items=selection(),data=model.trial(items,original);
      const stats=count.textContent;
      const used=[...picked].sort(([a],[b])=>a-b).map(([n,c])=>'第 '+n+' 条').join('、');
      const names=[...new Set(picked.values())].map(c=>samples.has(c)?source(c):c==='generic'?source(c)+'（generic）':c);
      const remaining=new Set([...cards.keys()].map(g=>g[0].number)).size-picked.size;
      const warning=cards.has(active)&&picked.get(active[0].number)!==cards.get(active).dataset.client?
        '当前预览未选用，不会导出。\n':'';
      const summary=names.length>1?[...picked].sort(([a],[b])=>a-b).map(([n,c])=>'第 '+n+' 条（'+c+'）').join('、'):
        used+'，来自'+names[0];
      const sheets=[...new Set(items.map(x=>x.sheet))];
      const scope=sheets.slice(0,5).map(name=>clean(name)).join('、')+(sheets.length>5?' 等 '+sheets.length+' 张图':'');
      if(!await ask('下载副本试改清单？',warning+stats+'\n'+scope+'\n'+summary+'。'+
        (remaining?'\n另有 '+remaining+' 组未选，本次不导出。':'')+
        '\n\n这里只下载清单。请在 CAD 打开'+(walkthrough?'配套教学项目':'对应项目')+
        '，运行 DWGWTAPPLY，选择清单创建副本。主稿保持不变。','下载清单'))return;
      must(original===getNotes()&&!hasDraft()&&model.trial(selection(),original)===data,'意见或所选建议已改变，请重新核对。');
      const a=el('a'),url=URL.createObjectURL(new Blob([data],{type:'application/json;charset=utf-8'}));
      a.href=url;a.download='副本试改-'+model.raw.code+'-'+model.pin.slice(0,10)+'.json';
      document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),45000);
      changed=false;by('cadNext').hidden=false;
      notify('请在浏览器的下载记录中查看清单。DWG 尚未改动。');
    }catch(e){notify(e.message)}
  };
  function clear(){
    resetPreview();picked.clear();clients.clear();cards.clear();samples.clear();changed=false;
    by('cadNext').hidden=true;
    area.replaceChildren();by('editFoot').hidden=true;
  }
  return {add,first,clear,render,resetPreview,isSample:c=>samples.has(c),hasData:()=>clients.size>0,hasClient:c=>clients.has(c),unsaved:()=>changed};
}

function showGuardedObjects(pane,data){
  const groups=[],titles=new Map();
  let total=0,empty=0,missing=0;
  for(const [sheet,s] of data){
    const {rows,headline}=s.guards;
    if(rows.length){
      total+=rows.length;empty+=s.guards.empty;missing+=s.guards.missing;groups.push({sheet,rows,headline});
    }
  }
  if(!total)return;
  const details=el('details','protectedList');details.id='guards';
  details.append(el('summary','','受保护对象 '+total+' 个'),el('p','help',
    '其中 '+empty+' 个没有可见几何。'+(missing?'未显示的专业对象：'+missing+'。':'')+
    '请回天正等原专业 CAD，按图名和句柄核对。未显示不代表原图为空。'));
  const types={proxy:'代理',native:'原生','nested-native':'块内原生','nested-proxy':'块内代理',unverified:'无法确认'};
  for(const {sheet,rows,headline} of groups){
    const title=el('strong','',clean(sheet)+' · 受保护 '+rows.length+' 个'),list=el('div');
    titles.set(sheet,title);details.append(title);
    if(headline)details.append(el('p','',headline));
    let start=0;
    const more=button('显示更多',()=>{
      const chunk=rows.slice(start,start+30);
      for(const row of chunk){
        const [key,code]=row.guard.split(':');
        list.append(el('p','','#'+row.h+'　'+types[key]+(code?' '+code:'')+(!row.parts.length?' · 无轮廓':'')));
      }
      start+=chunk.length;more.hidden=start===rows.length;
    });
    details.append(list,more);more.click();
  }
  pane.append(details);
  return titles;
}
