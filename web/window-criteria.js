function winRuleBadge(status){
  const names={pass:'通过',fail:'未通过',pending:'待核',not_assessed:'未选择'};
  return '<span class="tag '+(status==='fail'?'diff':status==='pass'?'fit':'open')+'">'+html(names[status]||'待核')+'</span>';
}

// Keep clause numbers attached to their source. Entry IDs link the presentation
// to the assessment even when the user picked terms in a different order.
function winRuleEvidence(a,selected){
  const terms=new Map(selected.map(t=>[t.entry,t]));
  const rows=[...a.courseRows,...a.engineeringRows];
  const references=new Map();
  const results=rows.map((r,i)=>{
    const t=terms.get(r.Entry);
    const label=(i+1)+'. '+(r.Track==='course'?'课设':'工程');
    references.set(r.Entry,label+'　'+html(t.condition)+'　优先级 '+html(t.priority));
    const duplicate=selected.some(other=>other!==t&&other.title===t.title&&other.ref===t.ref);
    const source='<bdi>'+html(t.title)+'</bdi>　<bdi>'+html(t.ref)+'</bdi>'+
      (duplicate?'　<bdi>'+html(t.source)+' / '+html(t.entry)+'</bdi>':'');
    return '<li><div class="rule-outcome">'+winRuleBadge(r.Status)+'<b>'+label+'</b><b>'+html(t.condition)+'</b>'+
      '<span>优先级 '+html(t.priority)+(t.mandatory?'　强制条件':'')+'</span></div>'+
      '<div class="rule-source">'+source+'</div></li>';
  });
  const body='<ul class="rule-results">'+results.join('')+'</ul>';
  const conflicts=a.draft.Conflicts;
  if(!conflicts.length)return body;
  const pair=c=>{
    const [x,y]=c.Tie||[c.Higher,c.Lower];
    return '<p><b>'+(c.Tie?'同级冲突':'优先条件')+'</b>　'+references.get(x)+
      '<br><b>'+(c.Tie?'同级冲突':'冲突条件')+'</b>　'+references.get(y)+'</p>';
  };
  // All 32 selected terms can conflict pairwise. Keep the first pairs in view.
  return body+'<section class="rule-conflicts"><strong>草图取值冲突（'+conflicts.length+' 组）</strong>'+
    conflicts.slice(0,2).map(pair).join('')+
    (conflicts.length>2?'<details><summary>其余 '+(conflicts.length-2)+' 组冲突</summary>'+
      conflicts.slice(2).map(pair).join('')+'</details>':'')+'</section>';
}

