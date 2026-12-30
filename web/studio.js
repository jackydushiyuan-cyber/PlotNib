// Small, explainable checks on the visible 2D projection. No design verdicts.
function studioIndex(sheet){
  const seen=new Map(),labels=new Map(),issues=[],objects=[];
  for(const row of sheet.rows.values()){
    if(!sheet.visible(row))continue;
    const {h,layer,type,parts}=row;
    const text=(row.text||row.block||'').trim(),title=text||({LINE:'直线',CIRCLE:'圆',LWPOLYLINE:'多段线',DIMENSION:'尺寸标注'}[type]||type);
    objects.push({h,layer,type,title});
    if(row.partial||row.guard)continue;
    if(type==='LINE'&&parts.length===1&&parts[0][0]===0){
      const [,x,y,u,v]=parts[0],a=[x,y],b=[u,v];
      if(x===u&&y===v)issues.push({id:'short-'+h,kind:'零长投影',reason:'起点和终点在平面上重合，请核对高度方向。',handles:[h]});
      else{
        const key=JSON.stringify([layer,...(x<u||x===u&&y<v?[a,b]:[b,a])]);
        if(!seen.has(key))seen.set(key,[]);
        seen.get(key).push(h);
      }
    }
    if((type==='TEXT'||type==='MTEXT')&&text){
      const key=JSON.stringify([layer,text]);
      if(!labels.has(key))labels.set(key,[]);
      labels.get(key).push(h);
    }
  }
  for(const ids of seen.values())if(ids.length>1)issues.push({id:'line-'+ids[0],kind:'线段投影重合',
    reason:'同层 '+ids.length+' 条直线的平面端点相同。请核对是否重复绘制。',handles:ids});
  for(const [key,ids] of labels)if(ids.length>1){
    const text=JSON.parse(key)[1],p=sheet.rows.get(ids[0]).box;
    const overlap=ids.every(h=>sheet.rows.get(h).box.every((v,i)=>v===p[i]));
    issues.push({id:'label-'+ids[0],kind:overlap?'文字投影重合':'同名文字',info:!overlap,
      reason:'“'+text.slice(0,45)+'” 出现 '+ids.length+' 次。'+(overlap?'请核对是否叠印。':'可逐个查看位置，同名可能是正常设计。'),handles:ids});
  }
  issues.sort((a,b)=>Number(!!a.info)-Number(!!b.info));
  function search(query){
    const q=query.trim().toUpperCase();
    return objects.filter(o=>q.startsWith('#')?o.h===q.slice(1):[o.title,o.layer,o.type].some(v=>v.toUpperCase().includes(q)));
  }
  return {issues,objects,search};
}
async function studioTools(api,badge){
  const string={type:'string',minLength:1,maxLength:256};
  const tools=[
    ['get_review_state','Read the current drawing, layout, zoom, selected handles and issue. Set readCad to also check AutoCAD selection.',{readCad:{type:'boolean'}},[],api.state],
    ['list_issues','List potential overlaps and repeated labels in this drawing. Informational results are not errors.',{},[],api.list],
    ['find_objects','Find visible labels, blocks, layers or #HANDLE. Multiple matches require user disambiguation.',{query:string},['query'],api.search],
    ['focus_issue','Highlight an issue by id in the webpage. Does not change CAD.',{id:string},['id'],api.issue],
    ['focus_object','Zoom to a visible handle in this webpage. Optionally require a matching drawing and layout. Does not change CAD.',{handle:string,drawing:string,layout:string},['handle'],api.object],
    ['show_cad_view','Display the active AutoCAD native preview in the sidebar. Return its status, never the image or drawing contents.',{},[],api.native],
    ['show_drawing','Return the preview to the full drawing and clear webpage selection.',{},[],api.fit]
  ];
  try{
    const mc=document.modelContext?.registerTool?document.modelContext:navigator.modelContext;
    const tm=mc?.registerTool?null:window.toolManager;
    if(!tm?.registerTool&&!mc?.registerTool)return;
    for(const [name,description,properties,required,run] of tools){
      const inputSchema={type:'object',properties,required,additionalProperties:false};
      const execute=async(args={})=>{
        if(!args||typeof args!=='object'||Array.isArray(args)||required.some(k=>!(k in args))||
          Object.keys(args).some(k=>!Object.hasOwn(properties,k)||typeof args[k]!==properties[k].type||
            (typeof args[k]==='string'&&(!args[k].trim()||args[k].length>256))))return {ok:false,code:'invalid_input'};
        return run(args);
      };
      if(tm?.registerTool)await tm.registerTool({name,naturalLanguageProperties:{description,inputSchema},execute});
      else await mc.registerTool({name,description,inputSchema,annotations:{readOnlyHint:true},
        execute:async args=>({content:[{type:'text',text:JSON.stringify(await execute(args))}]})});
    }
    badge.textContent='WebMCP 已就绪';
  }catch{badge.textContent='WebMCP 未完全接入';}
}
function startStudio(model){
  const sheet=[...model.sheets.values()][0],drawing=sheet.doc.name,layout=model.raw.code;
  const {issues,objects,search}=studioIndex(sheet),review=issues.filter(i=>!i.info).length;
  const header=document.querySelector('.mast'),nav=by('work').querySelector('nav'),side=by('work').querySelector('aside');
  document.body.classList.add('studio');
  document.title=drawing+' · PlotNib Studio';
  header.querySelector('h1').textContent='图纸快查';
  const conn=header.querySelector('.offline'),badge=el('span','studioBadge','网页操作');
  conn.textContent='本机快照';header.append(badge);
  by('export').hidden=by('giveAI').hidden=by('compare').hidden=true;
  by('title').textContent=drawing;by('title').title=drawing;
  by('ver').textContent=layout==='Model'?'模型':layout;
  const statusText=el('span','studioContext'),reset=button('全图',()=>fit(),'','Scan');
  const nativeImage=el('img'),nativePane=el('div','cadImage'),note=el('span','cadHint');
  const refresh=button('刷新',()=>showNative(true),'','Locate'),switcher=el('div','studioModes');
  const showReal=button('CAD 原图',()=>showNative(true)),showIndex=button('图元快查',()=>setMode(false));
  const nativeStatus=el('span','nativeStatus');
  switcher.append(showReal,showIndex);header.querySelector('h1').replaceWith(switcher);
  nativeImage.alt='由 AutoCAD 生成的当前视图';nativeImage.draggable=false;nativeImage.hidden=true;
  nativePane.hidden=true;nativePane.append(nativeImage,note);
  let native=false,waiting=false,stamp='',lastError='',scale=1,tx=0,ty=0,drag=null,sequence=0;
  document.querySelector('.status').replaceChildren(statusText,reset);
  by('viewer').setAttribute('aria-label','图纸预览');
  const input=el('input');input.type='search';input.placeholder='文字、图层或 #编号';input.maxLength=256;
  input.setAttribute('aria-label','查找图元');
  const results=el('div','studioList'),summary=el('div','studioSummary'),more=el('div','studioMore');
  nav.setAttribute('aria-label','检查结果');
  nav.replaceChildren(input,summary,results,more);
  const back=button('上一处',()=>step(-1)),forward=button('下一处',()=>step(1)),pager=el('div','studioPager');
  pager.append(back,forward);
  const detail=el('section','studioDetail'),message=el('p','studioMessage'),cad=el('div','studioCad');
  const locate=button('在 CAD 中定位',()=>sync(true),'primary','Crosshair'),read=button('读取 CAD 选择',()=>sync(false));
  message.setAttribute('role','status');
  cad.append(locate,read,message);
  side.setAttribute('aria-label','当前对象');
  side.replaceChildren(detail,cad);
  const frame=el('div','surface active'),canvas=el('canvas');
  canvas.tabIndex=0;canvas.setAttribute('aria-label','点选对象，滚轮缩放，拖动平移，双击显示全图');
  frame.append(canvas,nativePane);by('surfaces').replaceChildren(frame);
  by('work').hidden=false;by('loading').hidden=true;
  let current=null,index=-1,shown=[],busy=false,revision=0,limit=50,programmatic=false;
  const view=new SetCanvas(canvas,op=>{
    if(op==='paint'&&!native)by('zoom').textContent=view.percent()+'%';
    if(op==='select'&&!programmatic){
      current=null;message.textContent='';renderDetail();
      history.replaceState(null,'',location.pathname+(view.selected.size===1?'#handle='+[...view.selected][0]:''));
    }
  });
  view.mount(sheet);view.fit();
  function transform(){
    const limX=nativePane.clientWidth*(scale-1)/2,limY=nativePane.clientHeight*(scale-1)/2;
    tx=Math.max(-limX,Math.min(limX,tx));ty=Math.max(-limY,Math.min(limY,ty));
    nativeImage.style.transform='translate('+tx+'px,'+ty+'px) scale('+scale+')';
    if(native)by('zoom').textContent=Math.round(scale*100)+'%';
  }
  function zoom(k,x=0,y=0){
    if(!native){view.zoom(k);return;}
    const old=scale;scale=Math.min(12,Math.max(1,scale*k));tx=x+(tx-x)*scale/old;ty=y+(ty-y)*scale/old;transform();
  }
  function resetImage(){scale=1;tx=ty=0;transform();}
  nativePane.onwheel=e=>{
    e.preventDefault();const b=nativePane.getBoundingClientRect();
    zoom(e.deltaY>0?.84:1.2,e.clientX-b.left-b.width/2,e.clientY-b.top-b.height/2);
  };
  nativePane.onpointerdown=e=>{nativePane.setPointerCapture(e.pointerId);drag=[e.clientX-tx,e.clientY-ty];};
  nativePane.onpointermove=e=>{if(drag){tx=e.clientX-drag[0];ty=e.clientY-drag[1];transform();}};
  nativePane.onlostpointercapture=()=>{drag=null;};nativePane.ondblclick=resetImage;
  by('minus').onclick=()=>zoom(1/1.35);by('plus').onclick=()=>zoom(1.35);
  by('fit').onclick=()=>native?resetImage():fit();
  const identity=()=>({drawing,layout,selection:[...view.selected],zoom:native?Math.round(scale*100):view.percent(),issue:current?.id||null,
    display:native?'cad':'vector',frame:native?stamp||null:null,frameError:native?lastError||null:null});
  const fail=(code,why)=>{message.textContent=why;return {ok:false,code,message:why,...identity()};};
  const state=()=>({ok:true,...identity(),snapshot:model.raw.project,visible:objects.length,incomplete:sheet.doc.incomplete||0,issues:issues.length});
  function setMode(real){
    native=real;nativePane.hidden=!real;
    showReal.setAttribute('aria-pressed',String(real));showIndex.setAttribute('aria-pressed',String(!real));
    canvas.style.visibility=real?'hidden':'visible';
    document.querySelector('.status').replaceChildren(...(real?[nativeStatus,refresh]:[statusText,reset]));
    if(!real){by('zoom').textContent=view.percent()+'%';view.request();}
    else transform();
  }
  async function showNative(force=false){
    if(waiting){if(force)setMode(true);return {...state(),ok:false,code:'pending'};}
    if(force){setMode(true);resetImage();}
    if(!native||document.hidden||busy&&!force)return state();
    waiting=true;const serial=sequence;
    if(!stamp){note.hidden=false;note.textContent='正在读取 AutoCAD 视图…';}
    try{
      const r=await post('frame',force?{}:{'X-PlotNib-Frame':stamp});
      if(serial!==sequence)return state();
      if(!r.ok){
        lastError=r.code;nativeStatus.textContent='更新暂停';
        if(r.code==='small_view'&&stamp){
          nativeStatus.textContent='保留上次画面 · 请恢复 CAD 窗口';
          note.hidden=true;
        }else if(r.code!=='busy'||!stamp){
          nativeImage.hidden=true;stamp='';note.hidden=false;note.textContent=r.message;
        }
        return {...state(),ok:false,code:r.code};
      }
      if(r.image){
        const src='data:image/png;base64,'+r.image,img=new Image();img.src=src;await img.decode();
        if(serial!==sequence)return state();
        nativeImage.src=src;nativeImage.hidden=false;stamp=r.stamp;resetImage();
      }
      lastError='';note.hidden=true;
      nativeStatus.textContent='跟随 CAD 视图 · '+nativeImage.naturalWidth+' × '+nativeImage.naturalHeight;
      return state();
    }catch{
      lastError='offline';nativeStatus.textContent='同步中断';note.hidden=false;
      note.textContent='无法更新视图，请在 CAD 重新运行 PLOTNIB。';
      nativeImage.hidden=true;stamp='';return {...state(),ok:false,code:lastError};
    }finally{waiting=false;}
  }
  function renderDetail(){
    revision++;
    const rows=view.selectedRows(),first=rows[0],n=rows.length;
    statusText.textContent=(n?'已选 '+n+' 个  ·  #'+first.h:objects.length+' 个可见图元')+'  ·  '+(sheet.doc.unit==='Millimeters'?'毫米':sheet.doc.unit);
    locate.disabled=busy||n!==1;read.disabled=busy;
    detail.replaceChildren(el('span','studioKicker',current?(current.info?'提示':'待核对'):'当前选择'),
      el('h2','',current?.kind||(n===1?'图元 #'+first.h:n?n+' 个图元':'浏览全图')));
    if(!n)detail.append(el('p','',objects.length?'在 CAD 中缩放，原图会跟随更新。点选检查项，或切到图元快查再选对象。':'当前空间没有可检索的图元，请查看 CAD 原图。'));
    if(n){
      const ids=el('div','studioIds');
      for(const row of rows.slice(0,32)){
        const item=button('#'+row.h,()=>select([row.h],null),'studioHandle');
        item.title=row.type+' · '+row.layer;ids.append(item);
      }
      detail.append(ids);
      if(n>1)detail.append(el('p','studioLayer','点选编号后可在 CAD 中定位。'));
      else{
        detail.append(el('p','studioLayer',first.type+' · 图层 '+first.layer));
        if(first.text||first.block)detail.append(el('p','studioText',(first.text||first.block).slice(0,256)));
      }
    }
    if(current)detail.append(el('p','',current.reason));
    if(n>32)detail.append(el('p','','仅列出前 32 个，请搜索编号查看其他对象。'));
    if(layout!=='Model')detail.append(el('p','studioHint','图元快查只检索图纸空间。查看视口内容请切到 CAD 原图。'));
    if(sheet.doc.incomplete)detail.append(el('p','studioHint',sheet.doc.incomplete+' 个对象预览不完整，请在 CAD 核对。'));
    detail.scrollTop=0;
    for(const b of results.children)b.setAttribute('aria-current',String(current?b.dataset.id===current.id:n===1&&b.dataset.id===first.h));
  }
  function select(ids,issue,remember=true){
    if(!ids.length||!ids.every(h=>sheet.visible(sheet.rows.get(h))))return fail('not_found','当前布局中找不到可见的目标。');
    setMode(false);
    current=issue;message.textContent='';programmatic=true;
    try{view.select(ids);}finally{programmatic=false;}
    // Keep room context even for a small label. Full-sheet extents bound the padding.
    const [x,y,u,v]=merge(view.selectedRows()),b=view.extents;
    const pad=Math.max(Math.max(u-x,v-y)*.38,Math.max(b[2]-b[0],b[3]-b[1])*.065,1e-6);
    view.fit([{box:[x-pad,y-pad,u+pad,v+pad]}]);renderDetail();
    if(remember)history.replaceState(null,'',location.pathname+(issue?'#issue='+issue.id:ids.length===1?'#handle='+ids[0]:''));
    if(matchMedia('(max-width:740px)').matches)by('viewer').scrollIntoView({block:'start'});
    return state();
  }
  function fit(){
    setMode(false);view.select([]);view.fit();return state();
  }
  function choose(i){
    if(!shown[i])return fail('not_found','没有这个检查结果。');
    index=i;const it=shown[i];
    if(i>=limit){limit=i+1;renderList();}
    results.children[i]?.scrollIntoView({block:'nearest'});
    return it.id?select(it.handles,it):select([it.h],null);
  }
  function step(n){if(shown.length)choose(index<0?0:(index+n+shown.length)%shown.length);}
  function renderList(){
    const q=input.value.trim();
    shown=q?search(q):issues;results.replaceChildren();more.replaceChildren();
    summary.textContent=q?'找到 '+shown.length+' 个对象':review+' 项待核对  ·  '+(issues.length-review)+' 条提示';
    if(!shown.length)results.append(el('p','studioEmpty',q?'没有匹配对象。请核对图层或编号。':'未发现同层线段重合或同名文字。可直接搜索图元。'));
    shown.slice(0,limit).forEach((it,i)=>{
      const b=button('',()=>choose(i),'studioResult');b.dataset.id=it.id||it.h;
      const dot=el('span',it.id&&!it.info?'warn':'info',it.id?String(i+1).padStart(2,'0'):'#'+it.h);
      b.append(dot,el('strong','',it.kind||it.title),el('span','studioDesc',it.reason||it.layer+' · '+it.type));
      results.append(b);
    });
    if(shown.length>limit)more.append(button('显示更多',()=>{limit+=50;renderList();}));
    if(shown.length>1)more.append(pager);
  }
  input.oninput=()=>{index=-1;limit=50;renderList();};
  input.onkeydown=e=>{
    if(e.key==='Enter'&&shown.length===1)choose(0);
    if(e.key==='Escape'){input.value='';input.oninput();}
  };
  async function post(route,extra={}){
    const r=await fetch(route,{method:'POST',headers:{'X-PlotNib':'studio',...extra},signal:AbortSignal.timeout(10500)});
    if(!r.ok)throw Error('offline');return r.json();
  }
  async function cadState(){
    try{return await post('state');}catch{return {ok:false,code:'offline',message:'未连接到当前窗口，请在 CAD 重新运行 PLOTNIB。'};}
  }
  async function sync(toCad){
    if(busy||toCad&&view.selected.size!==1)return;
    const serial=revision,h=[...view.selected][0];
    busy=true;read.disabled=locate.disabled=true;message.textContent='正在核对 CAD…';
    try{
      const r=await (toCad?post('locate/'+h):cadState());
      if(serial!==revision)return;
      if(!r.ok)message.textContent=r.message;
      else if(toCad){message.textContent='CAD 已定位到 #'+h+'。';sequence++;stamp='';await showNative(true);}
      else if(!r.selection?.length)message.textContent='CAD 中没有可见选择。';
      else select(r.selection,null);
    }catch{message.textContent='连接已断开，请在 CAD 重新运行 PLOTNIB。';}
    finally{busy=false;read.disabled=false;locate.disabled=view.selected.size!==1;}
  }
  function showIssue(id){
    const i=issues.findIndex(it=>it.id===id);
    if(i<0)return fail('not_found','未找到这项检查结果。');
    input.value='';input.oninput();return choose(i);
  }
  function showObject({drawing:name,layout:tab,handle}){
    if(name!==undefined&&name!==drawing||tab!==undefined&&tab!==layout)return fail('wrong_target','图名或布局不同，未切换选择。');
    return select([handle.toUpperCase().replace(/^#/,'')],null);
  }
  function fromLink(){
    const p=new URLSearchParams(location.hash.slice(1));
    if(!location.hash)return;
    if([...p].length!==1)return fail('invalid_link','链接中的目标不唯一。');
    if(p.has('issue'))return showIssue(p.get('issue'));
    if(p.has('handle'))return showObject({handle:p.get('handle')});
    return fail('invalid_link','链接未指定有效目标。');
  }
  renderList();renderDetail();setMode(false);
  if(location.hash)fromLink();else showNative(true);
  window.addEventListener('hashchange',fromLink);
  setInterval(()=>{if(native&&!document.hidden&&!busy&&!waiting)showNative();},1600);
  document.addEventListener('visibilitychange',()=>{if(native&&!document.hidden)showNative();});
  const heartbeat=async()=>{
    if(document.hidden)return;
    try{
      const r=await post('visible');
      if(conn.textContent!=='本机连接正常')conn.textContent='本机连接正常';
      if(r.selection?.length)select(r.selection,null);
    }
    catch{conn.textContent='已断开 · 只读快照';}
  };
  heartbeat();setInterval(heartbeat,3000);
  studioTools({
    state:async({readCad})=>readCad?{...state(),cad:await cadState()}:state(),
    list:()=>({total:issues.length,issues:issues.slice(0,100).map(i=>({...i,handles:i.handles.slice(0,32)}))}),
    search:({query})=>{const matches=search(query);return {total:matches.length,matches:matches.slice(0,50)};},
    issue:({id})=>showIssue(id),object:showObject,fit,native:()=>showNative(true)
  },badge);
}
