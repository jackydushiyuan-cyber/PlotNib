// A user can try dimensions without accepting an inferred rule. A recorded
// reference is never interpreted as a verified project by itself.
class OfficeRules {
  constructor(getWidth,applyWidth) {
    this.getWidth=getWidth;this.applyWidth=applyWidth;
    this.hint=byId('spec-hint');
    this.panel=byId('terms');
    this.list=byId('term-list');
    this.filter=byId('filter');
    this.decision=byId('decision');
    this.clear=byId('clear');
    this.filter.oninput=()=>this.showOptions();
    this.list.onchange=e=>{
      const box=e.target;if(!box.matches('[data-entry]'))return;
      const id=box.dataset.entry;
      if(box.checked)this.chosen.add(id);else this.chosen.delete(id);
      this.reference=null;
      this.refresh();this.summary();
    };
    this.clear.onclick=()=>{this.reset();notice('已移除规范参考，保留当前尺寸。');};
    this.reset();
  }
  reset(brief=null){
    this.data=null;
    this.reference=brief?.sourceSha256?{sha:brief.sourceSha256,ids:brief.entries.slice()}:null;
    this.chosen=new Set();
    this.filter.value='';
    this.panel.hidden=true;
    this.list.replaceChildren();this.decision.replaceChildren();
    this.clear.hidden=!this.reference;
    this.showIntro();
  }
  showIntro(){
    byId('import-spec').querySelector('span').textContent=this.data?'更换规范项目':'导入规范项目';
    if(!this.data){
      this.hint.textContent=this.reference?
        '参数附有来源 '+this.reference.sha.slice(0,12)+'，共 '+this.reference.ids.length+' 项。待核，请导入对应规范项目。':
        '可跳过。这里只参考已核实的窗宽条文。';
      return;
    }
    const all=this.data.terms.length;
    this.hint.textContent=this.data.spec.Project+'　'+(all?
      '勾选适用条件，优先级高的排在前面。':'未找到以 mm 表示的 window_width_mm 条目。');
  }
  load(data){
    const prior=this.reference;
    this.reset();this.data=data;
    let note='已载入规范项目。勾选条件可查看建议。';
    if(prior){
      if(prior.sha!==data.spec.ProjectSha256)note='来源摘要不符，已清除旧关联。请重新选择适用条目。';
      else{
        const valid=new Set(data.terms.filter(v=>v.verified).map(v=>v.entry));
        if(prior.ids.length&&prior.ids.every(id=>valid.has(id))){
          this.chosen=new Set(prior.ids);
          note='来源摘要一致。请核对适用范围，重新确认建议后将记录关联。';
        }else note='原选择含待核、停用或缺失条目，请重新选择。';
      }
    }
    this.clear.hidden=false;
    this.showIntro();
    this.panel.hidden=!data.terms.length;
    this.filter.hidden=data.terms.length<6;
    this.showOptions();this.summary();
    notice(note);
  }
  showOptions(){
    if(!this.data)return;
    const needle=this.filter.value.trim().toLowerCase();
    const rows=this.data.terms.filter(t=>!needle||[t.title,t.ref,t.entry,t.condition].some(v=>v.toLowerCase().includes(needle)));
    this.found=rows.length;
    const fragment=document.createDocumentFragment();
    for(const row of rows.slice(0,100)){
      const label=document.createElement('label'),box=document.createElement('input'),span=document.createElement('span');
      box.type='checkbox';box.dataset.entry=row.entry;
      box.checked=this.chosen.has(row.entry);
      if(!row.verified)box.dataset.unverified='yes';
      span.append(textNode('b',row.title+'　'+row.ref));
      span.append(textNode('small',(row.track==='course'?'课设':'工程')+'　'+row.condition+'　优先级 '+row.priority+
        (row.mandatory?'　强制条件':'')+(row.verified?'':'　待核或停用')));
      label.append(box,span);fragment.append(label);
    }
    this.list.replaceChildren(fragment);
    this.refresh();
  }
  refresh(){
    byId('count').textContent='已选 '+this.chosen.size+' / 32　匹配 '+this.found+' 条'+(this.found>100?'，仅显示前 100 条':'');
    for(const box of this.list.querySelectorAll('input'))box.disabled=Boolean(box.dataset.unverified)||(!box.checked&&this.chosen.size>=32);
  }
  manual(){
    this.reference=null;this.clear.hidden=!this.data;this.showIntro();
    if(this.data)this.summary();
  }
  summary(){
    this.decision.replaceChildren();
    if(!this.chosen.size)return;
    const ids=[...this.chosen];
    const {allowed,conflicts,decision,reason}=officeRecommend(this.data,ids);
    const names=new Map(this.data.terms.map(t=>[t.entry,t.title+' '+t.ref]));
    this.decision.append(textNode('strong',decision),textNode('p',reason));
    if(conflicts.length){
      const list=document.createElement('ul');
      for(const c of conflicts)list.append(textNode('li',c.Tie?'同级冲突　'+c.Tie.map(id=>names.get(id)).join(' / '):
        names.get(c.Higher)+' 优先于 '+names.get(c.Lower)));
      this.decision.append(list);
    }
    if(!allowed.length)return;
    const row=document.createElement('div');row.className='apply';
    const sel=document.createElement('select');sel.setAttribute('aria-label','选择建议窗宽');
    for(const n of allowed)sel.add(new Option(n+' mm',String(n)));
    if(allowed.includes(this.getWidth()))sel.value=String(this.getWidth());
    const button=textNode('button','确认采用');button.className='primary';
    button.onclick=()=>{
      this.applyWidth(Number(sel.value));
      this.reference={sha:this.data.spec.ProjectSha256,ids};
      this.summary();notice('已更新窗宽并记录适用条目。工程合规性仍需另行核查。');
    };
    row.append(sel,button);this.decision.append(row);
    if(this.reference)this.decision.append(textNode('p','已记录 '+this.reference.ids.length+' 条参考。'));
  }
}
