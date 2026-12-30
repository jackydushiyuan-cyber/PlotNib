// Both stages use capabilities set by the local operator. Project data cannot set a model URL.
function downloadObject(name,data){
  const file=URL.createObjectURL(new Blob([JSON.stringify(data,null,2)],{type:'application/json'}));
  const a=node('a');a.href=file;a.download=name;a.click();
  setTimeout(()=>URL.revokeObjectURL(file),1000);
}
function connectControls(providers){
  const dialog=$('connect'),open=$('modelConnect'),select=$('provider'),model=$('modelName');
  const hint=$('providerHint'),warn=$('connectError'),save=$('saveConnection');
  for(const p of providers)select.add(new Option(p.label,p.id));
  const sync=()=>{
    const p=lookup(select.value,providers);
    hint.textContent=p.host+'　'+p.help;
    $('modelCanSample').checked=false;warn.hidden=true;
  };
  select.onchange=()=>{model.value='';sync()};
  model.oninput=()=>{$('modelCanSample').checked=false;warn.hidden=true};
  open.hidden=false;
  open.onclick=()=>{if(!busy){$('connectForm').reset();sync();dialog.showModal()}};
  $('closeConnect').onclick=()=>dialog.close();
  $('connectForm').onsubmit=async e=>{
    e.preventDefault();
    if(busy)return;
    busy=true;save.disabled=true;
    try{
      const req={preset:select.value,model:model.value.trim(),adjustable:$('modelCanSample').checked};
      const {client,config}=await request(req,'design-connect');
      if(!lookup(client.id,assistants)){
        assistants.push(client);
        clientSelect.add(new Option(client.label,client.id));
        if($('ideaClient'))$('ideaClient').add(new Option(client.label,client.id));
      }
      if($('saveModel').checked)downloadObject('plotnib-'+client.id+'.json',config);
      const active=$('ideaClient')||clientSelect;
      active.value=client.id;
      active.dispatchEvent(new Event('change'));
      consent.checked=false;
      if(state?.stage===0)ask.open=true;
      dialog.close();
      message(client.label+' 已加入本次会话。'+(client.limitation||'尚未发送请求。'),'good');
    }catch(err){warn.hidden=false;warn.textContent=err.message}
    finally{busy=false;save.disabled=false}
  };
}
function samplingControls(box,select,prefix){
  const angle=node('select'),heat=node('input'),cap=small(''),temp=node('label','采样温度'),way=node('label','构思角度');
  angle.id=prefix+'Angle';
  angle.add(new Option('自主构思','default'));
  const extra=node('optgroup');extra.label='可选侧重点';
  extra.append(new Option('自动换角度','auto'));
  for(const [key,text] of Object.entries(angles))extra.append(new Option(text,key));
  angle.append(extra);
  heat.id=prefix+'Temperature';heat.type='number';heat.inputMode='decimal';heat.step='any';heat.placeholder='模型默认';
  temp.append(heat);way.append(angle);box.append(way,temp,cap);
  cap.id=prefix+'Capability';
  const current=()=>lookup(select.value,assistants);
  function sync(){
    const info=current();
    temp.hidden=!info?.temperature;
    heat.value='';
    box.classList.toggle('direct',!temp.hidden);
    if(!info){cap.textContent='选择助手查看温度设置，也可点右上角「添加模型」。';return}
    const model=[info.model,info.host].filter(Boolean).join(' · ');
    if(!temp.hidden){
      [heat.min,heat.max]=info.temperature;
      cap.textContent=(model?model+' · ':'')+'可填 '+heat.min+' 至 '+heat.max+'。留空使用模型默认值。高温更发散，低温更集中。';
    }else{
      cap.textContent=(model?model+' · ':'')+(info.limitation||'温度由客户端管理。换角度只改变提问方式。');
    }
  }
  select.addEventListener('change',sync);sync();
  const read=()=>({angle:angle.value,temperature:temp.hidden||!heat.value?null:heat.valueAsNumber});
  const describe=()=>{
    const info=current(),t=read().temperature;
    return [info?.model,info?.host,t===null?'不传温度':'请求温度 '+t,angle.selectedOptions[0].text].filter(Boolean).join(' · ');
  };
  return {read,sync,describe,valid:()=>temp.hidden||heat.reportValidity()};
}
function receipt(r){
  return [r.model||r.client,r.field?'已发送 '+r.field+' = '+r.temperature:'未传温度',r.focus].filter(Boolean).join(' · ');
}
function generalStart(s){
  $('title').textContent='从你的项目开始';
  $('intro').textContent='可让 AI 按简述提问，也可直接填写项目名，核实依据后手动输入设计条件。';
  const home=div('generalStart'),label=node('label','项目名称'),input=node('input');
  input.id='generalTitle';input.maxLength=90;input.placeholder='例如，装配线可调支架';
  input.value=s.schema.title==='通用设计'?'':s.schema.title;
  label.append(input);
  const preset=btn('使用房建五图',()=>{
    if(!dirty||confirm('切换到房建课设？已检索依据会保留，未确认的输入会丢失。'))send({action:'course'});
  });
  preset.id='courseStart';preset.title='仅用于五层办公楼课程设计';
  const side=node('details','','optionalTemplate');side.id='templates';side.append(node('summary','选用模板'),preset);
  home.append(label,side);form.append(home);
}
function ideaStatus(s){
  const used=[...(s.generationSources||[]),...(s.stage===1||s.selectedIdea?s.ideas?.references||[]:[])];
  if(used.length)form.append(referenceHistory(used));
  if(s.generation&&s.stage===0){
    const info=node('details','','card generation');
    info.append(node('summary','查看简述与生成设置'),node('p',s.designBrief),small(receipt(s.generation)));
    form.append(info);
  }
  if(s.stage>=2){
    const chosen=s.selectedIdea;
    if(chosen){
      const box=div('card pickedIdea');box.id='chosenIdea';
      box.append(pill('已选思路','good'),node('h2',chosen.title),node('p',chosen.concept),small('取舍　'+chosen.tradeoff),small(receipt(chosen.sampling)));
      form.append(box);
    }
    if(!s.demo){
      const save=btn('下载当前设计任务单',async()=>{
        try{
          const data=await request({action:'plan',revision:s.revision});
          downloadObject('design-brief-v'+s.revision+'.json',data);
        }catch(err){message(err.message,'bad')}
      });
      save.id='exportPlan';
      const row=div('line aiDownload');row.append(save,small('含已确认参数、依据与待核项，供后续绘图使用。'));form.append(row);
    }
  }
}
function ideaControls(s,grid,getAnswers,setters){
  const draft=s.ideas;
  const wrap=div('ideas'),panel=node('details','','card ideaForm'),body=div('sampler');
  wrap.id='explore';form.append(wrap);
  const status=small(''),choices=[],pickers=[];
  let chosen=null,stale=false;
  const warn=div('hint warn');warn.hidden=true;warn.setAttribute('role','alert');
  const effective=()=>chosen===null?{}:{idea:chosen};
  read=()=>({...getAnswers(),...effective()});
  function markStale(){
    if(!draft)return;
    chosen=null;stale=true;
    pickers.forEach(b=>{b.disabled=true;b.setAttribute('aria-pressed','false');if(b.dataset.idea)b.textContent='选择此方案'});
    for(const el of grid.querySelectorAll('[data-origin]'))if(el.textContent==='按所选方案')el.textContent='当前值';
    status.textContent='参数或范围已修改。可按当前值继续，或重新构思。';
  }
  grid.addEventListener('input',markStale);
  if(hasClients){
    const select=node('select'),label=node('label','使用助手');
    select.id='ideaClient';select.add(new Option('请选择助手',''));
    for(const c of assistants)select.add(new Option(c.label,c.id));
    const preferred=(draft?.sampling||s.generation)?.client;
    if(lookup(preferred,assistants))select.value=preferred;
    label.append(select);body.append(label);
    const controls=samplingControls(body,select,'idea');
    panel.open=!draft;
    panel.append(node('summary',draft?'重新构思':'让 AI 提出不同方案'));
    const scope=div('line ideaFields');
    for(const q of s.schema.questions){
      if(!s.flexible.includes(q.id))continue;
      const tag=node('label'),box=node('input');box.type='checkbox';box.dataset.vary=q.id;
      box.checked=!!draft?.vary.includes(q.id);
      box.onchange=markStale;choices.push(box);
      tag.append(box,document.createTextNode(q.label));scope.append(tag);
    }
    if(choices.length)panel.append(node('h3','允许调整的选项'),scope);
    panel.append(small('默认锁定全部参数。未开放选项时，只提出不同的设计思路。数值、文本和已有依据建议的选项始终固定。'),body);
    const privacy=node('details','','privacyPreview'),preview=div('reviewData');
    privacy.append(node('summary','查看本次发送的项目内容'),preview);
    function payload(){
      if(!grid.querySelector(':invalid')){
        const answers=getAnswers().answers,vary=choices.filter(b=>b.checked).map(b=>b.dataset.vary);
        return {answers,vary};
      }
      return null;
    }
    function updatePreview(){
      preview.replaceChildren();
      const p=payload();
      if(!p){preview.append(small('请先补全设计参数。'));return}
      preview.append(node('strong',s.schema.title));
      if(s.designBrief)preview.append(node('p',s.designBrief));
      for(const q of s.schema.questions){
        const vary=p.vary.includes(q.id);
        preview.append(div('terms',q.label+'　'+(renderValue(q,p.answers[q.id])||'—')+
          (vary?'　可选 '+q.options.map(o=>o.label).join(' / '):'　固定')));
      }
      if(draft)preview.append(small('回避上轮题名　'+draft.items.map(x=>x.title).join('、')));
      preview.append(small(referenceNotice()));
      preview.append(small('包括对应参数编号、选项值和构思要求。不附加图纸、规范原文或会审记录。'));
    }
    privacy.ontoggle=updatePreview;
    wrap.addEventListener('refchange',()=>{if(privacy.open)updatePreview()});
    grid.addEventListener('input',()=>{if(privacy.open)updatePreview()});
    scope.onchange=()=>{if(privacy.open)updatePreview()};
    const button=btn(draft?'再想一批':'生成备选方案',async()=>{
      if(busy)return;
      warn.hidden=true;
      const data=payload();
      if(!data){grid.querySelector(':invalid')?.reportValidity();return}
      if(!select.value){select.focus();warn.hidden=false;warn.textContent='请选择生成方案的助手。';return}
      if(!controls.valid())return;
      if(!confirm('将项目名、简述、当前参数、可选值及上轮题名发送给 '+select.selectedOptions[0].text+'？\n'+controls.describe()+referenceNotice()+'\n仅生成提案，可能调用外部服务。'))return;
      const req={revision:s.revision,client:select.value,...data,sampling:controls.read(),...referenceIds()};
      const previousNote=form.querySelector('.memo textarea')?.value;
      const freeze=[...document.querySelectorAll('button:enabled,select:enabled,input:enabled,textarea:enabled')];
      busy=true;freeze.forEach(e=>e.disabled=true);
      const old=button.textContent;button.textContent='正在构思…';
      try{
        const result=await request(req,'design-explore');
        show(result);
        if(previousNote){
          const note=form.querySelector('.memo textarea');note.value=previousNote;note.dispatchEvent(new Event('input',{bubbles:true}));
        }
        $('ideaResults').scrollIntoView({block:'start'});
      }catch(e){warn.hidden=false;warn.textContent=e.message}
      finally{busy=false;button.textContent=old;freeze.forEach(e=>e.disabled=false)}
    },'next');
    button.id='makeIdeas';
    const foot=div('line between');foot.append(privacy,button);
    panel.append(foot,warn);wrap.append(panel);
  }
  if(!draft)return;
  const cards=div('ideaCards'),results=div('ideaResults');results.id='ideaResults';
  const selection=div('line between'),head=div('line between'),back=btn('恢复本轮基准',()=>apply(null));
  back.id='ideaReset';pickers.push(back);status.setAttribute('role','status');status.textContent='当前使用基准参数。';
  head.append(node('h2','比较设计思路'),small('本轮 '+draft.items.length+' 个备选'));
  selection.append(status,back);
  results.append(head,small(receipt(draft.sampling)),cards,selection);
  function apply(item){
    if(stale)return;
    const next={...draft.base,...(item?.changes||{})};
    for(const key of draft.vary){
      setters[key](next[key]);
      grid.querySelector('[data-origin="'+key+'"]').textContent=item&&Object.hasOwn(item.changes,key)?'按所选方案':'本轮基准';
    }
    chosen=item?.id??null;
    for(const b of pickers)if(b.dataset.idea){
      const active=chosen!==null&&b.dataset.idea===String(chosen);
      b.setAttribute('aria-pressed',String(active));b.textContent=active?'已选此方案':'选择此方案';
    }
    status.textContent=item?'已选「'+item.title+'」，确认参数后交给助手。':'已恢复本轮基准。';
    changed();
  }
  for(const item of draft.items){
    const box=div('ideaItem'),choose=btn('选择此方案',()=>apply(item));
    choose.dataset.idea=item.id;choose.setAttribute('aria-pressed','false');pickers.push(choose);
    box.append(node('h3',item.title),node('p',item.concept));
    const changes=Object.entries(item.changes);
    if(!changes.length)box.append(small('保留全部参数'));
    for(const [k,value] of changes){
      const q=lookup(k,s.schema.questions);
      box.append(div('ideaDelta',q.label+'　'+renderValue(q,draft.base[k])+' → '+renderValue(q,value)));
    }
    box.append(small('取舍　'+item.tradeoff),choose);cards.append(box);
  }
  wrap.prepend(results);
}
