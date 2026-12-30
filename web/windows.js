// Window evidence is inert. This page never loads a drawing, changes a link or contacts an AI.
const winStates={
  exact:['几何吻合','fit'],current:['关联吻合','fit'],boundary:['仅核窗边','limit'],
  ambiguous:['多个候选','open'],blocked:['证据不足','open'],unsupported:['无法量取','open'],
  unmatched:['未匹配','open'],recheck:['版本待核','open'],review:['差异候选','diff'],
  drift:['两图不一致','diff'],missing:['原表达缺失','diff'],conflict:['改动冲突','diff']
};
function validateWinReport(d,hash){
  winCriteria.report(d,hash);
  return d;
}
async function winReadEvidence(raw,hash){
  const bytes=new TextEncoder().encode(raw);
  must(bytes.length<=24*1024*1024&&/^[0-9a-f]{64}$/.test(hash||''),'报告过大或缺少校验值。');
  const actual=Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',bytes)),v=>v.toString(16).padStart(2,'0')).join('');
  must(actual===hash,'报告内容已变化，请重新导出。');
  return winCriteria.parseJson(raw);
}
const winNum=n=>String(+n.toFixed(4)),winWidth=m=>m.Right-m.Left;
const winHandle=h=>h?'#'+h:'—';
const winLabel=r=>winHandle(r.PlanHandle)+' ↔ '+winHandle(r.FrontHandle);
const winClass=r=>winStates[r.Status][1];
const winBadge=r=>'<span class="tag '+winClass(r)+'">'+winStates[r.Status][0]+'</span>';
const winSigned=n=>(+n.toFixed(4)>0?'+':'')+winNum(n);
const winDelta=(a,b)=>a&&b?winSigned(winWidth(b)-winWidth(a)):'—';
const winCut=m=>!m?'—':m.Divisions===null?'待核':!m.Divisions.length?'无中挺':m.Divisions.map(x=>winNum(x*winWidth(m))).join(' / ');
function winDiagram(r){
  const m=[r.Plan,r.Front,r.OldPlan,r.OldFront].filter(Boolean);
  if(!m.length)return '<div class="nodata">当前没有可用于投影的位置数据</div>';
  const lo=Math.min(...m.map(x=>x.Left)),hi=Math.max(...m.map(x=>x.Right));
  const x=n=>+(40+(n-lo)/(hi-lo)*620).toFixed(3);
  const item=(v,b,y,tint)=>{
    const box=(a,k)=>'<rect x="'+x(a.Left)+'" y="'+y+'" width="'+(x(a.Right)-x(a.Left))+'" height="42" class="'+k+'"/>';
    let g=b?box(b,'previous'):'';
    if(!v)return g+'<text x="350" y="'+(y+28)+'" text-anchor="middle" class="none">无可用测量</text>';
    g+=box(v,tint);
    if(v.Divisions==null)g+='<text x="350" y="'+(y+28)+'" text-anchor="middle" class="none">分格待核</text>';
    else for(const cut of v.Divisions){
      const cx=x(v.Left+cut*winWidth(v));
      g+='<path class="'+tint+'" d="M'+cx+' '+y+' v42"/>';
    }
    if(b&&(x(b.Left)!==x(v.Left)||x(b.Right)!==x(v.Right)))g+=box(b,'previous');
    return g;
  };
  const edges=[...new Set(m.flatMap(v=>[x(v.Left),x(v.Right)]))].sort((a,b)=>a-b);
  return '<svg class="span" viewBox="0 0 700 191" role="img" aria-label="上方是平面，下方是立面，沿同一方向按比例投影。高度仅作示意。">'+
    '<path class="guide" d="'+edges.map(e=>'M'+e+' 16 V155').join(' ')+'"/>'+
    item(r.Plan,r.OldPlan,19,'p')+item(r.Front,r.OldFront,98,'f')+
    '<path class="ruler" d="M40 153 H660 M40 147 v12 M660 147 v12"/>'+
    '<text x="40" y="181">'+winNum(lo)+'</text><text x="660" text-anchor="end" y="181">'+winNum(hi)+'</text></svg>';
}
function winBrief(d,r){
  // Deliberately exclude filenames, free text, other drawings, workspace paths and drawing content.
  const side=k=>{
    const m=o=>o?{left:o.Left,right:o.Right,divisions:o.Divisions}:null,a=r[k+'Axis'];
    return {sha256:d.Sheets.find(f=>f.Key===r[k+'Name']).Value,handle:r[k+'Handle']||null,
      baseline:a?[a.X,a.Y,a.Degrees]:null,observed:m(r[k]),prior:m(r['Old'+k])};
  };
  return JSON.stringify({format:'plotnib/window-observation/1',readOnly:true,units:'mm',project:d.ProjectId,
    linkHead:d.LinkHead||null,link:r.Link||null,sourceHead:r.SourceHeadId||null,inherited:r.Inherited,
    status:r.Status,stale:r.Stale,plan:side('Plan'),front:side('Front')},null,2);
}
function winDetail(d,r,idx){
  const old=r.OldPlan||r.OldFront,p=r.Plan,f=r.Front;
  const name=k=>{
    const a=r[k+'Axis'];
    return '<div><b>'+(k==='Plan'?'平面':'立面')+' '+html(winHandle(r[k+'Handle']))+'</b> '+html(r[k+'Name'])+
      '<small>'+html(r[k+'Label']||'未识别')+(a?'　基准 '+[winNum(a.X),winNum(a.Y),winNum(a.Degrees)+'°'].join(', '):'')+'</small></div>';
  };
  const values=(t,m)=>'<tr><th>'+t+'</th><td>'+(m?winNum(m.Left):'—')+'</td><td>'+(m?winNum(m.Right):'—')+'</td><td>'+(m?winNum(winWidth(m)):'—')+'</td><td>'+winCut(m)+'</td></tr>';
  const delta=(a,b,k)=>a&&b?winSigned(b[k]-a[k]):'—';
  const foot=d.Mode==='suggestions'?'确认两张图上是同一扇窗后，在平面图运行 DWGWINLINK 建立关联。':
    '要重新指定这扇窗，请在平面图运行 DWGWINRELINK。要解除关联，运行 DWGWINUNLINK。';
  return '<div class="title"><h2 tabindex="-1">'+html(r.Scope||'未记录范围')+'</h2>'+winBadge(r)+'</div>'+
    '<div class="pair">'+name('Plan')+name('Front')+'</div>'+
    (r.Inherited||r.Stale?'<p class="notice">'+(r.Inherited?'副本沿用了原图的窗户关联。':'')+(r.Stale?'图纸版本已变。请回 CAD 核对上方两个图元编号，确认平面图和立面图中仍是同一扇窗。':'')+'</p>':'')+
    '<figure><figcaption><span><i></i>平面投影</span><span><i></i>立面投影</span>'+(old?'<span><i></i>登记时</span>':'')+
      '<span class="units">沿基准线 / mm</span></figcaption>'+winDiagram(r)+'</figure>'+
    '<div class="reason '+winClass(r)+'">'+html(r.Reason)+'</div>'+
    '<div class="scroll"><table><thead><tr><th>测量项</th><th>左边</th><th>右边</th><th>宽度</th><th>中挺距左边</th></tr></thead>'+
    '<tbody>'+values('平面',p)+values('立面',f)+'<tr class="delta"><th>立面 − 平面</th><td>'+delta(p,f,'Left')+'</td><td>'+delta(p,f,'Right')+'</td><td>'+winDelta(p,f)+'</td><td>—</td></tr>'+
    (old?values('原平面',r.OldPlan)+values('原立面',r.OldFront):'')+'</tbody></table></div>'+
    '<p class="hint">两图按相同比例显示窗宽，窗高仅作示意。<br>'+foot+'</p>'+
    '<div class="check-slot"></div><details class="export"><summary>'+icon('FileJson',16)+' 导出这条记录给 AI</summary><p class="hint">文件只含这条记录的图元号、坐标、版本摘要和测量值。下载到本机后，请先检查内容，再决定是否发送。</p>'+
    '<button class="save" data-download="'+idx+'">'+icon('Download',15)+' 下载单条 JSON</button></details>';
}
class WindowReviewPage{
  constructor(el,options){
    this.root=el.attachShadow({mode:'open'});
    this.q=s=>this.root.querySelector(s);
    try{this.report=validateWinReport(options.context,options.reportSha);}
    catch(e){this.root.textContent='无法打开窗核查报告，请用 DWGWINREVIEW 或 DWGWINCHECK 重新导出。';return;}
    const d=this.report;
    this.criteria=new WindowRulePanel(d,options.reportSha,options.demo);
    this.rows=d.Rows;
    const filters=[['any','全部'],['diff','有差异'],['open','需核实'],['limit','仅核窗边'],['fit','吻合']];
    const counts={any:d.Rows.length,diff:0,open:0,limit:0,fit:0};
    for(const row of this.rows)counts[winClass(row)]++;
    this.filter='any';this.at=-1;this.start=0;this.size=16;
    const title=d.Mode==='links'?'核对已关联的窗户':'对照平面图与立面图中的窗户';
    if(options.standalone)document.title=title+' · '+clean(d.Code)+' · PlotNib';
    this.root.innerHTML='<style>'+winStyle+'</style><div class="wrapper"><header><div class="brand">'+icon('Layers',22)+' PlotNib <span>/</span> 跨图核查</div>'+
      '<span class="local">'+icon('CloudOff',16)+' 离线只读</span></header><main>'+
      '<div class="headline"><h1>'+title+'</h1><code>'+html(d.Code)+'</code></div>'+
      (options.demo?'<p class="alert"><strong>试试两条要求冲突时怎么选</strong>（虚构示例）<br>选择 #A3 与 #B3，展开下方的“按规范与课设核对这扇窗”，再点“载入演示条目”。</p>':'')+
      '<p class="sub">只核对已提交的整套图纸。'+
        (d.Mode==='suggestions'?'请逐对确认两张图上是否为同一扇窗。':'两张图沿用建立关联时的测量基准。')+'</p>'+
      '<nav aria-label="筛选核查结果">'+filters.map(([k,t])=>'<button data-filter="'+k+'" aria-pressed="'+(k==='any')+'">'+t+' <b>'+counts[k]+'</b></button>').join('')+'</nav>'+
      (d.Warnings.length?'<details class="alert"'+(!d.Rows.length?' open':'')+'><summary>核查范围与限制（'+d.Warnings.length+'）</summary><ul>'+d.Warnings.map(s=>'<li>'+html(s)+'</li>').join('')+'</ul></details>':'')+
      '<div class="layout"><aside><label class="search">'+icon('Search',16)+'<input type="search" placeholder="搜索图元号、范围或图名" aria-label="搜索图元号、范围或图名" maxlength="100"></label>'+
      '<div class="found" aria-live="polite"></div><div class="items"></div><div class="pager"></div></aside><article aria-label="所选记录"></article></div>'+
      '<details class="meta"><summary>查看提交与图纸校验值</summary><p>项目版本　'+html(d.ProjectId)+'</p><p>关联版本　'+html(d.LinkHead||'尚未登记')+'</p>'+
      d.Sheets.map(v=>'<p>'+html(v.Key)+'　'+html(v.Value)+'</p>').join('')+'</details></main></div>';
    this.q('input').addEventListener('input',()=>this.refresh());
    this.root.addEventListener('click',e=>{
      const b=e.target.closest('button');if(!b||b.disabled)return;
      const c=b.dataset;
      if(c.filter){this.filter=c.filter;this.refresh();}
      else if(c.step){this.start+=Number(c.step)*this.size;this.pick(this.ids[this.start],true);}
      else if(c.row!=null){this.pick(Number(c.row),false);if(this.q('.layout').clientWidth<740)this.q('h2').focus();}
      else if(c.download!=null&&this.at===Number(c.download)){
        download('window-'+(this.at+1)+'.json',winBrief(d,this.rows[this.at]),'application/json');
      }
    });
    this.refresh();
  }
  refresh(){
    this.root.querySelectorAll('[data-filter]').forEach(b=>b.setAttribute('aria-pressed',b.dataset.filter===this.filter));
    const query=this.q('input').value.toLowerCase().trim();
    this.ids=[];
    this.rows.forEach((r,i)=>{
      if(this.filter!=='any'&&this.filter!==winClass(r))return;
      if(query&&![winLabel(r),r.Scope,r.PlanName,r.FrontName,r.PlanLabel,r.FrontLabel,r.Reason,winStates[r.Status][0]].join(' ').toLowerCase().includes(query))return;
      this.ids.push(i);
    });
    this.start=0;this.pick(this.ids[0],true);
  }
  pick(id,rebuild){
    const total=this.ids.length,end=Math.min(total,this.start+this.size);
    this.at=id??-1;
    if(rebuild){
      this.q('.found').textContent=total?(this.start+1)+' – '+end+' / '+total+' 条':'0 条记录';
      this.q('.items').innerHTML=this.ids.slice(this.start,end).map(i=>{
        const r=this.rows[i];
        return '<button class="record" data-row="'+i+'"><span><b>'+html(winLabel(r))+'</b>'+winBadge(r)+'</span><small>'+html(r.Scope||'未记录范围')+
          (r.Stale?' ・ 版本已变':'')+'</small></button>';
      }).join('');
      this.q('.items').scrollTop=0;
      this.q('.pager').innerHTML=total<=this.size?'':'<button data-step="-1" '+(!this.start?'disabled':'')+'>上一页</button><button data-step="1" '+(end===total?'disabled':'')+'>下一页</button>';
    }
    this.root.querySelectorAll('[data-row]').forEach(b=>b.setAttribute('aria-pressed',Number(b.dataset.row)===this.at));
    const keepRules=!!this.q('.rules')?.open;
    this.q('article').innerHTML=total?winDetail(this.report,this.rows[id],id):
      '<div class="empty">'+icon('FileSearch',34)+'<h2>'+(this.rows.length?'没有符合条件的记录':'本次没有可对照的记录')+'</h2>'+
      '<p>'+(this.rows.length?'请更换筛选条件或清空搜索。':'请查看上方的核查范围与限制。')+'</p></div>';
    this.criteria.show(this.q('.check-slot'),id,keepRules);
  }
}
