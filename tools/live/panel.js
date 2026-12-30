// Injected only by the loopback service, after the exported DWGSETVIEW script.
// The viewer remains pinned to the original snapshot throughout this session.
(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const node = (tag, text = '', cls = '') => {
    const el = document.createElement(tag);
    el.className = cls;
    el.textContent = text;
    return el;
  };
  const btn = (text, fn, cls) => {
    const el = node('button', text, cls);
    el.type = 'button';
    el.onclick = fn;
    return el;
  };
  const label = {edit:'修改副本', review:'只核查', discuss:'讨论方案'};
  const status = {queued:'已排队', running:'处理中', done:'已完成', failed:'未完成', needs_input:'待补充'};
  const pending = j => j.status === 'queued' || j.status === 'running';
  const give = $('giveAI');
  if (!give || $('liveDialog')) return;
  const jobs = btn('任务记录', () => showJob(active || state.jobs[0]?.id));
  jobs.id = 'liveJobs';
  const design = node('a','设计流程');
  design.id = 'liveDesign';
  design.href = './design';
  design.title='设计流程';
  design.target = '_blank';
  design.rel = 'noopener noreferrer';
  document.querySelector('.offline').replaceWith(design);
  give.before(jobs);
  const glyph=path=>{
    const i=node('i');
    i.setAttribute('aria-hidden','true');
    i.innerHTML='<svg viewBox="0 0 24 24">'+path+'</svg>';
    return i;
  };
  design.prepend(glyph('<circle cx="12" cy="5" r="3"/><circle cx="5" cy="18" r="3"/><circle cx="19" cy="18" r="3"/><path d="m10.5 8-4 7m7-7 4 7"/>'));
  const historyIcon=glyph('<path d="M4.5 7A9.5 9.5 0 1 1 3 15M3 3v5h5M12 7v5l4 2"/>');
  document.querySelector('.compactRead').textContent = '快照只读';
  const modal = node('dialog');
  modal.id = 'liveDialog';
  modal.setAttribute('aria-labelledby', 'lvTitle');
  // Only static HTML is interpreted. All CAD, job, and assistant strings use textContent.
  modal.innerHTML = [
    '<div class="lvHead"><h2 id="lvTitle">交给助手</h2><span id="lvVersion"></span>',
    '<button id="lvClose" aria-label="关闭">×</button></div>',
    '<div class="lvBody"><div class="lvMenu"><button id="lvNew">新建任务</button>',
    '<button id="lvHistory">任务记录</button><a href="./design" target="_blank" rel="noreferrer">设计流程 ↗</a></div>',
    '<p id="lvError" role="alert" hidden></p>',
    '<div id="lvResult" hidden><label class="lvField">选择记录<select id="lvList"></select></label>',
    '<div id="lvDetails"></div></div>',
    '<div id="lvCompose"><div id="lvModes" role="group" aria-label="任务类型"></div>',
    '<p id="lvExplain" class="lvNote"></p><div id="lvSelection"></div>',
    '<div id="lvFields"><label class="lvField">处理方式<select id="lvClient"></select></label>',
    '<label class="lvField">交叉审阅（可选）<select id="lvReviewer"></select></label>',
    '</div><label class="lvField" id="lvSymbolLabel">更换图块<select id="lvSymbol"></select></label>',
    '<div id="lvSampling" hidden><label class="lvField">构思角度<select id="lvAngle"><option value="default">自主构思</option><option value="auto">自动换角度</option></select></label>',
    '<label class="lvField" id="lvTemperatureLabel">采样温度<input id="lvTemperature" type="number" step="any" placeholder="模型默认"></label>',
    '<p class="lvNote" id="lvCapability"></p></div>',
    '<label class="lvField"><span id="lvGoalTitle">补充要求（可选）</span>',
    '<textarea id="lvGoal" rows="2" maxlength="1000" placeholder="例如，保留原有图层和摆放方向"></textarea></label>',
    '<p class="lvNote" id="lvLocal"></p><p class="lvNote" id="lvPrivacy"></p>',
    '<div class="lvRow lvSubmit"><button id="lvManual">手动交接</button><button id="lvSend" class="primary">提交任务</button></div></div>',
    '</div><div id="lvInfo" role="status" aria-live="polite"></div>'
  ].join('');
  $('work').append(modal);
  const remembered=new Map(), positions=new Map();
  const inspect=item=>document.dispatchEvent(new CustomEvent('plotnib-inspect',{detail:item}));
  const closePanel=()=>{
    if(!modal.open)return;
    modal.close();
    $('viewer').inert=false;
    inspect(null);
    (active?jobs:give).focus({preventScroll:true});
  };
  document.addEventListener('keydown',e=>{
    if(modal.open&&e.key==='Escape'&&!e.defaultPrevented&&!e.isComposing&&e.target.tagName!=='SELECT'){
      e.preventDefault();closePanel();
    }
  });
  const showTarget=(targets=[])=>{
    const t=targets[0];
    inspect(t?{sheet:t.sheet,handles:t.handles}:null);
  };
  const shortSheet=n=>n.replace(/\.dwg$/i,'').replace(/_/g,' ');


  let state = {jobs:[], clients:[], symbols:[]};
  let active = '', mode = 'edit', original = '', source = null, resume = null;
  let pollTimer, requestNo = 0, submitting = false, online = false, rendered = '';
  let manual = false;
  const showError = message => {
    $('lvError').hidden = !message;
    $('lvError').textContent = message;
    if (message) $('lvError').scrollIntoView({block:'nearest'});
  };
  const name = id => state.clients.find(x => x.id === id)?.label || id;
  const actionName = j => Array.isArray(j.accepted) ? (j.accepted.length?'采纳所选项':'还原快照') :
    j.mode==='edit' && j.client==='local'?'快捷修改':label[j.mode];
  const topic = j => j.goal || j.title || actionName(j);
  function popup(history) {
    $('toast').hidden=true;
    $('lvVersion').textContent = $('code').textContent + ' · 主稿只读';
    $('lvNew').setAttribute('aria-pressed', String(!history));
    $('lvHistory').setAttribute('aria-pressed', String(history));
    if(!history)modal.classList.remove('lvHasChanges');
    $('lvResult').hidden = !history;
    $('lvCompose').hidden = history;
    $('lvInfo').textContent = '';
    showError('');
    if (!modal.open) modal.show();
    $('viewer').inert=true;
    $('lvTitle').textContent=history?'任务详情':'交给助手';
    $('lvClose').focus({preventScroll:true});
    if(matchMedia('(max-width:740px)').matches)window.scrollTo(0,0);
    modal.scrollTop = 0;
    modal.querySelector('.lvBody').scrollTop = 0;
  }
  function setOptions(select, pairs, preferred) {
    select.replaceChildren(...pairs.map(([value,text]) => new Option(text, value)));
    if (pairs.some(([id]) => id === preferred)) select.value = preferred;
  }
  function choices() {
    const client = $('lvClient'), reviewer = $('lvReviewer');
    setOptions(client, state.clients.map(x => [x.id,x.label]), client.value || 'codex');
    setOptions(reviewer, [['','关闭'],...state.clients.filter(x => x.id !== client.value).map(x => [x.id,x.label])], reviewer.value);
    setOptions($('lvSymbol'), [['','按意见处理'],...state.symbols.map(x => [x.id,x.label])], $('lvSymbol').value);
    refresh();
  }
  function picks() {
    return [...$('lvSelection').querySelectorAll('input:checked')].map(el => source.comments[+el.value]);
  }
  function refresh() {
    const editing = mode === 'edit', client = $('lvClient').value, reviewer = $('lvReviewer').value;
    const others = state.clients.filter(x => x.external && (x.id === client || x.id === reviewer));
    const notes = resume ? [] : picks();
    const local = client === 'local';
    const ai=state.clients.find(c=>c.id===client),box=$('lvSampling'),temp=$('lvTemperature');
    box.hidden=mode!=='discuss'||!ai?.external;
    if(temp.dataset.client!==client||box.hidden){
      temp.value='';temp.dataset.client=client;$('lvAngle').value='default';
    }
    if(!box.hidden){
      $('lvTemperatureLabel').hidden=!ai.temperature;
      if(ai.temperature){
        [temp.min,temp.max]=ai.temperature;
        $('lvCapability').textContent=(ai.model||ai.label)+' · 温度范围 '+temp.min+' 至 '+temp.max+'，留空使用默认值。仅影响当前讨论。';
      }else $('lvCapability').textContent=ai.limitation||'温度由客户端管理。换角度只改变本轮提问。';
    }
    $('lvModes').hidden = !!resume;
    $('lvSymbolLabel').hidden = !editing || !state.symbols.length;
    $('lvExplain').textContent = resume
      ? '沿用原任务的选区、对话和任务类型，从原始快照重新处理。已生成的副本会保留。'
      : editing ? '只修改勾选的图元。合入主稿需在 CAD 里确认。'
        : mode === 'review' ? '检查所选对象并返回核查意见，不改图。' : '讨论可选方案和取舍，不改图。';
    for (const b of $('lvModes').children) b.setAttribute('aria-pressed',String(b.dataset.mode === mode));
    $('lvSend').textContent = (resume ? '继续处理' : editing ? (local?'本机生成副本':'让助手修改副本') : mode==='review'?'提交核查':'开始讨论') + (resume ? '' : '（' + notes.length + ' 条）');
    const bySymbol=editing&&local&&!!$('lvSymbol').value;
    $('lvGoalTitle').textContent = resume ? '下一步怎么做' : local && editing ? '统一操作':'补充要求（可选）';
    $('lvGoal').parentElement.hidden=bySymbol&&!resume;
    if(bySymbol&&resume)$('lvGoalTitle').textContent='补充记录（仅执行选定的图块替换）';
    $('lvGoal').placeholder = local && editing ? '例如，向右移动100毫米' : '例如，保留原有图层和摆放方向';
    $('lvLocal').hidden = !local;
    $('lvLocal').textContent = bySymbol?'本机将为勾选的图元统一替换图块。':editing ? '可填“向右移动100毫米”“向上复制100毫米”或“改字为新文字”。单条意见可留空沿用。' : '本机规则仅提供基础核对，开放式问题可改用 AI 客户端。';
    $('lvPrivacy').classList.toggle('lvWarn',!!others.length);
    $('lvPrivacy').textContent = others.length
      ? others.map(x => x.label+(x.host?' ('+x.host+')':'')).join('、') + ' 可能将选区、意见和任务上下文发送到外部服务。确认可共享后再提交。'
      : '仅在本机处理。';
    $('lvSend').disabled = !online || !client || submitting || (resume ? !$('lvGoal').value.trim() : !notes.length);
  }
  for (const [id,text] of Object.entries(label)) {
    const b = btn(text, () => {mode = id; refresh()});
    b.dataset.mode = id;
    $('lvModes').append(b);
  }
  function targetsText(targets) {
    return targets.map(t => t.sheet + '　' + t.handles.slice(0,8).map(h => '#'+h).join(' ') +
      (t.handles.length > 8 ? ' 等 ' + t.handles.length + ' 个' : '')).join('\n');
  }
  function showNew() {
    if (submitting || !window.dwgLiveComments) return;
    if (modal.open) closePanel();
    // A selection left as a draft must be saved explicitly, not silently dropped.
    const text = window.dwgLiveComments();
    if (!text) return;
    resume = null;
    source = JSON.parse(text);
    const changed = original !== text;
    original = text;
    mode = 'edit';
    $('lvManual').hidden = false;
    $('lvSelection').replaceChildren();
    source.comments.forEach((note,i) => {
      const line = node('div','','lvPick');
      const box = node('input');
      box.type = 'checkbox';
      box.value = String(i);
      box.checked = true;
      box.onchange = refresh;
      box.id='lvCheck'+i;
      const text=node('div'), title=node('label',note.number+'. '+note.text);
      title.htmlFor=box.id;text.append(title);
      for(const t of note.targets){
        const loc=btn(shortSheet(t.sheet)+' · '+t.handles.length+' 个图元',e=>{
          e.preventDefault();showTarget([t]);
        },'lvLocate');
        loc.title='在原图定位 '+targetsText([t]);
        text.append(loc);
      }
      line.append(box,text);
      $('lvSelection').append(line);
    });
    if (changed) $('lvGoal').value = '';
    $('lvSymbol').value = '';
    choices();
    popup(false);
    showTarget(source.comments[0]?.targets);
    sync();
  }
  function continueJob(job) {
    mode = job.mode;
    resume = job.id;
    $('lvSelection').replaceChildren(node('strong',topic(job)),node('small',targetsText(job.targets || [])));
    $('lvClient').value = job.client;
    $('lvReviewer').value = '';
    $('lvSymbol').value = '';
    $('lvGoal').value = '';
    $('lvManual').hidden = true;
    choices();
    popup(false);
    showTarget(job.targets);
    $('lvGoal').focus();
  }
  function showJob(id) {
    if (submitting) return;
    active = id;
    popup(true);
    renderJobs(true);
    sync();
  }
  function downloadLink(file) {
    // Only permit links within the live session. Never interpret returned paths as commands.
    const base = new URL('./',location.href);
    let url;
    try { url = new URL(file.url,base); } catch { return ''; }
    if (url.origin !== base.origin || url.username || url.password || !url.pathname.startsWith(base.pathname)) return '';
    const link = node('a',file.name);
    link.href = url.href;
    link.download = file.name;
    return link;
  }
  function preview(g, copy) {
    if (!g || ![g.before,g.after].every(lines => Array.isArray(lines) && lines.length &&
        lines.length <= 20000 && lines.every(seg => Array.isArray(seg) && seg.length === 4 && seg.every(Number.isFinite)))) return null;
    // Shared WCS bounds preserve distance, scale and orientation across both panes.
    let left=Infinity, right=-Infinity, top=-Infinity, bottom=Infinity;
    for (const lines of [g.before,g.after]) for (const [a,b,c,d] of lines) {
      left=Math.min(left,a,c); right=Math.max(right,a,c);
      bottom=Math.min(bottom,b,d); top=Math.max(top,b,d);
    }
    const k = Math.min(260/Math.max(right-left,1e-6),128/Math.max(top-bottom,1e-6));
    const middleX=(left+right)/2, middleY=(bottom+top)/2;
    const pair = node('div','','lvPair');
    for (const [i,lines] of [g.before,g.after].entries()) {
      const c = node('canvas');
      c.width=420; c.height=219;
      c.setAttribute('aria-label',i?'修改后轮廓':'修改前轮廓');
      const ctx=c.getContext('2d');
      ctx.scale(1.5,1.5);
      function draw(segments,color) {
        ctx.strokeStyle=color;
        ctx.lineWidth=1.35;
        ctx.beginPath();
        for (const [a,b,x,y] of segments) {
          ctx.moveTo(140+(a-middleX)*k,73-(b-middleY)*k);
          ctx.lineTo(140+(x-middleX)*k,73-(y-middleY)*k);
        }
        ctx.stroke();
      }
      if (i && copy) draw(g.before,'#9caeb6');
      draw(lines,i?'#1954ed':'#b84c20');
      pair.append(c);
    }
    return pair;
  }
  function compare(job,box,previous) {
    const all = job.changes || [];
    if (!all.length || job.status !== 'done') return;
    const title = node('div','','lvRow');
    const rows = node('div');
    const inputs = [];
    const cards=[];
    const current=node('output','','lvIndex');
    current.setAttribute('aria-live','polite');
    const back=btn('上一项',()=>go(index-1));
    const next=btn('下一项',()=>go(index+1));
    back.id='lvPrev';next.id='lvNext';
    const pages=node('div','','lvPager');
    pages.append(back,current,next);
    const together=btn('同图勾选项',()=>{grouped=!grouped;locate()});
    together.id='lvTogether';
    together.title='只叠加当前图上已勾选的修改';
    let grouped=false;
    function locate(){
      const item=all[index];
      const group=all.filter((x,k)=>x.sheet===item.sheet&&inputs[k].checked);
      if(!group.length)grouped=false;
      together.disabled=!group.length;
      together.setAttribute('aria-pressed',String(grouped));
      together.textContent=grouped?'返回单项':'同图勾选 '+group.length;
      inspect(grouped?{...item,group}:item);
    }
    let index=positions.get(job.id)||0;
    function go(i,scroll=true){
      if(i<0||i>=all.length)return;
      index=i;
      positions.set(job.id,i);
      cards.forEach((row,n)=>row.classList.toggle('isCurrent',n===i));
      back.disabled=!i;next.disabled=i===all.length-1;
      current.textContent=(i+1)+' / '+all.length;
      grouped=false;locate();
      if(scroll)cards[i].scrollIntoView({block:'nearest',behavior:'instant'});
    }
    const undo = btn('撤销本次修改',() => send({action:'undo',id:job.id}),'lvOutline');
    const accept = btn('',() => {
      const chosen=indices();
      if(chosen.length!==all.length)return send({action:'accept',id:job.id,indices:chosen});
      // This exact result already exists. Reusing it avoids a redundant CAD job.
      const info=box.querySelector('.lvMeta');
      info.open=true;
      info.querySelector('summary').focus({preventScroll:true});
      info.scrollIntoView({block:'center'});
    },'primary');
    const hint=node('p','','lvNote');
    const indices = () => inputs.flatMap((x,i) => x.checked ? [i] : []);
    const toggle = btn('全不选',() => {
      const value = indices().length !== all.length;
      inputs.forEach(x => {x.checked=value});
      update();locate();
    });
    function update() {
      const n = indices().length;
      remembered.set(job.id,inputs.map(x=>x.checked));
      toggle.textContent = n===all.length?'全不选':'全选';
      accept.textContent = n===all.length?'查看已有副本':'采纳 ' + n + ' 项到新副本';
      hint.textContent=n===all.length?'已有副本包含全部修改。撤销会另存原始快照。':'只将勾选项另存为新副本。撤销会另存原始快照。';
      accept.disabled = !n || submitting || !online;
      undo.disabled = submitting || !online;
    }
    title.classList.add('lvDiffHeader');
    title.append(pages,together,toggle);
    all.forEach((item,i) => {
      const row = node('div','','lvDiff'), check = node('input');
      check.type='checkbox'; check.checked=previous[i]??true; check.onchange=()=>{update();if(grouped)locate();else go(i,false)};
      const head = node('label');
      const action = ({replaceBlock:'更换图块',move:'移动',copy:'复制',setText:'改字'})[item.op] || '';
      const handle = '#'+item.handle+(item.op==='copy' && item.target?' → #'+item.target:'');
      head.append(check,node('strong',handle),node('small',action + '　' + shortSheet(item.sheet)));
      const pair = node('div','','lvPair');
      pair.append(node('span','原　'+item.before),node('span','新　'+item.after));
      row.append(head,pair);
      if (item.geometry) {
        const thumb = preview(item.geometry,item.op==='copy');
        if (thumb) row.append(thumb);
      }
      const target=btn('定位',()=>go(i),'lvLocate');
      target.setAttribute('aria-label','定位改动 '+handle);
      row.prepend(target);
      row.addEventListener('click',e=>{if(!e.target.closest('button,input,label'))go(i,false)});
      cards.push(row);
      rows.append(row);
      inputs.push(check);
    });
    const foot = node('div','','lvActions');
    const actions = node('div','','lvRow');
    actions.append(undo,accept);
    foot.append(hint, actions);
    box.append(title, rows, foot);
    update();go(index,index>0);
  }
  function renderJobs(force=false) {
    const list = state.jobs;
    const busy = list.filter(pending).length;
    jobs.textContent = !online ? '重新连接' : busy ? '处理中 '+busy : '任务记录' + (list.length ? ' '+list.length : '');
    jobs.prepend(historyIcon);
    jobs.classList.toggle('lvBusy',!!busy);
    if (!modal.open || $('lvResult').hidden) return;
    const job = list.find(x => x.id===active) || list[0];
    active = job?.id;
    const picker = $('lvList');
    picker.parentElement.hidden = !job;
    const details = $('lvDetails');
    if (!job) {
      inspect(null);
      details.replaceChildren(node('p','暂时没有任务。先在图上选中要调整的对象，填写并添加意见，再点“交给助手”。','lvNote'));
      return;
    }
    const pairs = list.map((j,i) => [j.id,[String(list.length-i).padStart(2,'0'),status[j.status],Array.isArray(j.accepted)?actionName(j):name(j.client),topic(j).slice(0,11)+(topic(j).length>11?'…':'')].join(' · ')]);
    if (picker.dataset.items !== JSON.stringify(pairs)) {
      setOptions(picker,pairs,active);
      picker.dataset.items = JSON.stringify(pairs);
    }
    picker.value=active;
    picker.title=topic(job);
    const version = JSON.stringify([job,online,submitting]);
    if (!force && version === rendered) return;
    rendered=version;
    const previous = remembered.get(job.id)||[];
    details.replaceChildren();
    const head=node('div','','lvRow');
    const badge=node('strong',status[job.status] || job.status,'lvStatus');
    badge.dataset.status=job.status;
    const derived = Array.isArray(job.accepted);
    const hasChanges = !!job.changes?.length && job.status==='done';
    modal.classList.toggle('lvHasChanges',hasChanges);
    const short = node('div','','lvSummary');
    short.append(badge,node('small',derived?actionName(job):name(job.client)+' · '+actionName(job)));
    head.append(short);
    const prior = job.parent && list.find(x => x.id===job.parent);
    if (prior) head.append(btn('上一步',() => showJob(prior.id)));
    if (!pending(job)) head.append(btn(job.status==='needs_input'?'补充要求并继续':'继续处理或换助手',() => continueJob(job),'lvOutline'));
    details.append(head);
    if(job.sampling){
      const s=job.sampling;
      details.append(node('small',(s.focus||'按原需求')+' · '+(s.field?'请求温度 '+s.temperature:'模型默认温度')));
    }
    if (job.message) details.append(node('p', job.message));
    if (job.reviewer && !derived) details.append(node('strong','交叉审阅 · '+name(job.reviewer)),node('p',job.review || '暂无审阅结果'));
    const meta = node('details','','lvMeta');
    meta.open = !hasChanges;
    meta.append(node('summary',job.output?'选区与副本位置':'任务选区'),node('h3',topic(job)),
      node('small',targetsText(job.targets || [])));
    details.append(meta);
    meta.append(node('small','任务编号 '+job.id));
    if (job.output) {
      const links=node('div','','lvOutput');
      meta.append(node('small',job.output));
      links.append(node('strong','下载副本'));
      (job.files || []).forEach(f => links.append(downloadLink(f)));
      details.append(links);
    }
    if(!hasChanges)showTarget(job.targets);
    compare(job,details,previous);
    $('lvInfo').textContent = pending(job)?'结果会自动更新，关闭此窗口也可继续处理。':'';
  }
  async function request(path,body) {
    const resp=await fetch(path,{
      method:body?'POST':'GET',cache:'no-store',redirect:'error',
      ...(body?{headers:{'Content-Type':'application/json','X-PlotNib':'1'},body:JSON.stringify(body)}:{})
    });
    const data=await resp.json();
    if (!resp.ok || data.error) throw new Error(data.error || '请求失败');
    return data;
  }
  function schedule() {
    clearTimeout(pollTimer);
    if (!online || state.jobs.some(pending) || (modal.open && !$('lvResult').hidden)) {
      pollTimer=setTimeout(sync, !online?6000:state.jobs.some(pending)?1800:9000);
    }
  }
  async function sync() {
    if (submitting) return;
    clearTimeout(pollTimer);
    const n=++requestNo;
    try {
      const data=await request('live-state');
      if (n!==requestNo) return;
      const changed = JSON.stringify([data.clients,data.symbols])!==JSON.stringify([state.clients,state.symbols]);
      state=data;
      const reconnect=!online;
      online=true;
      if (changed || reconnect) choices();
      if (reconnect) showError('');
      renderJobs();
    } catch {
      if (n!==requestNo) return;
      online=false;
      jobs.textContent='重新连接';
      showError('无法连接本机协作服务，正在重试。请保留选区，可改用手动交接。');
      refresh();
      renderJobs();
    }
    schedule();
  }
  async function send(payload) {
    if (submitting || !online) return;
    submitting=true;
    ++requestNo;
    clearTimeout(pollTimer);
    showError('');
    $('lvInfo').textContent='正在提交…';
    modal.querySelector('.lvBody').inert=true;
    try {
      const job = await request('live-action',payload);
      active=job.id;
      state.jobs=[job,...state.jobs.filter(j => j.id!==active)];
      $('lvGoal').value='';
      if (modal.open) popup(true);
    } catch (e) {
      showError(e.message+'。若连接中断，请先查看任务记录再重试。');
    } finally {
      submitting=false;
      modal.querySelector('.lvBody').inert=false;
      $('lvInfo').textContent='';
      renderJobs();
      schedule();
    }
  }
  $('lvSend').onclick = () => {
    const fields = {client:$('lvClient').value,reviewer:$('lvReviewer').value,
      goal:$('lvGoal').parentElement.hidden?'':$('lvGoal').value.trim(),symbol:mode==='edit'?$('lvSymbol').value:''};
    if(!$('lvSampling').hidden){
      const t=$('lvTemperature');
      if(!$('lvTemperatureLabel').hidden&&!t.reportValidity())return;
      fields.sampling={angle:$('lvAngle').value,temperature:$('lvTemperatureLabel').hidden||t.value===''?null:t.valueAsNumber};
    }
    if (resume) return send({action:'resume',id:resume,...fields});
    if (window.dwgLiveComments()!==original) return showError('意见有变，请重新打开任务。');
    const selected = picks();
    const comments = selected.length===source.comments.length ? original :
      JSON.stringify({...source,comments:selected.map((c,i)=>({...c,number:i+1}))},null,2)+'\n';
    send({action:'submit',mode,comments,...fields});
  };
  $('lvManual').onclick = () => {
    closePanel();
    manual=true;
    try {give.click()} finally {manual=false}
  };
  $('lvClose').onclick=closePanel;
  $('lvNew').onclick=showNew;
  $('lvHistory').onclick=() => showJob(active);
  $('lvClient').onchange=choices;
  $('lvReviewer').onchange=refresh;
  $('lvList').onchange=() => showJob($('lvList').value);
  $('lvGoal').oninput=refresh;
  give.addEventListener('click',e => {
    if (manual || !window.dwgLiveComments) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    showNew();
  },true);

  // AC1027 blocks the legacy JSON trial, not this separately guarded live editor.
  const clarify = () => {
    if (give.disabled) return;
    watcher.disconnect();
    for (const sheet of document.querySelectorAll('.sheet')) {
      if (/ · (试改要求 AC1032|旧快照的离线试改受限)/.test(sheet.title)) {
        const tag=sheet.querySelector('.reviewOnly');
        if (tag) tag.hidden=true;
        sheet.title=sheet.title.split(/ · (?:试改要求 AC1032|旧快照的离线试改受限)/)[0]+' · 离线试改受限，本机工作副本按图元核验';
      }
    }
  };
  const watcher = new MutationObserver(clarify);
  watcher.observe(give,{attributes:true,attributeFilter:['disabled']});
  clarify();
  sync();
})();
