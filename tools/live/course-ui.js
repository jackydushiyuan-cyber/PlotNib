// Room choices are produced by the same project service as the drawing handoff.
function courseStart(s){
  const card=div('courseStart'),intro=div();
  intro.append(node('h2','房屋建筑学 · 五图课设'),node('p','七跨五层办公楼。按任务书选截面，比较布局，保留手改要求。'));
  const start=btn('使用房建五图',()=>{
    if(!dirty||confirm('切换为房建五图？已录入的规范库候选会保留，未确认的输入会丢失。'))send({action:'course'})
  },'next');
  start.id='courseStart';card.append(intro,start);form.append(card)
}
function courseCanvas(m,large=false){
  const view=node('canvas','',''+(large?'large':''));
  view.width=1360;view.height=736;
  view.setAttribute('role','img');
  view.setAttribute('aria-label','首层分区、工位、入口、临街窗和屋面定位示意');
  const c=view.getContext('2d'),w=m.x.at(-1),h=m.y.at(-1);
  const X=x=>34+x*1292/w,Y=y=>555-y*1292/w;
  function box(x,y,r,t,fill,stroke){
    if(fill){c.fillStyle=fill;c.fillRect(X(x),Y(t),X(r)-X(x),Y(y)-Y(t))}
    if(stroke){c.strokeStyle=stroke;c.lineWidth=3;c.strokeRect(X(x),Y(t),X(r)-X(x),Y(y)-Y(t))}
  }
  box(0,0,w,h,'#fff','#132d4c');
  for(const room of m.rooms){
    const [a,b,u,v]=room.box,name=room.name;
    const color=/楼梯|门厅/.test(name)?'#d3e2ff':/卫生|茶水/.test(name)?'#d8efe9':/办公室/.test(name)?'#f9fcff':'#e4ecf8';
    box(a,b,u,v,color,'#48617f')
  }
  for(const d of m.desks)box(...d,'#829ab7','#69809f');
  c.font='500 32px "Noto Sans SC","Noto Sans CJK SC","Source Han Sans SC","思源黑体","Microsoft YaHei", sans-serif';c.textBaseline='middle';c.textAlign='center';
  for(const room of m.rooms){
    const [a,b,u,v]=room.box,name=room.name;
    c.fillStyle='#193754';c.fillText(name.replace('卫生间','卫').replace('办公室','办公'),X((a+u)/2),Y(room.label[1]),(u-a)*.026)
  }
  for(const d of m.front)if(d.ground)box(d.x-d.width/2,-100,d.x+d.width/2,100,'#1961c7','#1961c7');
  const side=m.ramp==='west'?-1:1;
  box(w/2-3100,-3200,w/2+3100,0,'#cedeff','#2355ab');
  const end=w/2+side*3100;
  box(end,-3200,end+side*6900,-1350,'#e3ebff','#2355ab');
  c.fillStyle='#2355ab';c.fillText(side<0?'→':'←',X(end+side*3000),Y(-2250));
  const [x,y,r,t]=m.hatch;
  box(x,y,x+r,y+t,'#ffecce','#bd6c08');
  for(const px of m.pipes){
    for(const py of [h,0]){
      c.beginPath();c.arc(X(px),Y(py),8,0,2*Math.PI);c.fillStyle='#137263';c.fill()
    }
  }
  for(const xx of m.x)box(xx-90,-100,xx+90,100,'#1c334a',null);
  c.fillStyle='#5b7391';c.font='30px "Noto Sans SC","Noto Sans CJK SC","Source Han Sans SC","思源黑体","Microsoft YaHei", sans-serif';
  for(let j=1;j<m.x.length;j++)c.fillText(String(m.x[j]-m.x[j-1]),X((m.x[j]+m.x[j-1])/2),706);
  return view
}
function courseDiff(s,v,changes){
  return s.course.fields.filter(f=>!changes||changes.includes(f.key)).map(f=>f.choices[v[f.key]]).join(' · ')
}
function courseControls(s,grid,getAnswers){
  const section=div('study'),head=div('heading'),body=div('fieldset'),tools=div('rowtools'),out=div('candidates');
  const info=small('先在上方选择学号尾号分组。');info.className='tip';info.setAttribute('role','status');
  const prev=s.previous,fields=s.course.fields,keys=fields.map(f=>f.key);
  const settings={base:{...(prev?.values||s.course.base)},locks:[...(prev?.locks||[])],batch:0,
    scope:[...(prev?.scope||keys)],seed:prev?.seed||s.course.seed,strength:prev?.strength||'balanced'};
  let pick=0,round=0,ready=false,controls=[],selected=null;
  head.append(node('h2','比较方案'),pill('结构尺寸固定','good'));
  section.append(head,node('p','勾选允许变化的部分。锁定后，换一批也会保留。选择方案后可用它接着推敲。'),body,tools,info,out);
  section.id='courseControls';form.append(section);
  const strength=node('select'),seed=node('input');
  seed.id='courseSeed';seed.type='text';seed.value=settings.seed;seed.maxLength=48;seed.required=true;
  for(const [key,t] of [['small','微调一项'],['balanced','调整两三项'],['wide','多项联动']])strength.add(new Option(t,key));
  strength.value=settings.strength;
  function stale(){
    round++;pick=0;ready=false;selected=null;settings.batch=0;carry.disabled=zoom.disabled=again.disabled=true;out.replaceChildren();changed();
    info.textContent='设置已变更。请点“比较方案”查看本轮结果。';
    if($('next'))$('next').disabled=true
  }
  function reflect(){
    for(const [key,lock,cb,sel,tile] of controls){
      const locked=settings.locks.includes(key);
      lock.setAttribute('aria-pressed',String(locked));lock.textContent=locked?'已锁定':'锁定';
      tile.classList.toggle('locked',locked);cb.disabled=sel.disabled=locked;
      cb.checked=settings.scope.includes(key)&&!locked;sel.value=settings.base[key]
    }
  }
  for(const f of fields){
    const k=f.key,tile=div('control'),include=node('label'),cb=node('input'),sel=node('select');
    cb.type='checkbox';cb.dataset.scope=k;
    cb.onchange=()=>{settings.scope=cb.checked?[...settings.scope,k]:settings.scope.filter(v=>v!==k);stale()};
    include.append(cb,document.createTextNode(f.label));
    const lock=btn('',()=>{
      settings.locks=settings.locks.includes(k)?settings.locks.filter(v=>v!==k):[...settings.locks,k];
      reflect();stale()
    });
    lock.dataset.lock=k;lock.setAttribute('aria-label','切换锁定'+f.label);
    for(const [v,label] of Object.entries(f.choices))sel.add(new Option(label,v));
    sel.dataset.value=k;sel.setAttribute('aria-label',f.label+'当前选项');
    sel.onchange=()=>{settings.base[k]=sel.value;stale()};
    controls.push([k,lock,cb,sel,tile]);tile.append(include,lock,sel);body.append(tile)
  }
  reflect();
  seed.oninput=strength.onchange=stale;
  seed.onkeydown=e=>{if(e.key==='Enter'){e.preventDefault();compare(false)}};
  grid.addEventListener('input',stale);
  grid.addEventListener('change',e=>{if(e.target.name==='f-parity')compare(false,prev?0:1)});
  for(const [t,el] of [['变化幅度',strength],['种子 · 可复现',seed]]){
    const lab=node('label',t);lab.append(el);tools.append(lab)
  }
  const run=btn('比较方案',()=>compare(false),'next'),again=btn('换一批',()=>compare(true));
  const fresh=btn('新种子',()=>{
    remember();seed.value=crypto.getRandomValues(new Uint32Array(1))[0].toString(16).padStart(8,'0');
    stale();compare(false,1)
  });
  run.id='compareCourse';again.id='rerollCourse';fresh.id='newCourseSeed';again.disabled=true;
  const carry=btn('以所选为起点',()=>{
    if(!selected)return;
    remember();
    settings.base={...selected.values};reflect();stale();compare(false)
  });
  carry.id='carryCourse';carry.disabled=true;
  const undo=btn('撤回换方案',()=>{
    const prior=recent.pop();
    if(!prior)return;
    Object.assign(settings,prior.cfg);
    seed.value=settings.seed;strength.value=settings.strength;reflect();stale();settings.batch=prior.cfg.batch;compare(false,prior.index)
  });
  const recent=[];
  undo.id='undoCourse';undo.disabled=true;
  function remember(){
    if(!ready)return;
    recent.push({cfg:structuredClone(settings),index:pick});
    if(recent.length>200)recent.shift()
  }
  const zoom=btn('放大所选',()=>{
    if(!ready||!selected)return;
    const win=node('dialog','','planZoom'),wrap=div('widePlan'),bar=div('line between'),map=courseCanvas(selected,true);
    const caption=node('h2',pick?'备选 '+String.fromCharCode(64+pick):'基准方案');
    win.setAttribute('aria-label','查看所选平面');
    let big=innerWidth<720;
    const fit=btn('',()=>{big=!big;resize()});
    function resize(){fit.textContent=big?'适应窗口':'放大图面';map.classList.toggle('expanded',big)}
    const close=btn('关闭',()=>win.close());
    bar.append(caption,fit,close);wrap.append(map);resize();
    win.append(bar,wrap,node('p',courseDiff(s,selected.values)));
    win.addEventListener('close',()=>win.remove(),{once:true});
    document.body.append(win);win.showModal()
  });
  zoom.id='zoomCourse';zoom.disabled=true;
  tools.append(run,again,fresh,carry,undo,zoom);
  const reset=btn('还原课设基准',()=>{
    remember();
    for(const k of keys)if(!settings.locks.includes(k))settings.base[k]=s.course.base[k];
    reflect();stale();compare(false)
  });tools.append(reset);
  async function compare(shuffle,indexToRestore=0){
    let answers;
    try{answers=getAnswers().answers}catch{info.textContent='请先完成上面的参数选择。';return}
    if(answers.parity==='unset'){
      info.textContent='先核实任务书，选择单号或双号。';grid.querySelector('input')?.focus();return
    }
    if(shuffle){if(!ready||again.disabled)return;remember();settings.batch++;changed()}
    settings.seed=seed.value.trim();settings.strength=strength.value;
    const nonce=++round;
    ready=false;again.disabled=carry.disabled=zoom.disabled=true;undo.disabled=!recent.length;out.replaceChildren();info.textContent='正在核对工位、门窗和雨水管…';
    if($('next'))$('next').disabled=true;
    try{
      const {cards,components:c,total,remaining}=await request({action:'variants',revision:s.revision,answers,settings});
      if(nonce!==round||state!==s)return;
      out.replaceChildren();
      const buttons=[];
      function select(index){
        pick=index;selected=cards[pick];carry.disabled=index===0;zoom.disabled=false;
        buttons.forEach((b,j)=>{
          b.setAttribute('aria-pressed',String(j===pick));
          b.querySelector('.pill').textContent=j===pick?'已选':'选用'
        })
      }
      for(const [i,m] of cards.entries()){
        const b=btn('',()=>{select(i);changed()},'option'),top=div('line between');
        b.dataset.candidate=i;b.dataset.variant=m.id;buttons.push(b);
        top.append(node('strong',i?'备选 '+String.fromCharCode(64+i):'基准方案'),pill('选用','good'));
        const changes=keys.filter(k=>m.values[k]!==settings.base[k]);
        b.append(top,courseCanvas(m),small(courseDiff(s,m.values,i?changes:null)));
        out.append(b)
      }
      ready=true;select(shuffle&&cards.length>1?1:indexToRestore<cards.length?indexToRestore:0);$('next').disabled=false;
      again.disabled=remaining===0;
      const result=total===0?'没有其他可选组合。':('第 '+(settings.batch+1)+' 批，共 '+total+' 个备选。'+
        (remaining?'还有 '+remaining+' 个未看，换一批不会重复。':'本轮已全部列出。'));
      info.textContent='柱 '+c.column.join('×')+'，主梁 '+c.beam.join('×')+'，板厚 '+c.slab+' mm。'+result+
        ' 蓝色为入口和窗，橙框为上人孔，绿点为雨水口。仅作平面定位示意。'
    }catch(err){if(nonce===round&&state===s){info.textContent=err.message;out.replaceChildren()}}
  }
  read=()=>{
    if(!ready)throw Error('请先比较并核实本轮方案。');
    return {...getAnswers(),settings,pick}
  };
  queueMicrotask(()=>{if(state===s){$('next').disabled=true;if(prev)compare(false)}})
}
function courseStatus(s){
  const intro=div('study');
  if(s.stage===0){
    intro.append(node('h2','房建五图已启用'),node('p','先核对任务书和课堂记录，再查适用规范。可保留待核项继续试排。'));
    form.append(intro)
  }
  if(!s.picked)return;
  const details=node('details'),top=div('heading');
  const locked=s.course.fields.filter(f=>s.picked.locks.includes(f.key)).map(f=>f.label).join('、');
  top.append(node('h2','已选方案'),pill('种子 '+s.picked.seed+' · 第 '+((s.picked.batch||0)+1)+' 批','good'));
  intro.append(top,node('p',courseDiff(s,s.picked.values)));
  if(locked)intro.append(small('保留 '+locked));
  details.append(node('summary','查看定位和绘图要求'),courseCanvas(s.preview,true));
  for(const h of s.drawingTasks){
    const item=node('details'),ul=node('ul');
    for(const t of h.tasks)ul.append(node('li',t));
    item.append(node('summary',h.no+'　'+h.name+'　'+h.scale),ul);details.append(item)
  }
  const list=node('ul');for(const t of s.commonChecks)list.append(node('li',t));details.append(list);
  if(s.corrections?.length){
    details.append(node('h3','历次退改'));
    for(const r of s.corrections)details.append(node('p','v'+r.revision+'　'+r.note))
  }
  details.append(node('p','需要单独核对的工程问题　'+s.safetyChecks.join('、')));
  intro.append(details);
  if(s.stage===2){
    const t=node('details');t.append(node('summary','查看效果图要求'),node('p',s.imagePrompt));intro.append(t)
  }
  if(s.stage===3){
    const dl=div('line dl'),help=div('metaBox','天正优先。先预检建筑与结构，分别在新图生成。兼容草图用于普通 CAD 试排。');
    const title=node('details'),items=div('titleFields'),fields={};
    title.append(node('summary','填写本次草图的图签（选填）'),node('p','仅写入下载的兼容草图。此页刷新后清空，空项可在 CAD 里双击图签补齐。'));
    for(const [key,text] of Object.entries({PROJECT:'项目题名',COURSE:'学校和课程',COLLEGE:'学院',MAJOR:'专业',
      STUDENT:'姓名',STUDENT_ID:'学号',TEACHER:'指导教师',YEAR:'学年',TERM:'学期'})){
      const label=node('label',text),input=node('input');
      input.type='text';input.maxLength=['PROJECT','COURSE'].includes(key)?24:14;
      input.autocomplete='off';input.dataset.title=key;
      if(key==='PROJECT')input.placeholder='五层行政服务办公楼设计';
      if(key==='COURSE')input.placeholder='房屋建筑学课程设计';
      fields[key]=input;label.append(input);items.append(label)
    }
    title.append(items);
    for(const [key,label] of [['plan','五图任务单'],['architecture','天正墙和门窗'],['structure','天正梁柱'],['draft','CAD 兼容草图']]){
      const b=btn(label,async()=>{
        try{
          const args={action:'course-plan',kind:key,revision:s.revision};
          if(key==='draft')args.title=Object.fromEntries(Object.entries(fields).map(([k,e])=>[k,e.value.trim()]).filter(a=>a[1]));
          const data=await request(args);
          if(state!==s)return;
          const url=URL.createObjectURL(new Blob([JSON.stringify(data)],{type:'application/json'})),a=node('a');
          a.href=url;a.download='course-'+s.picked.id+'-'+key+'.json';a.click();setTimeout(()=>URL.revokeObjectURL(url),30000);
          if(key==='draft')help.textContent='在 AutoCAD 输入 DWGCOURSE。先选下载的 JSON，可指定同类旧图复用图块。选择独立目录生成后再登记和核查。'
        }catch(err){message(err.message,'bad',true)}
      });
      b.dataset.export=key;dl.append(b)
    }
    intro.append(title,dl,help)
  }
  if(s.reservedSheets?.length)intro.append(node('p','本轮保留原文件　'+s.reservedSheets.map(r=>r.name.slice(0,5)).join('、')));
  if(s.replaced)intro.append(node('p',s.replaced.length?'本轮实际变化　'+s.replaced.join('、'):'尚未发现文件变化，请核对是否登记了修改后版本。'));
  if(s.courseChecks){
    const summary=s.courseChecks.summary;
    const report=node('details');
    report.append(node('summary','AutoCAD 实测　'+['通过','待核','未通过'].map(k=>k+' '+(summary[k]||0)).join('　')));
    for(const row of s.courseChecks.rows)report.append(div('terms',row.status+'　'+row.title),small(row.evidence));
    intro.append(report)
  }
  if(s.packageCheck){
    const info=node('details');info.append(node('summary','已比对五张 DWG 和合订 PDF。'+s.packageCheck.pdf));
    for(const f of s.packageCheck.members)info.append(div('terms',f.name),div('tag',f.sha256));
    intro.append(info)
  }
  form.append(intro)
}
function courseScope(s){
  const card=node('details','','study limits'),choices=[];
  card.append(node('summary','只改指定图纸'),node('p','退回给助手前，勾选允许修改的图纸。未勾选的原文件必须保持一致。'));
  for(const f of s.reports.cad){
    const label=node('label'),check=node('input');check.type='checkbox';check.checked=true;check.dataset.sheet=f.name;
    label.append(check,document.createTextNode(f.name));card.append(label);choices.push(check)
  }
  form.append(card);
  return ()=>choices.filter(c=>c.checked).map(c=>c.dataset.sheet)
}