// A scope is explicitly confirmed per report row. No checkboxes persist across
// changes to the selected row, specification file, or set of applicable rules.
class WindowRulePanel{
  constructor(doc,hash,demo){
    this.doc=doc;this.hash=hash;this.token=0;this.data=null;this.file='';this.demo=demo;
  }
  show(container,index,open=false){
    const token=++this.token,d=this.doc,r=d.Rows[index];
    if(!container||!r||d.Mode!=='links'||!/^[0-9a-f]{64}$/i.test(this.hash||''))return;
    const details=document.createElement('details');
    details.className='rules';details.open=open;
    details.innerHTML='<summary>'+icon('Ruler',16)+' 按规范与课设核对这扇窗</summary>'+
      '<div class="rule-controls"><button class="loadSpec">'+icon('FolderOpen',16)+(this.data?' 更换规范项目':' 选择规范项目 JSON')+'</button>'+
      '<input type="file" accept=".json,application/json" aria-label="导入规范工作台项目" hidden>'+
      (this.demo&&!this.data?'<button class="sample">载入演示条目</button>':'')+
      (this.data?'<button class="forget">移除</button>':'')+'</div>'+
      '<div class="rule-state" role="status"></div><div class="terms"></div>';
    container.replaceChildren(details);
    const q=s=>details.querySelector(s),status=q('.rule-state'),load=q('.loadSpec'),file=q('input');
    const reset=()=>{this.data=null;this.file='';this.show(container,index,true);};
    q('.forget')?.addEventListener('click',reset);
    load.onclick=()=>file.click();
    const parse=async(f)=>{
      if(!f||load.disabled)return;
      this.data=null;this.file='';q('.terms').replaceChildren();
      status.textContent='正在本机读取…';load.disabled=true;
      try{
        if(f.size>24*1024*1024||!f.size)throw new Error('size');
        const parsed=await winSpec(await f.arrayBuffer());
        if(token!==this.token)return;
        this.data=parsed;this.file=f.name;
        this.show(container,index,true);
      }catch(error){
        if(token!==this.token)return;
        this.show(container,index,true);
        container.querySelector('.rule-state').textContent='无法读取，请导入规范工作台导出的 spec-project/1 JSON（不超过 24 MiB）。上次选择已清除。';
      }
    };
    file.onchange=()=>parse(file.files[0]);
    if(this.demo&&!this.data)q('.sample').onclick=()=>{
      const payload=document.getElementById('demo-spec')?.textContent;
      if(!payload){status.textContent='演示数据未打包。';return;}
      const bytes=Uint8Array.from(atob(payload),c=>c.charCodeAt(0));
      parse(new File([bytes],'演示条目（仅用于测试）.json',{type:'application/json'}));
    };
    if(!this.data){
      status.textContent='从规范工作台导入项目，选择适用于这扇窗的条文。这里只核对窗宽（毫米），数据留在本页。';return;
    }
    const terms=this.data.terms;
    status.textContent=clean(this.file)+'　'+terms.length+' 条窗宽条件。'+(terms.length?
        '选出适用于此窗的条文，最多 32 条。':'项目没有 window_width_mm 条件，未作数值判断。');
    if(!terms.length)return;
    const t=q('.terms'),chosen=new Set();
    t.innerHTML='<label class="ruleSearch">按名称或条号筛选 <input type="search" maxlength="80" placeholder="搜索窗宽条件"></label>'+
      '<div class="terms-list"></div><p class="term-count"></p>'+
      '<label class="consent"><input type="checkbox">我已核实这些条目的适用范围，确认用于 '+html(winLabel(r))+'</label>'+
      '<div class="assessment" aria-live="polite"></div>';
    const list=q('.terms-list'),confirm=q('.consent input'),search=q('.ruleSearch input'),count=q('.term-count');
    const renderResults=()=>{
      const n=chosen.size,out=q('.assessment');confirm.disabled=!n;
      if(!n){out.replaceChildren();return;}
      try{
        const selected=[...chosen].map(i=>terms[i]);
        const a=winAssess(this.data,d,this.hash,index,selected,confirm.checked);
        out.innerHTML='<div class="verdict"><span>课设要求 '+winRuleBadge(a.course)+'</span><span>工程规范 '+winRuleBadge(a.engineering)+'</span></div>'+
          '<p>'+html(a.decision)+'</p><p>'+html(a.reason)+'</p>'+
          '<p>图中尺寸最多显示四位小数，核查使用未取整的测量值。</p>'+
          (d.Warnings.length?'<p>图纸报告含范围警告，请先检查上方的限制。</p>':'')+
          (r.Status!=='current'||r.Stale?'<p>当前窗的身份或实测信息待核，暂不作通过判断。</p>':'')+
          (!confirm.checked?'<p>尚未确认条目适用范围。</p>':'')+
          winRuleEvidence(a,selected)+
          (confirm.checked&&a.scope?'<button class="save">'+icon('Download',15)+' 下载本窗适用范围 JSON</button>':'')+
          '<p class="hint">只比较已选条件与本次快照。优先级用于设计取舍，未满足的条件仍会列出。结果不代表整栋建筑合规。</p>';
        const save=out.querySelector('.save');
        if(save)save.onclick=()=>download('scope-'+d.Code+'-'+(index+1)+'.json',JSON.stringify(a.scope,null,2),'application/json');
      }catch(e){out.textContent='这些条目与报告无法完整核对。请检查项目版本及证据文件。';}
    };
    const showTerms=()=>{
      const term=search.value.trim().toLowerCase();
      const found=terms.map((_,i)=>i).filter(i=>!term||[terms[i].title,terms[i].ref,terms[i].entry,terms[i].condition].join(' ').toLowerCase().includes(term));
      const shown=found.slice(0,100);
      count.textContent='已选 '+chosen.size+' 条，匹配 '+found.length+' 条。'+
        (found.length>100?'仅显示前 100 条，可继续筛选。':'')+(chosen.size>=32?'已达到选择上限。':'');
      list.innerHTML=shown.map(i=>{
        const v=terms[i];
        return '<label><input type="checkbox" data-term="'+i+'" '+(chosen.has(i)?'checked':chosen.size>=32?'disabled':'')+'>'+
          '<span><b>'+html(v.title)+'</b>　'+html(v.ref)+'<small>'+(v.track==='course'?'课设':'工程')+'　'+html(v.condition)+
          '　优先级 '+html(v.priority)+(v.verified?'':'　待核或未启用')+(v.mandatory?'　强制条件':'')+'</small></span></label>';
      }).join('');
    };
    search.oninput=showTerms;
    list.addEventListener('change',e=>{
      const n=Number(e.target.dataset.term);if(!Number.isInteger(n)||n<0||n>=terms.length)return;
      if(e.target.checked&&chosen.size<32)chosen.add(n);else chosen.delete(n);
      confirm.checked=false;showTerms();renderResults();
      list.querySelector('[data-term="'+n+'"]')?.focus({preventScroll:true});
    });
    confirm.onchange=renderResults;
    showTerms();renderResults();
  }
}
