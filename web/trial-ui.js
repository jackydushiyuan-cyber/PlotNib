// The trial stays in this tab until downloaded. No file paths or CAD actions.
class TrialPanel {
  constructor(app){
    this.app=app;
    this.base=null;
    this.rows=[];
    this.title='多图调整';
    this.revision=0;
  }
  open(){
    const p=this.app,$=p.$;
    p.dialog('多图试改',
      '<section class="trial" id="trial"><input hidden type="file" id="trFile" accept=".json">'+
      '<div id="trStart"><h3>从主稿导入基线</h3>'+
      '<p>在 CAD 中提交整套，输入 <code>DWGWTBASE</code>，选择需要改动的图纸。</p>'+
      '<button class="primary" id="trLoad">'+icon('FolderOpen')+'导入基线 JSON</button>'+
      '<p>接下来可以逐张添加修改方案，或核对一份已有的多图清单。</p></div>'+
      '<section id="trWork" hidden><div class="trbar"><strong id="trProject"></strong>'+
      '<button class="link" id="trReset">更换基线</button></div>'+
      '<div id="trConfirm" hidden><span>更换会清空本页的试改内容。</span>'+
      '<button class="light" id="trKeep">保留</button><button class="light" id="trClear">清空并更换</button></div>'+
      '<label>试改标题<input id="trTitle" maxlength="140" autocomplete="off"></label>'+
      '<div id="trAdd"><label>选择图纸<select id="trSheet"></select></label>'+
      '<div class="trbar"><button class="light" id="trSingle">'+icon('FileUp')+'导入单图方案</button>'+
      '<button class="light" id="trCurrent" hidden>加入当前预览</button>'+
      '<button class="link" id="trMulti">导入多图清单</button></div></div>'+
      '<p id="trNote"></p><div id="trRows"></div></section>'+
      '<div role="status" id="trMessage" hidden></div></section>',
      '<span id="trCount">仅在本机处理</span><button id="trDownload" disabled class="primary">'+icon('Download')+'下载试改清单</button>');
    const dialog=$('dialog');
    dialog.classList.add('trial-open');
    dialog.addEventListener('close',()=>{
      ++this.revision;
      if(!dialog.open)dialog.classList.remove('trial-open');
    },{once:true});
    const choose=mode=>{
      $('trFile').onchange=()=>{
        const f=$('trFile').files[0];
        if(f)this.load(f,mode,$('trSheet').value);
      };
      $('trFile').value='';
      $('trFile').click();
    };
    $('trLoad').onclick=()=>choose('base');
    $('trSingle').onclick=()=>choose('single');
    $('trMulti').onclick=()=>choose('batch');
    $('trReset').onclick=()=>{
      if(!this.rows.length)return choose('base');
      $('trConfirm').hidden=false;$('trKeep').focus();
    };
    $('trKeep').onclick=()=>{$('trConfirm').hidden=true;$('trReset').focus();};
    $('trClear').onclick=()=>{
      this.base=null;this.rows=[];this.title='多图调整';
      this.update();$('trLoad').focus();
    };
    $('trTitle').oninput=()=>{this.title=$('trTitle').value;this.count();};
    $('trSheet').onchange=()=>{this.message();this.available();};
    $('trCurrent').onclick=()=>this.attempt(()=>{
      must(this.isCurrent(),'当前单图预览与选中的图纸或基线不符。');
      this.append($('trSheet').value,JSON.stringify(p.plan.plan));
    });
    $('trDownload').onclick=()=>this.attempt(()=>{
      const raw=trialData.pack(this.base,this.title.trim(),this.rows);
      download('PlotNib-'+this.base.code+'-'+this.base.project.slice(0,8)+'.json',raw,'application/json;charset=utf-8');
      this.message('在 CAD 主稿中输入 DWGWTAPPLY，核对清单并创建独立副本。');
    });
    this.update();
  }
  isCurrent(){
    const p=this.app,sheet=p.$('trSheet').value;
    return !!(p.data&&p.plan&&p.data.name===sheet&&
      this.base?.drawings.some(d=>d.sheet===sheet&&d.base===p.plan.plan.base&&d.base===p.data.sha));
  }
  attempt(fn){
    try{fn();}catch(e){this.message(e.message||'操作未完成，已保留原清单。',true);}
  }
  message(text='',error=false){
    const box=this.app.$('trMessage');
    box.hidden=!text;box.textContent=text;box.classList.toggle('invalid',error);
    if(text)box.scrollIntoView({block:'nearest'});
  }
  async load(file,mode,sheet){
    const $=this.app.$,token=++this.revision;
    const active=()=>this.revision===token&&$('dialog').open&&$('trial');
    const controls=[...$('trial').querySelectorAll('select,button,input'),$('trDownload')];
    const enabled=controls.filter(b=>!b.disabled);
    enabled.forEach(b=>b.disabled=true);
    this.message('正在核对文件…');
    let source,problem;
    try{
      must(file.size>0&&file.size<=1048576&&/\.json$/i.test(file.name),'请选择不超过 1 MiB 的 JSON 文件。');
      const bytes=await file.arrayBuffer();
      try{source=new TextDecoder('utf-8',{fatal:true,ignoreBOM:true}).decode(bytes);}
      catch{throw Error('请保存为 UTF-8 格式后再导入。');}
    }catch(e){problem=e;}
    if(!active())return;
    enabled.forEach(b=>b.disabled=false);
    this.attempt(()=>{
      if(problem)throw problem;
      if(mode==='single')return this.append(sheet,source);
      must(!this.rows.length,'请先移除已添加的方案。');
      if(mode==='base'){
        const base=trialData.readBase(source);
        this.base=base;this.title='多图调整';
      }else{
        const batch=trialData.readTrial(source,this.base);
        const canonical=trialData.pack(this.base,batch.title,batch.drawings);
        this.rows=JSON.parse(canonical).drawings;this.title=batch.title;
      }
      this.update();
    });
  }
  append(sheet,text){
    const plan=trialData.readPlan(text,this.base,sheet);
    const rows=[...this.rows,{sheet,plan}];
    trialData.pack(this.base,this.title.trim(),rows);
    this.rows=rows;
    this.update();
    this.message('已加入 '+sheet+'。下载后在 CAD 中核对目标和几何。');
  }
  count(){
    const $=this.app.$;
    const n=this.rows.length,total=this.rows.reduce((v,r)=>v+r.plan.operations.length,0);
    $('trCount').textContent=this.base?n+' 张图，'+total+' 项操作':'仅在本机处理';
    $('trDownload').disabled=!n||!this.title.trim();
  }
  available(){
    const $=this.app.$;
    const current=this.isCurrent(),sheet=$('trSheet').value;
    $('trAdd').hidden=!sheet||this.rows.length>=32;
    $('trSingle').disabled=!sheet||this.rows.length>=32;
    $('trCurrent').hidden=!current||$('trSingle').disabled;
    $('trMulti').hidden=this.rows.length>0;
    $('trSheet').disabled=!sheet;
    $('trNote').textContent=!this.rows.length?'单图方案应与所选图纸的摘要一致。每张图只添加一次。':
      '展开图名可查看操作。图元、图层和实际效果仍需在 CAD 中验证。';
  }
  describe(op){
    const pos=a=>'('+a.join(', ')+')';
    const h='#'+op.handle,layer='    图层 '+op.layer;
    switch(op.op){
      case 'copy':case 'move':
        return (op.op==='copy'?'复制 ':'移动 ')+h+'    位移 '+pos(op.by)+' mm';
      case 'setText':return '修改文字 '+h+'    '+op.text;
      case 'setLayer':return '更换图层 '+h+'    '+op.layer;
      case 'line':return '直线    '+pos(op.a)+' → '+pos(op.b)+layer;
      case 'polyline':return (op.closed?'闭合':'开放')+'多段线    '+op.points.length+' 点'+layer+'\n   '+op.points.map(pos).join(' → ');
      case 'circle':return '圆    '+pos(op.center)+'    R '+op.radius+layer;
      case 'arc':return '圆弧    '+pos(op.center)+'    R '+op.radius+'    '+op.start+'° → '+op.end+'°'+layer;
      case 'text':return '文字    '+pos(op.at)+'    '+op.text+'    高 '+op.height+'    '+op.rotation+'°'+layer;
      case 'insert':return '插入块    '+op.block+'    '+pos(op.at)+'    比例 '+op.scale+'    '+op.rotation+'°'+layer;
      default:throw Error('操作类型不支持。');
    }
  }
  update(){
    const p=this.app,$=p.$,base=this.base;
    this.message();
    $('trStart').hidden=!!base;$('trWork').hidden=!base;$('trConfirm').hidden=true;
    $('trRows').replaceChildren();$('trSheet').replaceChildren();$('trTitle').value=this.title;
    this.count();
    if(!base)return;
    $('trProject').textContent=base.code+'   /   '+base.drawings.length+' 张基线图   /   '+base.project.slice(0,12);
    const chosen=new Set(this.rows.map(r=>r.sheet));
    for(const r of base.drawings){
      if(chosen.has(r.sheet))continue;
      const opt=new Option(r.sheet+'   ·   '+r.base.slice(0,12),r.sheet);
      if(p.data?.name===r.sheet&&p.data.sha===r.base)opt.selected=true;
      $('trSheet').append(opt);
    }
    if(!$('trSheet').options.length)$('trSheet').append(new Option('全部图纸已加入',''));
    for(const [index,{sheet,plan}] of this.rows.entries()){
      const row=document.createElement('div');row.className='trrow';
      const details=document.createElement('details'),heading=document.createElement('summary');
      heading.textContent=sheet+'   /   '+plan.operations.length+' 项';
      const description=document.createElement('p');description.textContent=plan.title;
      details.append(heading,description);
      const list=document.createElement('pre');details.append(list);
      list.textContent=plan.operations.map((o,i)=>(i+1)+'. '+this.describe(o)).join('\n');
      const remove=document.createElement('button');remove.className='link';remove.textContent='移除';
      remove.setAttribute('aria-label','移除 '+sheet);
      remove.onclick=()=>{this.rows.splice(index,1);this.update();$('trSheet').value=sheet;this.available();$('trSheet').focus();};
      row.append(details,remove);$('trRows').append(row);
    }
    this.available();
  }
}
