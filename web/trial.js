// Local proposal exchange only. This code never opens a file, runs CAD or
// grants permission to apply a trial. The host must recheck the live project.
const trialData=(()=>{
  const limit=1024*1024,format='plotnib/trial/1';
  const owns=(o,k)=>Object.prototype.hasOwnProperty.call(o,k);
  const count=(rows,max)=>Array.isArray(rows)&&rows.length>=1&&rows.length<=max;
  const sha=v=>typeof v==='string'&&/^[0-9a-f]{64}$/.test(v);
  const unsafe=/[\x00-\x1f\x7f-\x9f\u061c\u200e\u200f\u2028-\u202e\u2066-\u2069\ud800-\udfff\ufffe\uffff]/u;
  const device=/^(?:con|prn|aux|nul|clock\$|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³])\s*\./i;
  function text(v,n){
    must(typeof v==='string'&&v.length>0&&v.length<=n&&v===v.trim()&&!unsafe.test(v),
      '文字不能为空、超长、两端留空或含控制字符。');
  }
  function fields(obj,names){
    const keys=names.split(' ');
    must(obj&&typeof obj==='object'&&!Array.isArray(obj)&&keys.length===Object.keys(obj).length&&
      keys.every(k=>owns(obj,k)),'清单中缺少字段或含有额外字段。');
  }
  function size(s){
    must(typeof s==='string'&&s.length>0&&s.length<=limit&&new TextEncoder().encode(s).length<=limit,
      '请使用不超过 1 MiB 的 UTF-8 JSON。');
  }
  function parse(s){
    size(s);
    if(s.charCodeAt(0)===0xfeff)s=s.slice(1);
    let data;
    try{data=winCriteria.parseJson(s)}
    catch{throw Error('请检查 JSON 语法、重复字段、数值和嵌套层数。')}
    // JSON.parse rounds a nonzero 1e-999 to zero. Check only numeric tokens
    // outside strings. Other token bounds and depth come from parseJson.
    if(/[eE]-/.test(s)){
      for(let i=0;i<s.length;i++){
        if(s[i]==='"'){
          while(++i<s.length&&s[i]!=='"')if(s[i]==='\\')i++;
        }else if((s[i]==='e'||s[i]==='E')&&s[i+1]==='-'){
          let a=i,b=i+2;
          while(a>0&&/[0-9.]/.test(s[a-1]))a--;
          while(b<s.length&&/[0-9]/.test(s[b]))b++;
          must(Number(s.slice(a,b))!==0||!/[1-9]/.test(s.slice(a,i)),'数值过小，无法准确表示。');
        }
      }
    }
    return data;
  }
  // The browser, Python and .NET can disagree on Unicode case. Only ASCII
  // letters may vary in a lookup. Always pack the baseline's original name.
  function sheetKey(name){
    text(name,180);
    must(name.length>4&&/\.dwg$/i.test(name)&&!device.test(name)&&!/[\\/:*?"<>|]/.test(name),
      '图名须为单个 DWG 文件名，不能包含路径。');
    return name.replace(/[a-z]/g,c=>c.toUpperCase());
  }
  function index(base){
    fields(base,'format project code drawings');
    must(base.format==='plotnib/trial-base/1'&&sha(base.project)&&typeof base.code==='string'&&
      /^p[0-9]{4,8}$/.test(base.code)&&base.code!=='p0000'&&
      base.code==='p'+String(Number(base.code.slice(1))).padStart(4,'0'),'请使用 DWGWTBASE 导出的项目基线。');
    must(count(base.drawings,500),'基线须包含 1 至 500 张图。');
    const map=new Map();
    for(const row of base.drawings){
      fields(row,'sheet base');
      const key=sheetKey(row.sheet);
      must(!map.has(key),'基线中存在重复图名。');
      must(sha(row.base),'图纸基线摘要无效。');
      map.set(key,row);
    }
    return map;
  }
  function target(map,sheet){
    const row=map.get(sheetKey(sheet));
    must(row,'基线中找不到这张图。请使用基线原名，仅英文字母忽略大小写。');
    return row;
  }
  function checkPlan(plan,row){
    fields(plan,'format base title operations');
    must(plan.format==='plotnib/1','请选择 plotnib/1 单图清单。');
    must(plan.base===row.base,'单图清单的版本与所选图纸不符，请按当前基线重新生成。');
    text(plan.title,100);
    must(count(plan.operations,500),'单图须包含 1 至 500 项操作。');
    const changed=new Set();
    let vertices=0;
    for(const op of plan.operations){
      validateOperation(op);
      for(const key of ['layer','block','text'])if(owns(op,key))text(op[key],key==='text'?240:120);
      if(op.op==='polyline'){
        vertices+=op.points.length;
        must(vertices<=20000,'单图的多段线总点数不能超过 20000。');
      }
      if(owns(op,'handle')){
        const handle=op.handle.toUpperCase();
        must(!changed.has(handle),'同一图元只能改一次，复制须排在修改之前。');
        if(op.op!=='copy')changed.add(handle);
      }
    }
  }
  function selection(base,title,rows){
    const map=index(base),seen=new Set();
    text(title,140);
    must(count(rows,32),'试改清单须包含 1 至 32 张图。');
    let total=0;
    const drawings=[];
    for(const item of rows){
      fields(item,'sheet plan');
      const row=target(map,item.sheet);
      must(!seen.has(row.sheet),'同一张图只能选择一次。');
      seen.add(row.sheet);
      checkPlan(item.plan,row);
      total+=item.plan.operations.length;
      must(total<=500,'全部图纸合计不能超过 500 项操作。');
      drawings.push({sheet:row.sheet,plan:item.plan});
    }
    return drawings;
  }
  // pack() can also receive objects assembled in the UI. Take a bounded
  // data-only copy before validation so sparse arrays, getters and toJSON
  // hooks cannot substitute different output after a successful check.
  function snapshot(input){
    let remaining=limit;
    function visit(v,depth){
      must(--remaining>=0&&depth>0,'清单过大或嵌套过深。');
      if(typeof v==='string'){
        remaining-=v.length;
        must(remaining>=0&&v.length<=240,'清单或文字过长。');
        return v;
      }
      if(typeof v==='boolean'||Number.isFinite(v))return v;
      must(v&&typeof v==='object','清单中含有无效的值。');
      const arr=Array.isArray(v),keys=Object.keys(v);
      must(arr?keys.length===v.length&&v.length<=2000:keys.length<=32,'字段过多、数组过长或缺项。');
      const out=arr?[]:Object.create(null);
      for(let i=0;i<keys.length;i++){
        const key=keys[i],p=Object.getOwnPropertyDescriptor(v,key);
        must((arr?key===String(i):/^[a-zA-Z]{1,32}$/.test(key))&&p&&owns(p,'value'),'清单字段无效。');
        out[key]=visit(p.value,depth-1);
      }
      return out;
    }
    return visit(input,13);
  }
  function readBase(source){
    const base=parse(source);
    index(base);
    return base;
  }
  function readPlan(source,base,sheet){
    const plan=parse(source);
    checkPlan(plan,target(index(base),sheet));
    return plan;
  }
  function pack(base,title,rows){
    const checked=snapshot(base);
    const drawings=selection(checked,title,snapshot(rows));
    // The CLI emits ASCII-safe UTF-8. Use the same wire representation so
    // transferred Chinese labels and surrogate pairs have the same byte cost.
    const output=JSON.stringify({format,project:checked.project,title,drawings})
      .replace(/[^\x00-\x7f]/g,c=>'\\u'+c.charCodeAt(0).toString(16).padStart(4,'0'));
    size(output);
    return output;
  }
  function readTrial(source,base){
    const batch=parse(source);
    fields(batch,'format project title drawings');
    must(batch.format===format&&batch.project===base?.project,'请核对试改清单格式和主稿项目版本。');
    selection(base,batch.title,batch.drawings);
    return batch;
  }
  return Object.freeze({readBase,readPlan,pack,readTrial});
})();
