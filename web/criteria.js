// Offline, read-only companion to tools/design-review/review.py. No file paths,
// network operations, dynamic expressions or HTML generation in this module.
const winCriteria=(()=>{
  const parsedProjects=new WeakMap();
  const object=v=>v!==null&&typeof v==='object'&&!Array.isArray(v);
  const owns=(v,k)=>Object.prototype.hasOwnProperty.call(v,k);
  const sha=v=>typeof v==='string'&&/^[0-9a-f]{64}$/.test(v);
  const list=(v,n)=>Array.isArray(v)&&v.length<=n;
  const number=(v,n)=>Number.isFinite(v)&&Math.abs(v)<=n;
  const rank=v=>Number.isInteger(v)&&v>=1&&v<=5;
  const id=v=>typeof v==='string'&&/^[A-Za-z][A-Za-z0-9_-]{0,79}$/.test(v)&&v!=='prototype'&&!(v in Object.prototype);
  const fits=(v,n)=>typeof v==='string'&&(v.length<=n||v.length<=2*n&&[...v].length<=n);
  const label=(v,n)=>fits(v,n)&&v.trim()&&!/[\x00-\x08\x0b\x0c\x0e-\x1f\u202a-\u202e\u2066-\u2069\ud800-\udfff]/u.test(v);
  const clean=(v,n)=>fits(v,n)&&!/[\x00-\x1f\x7f-\x9f\u2028\u2029\ud800-\udfff]/u.test(v);
  function check(ok,why='输入与工作台或跨图报告格式不符，请重新导出。'){if(!ok)throw Error(why)}
  // Cache only our own static field definitions. Never cache a mutable report.
  const shapes=new Map();
  function fields(v,required,optional=''){
    let shape=shapes.get(required);
    if(!shape){
      const keys=required.split(' ');
      shape={keys,allowed:new Set(keys.concat(optional.split(' ').filter(Boolean))),optional};
      shapes.set(required,shape);
    }
    check(shape.optional===optional&&object(v));
    const actual=Object.keys(v);
    if(!optional)check(actual.length===shape.keys.length);
    else check(actual.every(k=>shape.allowed.has(k)));
    for(const k of shape.keys)check(owns(v,k));
  }
  function parseJson(text,integersOnly=false){
    // Reject duplicate keys (including escaped aliases) before native parsing
    // can silently discard either copy. Strings are never treated as programs.
    const stack=[];
    let containers=0,commas=0;
    for(let i=0;i<text.length;i++){
      const c=text[i];
      if(c==='"'){
        const start=i;
        while(++i<text.length&&text[i]!=='"'){if(text[i]==='\\')i++}
        let next=i+1;
        while(next<text.length&&/\s/.test(text[next]))next++;
        if(text[next]===':'){
          const key=JSON.parse(text.slice(start,i+1)),seen=stack[stack.length-1];
          check(seen&&!seen.has(key),'项目文件含有重复字段。');
          seen.add(key);
        }
      }else if(c==='['||c==='{'){
        check(stack.length<32&&++containers<=500000);
        stack.push(c==='{'?new Set():null);
      }else if(c===']'||c==='}')stack.pop();
      else if(c===',')check(++commas<=3000000);
      else if(c==='-'||c>='0'&&c<='9'){
        const start=i;
        while(i+1<text.length&&/[0-9.eE+-]/.test(text[i+1]))i++;
        const token=text.slice(start,i+1);
        check(token.length<=(/[.eE]/.test(token)?64:20)&&Number.isFinite(Number(token))&&
          (!integersOnly||/^-?[0-9]+$/.test(token)));
      }
    }
    return JSON.parse(text);
  }
  // Keep decimal comparisons consistent across JS and Python, even when
  // subtraction in binary floating point would round a width across a limit.
  function decimal(n){
    const [s,e]=String(n).split('e'),[left,right='']=s.split('.');
    return {digits:BigInt(left+right),power:Number(e||0)-right.length};
  }
  function meets(m,t){
    const parts=[m.Right,m.Left,t.Value].map(decimal);
    const scale=Math.min(...parts.map(p=>p.power));
    const [right,left,threshold]=parts.map(p=>p.digits*10n**BigInt(p.power-scale));
    return t.Op==='eq'?right-left===threshold:t.Op==='min'?right-left>=threshold:right-left<=threshold;
  }
  function order(a,b){return b.Priority-a.Priority||(a.Entry<b.Entry?-1:a.Entry>b.Entry?1:0)}
  async function parse(bytes){
    const buffer=Object.prototype.toString.call(bytes)==='[object ArrayBuffer]';
    check((buffer||ArrayBuffer.isView(bytes)&&bytes.BYTES_PER_ELEMENT===1)&&bytes.byteLength>0&&
      bytes.byteLength<=24*1024*1024,'请选择 24 MiB 以内的工作台项目 JSON。');
    const raw=buffer?new Uint8Array(bytes).slice():new Uint8Array(bytes);
    let p;
    try{p=parseJson(new TextDecoder('utf-8',{fatal:true,ignoreBOM:true}).decode(raw))}
    catch{throw Error('请使用有效的 UTF-8 工作台项目，检查重复字段、文件大小和嵌套层数。')}
    fields(p,'schema id rev variant name updated release baseline sources items targets conditions values notes');
    check(p.schema==='spec-project/1'&&id(p.id)&&id(p.rev)&&['guide','simple','blank'].includes(p.variant)&&
      (p.variant==='blank'?p.release==='':sha(p.release))&&label(p.name,80)&&label(p.updated,40)&&
      ['items','targets','conditions','values'].every(k=>object(p[k]))&&list(p.baseline,1000)&&list(p.notes,100)&&
      list(p.sources,500),'请导入完整的 spec-project/1 项目。');
    const sources=new Set(),entries=new Set(),rules=new Map(),titles=new Map();
    let metric=null,length=0;
    for(const s of p.sources){
      fields(s,'id title code kind issuer url effective scope origin status level enabled entries','file');
      const course=['课程文档','课堂转写','项目记录'].includes(s.kind);
      check(id(s.id)&&!sources.has(s.id)&&label(s.title,160)&&(course||['国家规范','国家标准','行业标准','地方文件','其他'].includes(s.kind))&&
        ['builtin','user','shared','ai'].includes(s.origin)&&['verified','pending'].includes(s.status)&&
        typeof s.enabled==='boolean'&&list(s.entries,18000)&&rank(s.level));
      sources.add(s.id);
      for(const e of s.entries){
        fields(e,'id ref text verified kind origin','level page rule url tags');
        check(id(e.id)&&!entries.has(e.id)&&entries.size<36000&&label(e.ref,100)&&label(e.text,12000)&&label(e.kind,32)&&
          typeof e.verified==='boolean'&&['user','ai','shared','builtin','file'].includes(e.origin)&&rank(e.level??s.level));
        entries.add(e.id);
        check((length+=[...e.text].length)<=12000000);
        const r=e.rule;
        if(r==null)continue;
        fields(r,'key label unit op value','mandatory');
        check(e.origin!=='builtin'&&id(r.key)&&label(r.label,72)&&clean(r.unit,18)&&['eq','min','max'].includes(r.op)&&
          (!owns(r,'mandatory')||typeof r.mandatory==='boolean')&&number(r.value,1e9)&&decimal(r.value).power>=-6);
        if(r.key!=='window_width_mm')continue;
        check(r.unit==='mm'&&r.value>0&&(!metric||r.label===metric),'窗宽条件需要统一名称和以毫米为单位的正数。');
        metric=r.label;
        const reasons=[];
        if(!s.enabled)reasons.push('source_disabled');
        if(s.status!=='verified')reasons.push('source_pending');
        if(!e.verified)reasons.push('entry_pending');
        if(s.kind==='其他')reasons.push('track_unspecified');
        titles.set(e.id,{title:s.title,ref:e.ref});
        rules.set(e.id,{Source:s.id,Entry:e.id,Track:course?'course':'code',Priority:e.level??s.level,
          Mandatory:r.mandatory??false,Op:r.op,Value:r.value,Reasons:reasons});
      }
    }
    check(globalThis.crypto?.subtle,'当前浏览器无法核对项目摘要，请在本机安全环境中打开。');
    const digest=typeof shaOf==='function'?await shaOf(raw):
      [...new Uint8Array(await crypto.subtle.digest('SHA-256',raw))].map(v=>v.toString(16).padStart(2,'0')).join('');
    const spec=Object.freeze({Project:p.id,Revision:p.rev,Variant:p.variant,Release:p.release,ProjectSha256:digest});
    const terms=[...rules.values()].sort(order).map(t=>Object.freeze({...titles.get(t.Entry),source:t.Source,entry:t.Entry,
      track:t.Track,priority:t.Priority,mandatory:t.Mandatory,verified:!t.Reasons.length,reasons:Object.freeze(t.Reasons.slice()),
      condition:'窗宽 '+({eq:'=',min:'≥',max:'≤'})[t.Op]+' '+t.Value+' mm'}));
    const result=Object.freeze({spec,terms:Object.freeze(terms)});
    parsedProjects.set(result,rules);
    return result;
  }

  function measure(m){
    fields(m,'Left Right Divisions');
    check(number(m.Left,1e11)&&number(m.Right,1e11)&&m.Right-m.Left>.01);
    const cuts=m.Divisions;
    check(cuts===null||list(cuts,64)&&cuts.every((x,i)=>number(x,1)&&x<1&&x>(i?cuts[i-1]:0)));
  }
  const cutsEqual=(a,b)=>a&&b&&a.length===b.length&&a.every((v,i)=>Math.abs(v-b[i])<=1e-5);
  function auditStatus(r){
    const all=[r.Plan,r.Front,r.OldPlan,r.OldFront],unknown=all.some(m=>m.Divisions===null);
    let changed=false,different=false;
    for(const field of ['Left','Width','Right','Divisions']){
      if(field==='Divisions'&&unknown){
        const x=r.Plan.Divisions,y=r.Front.Divisions;
        if(x!==null&&y!==null&&!cutsEqual(x,y))different=true;
        continue;
      }
      const [a,b,c,d]=all.map(m=>field==='Width'?m.Right-m.Left:m[field]);
      const same=field==='Divisions'?cutsEqual:(x,y)=>Math.abs(x-y)<=.01;
      const x=!same(a,c),y=!same(b,d);
      changed=changed||x||y;
      if(!same(a,b)){
        if(x&&y&&same(c,d))return 'conflict';
        different=true;
      }
    }
    return different?'drift':changed||r.Stale?'recheck':unknown?'boundary':'current';
  }
  function report(d,digest){
    fields(d,'Format Mode ProjectId Code LinkHead ReadOnly Rows Sheets Warnings');
    const linked=d.Mode==='links';
    check(sha(digest)&&d.Format==='plotnib/window-review/1'&&d.ReadOnly===true&&(linked||d.Mode==='suggestions')&&
      sha(d.ProjectId)&&(d.LinkHead===''||sha(d.LinkHead))&&typeof d.Code==='string'&&/^p[0-9]{4,8}$/.test(d.Code)&&
      d.Code!=='p0000'&&d.Code==='p'+String(Number(d.Code.slice(1))).padStart(4,'0')&&list(d.Rows,100000)&&
      list(d.Warnings,1024)&&d.Warnings.every(s=>clean(s,4096))&&list(d.Sheets,500)&&(linked||d.Sheets.length===2));
    const aliases=new Map(),seen=new Set(),links=new Set(),refs=new Set(),heads=new Set(),sheets={};
    for(const f of d.Sheets){
      fields(f,'Key Value');
      const k=f.Key;
      check(clean(k,180)&&k.length>4&&k.length<=180&&/\.dwg$/i.test(k)&&k.trim()===k&&
        !/[<>:"/\\|?*\u061c\u200e\u200f\u202a-\u202e\u2066-\u2069\ufeff\ufffe\uffff]/.test(k)&&
        !/^(?:con|prn|aux|nul|clock\$|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³])\s*\./i.test(k)&&
        sha(f.Value));
      // Only reject ASCII case aliases here. Unicode case tables vary between
      // runtimes. Never use the comparison key to resolve a row to a sheet.
      const comparison=k.replace(/[a-z]/g,c=>c.toUpperCase());
      check(!seen.has(comparison));
      const alias='S'+(aliases.size+1);
      aliases.set(k,alias);seen.add(comparison);sheets[alias]=f.Value;
    }
    const states=linked?['current','boundary','conflict','drift','recheck','missing','unsupported']:
      ['exact','boundary','review','ambiguous','unmatched','blocked','unsupported'];
    for(const r of d.Rows){
      fields(r,'PlanName FrontName PlanHandle FrontHandle Status Reason Scope Link Plan Front OldPlan OldFront Stale PlanAxis FrontAxis',
        'Inherited SourceHeadId PlanLabel FrontLabel');
      const inherited=r.Inherited===true;
      check(states.includes(r.Status)&&typeof r.Stale==='boolean'&&(!owns(r,'Inherited')||typeof r.Inherited==='boolean')&&
        (inherited?sha(r.SourceHeadId):r.SourceHeadId==null)&&clean(r.Reason,4096)&&
        (r.Scope===null||clean(r.Scope,64))&&r.PlanName!==r.FrontName&&aliases.has(r.PlanName)&&aliases.has(r.FrontName)&&
        (r.PlanHandle!==null||r.FrontHandle!==null));
      if(inherited)heads.add(r.SourceHeadId);
      if(linked){
        check(sha(r.Link)&&!links.has(r.Link)&&(inherited||d.LinkHead));
        links.add(r.Link);
      }else check(!inherited&&!r.Stale&&r.Link===null);
      const unknown=linked&&r.Status==='unsupported'&&r.Stale&&r.Scope===null;
      check(unknown||r.Scope?.trim());
      const group=[aliases.get(r.PlanName),aliases.get(r.FrontName)].sort().join('/');
      for(const k of ['Plan','Front']){
        const h=r[k+'Handle'],axis=r[k+'Axis'],m=r[k],old=r['Old'+k],name=r[k+'Label'];
        check(name==null||clean(name,1024));
        if(h===null)check(!linked&&m===null);
        else{
          const key=group+'/'+aliases.get(r[k+'Name'])+'/'+h;
          check(typeof h==='string'&&/^[1-9A-F][0-9A-F]{0,15}$/.test(h)&&!refs.has(key));
          refs.add(key);
        }
        if(m!==null)measure(m);
        if(unknown)check(old===null&&axis===null&&m===null);
        else{
          if(!(k==='Plan'&&h===null&&axis===null)){
            fields(axis,'X Y Degrees');
            check(number(axis.X,1e10)&&number(axis.Y,1e10)&&number(axis.Degrees,360));
          }
          if(linked)measure(old);
          else check(old===null);
        }
      }
      const a=r.Plan,b=r.Front;
      if(linked){
        if(['missing','unsupported'].includes(r.Status))check(!a||!b);
        else check(a&&b&&auditStatus(r)===r.Status);
      }else if(['exact','boundary','review'].includes(r.Status)){
        check(a&&b&&Math.min(a.Right,b.Right)>Math.max(a.Left,b.Left));
        const gap=Math.max(Math.abs(a.Left-b.Left),Math.abs(a.Right-b.Right));
        const widthGap=Math.abs((a.Right-a.Left)-(b.Right-b.Left));
        const expected=gap>.01||widthGap>.01?'review':a.Divisions===null||b.Divisions===null?'boundary':
          cutsEqual(a.Divisions,b.Divisions)?'exact':'review';
        check(gap<=300&&r.Status===expected);
      }else check((r.PlanHandle===null)!==(r.FrontHandle===null)&&(!a&&!b)===(r.Status==='unsupported'));
    }
    check(heads.size<=1);
    return {aliases,cad:{ProjectId:d.ProjectId,Code:d.Code,Mode:d.Mode,LinkHead:d.LinkHead,Sheets:sheets,ReportSha256:digest}};
  }
  function suggest(terms,confirmed){
    const active=terms.filter(t=>confirmed&&!t.Reasons.length),accepted=[],conflicts=[];
    const low=t=>t.Op==='max'?-Infinity:t.Value,high=t=>t.Op==='min'?Infinity:t.Value;
    const separate=(a,b)=>low(a)>high(b)||low(b)>high(a);
    let tie=false;
    for(let level=5;level>=1;level--){
      const pool=[];
      for(const term of active.filter(t=>t.Priority===level)){
        const blocked=accepted.filter(t=>separate(t,term));
        if(blocked.length)for(const t of blocked)conflicts.push({Higher:t.Entry,Lower:term.Entry});
        else pool.push(term);
      }
      pool.forEach((a,i)=>pool.slice(i+1).filter(b=>separate(a,b)).forEach(b=>{
        tie=true;conflicts.push({Tie:[a.Entry,b.Entry]});
      }));
      if(tie)break;
      accepted.push(...pool);
    }
    const lo=Math.max(...accepted.map(low)),hi=Math.min(...accepted.map(high));
    return {Status:tie?'tie':accepted.length?'proposed':'pending',Min:tie||!Number.isFinite(lo)?null:lo,
      Max:tie||!Number.isFinite(hi)?null:hi,Accepted:accepted.map(t=>t.Entry),Conflicts:conflicts,
      Pending:terms.filter(t=>!active.includes(t)).map(t=>t.Entry)};
  }
  function recommendation(d){
    if(d.Status==='tie')return '同级条件冲突，暂不定值';
    if(d.Status==='pending')return '尚无已核且确认适用的条件';
    if(d.Min===d.Max)return '建议窗宽 '+d.Min+' mm';
    return '建议窗宽 '+(d.Min===null?'不超过 '+d.Max:d.Max===null?'至少 '+d.Min:d.Min+' 至 '+d.Max)+' mm';
  }
  const status=rows=>rows.some(x=>x.Status==='fail')?'fail':rows.some(x=>x.Status==='pending')?'pending':rows.length?'pass':'not_assessed';
  function selectedTerms(parsed,selected){
    const rules=parsedProjects.get(parsed);
    check(rules&&list(selected,32),'请为本窗选择最多 32 条适用条件。');
    const seen=new Set(),terms=[];
    for(const ref of selected){
      const entry=typeof ref==='string'?ref:ref?.entry,t=rules.get(entry);
      check(t&&!seen.has(entry)&&(typeof ref==='string'||ref.source===t.Source),'条目重复或与当前项目不符。');
      seen.add(entry);terms.push(t);
    }
    return terms;
  }
  function verifiedDraft(parsed,selected){
    const terms=selectedTerms(parsed,selected);
    check(terms.every(t=>!t.Reasons.length),'请仅选择已启用、已核实且类别明确的条目。');
    const draft=suggest(terms.sort(order),true);
    return {draft,decision:recommendation(draft)};
  }
  function assess(parsed,doc,digest,index,selected,confirmed){
    check(Number.isInteger(index)&&typeof confirmed==='boolean');
    const terms=selectedTerms(parsed,selected);
    const {aliases,cad}=report(doc,digest),row=doc.Rows[index];
    check(row&&index>=0&&index<doc.Rows.length);
    const side=k=>({Sheet:aliases.get(row[k+'Name']),Handle:row[k+'Handle']});
    const scope=terms.length?{Format:'plotnib/design-scope/1',Spec:{...parsed.spec},Cad:cad,
      Windows:[{Row:index+1,Link:row.Link,SourceHeadId:row.SourceHeadId??null,Plan:side('Plan'),Front:side('Front'),
        Confirmed:confirmed,Rules:terms.map(t=>({Source:t.Source,Entry:t.Entry}))}]}:null;
    terms.sort(order);
    const draft=suggest(terms,confirmed),reasons=[],notes=[];
    if(!terms.length)notes.push('请先选择适用条目');
    if(row.Status!=='current'){reasons.push('window_'+row.Status);notes.push('请先在 CAD 中确认两图对应关系')}
    if(row.Stale){reasons.push('identity_stale');notes.push('图纸版本已变')}
    if([row.Plan,row.Front,row.OldPlan,row.OldFront].some(m=>m?.Divisions===null)){
      reasons.push('divisions_unknown');notes.push('分格未知');
    }
    for(const k of ['Plan','Front'])if(!row[k]){reasons.push('missing_'+k.toLowerCase());notes.push('缺少实测值')}
    if(!confirmed){reasons.push('scope_unconfirmed');notes.push('适用范围待确认')}
    if(doc.Warnings.length){reasons.push('inspect_cad_warnings');notes.push('报告含待核警告')}
    if(terms.some(t=>t.Reasons.length))notes.push('未启用或待核的条目不参与取值');
    if(draft.Conflicts.length)notes.push('冲突双方仍分别核查');
    const results=terms.map(t=>{
      const why=reasons.concat(t.Reasons);
      const state=why.length?'pending':meets(row.Plan,t)&&meets(row.Front,t)?'pass':'fail';
      if(state==='fail')why.push('outside_required_range');
      return {...t,Row:index+1,Reasons:why,Status:state};
    });
    const courseRows=results.filter(t=>t.Track==='course'),engineeringRows=results.filter(t=>t.Track==='code');
    return {scope,course:status(courseRows),engineering:status(engineeringRows),decision:recommendation(draft),draft,
      reason:[...new Set(notes)].join('。')||'按已提交的平立面窗宽分别核对，仅覆盖所选条目。',courseRows,engineeringRows};
  }
  return {parse,assess,report,parseJson,verifiedDraft,id};
})();
async function winSpec(bytes){return winCriteria.parse(bytes)}
function winAssess(parsed,doc,reportSha,index,selectedTerms,confirmed){
  return winCriteria.assess(parsed,doc,reportSha,index,selectedTerms,confirmed);
}
