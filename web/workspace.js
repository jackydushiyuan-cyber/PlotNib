const icon=(name,size=18)=>'<svg width="'+size+'" height="'+size+'" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">'+(glyphs[name]||'')+'</svg>';
const action=(id,title,ic='',cls='',compact=false)=>'<button type="button" data-do="'+id+'" class="'+cls+'" title="'+html(title)+'" aria-label="'+html(title)+'">'+(ic?icon(ic):'')+(compact?'':'<span>'+html(title)+'</span>')+'</button>';
const tool=(id,title,ic)=>action(id,title,ic,'tool',true);
const options=(items,active)=>items.map(([id,label])=>'<option value="'+html(id)+'"'+(String(active)===String(id)?' selected':'')+'>'+html(label)+'</option>').join('');
const intro='<b>打开一张 DWG</b><p>可直接拖入，或在 CAD 中运行 DWGTASK。</p>';
class Workspace{
  constructor(mount,config){
    this.host=mount;this.cfg=config;this.root=mount.attachShadow({mode:'open'});
    this.$=id=>this.root.getElementById(id);
    this.bundles=config.bundles||[];
    this.state=config.state||{};
    this.drafts=this.state.drafts??=new Map();
    this.root.innerHTML='<style>'+sheetStyle+'</style>'+
      '<div id="work" class="'+(config.standalone?'wide':'embedded')+'">'+
      '<header><h1>图纸协作</h1><div id="sheet"></div><div class="buttons">'+action('trial','多图试改','Layers','light')+action('new','新建任务','FilePlus2','light')+action('open','打开 DWG','FolderOpen','primary')+'</div></header>'+
      '<input id="openfile" hidden type="file" accept=".dwg,.json"><input id="replyfile" hidden type="file" accept=".json">'+
      '<section class="grid"><section id="drawing">'+
        '<div class="tools"><div class="group">'+action('pick','点选','MousePointer2','mode active')+action('box','框选','SquareDashedMousePointer','mode')+'</div>'+
        '<div class="group">'+action('layers','图层','Layers','mode')+tool('find','查找图元','Search')+'</div><div class="grow"></div>'+
        '<div class="group zoom">'+tool('minus','缩小','ZoomOut')+'<span id="level">100%</span>'+tool('plus','放大','ZoomIn')+'</div>'+tool('fit','全图显示','Scan')+tool('expand','展开图面','Maximize2')+'</div>'+
        '<div class="stage" id="stage"><canvas id="model" tabindex="0" aria-label="DWG 模型空间，滚轮缩放，拖动平移，F 显示全图"></canvas>'+
        '<div id="intro">'+icon('FolderOpen',40)+intro+action('open','选择文件')+'</div><div id="notice" role="alert" hidden></div>'+
        '<div id="layers" class="float" hidden></div><div id="finder" class="float" hidden></div>'+
        '<div class="key" id="legend" hidden><i></i>原位置<i></i>拟修改</div><div id="loading" hidden>正在读取本机图纸…</div></div>'+
        '<footer><span id="meta">本机只读</span><span id="position"></span>'+action('proof','试印 PDF','','link')+tool('savefile','下载 DWG 副本','Download')+'</footer></section>'+
        '<aside><div class="tabs">'+action('compose','交给 AI','Send','tab on')+action('accept','核对方案','GitCompareArrows','tab')+'</div>'+
        '<div class="side" id="compose"><div id="selection"></div><label>希望怎么改<textarea id="goal" rows="4" maxlength="2500" placeholder="例如，将选中的办公桌向右移 300 毫米，给门口留出通道。"></textarea></label>'+
        '<label>保持不变的内容<textarea id="keep" rows="2" maxlength="1400" placeholder="例如，墙、门窗和标注保持原位。"></textarea></label>'+
        (config.evidence?'<label class="refs"><input type="checkbox" id="refs" checked>带上相关规范和优先级</label>':'')+
        '<div class="primaryrow">'+action('previewTask','预览任务','Eye','light')+action('copyTask','复制给 AI','Copy','primary')+'</div>'+
        '<p class="hint">按住 Ctrl 可连续点选。复制前，点“预览任务”检查选中的图元、图层名和修改要求。</p></div>'+
        '<div class="side" id="accept" hidden><div class="line"><b>AI 修改清单</b>'+action('readReply','读取文件','FileUp','link')+'</div>'+
        '<textarea id="answer" rows="7" maxlength="1048576" aria-label="AI 修改清单" placeholder="粘贴 AI 返回的 plotnib/1 JSON"></textarea>'+
        '<div class="primaryrow">'+action('check','预览改动','Eye','primary')+action('original','只看原图','','light')+'</div>'+
        '<div id="result"></div><p class="hint">多张图一起改时，把清单加入“多图试改”，再用 DWGWTAPPLY 创建副本。<br>只改一张图时，在工作副本里运行 DWGAPPLY。</p></div>'+
        '<div class="privacy">'+icon('CloudOff',16)+'仅在本机处理'+action('help','使用说明','','link')+'</div></aside></section>'+
      '<div id="message" role="status" hidden></div><dialog id="dialog"><div class="line"><h2 id="dialogTitle"></h2>'+tool('close','关闭','X')+'</div><div id="info"></div><div class="line foot" id="foot"></div></dialog></div>';
    const $=this.$;this.view=new DrawingView($('model'),(key,arg)=>this.changed(key,arg));
    this.button=id=>this.root.querySelector('button[data-do="'+id+'"]');
    const listen=(el,key,fn)=>el.addEventListener(key,e=>this.run(()=>fn(e)));
    listen(this.root,'click',e=>{
      const b=e.target.closest('[data-do]');if(b&&!b.disabled)return this.command(b.dataset.do,b);
    });
    listen(this.root,'change',e=>{
      const t=e.target;
      if(t.id==='bookPage'&&this.book)return this.book.jump(+t.value,this.book.source);
      if(t.id==='openfile'||t.id==='replyfile'){const f=t.files[0];t.value='';if(f)return t.id==='openfile'?this.open(f):this.reply(f)}
      if(t.id==='branch')return this.builtin(t.value,this.index||0);
      if(t.id==='page')return this.builtin(this.branch,+t.value);
      if(t.hasAttribute('data-layer')){
        const name=t.dataset.layer;if(t.checked)this.view.hide.delete(name);else this.view.hide.add(name);
        this.clearPlan();this.view.select(this.view.selectedRows().filter(r=>!this.view.hide.has(r.layer)).map(r=>r.h));this.meta();
      }
      if(t.id==='refs')this.clearPlan();
    });
    listen(this.root,'input',e=>{
      const id=e.target.id;
      if(id==='query')this.search();
      if(['answer','goal','keep'].includes(id))this.clearPlan();
    });
    listen(this.root,'keydown',e=>{
      if(e.key==='Escape'&&!$('dialog').open){this.overlay();if(this.expanded)this.expand()}
      if(e.key==='Enter'&&e.target.id==='query'){e.preventDefault();this.root.querySelector('[data-do=match]')?.click()}
      if(this.book&&!e.target.matches('input,select,textarea')&&!$('dialog').open&&['PageDown','PageUp'].includes(e.key)){
        e.preventDefault();this.book.jump(this.book.index+(e.key==='PageDown'?1:-1),this.book.source);return;
      }
      if(!this.branch||e.target.matches('input,select,textarea')||$('dialog').open)return;
      if(e.key==='PageDown'||e.key==='PageUp'){e.preventDefault();return this.builtin(this.branch,Math.max(0,Math.min(this.bundle().sheets.length-1,this.index+(e.key==='PageDown'?1:-1))))}
    });
    for(const ev of ['dragenter','dragover','drop'])listen($('stage'),ev,e=>{
      e.stopPropagation();e.preventDefault();
      if(ev==='drop'&&e.dataTransfer?.files?.[0])return this.open(e.dataTransfer.files[0]);
    });
    this.button('savefile').hidden=true;this.button('proof').hidden=true;
    this.init();
  }
  async run(fn){try{await fn()}catch(e){if(e?.name!=='AbortError')this.say(e.message||'操作未完成。',true)}}
  init(){
    const s=this.state,config=this.cfg;
    this.run(async()=>{
      const initial=config.initial;
      if(initial)await this.builtin(initial.branch,initial.n-1,initial.handles||[]);
      else if(s.data){
        this.load(s.data,s.bytes,s.branch,s.index);
      }else if(config.context?.format==='plotnib/project-view/1'){
        this.book=new ProjectReview(this,config.context);this.book.install()
      }else if(config.context){
        this.load(validateContext(config.context));
        if(this.data.library===true)browseSymbols(this);
      }
      else if(this.bundles.length)await this.builtin(config.branch||this.bundles[0].id,0);
      else this.sheets();
    });
  }
  draftKey(data){return data.sha+' '+data.name}
  saveDraft(){
    if(!this.data)return;
    const $=this.$,key=this.draftKey(this.data);
    this.drafts.delete(key);
    this.drafts.set(key,{selection:[...this.view.selected],scope:this.scope,goal:$('goal').value,keep:$('keep').value,
      answer:$('answer').value,refs:$('refs')?.checked});
    if(this.drafts.size>24)this.drafts.delete(this.drafts.keys().next().value);
  }
  dispose(){
    this.abort?.abort();clearTimeout(this.timer);this.saveDraft();this.view.dispose();
    Object.assign(this.state,{data:this.data,bytes:this.bytes,branch:this.branch,index:this.index});
  }
  say(msg,error=false){
    const t=this.$('message');t.hidden=false;t.textContent=msg;t.classList.toggle('error',error);clearTimeout(this.timer);
    this.timer=setTimeout(()=>{t.hidden=true},error?7200:3000);
  }
  bundle(id=this.branch){return this.bundles.find(b=>b.id===id)}
  sheets(){
    if(this.book)return this.book.sheets();
    const b=this.bundle(),data=this.data;
    const choice=this.bundles.map(x=>[x.id,x.label]);
    const versions=choice.length?'<select aria-label="查看图套" id="branch">'+options([...(b?[]:[['','本机文件']]),...choice],this.branch||'')+'</select>':'';
    this.$('sheet').innerHTML=versions+(b?'<select aria-label="切换图纸" id="page">'+options(b.sheets.map((s,i)=>[i,s.label]),this.index)+'</select>':
      '<strong title="'+html(data?.name)+'">'+html(data?.name||'')+'</strong>');
  }
  async builtin(branch,index,selected=[]){
    const b=this.bundle(branch);if(!b){this.sheets();return}
    const s=b.sheets[index]||b.sheets[0];
    await this.decode(decode64(s.content).buffer,s.name,branch,b.sheets.indexOf(s),selected,s.sha);
  }
  async open(file){
    must(/\.(dwg|json)$/i.test(file.name)&&file.size<=64*1024*1024&&file.size>0,'请打开 64 MiB 以内的 DWG 或 CAD 协作 JSON。大图请在 CAD 中用 WBLOCK 拆分。');
    if(/\.dwg$/i.test(file.name))return this.decode(file,file.name);
    if(this.abort){this.abort.abort();this.sheets()}
    const request=this.abort=new AbortController();
    try{
      const text=await file.text();request.signal.throwIfAborted();
      let ctx;try{ctx=JSON.parse(text)}catch{throw Error('协作快照格式错误。')}
      if(ctx?.format==='plotnib/1')return this.reply({size:file.size,text:()=>text});
      this.abort=null;this.load(validateContext(ctx));
    }catch(e){request.signal.throwIfAborted();throw e}
    finally{if(this.abort===request)this.abort=null}
  }
  async decode(input,name,branch=null,index=0,selected=null,expected=''){
    this.abort?.abort();const request=this.abort=new AbortController(),signal=request.signal;
    const loading=this.$('loading'),status=document.createElement('span'),cancel=document.createElement('button');
    status.setAttribute('role','status');status.textContent='正在检查并读取本机 DWG…';
    cancel.type='button';cancel.className='primary';cancel.textContent='取消读取';
    cancel.onclick=()=>{if(this.abort===request){request.abort();this.sheets();this.say('已取消读取。')}};
    loading.replaceChildren(status,cancel);loading.hidden=false;
    const close=()=>{
      if(this.abort!==request)return;
      this.abort=null;loading.hidden=true;loading.replaceChildren();
    };
    signal.addEventListener('abort',close,{once:true});
    try{
      const bytes=input.byteLength!==undefined?input:await dwgFileBytes(input,signal);
      const data=await readDwg(bytes,name,signal,msg=>{status.textContent=msg});
      signal.throwIfAborted();must(!expected||data.sha===expected,'课设原图校验失败。');
      close();
      this.load(data,bytes,branch,index,selected);
    }catch(e){signal.throwIfAborted();close();this.sheets();throw e}
  }
  load(data,bytes=null,branch=null,index=0,selected=null){
    this.abort?.abort();
    if(this.book&&!this.book.synced)this.book.detach();
    const $=this.$;
    $('message').hidden=true;
    this.saveDraft();
    const draft=this.drafts.get(this.draftKey(data));
    for(const id of ['answer','goal','keep'])$(id).value=draft?.[id]||'';
    if($('refs'))$('refs').checked=draft?.refs??true;
    if($('dialog').open&&$('symbolGrid'))$('dialog').close();
    this.branch=branch;this.index=index;this.bytes=bytes;this.data=data;
    this.hasSymbols=data.rows.some(r=>r.type==='INSERT'&&r.block);this.seatChoice=null;
    $('work').classList.toggle('catalogue',data.library===true);
    this.overlay();this.clearPlan();this.sheets();$('intro').hidden=true;$('loading').hidden=true;
    this.view.load(data);
    const picks=selected?.length?selected:data.selected?.length?data.selected:draft?.selection;
    if(picks)this.view.selected=new Set(picks.filter(h=>this.view.byId.has(h)&&this.view.visible(this.view.byId.get(h))));
    if(this.view.selected.size)this.view.focus(this.view.selectedRows());
    this.mode('pick');this.tab('compose');this.scope=selected?.length||data.selected?.length?null:draft?.scope;this.selection();this.meta();
    const blank=data.sha==='NEW';
    $('goal').placeholder=blank?'例如，画一个 4200 × 6600 毫米的办公室轮廓，左下角为原点。':'例如，将选中的办公桌向右移 300 毫米，给门口留出通道。';
    this.button('savefile').hidden=!bytes;
    this.button('proof').hidden=!this.bundle()?.pdf;
    const {rows:guarded,partial,empty,headline}=guardSummary(data);
    let warning='';
    if(data.native)warning+='可能含天正对象。';
    if(partial)warning+='共有 '+partial+' 个对象未完整显示。';
    if(data.issue)warning+='解析器提示可能缺少内容。';
    if(data.native||partial||data.issue)warning+=guarded.length?'请回原专业 CAD 用 DWGTASK 核对。':'请在原 CAD 环境用 DWGTASK 核对。';
    if(!blank&&!data.rows.some(r=>valid(r.box)))warning+=' 当前模型没有可显示的二维图元。';
    if(guarded.length)warning+=' 受保护 '+guarded.length+' 个，含 '+empty+
      ' 个无可见几何的对象。'+guarded.slice(0,3).map(r=>'#'+r.h+' '+(r.guard.length>28?r.guard.slice(0,27)+'…':r.guard)).join('、')+
      '。运行 DWGSETVIEW 查看完整受保护列表。';
    const own=this.cfg.compatible?.[data.sha];
    $('notice').hidden=!warning;
    $('notice').innerHTML=(headline?'<strong>'+html(headline)+'。</strong>':'')+html(warning)+
      (own?action('compatible','查看对应的兼容 DWG','','link'):'');
    if(own)this.originalSha=data.sha;
  }
  meta(){
    const n=this.data.rows.filter(r=>this.view.visible(r)).length;
    const text=(this.bytes?'DWG':this.data.sha==='NEW'?'新图':'CAD 快照')+'　'+n+' / '+this.data.rows.length+' 图元　'+this.data.unit;
    this.$('meta').textContent=text;this.$('meta').title=this.data.sha;
  }
  changed(type,box){
    const $=this.$,v=this.view;
    if(type==='cursor')$('position').textContent=v.cursor.map(x=>x.toFixed(1)).join(' , ');
    else if(type==='paint')$('level').textContent=Math.round(v.s/(v.baseScale||1)*100)+'%';
    else if(type==='box'){this.scope=box;this.selection()}
    else if(type==='select'){this.scope=null;this.clearPlan();this.selection()}
  }
  selection(){
    const rows=this.view.selectedRows(),item=rows[0],n=rows.length;
    const content=n?'<div class="line"><b>已选 '+n+' 个图元</b>'+action('clear','清空','','link')+'</div>'+
      '<button class="chosen" data-do="focus">'+icon('Crosshair')+'<span>'+html(n===1?labelOf(item):[...new Set(rows.map(r=>r.layer))].join('、'))+'</span></button>'+
      '<p class="hint">'+html(n===1?item.layer+'   ·   '+item.type+'   ·   #'+item.h:rows.slice(0,5).map(r=>'#'+r.h).join(' ')+(n>5?' …':''))+'</p>'+
      (rows.some(r=>r.locked||r.partial||!['INSERT','LINE','LWPOLYLINE','CIRCLE','ARC','TEXT'].includes(r.type))?'<p class="caution">选中内容含只读图元，可作参考。</p>':''):
      '<div class="line"><b>'+(this.data?.sha==='NEW'?'新建毫米图':this.scope?'已圈定区域':'修改范围')+'</b></div><p class="hint">'+
      (this.data?.sha==='NEW'?'方案可放入已保存的空白毫米模型。':this.scope?'区域内没有选中图元，可在此范围补画。':'点选或框选原图。未选图元时，仅可新增。')+'</p>';
    const at=n===1&&item.placement;
    const detail=at?'插入点 ('+round(at[0])+', '+round(at[1])+')　比例 '+round(at[2])+'　'+round(at[3])+'°':'';
    const info=this.data?.library===true?'<b>本机图库</b><p class="hint">仅显示图块实例，未载入原图的独立文字和图线。选择桌椅后可导出选型清单，原库保持不变。</p>':content;
    this.$('selection').innerHTML=info+(this.hasSymbols?'<div class="symbolEntry">'+
      action('symbols',this.data.library===true?'选择办公桌椅':'图中已有块','Layers','link')+(detail?'<small>'+html(detail)+'</small>':'')+'</div>':'');
  }
  overlay(id=''){
    for(const key of ['layers','finder'])this.$(key).hidden=key!==id;
    this.button('layers').classList.toggle('active',id==='layers');
  }
  layerMenu(){
    if(!this.$('layers').hidden)return this.overlay();
    const names=new Map();
    for(const r of this.data.rows)names.set(r.layer,(names.get(r.layer)||0)+1);
    this.$('layers').innerHTML='<div class="line"><b>图层</b>'+action('showAll','全部显示','','link')+tool('dismiss','关闭图层','X')+'</div>'+
      [...names].sort((a,b)=>b[1]-a[1]).map(([n,count])=>'<label class="layer"><input type="checkbox" data-layer="'+html(n)+'" '+(!this.view.hide.has(n)?'checked':'')+'><i style="background:'+colorOf(this.view.layers.get(n))+'"></i><span>'+html(n)+'</span><small>'+count+'</small></label>').join('');
    this.overlay('layers');
  }
  search(){
    const term=this.$('query').value.trim().toLowerCase();
    const rows=this.data.rows.filter(r=>this.view.visible(r)&&(!term||(term[0]==='#'?r.h.toLowerCase()===term.slice(1):[r.h,r.layer,labelOf(r),r.type].join(' ').toLowerCase().includes(term)))).slice(0,60);
    this.$('matches').innerHTML=rows.map(r=>'<button class="match" data-do="match" data-h="'+html(r.h)+'"><span>'+html(labelOf(r))+'</span><small>'+html(r.layer+' #'+r.h)+'</small></button>').join('')||'<p>没有找到可见图元。</p>';
  }
  clearPlan(){
    this.plan=null;this.view?.setPatch(null);this.$('legend').hidden=true;this.$('result').innerHTML='';
    this.book?.update();
  }
  mode(mode){
    this.view.mode=mode;this.$('model').classList.toggle('boxing',mode==='box');
    for(const k of ['pick','box'])this.button(k).classList.toggle('active',mode===k);
  }
  expand(){this.expanded=!this.expanded;this.$('work').classList.toggle('expanded',this.expanded);this.button('expand').innerHTML=icon(this.expanded?'Minimize2':'Maximize2');this.button('expand').title=this.expanded?'收回图面':'展开图面'}
  tab(key){for(const id of (this.book?['compose','accept','changes']:['compose','accept'])){this.$(id).hidden=key!==id;this.button(id).classList.toggle('on',key===id)}}
  task(){
    must(this.data,'先打开 DWG 或选择“新建任务”。');
    const $=this.$,q=$('goal').value;
    const evidence=$('refs')?.checked&&q.trim()?this.cfg.evidence(q.trim().slice(0,550)):null;
    return taskText(this.data,this.view.selectedRows(),q,$('keep').value,this.scope,evidence);
  }
  async reply(f){
    must(f.size>0&&f.size<=1048576,'方案文件过大或为空。');
    this.tab('accept');this.clearPlan();this.$('answer').value=await f.text();this.check();
  }
  check(){
    this.clearPlan();
    this.$('message').hidden=true;
    must(this.data,'先选择原图，或新建空白任务。');
    const plan=proposal(parseReply(this.$('answer').value),this.data,this.view.selected);
    this.plan=plan;this.view.setPatch(plan);this.$('legend').hidden=false;
    this.book?.update();
    this.$('result').innerHTML='<b>'+html(plan.plan.title)+'</b><ol>'+plan.changes.map((x,i)=>'<li><button data-do="jump" data-n="'+i+'">'+html(x)+'</button></li>').join('')+'</ol>'+
      action('export','下载 CAD 修改清单','Download','primary full');
    if(this.data.rows.length)this.view.focus([...plan.after,...[...plan.before].map(h=>this.view.byId.get(h))]);
    else this.view.fit();
  }
  dialog(title,body,foot=''){
    const $=this.$;$('dialogTitle').textContent=title;$('info').innerHTML=body;$('foot').innerHTML=foot;
    $('dialog').showModal();
  }
  async command(k,b){
    const $=this.$,v=this.view;
    if(this.book&&(k==='changes'||k.startsWith('book')))return this.book.command(k,b);
    if(k==='trial'){
      if(!this.trial)this.trial=new TrialPanel(this);
      return this.trial.open();
    }
    if(k==='open')return $('openfile').click();
    if(k==='new'){this.abort?.abort();this.load(emptyContext());$('goal').focus();return}
    if(k==='close')return $('dialog').close();
    if(k==='help')return this.dialog('图纸协作使用说明','<h3>在 CAD 里开始</h3><p>先 Ctrl+S，运行 PLOTNIB 启用记录。预选图元后运行 DWGTASK，可带上选择和当前图纸版本。本页只显示二维模型空间，图纸布局和专业对象请用 CAD 确认。</p><h3>核对与执行</h3><p>点选或框选后描述需求，复制任务到 AI 工具。把 JSON 回复粘贴到“核对方案”。核对图面后下载清单，在 CAD 内执行 DWGAPPLY。新图请用已保存的空白毫米模型。</p><p>图元框选从左到右为完整包围，从右到左为包围框相交。滚轮缩放，拖动平移，双击全图。PageUp 和 PageDown 切换内置图纸。</p><p>预览采用替代字体和简化线型，不作尺寸或施工审核。网页不会自动发送图纸，协作文件中含图纸信息，请留在本地。CAD 版本面板可比较或恢复旧图。</p>',action('license','开源组件','','link')+action('close','知道了','','primary'));
    if(k==='license'){
      $('dialog').close();this.dialog('开源组件与许可','<pre id="license"></pre>',action('close','关闭','','light'));$('license').textContent=document.getElementById('dwg-licenses')?.textContent||'';return;
    }
    if(k==='compose'||k==='accept'){this.tab(k);return}
    if(k==='expand')return this.expand();
    if(k==='dismiss')return this.overlay();
    if(k==='readReply')return $('replyfile').click();
    if(k==='pick'||k==='box')return this.mode(k);
    if(['previewTask','copyTask','saveTask'].includes(k)){
      const s=this.task();
      if(k==='saveTask')return download('CAD任务-'+this.data.sha.slice(0,8)+'.md',s,'text/markdown;charset=utf-8');
      if(k==='copyTask'){
        try{await navigator.clipboard.writeText(s);if($('dialog').open)$('dialog').close();this.say('任务已复制，可交给 AI。');this.tab('accept');return}catch{}
      }
      if(!$('dialog').open)this.dialog('确认给 AI 的任务','<textarea id="draft" aria-label="任务内容" readonly></textarea>',action('saveTask','下载任务','Download','light')+action('copyTask','复制给 AI','Copy','primary'));
      $('draft').value=s;
      if(k==='copyTask'){$('draft').focus();$('draft').select();$('dialogTitle').textContent='内容已选中，请手动复制'}
      return;
    }
    must(this.data,'先打开 DWG 或选择“新建任务”。');
    switch(k){
      case 'plus':return v.zoom(1.4);
      case 'minus':return v.zoom(1/1.4);
      case 'fit':return v.fit();
      case 'focus':return v.focus(v.selectedRows());
      case 'symbols':return browseSymbols(this);
      case 'clear':return v.select([]);
      case 'layers':return this.layerMenu();
      case 'showAll':v.hide.clear();this.overlay();this.layerMenu();this.meta();return v.request();
      case 'find':
        if(!$('finder').hidden)return this.overlay();
        this.overlay('finder');$('finder').innerHTML='<div class="line"><input id="query" type="search" placeholder="文字、图块、图层或 #句柄" aria-label="查找对象">'+tool('dismiss','关闭查找','X')+'</div><div id="matches"></div>';
        this.search();return $('query').focus();
      case 'match':this.overlay();v.select([b.dataset.h]);return v.focus(v.selectedRows());
      case 'check':return this.check();
      case 'original':if(this.book)this.book.showing=false;this.clearPlan();return v.fit();
      case 'jump':return v.focus([this.plan.after[+b.dataset.n]]);
      case 'savefile':if(this.bytes)return download(this.data.name,this.bytes,'application/acad');return;
      case 'proof':{const pdf=this.bundle()?.pdf;if(pdf)download(this.branch+'_'+pdf.name,decode64(pdf.content),'application/pdf');return}
      case 'compatible':{
        const item=this.cfg.compatible[this.originalSha];
        await this.decode(decode64(item.content).buffer,item.name,null,0,null,item.sha);
        if(this.data?.sha===item.sha){
          $('notice').hidden=false;
          $('notice').textContent='当前为对应的二维兼容副本。修改清单仅适用此副本。'+$('notice').textContent;
        }
        return;
      }
      case 'export':must(this.plan,'请先预览改动。');return download('CAD修改-'+this.data.sha.slice(0,8)+'.json',JSON.stringify(this.plan.plan,null,2),'application/json;charset=utf-8');
    }
  }
}
