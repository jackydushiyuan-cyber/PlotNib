// Drawing data remains immutable. The UI uses shallow copies for its viewport caches.
const SetReviewModel=(()=>{
  const mb=1024*1024;
  const trialTypes=new Set(['LINE','LWPOLYLINE','CIRCLE','ARC','TEXT','INSERT']);
  // The CAD host checks ownership, style and every anonymous member again.
  // A complete read-only dimension can accompany an edit but never be its target.
  const dimensionBackdrop=r=>r.type==='DIMENSION'&&r.layer==='A-NOTE'&&r.locked===true&&
    !r.partial&&r.parts.length>0&&Number.isFinite(r.measure)&&r.measure>0;
  const blocks=new Map([
    ['format','离线试改要求 AC1032。AC1027 请改用 DWGLIVE 独立后台试改。'],
    ['security','受保护的图纸只能会审，请在原宿主核对。'],
    ['size','试改限不超过 128 MiB 的有效 DWG。'],
    ['space','试改要求毫米制模型空间，请先在副本核对单位与当前空间。'],
    ['structure','整图包含无法完整验证的对象或定义。请用 DWGWTSCAN 查看原因。'],
    ['unknown','整图检查未完成，请在 CAD 用 DWGWTSCAN 复核并重新导出。']
  ]);
  const hash=v=>typeof v==='string'&&/^[a-f0-9]{64}$/.test(v);
  // A source is a user-chosen label, not a trusted identity. Reject invalid
  // characters anywhere, including a trailing line break. Never normalise IDs.
  const reservedClients=new Set(['both','prototype','constructor']);
  const validClient=v=>typeof v==='string'&&v.length<=32&&/^[a-z]/.test(v)&&
    !/[^a-z0-9_-]/.test(v)&&!reservedClients.has(v);
  const safe=v=>typeof v==='string'&&!/[\x00-\x09\x0b-\x1f\x7f-\x9f\u202a-\u202e\u2066-\u2069\ud800-\udfff]/u.test(v);
  const small=(a,n)=>Array.isArray(a)&&a.length>=1&&a.length<=n;
  function shape(o,s){
    const keys=s.split(' ');
    must(o&&typeof o==='object'&&!Array.isArray(o)&&Object.keys(o).length===keys.length&&
      keys.every(k=>Object.prototype.hasOwnProperty.call(o,k)),'会审文件字段不完整或版本不支持。');
  }
  function indexed(raw,pin){
    shape(raw,'format project code drawings');
    const studio=raw.format==='plotnib/studio/1';
    must(hash(raw.project)&&hash(pin)&&typeof raw.code==='string'&&small(raw.drawings,8)&&
      (studio ? raw.drawings.length===1&&safe(raw.code)&&raw.code.length<=255 :
       raw.format==='plotnib/set-view/1'&&/^p[0-9]{4,10}$/.test(raw.code)&&+raw.code.slice(1)>0),'请选择从 DWGSETVIEW 导出的 1 至 8 张图。');
    const sheets=new Map(),seen=new Set();
    for(const record of raw.drawings){
      shape(record,'version drawing');
      const {version,drawing:d}=record;
      must(Number.isSafeInteger(version)&&(studio?version===0:version>0)&&version<=2147483647&&d&&safe(d.name)&&d.name.length<=255&&
        !/[\\/:\n]/.test(d.name)&&/\.dwg$/i.test(d.name)&&!seen.has(d.name.toUpperCase()),'图纸版本或名称无效，或所选图纸重名。');
      seen.add(d.name.toUpperCase());
      const doc=validateContext({...d,rows:d.rows.map(r=>({...r}))});
      const layers=new Map(doc.layers.map(l=>[l.name,l]));
      must(layers.size===doc.layers.length&&doc.rows.every(r=>layers.has(r.layer)&&!/^0/.test(r.h)),'图层或句柄不明确，无法定位。');
      // Preserve original units for exchange. Never let display-only normalisation
      // (bounds, labels, selected ids) change data used by the checker.
      const rows=new Map(doc.rows.map(r=>[r.h,bounds(r)]));
      const visible=r=>r&&valid(r.box)&&!layers.get(r.layer).off;
      must(!Object.prototype.hasOwnProperty.call(d,'trialBlock')||blocks.has(d.trialBlock),'图纸的试改限制代码无效，请重新导出。');
      const trialBlocked=blocks.has(d.trialBlock)||d.unit!=='Millimeters'||d.rows.some(r=>r.guard||
        (!trialTypes.has(r.type)&&!dimensionBackdrop(r))||(r.type==='INSERT'&&r.partial));
      const trialReason=trialBlocked?(blocks.get(d.trialBlock)||'整图含不支持的对象、缺少完整轮廓的块或单位不符。请运行 DWGWTSCAN 核对或重新导出。'):'';
      sheets.set(d.name,{version,doc,layers,rows,visible,trialBlocked,trialReason,guards:guardSummary(doc),
        unit:({Millimeters:'mm',Meters:'m',Centimeters:'cm',Feet:'ft',Inches:'in'})[d.unit]||doc.unit});
    }
    // SELECTSIMILAR on one drawing. A block name in a second drawing has
    // no identity relationship to this one. Never auto-expand a saved comment.
    function similar(name,id){
      const sheet=sheets.get(name),seed=sheet?.rows.get(id);
      const eligible=r=>r?.type==='INSERT'&&r.block&&r.placement&&!r.partial&&!r.locked&&!r.guard&&
        !sheet.layers.get(r.layer).locked&&sheet.visible(r);
      if(!eligible(seed))return [];
      return [...sheet.rows.values()].filter(r=>eligible(r)&&r.layer===seed.layer&&r.block===seed.block)
        .map(r=>r.h);
    }
    function target(name,ids){
      const s=sheets.get(name),list=[...ids];
      must(s&&small(list,128)&&new Set(list).size===list.length&&
        list.every(h=>typeof h==='string'&&/^[1-9A-F][0-9A-F]{0,15}$/.test(h)&&s.visible(s.rows.get(h))),
        '每张图请选 1 至 128 个可见图元。无法定位隐藏、缺失或重复的对象。');
      return {sheet:name,version:s.version,base:s.doc.sha,handles:list};
    }
    function packet(comments){
      const result={format:'plotnib/set-comments/1',project:raw.project,code:raw.code,snapshot:pin,comments};
      validate(result);
      return result;
    }
    function validate(f){
      shape(f,'format project code snapshot comments');
      must(f.format==='plotnib/set-comments/1'&&f.project===raw.project&&f.code===raw.code&&f.snapshot===pin,
        '意见来自另一套图或其他快照，请打开原会审页。');
      must(small(f.comments,60),'一份清单可包含 1 至 60 条意见。');
      f.comments.forEach((c,i)=>{
        shape(c,'number text targets');
        must(c.number===i+1&&safe(c.text)&&c.text.length&&c.text.trim()===c.text&&[...c.text].length<=1000,
          '请按顺序编号，每条意见填写 1 至 1000 个字符，勿用控制字符。');
        must(small(c.targets,2)&&new Set(c.targets.map(t=>t.sheet)).size===c.targets.length,
          '一条意见最多关联两张不同的图纸。');
        for(const t of c.targets){
          shape(t,'sheet version base handles');
          must(Array.isArray(t.handles),'图元列表格式不正确。');
          const known=target(t.sheet,t.handles);
          must(known.version===t.version&&known.base===t.base,'图纸版本或摘要不同，请在对应快照中查看。');
        }
      });
    }
    function serialize(comments){
      const text=JSON.stringify(packet(comments),null,2)+'\n';
      must(new TextEncoder().encode(text).length<=mb,'意见文件超过 1 MiB，请减少关联对象。');
      return text;
    }
    function parseFile(bytes){
      must(bytes.byteLength<=mb&&bytes.byteLength>0,'请选择不超过 1 MiB 的意见、回复或试改 JSON。');
      return winCriteria.parseJson(new TextDecoder('utf-8',{fatal:true}).decode(bytes),true);
    }
    function readComments(bytes){
      const f=parseFile(bytes);validate(f);return f.comments;
    }
    // An imported suggestion has no authority to set project IDs or baselines.
    // Work from the visible original snapshot and the matching numbered note.
    function trial(items,notes){
      const plans=new Map(),seen=new Set(),title='会审选区试改';
      must(small(items,500),'请选用 1 至 500 项试改。');
      for(const x of [...items].sort((a,b)=>a.number-b.number)){
        const {number,sheet,handle,op}=x||{};
        const field=op==='setText'?'text':'by';
        shape(x,'number sheet handle op '+field);
        const note=Number.isInteger(number)&&notes[number-1];
        const t=note&&note.targets.find(v=>v.sheet===sheet&&v.handles.includes(handle));
        if(!t){
          // Never echo an arbitrary sheet name or a free-form value from an untrusted reply.
          must(note,'试改中的意见编号无效。请让助手沿用原任务里的编号。');
          const known=note.targets.find(v=>v.sheet===sheet);
          const ref=typeof handle==='string'&&/^[1-9A-F][0-9A-F]{0,15}$/.test(handle)?' #'+handle:'';
          // A wrong handle in one sheet must not hide the allowed target on its paired view.
          const allowed=note.targets.map(v=>clean(v.sheet)+' #'+v.handles.slice(0,4).join('、#')+
            (v.handles.length>4?' 等 '+v.handles.length+' 个':'')).join('\n');
          const rejected=known?clean(known.sheet)+(ref||'（图元编号无效）'):'未选中的图纸';
          const title='第 '+number+' 条建议超出选区';
          const error=new Error(title+'。助手误选 '+rejected+'，仅可修改 '+allowed+'。请让助手按原选区重写。');
          error.range={title,rejected,allowed,number,sheetCount:note.targets.length};
          throw error;
        }
        const s=sheets.get(sheet),row=s.rows.get(handle),layer=s.layers.get(row.layer);
        must(s.version===t.version&&s.doc.sha===t.base,'试改底图已变化，请重新选取。');
        must(!s.trialBlocked,sheet+'　'+s.trialReason);
        must(s.visible(row)&&!layer.locked&&!row.locked&&!row.guard&&!row.partial&&
          trialTypes.has(row.type)&&
          (row.type!=='INSERT'||row.placement),'限毫米图中的可编辑普通二维图元。专业对象、轮廓不完整或缺少定位的块请回 CAD 复核。');
        const id=sheet+'\0'+handle;
        must(!seen.has(id),'同一图元被多组选中，请保留其中一组。');
        seen.add(id);
        if(op==='setText'){
          const p=row.parts[0];
          must(row.type==='TEXT'&&row.text&&row.text!==x.text&&row.parts.length===1&&p[0]===4&&
               ((p[6]===0&&p[7]===0)||(p[6]===1&&p[7]===2)),'仅支持确有变化的普通左对齐或正中单行文字。');
        }else{
          must(['move','copy'].includes(op)&&Array.isArray(x.by)&&x.by.length===2&&x.by.every(Number.isInteger),
            '仅支持普通单行文字替换，以及整数毫米的平移和复制。');
        }
        if(!plans.has(sheet))plans.set(sheet,{format:'plotnib/1',base:s.doc.sha,title,operations:[]});
        plans.get(sheet).operations.push({op,handle,[field]:x[field]});
      }
      const drawings=[...plans].map(([sheet,plan])=>({sheet,plan}));
      const base={format:'plotnib/trial-base/1',project:raw.project,code:raw.code,
        drawings:drawings.map(x=>({sheet:x.sheet,base:x.plan.base}))};
      return trialData.pack(base,title,drawings);
    }
    async function readFile(bytes,notes,sourceBytes){
      const f=parseFile(bytes);
      if(f?.format==='plotnib/set-edits/1'){
        shape(f,'format snapshot commentsSha256 client changes');
        must(notes.length,'请先导入给助手使用的原意见。');
        must(validClient(f.client),'助手标识无效，请核对 client 字段。');
        must(f.snapshot===pin&&hash(f.commentsSha256),'建议与当前图纸快照不匹配。请打开原会审页，或用本页的任务重新生成建议。');
        must(await digest(sourceBytes||new TextEncoder().encode(serialize(notes)))===f.commentsSha256,
          '意见版本已经不同，请导入助手使用的原意见 JSON。');
        trial(f.changes,notes);
        return f;
      }
      if(f?.format!=='plotnib/set-reply/1'){
        validate(f);
        return {comments:f.comments};
      }
      shape(f,'format snapshot commentsSha256 client replies');
      must(notes.length,'请先导入给助手使用的那份意见 JSON。');
      must(f.snapshot===pin&&hash(f.commentsSha256),'回复与当前图纸快照不匹配。请打开原会审页，或用本页的任务重新核对。');
      must(validClient(f.client),'助手标识无效，请核对 client 字段。');
      must(small(f.replies,60),'一份文件可包含 1 至 60 条回复。');
      const seen=new Set();
      for(const r of f.replies){
        shape(r,'number kind text');
        must(Number.isInteger(r.number)&&r.number>=1&&r.number<=notes.length&&!seen.has(r.number),
          '回复编号重复或对应的意见不存在。');
        seen.add(r.number);
        must(['建议','待核','有差异'].includes(r.kind)&&safe(r.text)&&r.text.trim()===r.text&&
          r.text.length>0&&[...r.text].length<=1000,'每条回复须有有效类别和 1 至 1000 个字符的正文。');
      }
      const original=sourceBytes||new TextEncoder().encode(serialize(notes));
      must(await digest(original)===f.commentsSha256,'意见版本已经不同，请导入助手使用的原意见 JSON。');
      return f;
    }
    return {sheets,target,similar,serialize,readComments,readFile,trial};
  }
  async function digest(bytes){
    return Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',bytes)),
      b=>b.toString(16).padStart(2,'0')).join('');
  }
  async function load(text,pin){
    must(hash(pin)&&globalThis.crypto?.subtle,'本机页面缺少快照摘要，或浏览器不支持本地 Web Crypto 校验。');
    const bytes=new TextEncoder().encode(text);
    must(bytes.length<=45*mb,'快照超过 45 MiB，请分批导出。');
    const actual=await digest(bytes);
    must(pin===actual,'快照与导出时的摘要不一致，已停止加载。请重新运行 DWGSETVIEW。');
    const raw=JSON.parse(text);
    return {raw,pin,...indexed(raw,pin)};
  }
  return {load,indexed,validClient};
})();
