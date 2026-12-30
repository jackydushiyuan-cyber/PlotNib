// Parameter-only exchange for the five-sheet example. All distances are mm.
// The file carries provenance hints, never local file paths or write authority.
const officeData=(()=>{
  const format='plotnib/office-brief/1';
  const keys=['format','windowWidth','floorHeight','lobbySetback','sourceSha256','entries'];
  const widths=[1500,1600,1700,1800,1900,2000,2100];
  const heights=[3360,3600,3840];
  const setbacks=[900,1000,1100,1200,1300,1400,1500,1600,1700,1800];
  function check(ok){
    if(!ok)throw Error('办公楼参数不符合示例格式或可选范围，请重新导出参数文件。');
  }
  function make(width,height,setback,sha,ids){
    check(widths.includes(width)&&heights.includes(height)&&setbacks.includes(setback));
    check(Array.isArray(ids)&&ids.length<=32&&(sha===null?ids.length===0:
          typeof sha==='string'&&/^[0-9a-f]{64}$/.test(sha)));
    const entries=Array.from(ids);
    check(entries.every(winCriteria.id)&&new Set(entries).size===entries.length);
    return {format,windowWidth:width,floorHeight:height,lobbySetback:setback,sourceSha256:sha,entries};
  }
  function read(text){
    check(typeof text==='string'&&text.length>0&&text.length<=32768);
    if(text.startsWith('\ufeff')){
      check(text.length+2<=32768);
      text=text.slice(1);
    }
    // Non-ASCII IDs are not part of the file format. Escaped JSON keys are
    // decoded by the duplicate-key guard before the fixed schema is checked.
    check(!/[^\x00-\x7f]/.test(text));
    let v;
    try{v=winCriteria.parseJson(text,true)}catch{throw Error('参数 JSON 无效，请核对整数格式和重复字段。')}
    check(v&&typeof v==='object'&&!Array.isArray(v)&&Object.keys(v).length===keys.length&&
      keys.every(k=>Object.prototype.hasOwnProperty.call(v,k))&&v.format===format);
    return make(v.windowWidth,v.floorHeight,v.lobbySetback,v.sourceSha256,v.entries);
  }
  function recommend(parsed,entries){
    const {draft,decision}=winCriteria.verifiedDraft(parsed,entries);
    const allowed=draft.Status==='proposed'?widths.filter(v=>
      (draft.Min===null||v>=draft.Min)&&(draft.Max===null||v<=draft.Max)):[];
    const reason=[];
    if(draft.Status==='pending')reason.push('请选择已核实且适用于本窗的条目');
    if(draft.Status==='tie')reason.push('同级条件互相排斥，需要先确定采用范围');
    if(draft.Conflicts.some(p=>p.Higher))reason.push('草图优先采用较高等级条件，低等级冲突仍需核查');
    if(draft.Status==='proposed'&&!allowed.length)reason.push('条件与示例的七种窗宽均不相容，不能自动取整');
    if(!reason.length)reason.push('按所选条件的交集筛选可选窗宽，仅供草图取值');
    return {decision:draft.Status==='proposed'&&!allowed.length?'没有符合所选条件的示例窗宽':decision,
      reason:reason.join('。')+'。',conflicts:draft.Conflicts,allowed};
  }
  return {make,read,recommend};
})();
function officeBriefRead(text){return officeData.read(text)}
function officeBriefMake(width,height,setback,sourceSha256=null,entries=[]){
  return officeData.make(width,height,setback,sourceSha256,entries);
}
function officeRecommend(parsed,entries){return officeData.recommend(parsed,entries)}
