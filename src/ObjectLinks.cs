// Confirmed plan / front correspondences. This sidecar never writes DWG data.
// The project revision and the link log head are independent optimistic tokens.
using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Serialization;
using System.Threading;

namespace PlotNib {
    [DataContract]
    public sealed class ObjectLinkRecord {
        [DataMember] public int Number,ProjectNumber;
        [DataMember] public string Format,Series,Parent,ProjectId,Action,Time,Note;
        [DataMember] public string PlanName,PlanSha,PlanHandle,FrontName,FrontSha,FrontHandle;
        [DataMember(EmitDefaultValue=false)] public string Target,Context;
        public string Id; // Calculated from the immutable bytes, never trusted from a caller.
    }

    public sealed class ObjectLinkView {
        public ObjectLinkRecord Record;
        public bool Current;
        public string Issue;
        public bool Inherited;
        public string SourceHeadId;
    }

    public sealed class ObjectLinkState {
        public ProjectStamp Project;
        public string HeadId; // Empty string before the first explicit confirmation.
        public ObjectLinkView[] Active;
        public ObjectLinkRecord[] Log;
        public bool HasInheritanceSnapshot;
        public string InheritanceIssue;
    }

    public sealed class ObjectLinkAudit {
        public int Events,Active,Stale,Inherited;
        public long IndexBytes;
    }

    public sealed partial class ProjectStore {
        const string LinkFormat="plotnib/object-link/1";
        const int LinkRecordMax=65536;
        string LinkDirectory {get{return Path.Combine(Meta,"links");}}
        string LinkTip {get{return Path.Combine(Meta,"links.head");}}
        // Test hook for the isolated storage executable, like ProjectRestore.Boundary.
        internal Action<string> ObjectLinkBoundary {get;set;}

        static string LinkFileName(int n,string id){
            return n.ToString("D8",CultureInfo.InvariantCulture)+"-"+id+".json";
        }
        static string LinkKey(string a,string b,string handle){
            // Drawing names have already passed SimpleName (no control characters).
            return a+"\n"+b+"\n"+handle;
        }
        static string LinkHandle(string value){
            string h=(value??"").ToUpperInvariant();
            Codec.Require(Change.ValidId(h),"请选择有效的十六进制图元号。");
            return h;
        }
        static string LinkText(string value,int limit){
            Codec.Require(value!=null&&value.Length<=limit&&!value.Any(c=>Char.IsControl(c)||c=='\u2028'||c=='\u2029'),
                "关联记录文字过长或包含控制字符。");
            new UTF8Encoding(false,true).GetByteCount(value);
            return value;
        }

        sealed class LinkBook {
            public readonly List<ObjectLinkRecord> Events=new List<ObjectLinkRecord>();
            public readonly Dictionary<string,ObjectLinkRecord> Active=new Dictionary<string,ObjectLinkRecord>();
            // One-to-one within a drawing pair, independent of argument order.
            readonly HashSet<string> endpoints=new HashSet<string>(Names);
            readonly Dictionary<string,ProjectStamp> versions;
            public readonly ProjectStamp Latest,Start;
            public readonly HashSet<string> Inherited=new HashSet<string>();
            public string SourceHeadId,InheritanceIssue;
            public string Head {get{return Events.Count==0?"":Events[Events.Count-1].Id;}}
            public string Staged;
            public long IndexBytes;
            public LinkBook(IList<ProjectStamp> entries){
                Codec.Require(entries.Count>0,"先在当前文件夹建立图纸项目。");
                Start=entries[0];Latest=entries.Last();
                versions=entries.ToDictionary(p=>p.Id);
            }
            void Attach(ObjectLinkRecord e,string a,string b){
                Codec.Require(!endpoints.Contains(a)&&!endpoints.Contains(b),"这两张图上的一个图元已有对应关系。请先核对或撤销原关联。");
                endpoints.Add(a);endpoints.Add(b);
                Active.Add(e.Id,e);
            }
            public void Inherit(ObjectLinkRecord e){
                Attach(e,LinkKey(e.PlanName,e.FrontName,e.PlanHandle),LinkKey(e.FrontName,e.PlanName,e.FrontHandle));
                Inherited.Add(e.Id);
            }
            public void Accept(ObjectLinkRecord e){
                DateTime stamp;
                Codec.Require(e!=null&&e.Format==LinkFormat&&e.Series==Latest.Series&&Codec.IsSha(e.Id)&&
                    e.Number==Events.Count+1&&e.Number<100000000&&e.Parent==Head&&Codec.IsSha(e.ProjectId)&&
                    versions.ContainsKey(e.ProjectId)&&versions[e.ProjectId].Number==e.ProjectNumber&&
                    (Events.Count==0||Events.Last().ProjectNumber<=e.ProjectNumber)&&
                    DateTime.TryParseExact(e.Time,"o",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out stamp)&&stamp.Kind==DateTimeKind.Utc,
                    "关联记录的编号、项目来源或前后关系错误。");
                LinkText(e.Note,160);
                if(e.Context!=null)LinkText(e.Context,2048);
                var project=versions[e.ProjectId];
                var plan=project.Sheet(e.PlanName);
                var front=project.Sheet(e.FrontName);
                Codec.Require(!Same(plan.Name,front.Name)&&plan.Name==e.PlanName&&front.Name==e.FrontName&&
                    Change.ValidId(e.PlanHandle)&&Change.ValidId(e.FrontHandle),"关联记录图名或图元号有误。");
                string a=LinkKey(e.PlanName,e.FrontName,e.PlanHandle),b=LinkKey(e.FrontName,e.PlanName,e.FrontHandle);
                if(e.Action=="确认"||e.Action=="重新确认"){
                    Codec.Require(e.PlanSha==plan.Sha&&e.FrontSha==front.Sha,"确认时的图纸摘要不匹配。");
                    if(e.Action=="确认")Codec.Require(e.Target==null,"新增关联不能替换旧记录。");
                    else{
                        // One atomic event. No observable intermediate state in
                        // which a failed replacement has revoked the old link.
                        Codec.Require(Codec.IsSha(e.Target)&&Active.ContainsKey(e.Target),"原关联已更新或已撤销，请重新选择。");
                        var old=Active[e.Target];
                        Codec.Require(old.PlanName==e.PlanName&&old.FrontName==e.FrontName,
                            "重新确认必须保持两张图的名称与角色。");
                        Active.Remove(old.Id);
                        endpoints.Remove(LinkKey(old.PlanName,old.FrontName,old.PlanHandle));
                        endpoints.Remove(LinkKey(old.FrontName,old.PlanName,old.FrontHandle));
                    }
                    Attach(e,a,b);
                }else{
                    ObjectLinkRecord reference;
                    Codec.Require(Codec.IsSha(e.Target)&&Active.ContainsKey(e.Target)&&
                        e.Action==(Inherited.Contains(e.Target)?"撤销继承":"撤销"),"找不到可撤销的关联。");
                    reference=Active[e.Target];
                    // A stale binding can be revoked from a later committed drawing set.
                    // Its original evidence must survive unchanged even after the DWGs change.
                    Codec.Require(reference.PlanName==e.PlanName&&reference.PlanSha==e.PlanSha&&reference.PlanHandle==e.PlanHandle&&
                        reference.FrontName==e.FrontName&&reference.FrontSha==e.FrontSha&&reference.FrontHandle==e.FrontHandle&&
                        reference.Context==e.Context,"撤销记录与原确认依据不匹配。");
                    Active.Remove(e.Target);endpoints.Remove(a);endpoints.Remove(b);
                }
                Events.Add(e);
            }
        }

        void CheckLinkPaths(){
            CheckRoot();PlainChain(LinkDirectory);Codec.Plain(LinkTip);
            Codec.Require(!File.Exists(LinkDirectory)&&!Directory.Exists(LinkTip)&&
                Path.Combine(LinkDirectory,new string('x',78)).Length<260,"关联目录不可用或路径过长。");
        }
        static byte[] TipBytes(string series,string id){
            return Encoding.ASCII.GetBytes(LinkFormat+"\n"+series+"\n"+(id==""?"-":id)+"\n");
        }
        string ReadLinkTip(string series){
            CheckLinkPaths();
            if(!File.Exists(LinkTip)){
                Codec.Require(!Directory.Exists(LinkDirectory),"关联目录存在但缺少头记录，请核对备份。");
                return "";
            }
            Codec.Require(new FileInfo(LinkTip).Length<256,"关联头记录过大。");
            var data=File.ReadAllBytes(LinkTip);
            var lines=Encoding.ASCII.GetString(data).Split('\n');
            Codec.Require(lines.Length==4&&(lines[2]=="-"||Codec.IsSha(lines[2]))&&
                data.SequenceEqual(TipBytes(series,lines[2])),"关联头记录与本项目不符或已经损坏。");
            return lines[2]=="-"?"":lines[2];
        }
        static ObjectLinkRecord DecodeLink(string path,string hash){
            Codec.Plain(path);
            Codec.Require(File.Exists(path)&&new FileInfo(path).Length<=LinkRecordMax,"关联记录缺失或过大。");
            var bytes=File.ReadAllBytes(path);
            Codec.Require(Codec.Hash(bytes)==hash,"关联记录损坏，请保留现场并核对备份。");
            var r=Codec.Decode<ObjectLinkRecord>(bytes);
            Codec.Require(r!=null&&Codec.Encode(r).SequenceEqual(bytes),"关联记录格式异常。");
            r.Id=hash;return r;
        }
        LinkBook LoadLinks(IList<ProjectStamp> checkedVersions=null,CancellationToken cancel=default(CancellationToken)){
            var book=new LinkBook(checkedVersions??Versions());
            if(checkedVersions!=null)
                Codec.Require(Head().Id==book.Latest.Id,"核对关联期间有新的项目版本，请重新检查。");
            var tip=ReadLinkTip(book.Latest.Series);
            ApplyLinkSeed(book,cancel);
            if(File.Exists(LinkTip))book.IndexBytes+=new FileInfo(LinkTip).Length;
            if(Directory.Exists(LinkDirectory)){
                var files=Directory.GetFiles(LinkDirectory,"*.json");
                Array.Sort(files,StringComparer.Ordinal);
                foreach(var path in files){
                    cancel.ThrowIfCancellationRequested();
                    string file=Path.GetFileName(path);
                    Codec.Require(file.Length==78,"关联文件名错误。");
                    var id=file.Substring(9,64);
                    Codec.Require(Codec.IsSha(id)&&file==LinkFileName(book.Events.Count+1,id),"关联记录缺失、重复或编号错误。");
                    book.Accept(DecodeLink(path,id));
                    book.IndexBytes+=new FileInfo(path).Length;
                }
            }
            if(book.Head!=tip){
                // The tip replacement commits an event. A crash may leave only the
                // verified stage with that exact id. Ignore all unpublished stages.
                Codec.Require(Codec.IsSha(tip),"关联头记录与历史不符。");
                book.Staged=Path.Combine(LinkDirectory,tip+".stage");
                book.Accept(DecodeLink(book.Staged,tip));
                book.IndexBytes+=new FileInfo(book.Staged).Length;
            }
            return book;
        }
        static void ExpectLinks(LinkBook book,string projectId,string head){
            Codec.Require(book.Latest.Id==projectId&&book.Head==head,"图纸项目或关联已有变化，请刷新后重新核对。");
        }

        ObjectLinkView[] LinkViews(LinkBook book,bool trustSheetAudit,bool strict,CancellationToken cancel){
            var issues=new Dictionary<string,string>(Names);
            var verified=new HashSet<string>();
            foreach(var s in book.Active.Values.SelectMany(e=>new[]{e.PlanName,e.FrontName}).Distinct(Names)){
                cancel.ThrowIfCancellationRequested();
                try{
                    var member=book.Latest.Sheet(s);
                    var h=Sheet(s);
                    if(!trustSheetAudit)h.VerifyBytes(Resolve(member),verified);
                    if(!h.Active||!File.Exists(h.FilePath))
                        issues[s]=s+" 记录已暂停或文件缺失。";
                    else if(!member.Matches(h.Head()))
                        issues[s]=s+" 有未提交到整套项目的版本。";
                    // A save outside the history writer can occur between
                    // History.Verify and acquisition of the project lease.
                    // Reuse immutable chunk checks only, never the mutable file.
                    else if(Codec.HashFile(h.FilePath)!=member.Sha)
                        issues[s]=s+" 磁盘内容与整套项目不符。";
                    else issues[s]=null;
                }catch(Exception ex){
                    if(strict)throw;
                    issues[s]=s+" 待核。"+ex.Message;
                }
            }
            return book.Active.Values.OrderBy(e=>book.Inherited.Contains(e.Id)?0:1).ThenBy(e=>e.Number).Select(e=>{
                string issue=issues[e.PlanName]??issues[e.FrontName];
                if(issue==null&&(book.Latest.Sheet(e.PlanName).Sha!=e.PlanSha||book.Latest.Sheet(e.FrontName).Sha!=e.FrontSha))
                    issue="已提交的图纸内容改变，原关联需重新核对。";
                bool inherited=book.Inherited.Contains(e.Id);
                return new ObjectLinkView{Record=e,Current=issue==null,Issue=issue,Inherited=inherited,
                    SourceHeadId=inherited?book.SourceHeadId:null};
            }).ToArray();
        }

        // Snapshot on disk only. The CAD command must also check unsaved documents.
        public ObjectLinkState ObjectLinks(){
            Codec.Require(Exists,"请先建立图纸项目。");
            using(Lease()){
                var book=LoadLinks();
                return new ObjectLinkState{Project=book.Latest,HeadId=book.Head,Log=book.Events.ToArray(),
                    HasInheritanceSnapshot=book.SourceHeadId!=null,InheritanceIssue=book.InheritanceIssue,
                    Active=LinkViews(book,false,false,CancellationToken.None)};
            }
        }

        public ObjectLinkAudit VerifyObjectLinks(){
            return VerifyObjectLinks(null,false);
        }
        // Invoke outside Lease()/History.Acquire(). Only ProjectStore.Verify may
        // reuse its freshly checked projects and historical chunks in this call.
        internal ObjectLinkAudit VerifyObjectLinks(IList<ProjectStamp> verifiedVersions,bool trustSheetAudit,
                CancellationToken cancel=default(CancellationToken)){
            cancel.ThrowIfCancellationRequested();
            Codec.Require(Exists,"请先建立图纸项目。");
            using(Lease()){
                CheckLinkPaths();
                if(!Directory.Exists(LinkDirectory)&&!File.Exists(LinkTip)&&!File.Exists(SeedPath)&&!Directory.Exists(SeedPath)&&
                   (verifiedVersions==null?Head():verifiedVersions.Last()).InheritedLinksId==null)return new ObjectLinkAudit();
                var book=LoadLinks(verifiedVersions,cancel);
                var rows=LinkViews(book,trustSheetAudit&&verifiedVersions!=null,true,cancel);
                return new ObjectLinkAudit{Events=book.Events.Count,Active=rows.Length,
                    Stale=rows.Count(r=>!r.Current),Inherited=rows.Count(r=>r.Inherited),IndexBytes=book.IndexBytes};
            }
        }

        public ObjectLinkRecord ConfirmObjectLink(string expectedProjectId,string expectedHeadId,
            string planName,string planSha,string planHandle,string frontName,string frontSha,string frontHandle,
            string note,string context=null,string replaces=null){
            Codec.Require(Exists,"请先建立图纸项目。");
            using(Lease()){
                var book=LoadLinks();
                ExpectLinks(book,expectedProjectId,expectedHeadId);
                var plan=book.Latest.Sheet(planName);
                var front=book.Latest.Sheet(frontName);
                return PublishLink(book,new ObjectLinkRecord{Action=replaces==null?"确认":"重新确认",Target=replaces,Note=note??"",Context=context,
                    PlanName=plan.Name,PlanSha=planSha,PlanHandle=LinkHandle(planHandle),
                    FrontName=front.Name,FrontSha=frontSha,FrontHandle=LinkHandle(frontHandle)});
            }
        }

        public ObjectLinkRecord RevokeObjectLink(string expectedProjectId,string expectedHeadId,string linkId,string note){
            Codec.Require(Exists,"请先建立图纸项目。");
            using(Lease()){
                var book=LoadLinks();
                ExpectLinks(book,expectedProjectId,expectedHeadId);
                Codec.Require(Codec.IsSha(linkId)&&book.Active.ContainsKey(linkId),"请指定仍有效或待核的关联。");
                var r=book.Active[linkId];
                return PublishLink(book,new ObjectLinkRecord{Action=book.Inherited.Contains(r.Id)?"撤销继承":"撤销",Target=r.Id,Note=note??"",Context=r.Context,
                    PlanName=r.PlanName,PlanSha=r.PlanSha,PlanHandle=r.PlanHandle,
                    FrontName=r.FrontName,FrontSha=r.FrontSha,FrontHandle=r.FrontHandle});
            }
        }

        ObjectLinkRecord PublishLink(LinkBook book,ObjectLinkRecord e){
            var project=book.Latest;
            string previous=book.Head;
            e.Format=LinkFormat;e.Series=project.Series;e.Number=book.Events.Count+1;
            e.Parent=previous;e.ProjectId=project.Id;e.ProjectNumber=project.Number;
            e.Time=DateTime.UtcNow.ToString("o",CultureInfo.InvariantCulture);
            var bytes=Codec.Encode(e);
            Codec.Require(bytes.Length<=LinkRecordMax,"关联记录过长。");
            e.Id=Codec.Hash(bytes);
            book.Accept(e);
            var pair=new[]{project.Sheet(e.PlanName),project.Sheet(e.FrontName)};
            foreach(var s in pair)Codec.Require(s.Matches(Sheet(s.Name).EnsureCurrent()),s.Name+" 有尚未提交的版本。");
            CheckLinkPaths();
            if(!File.Exists(LinkTip))Codec.NewFile(LinkTip,TipBytes(project.Series,""));
            Codec.DirectoryAt(LinkDirectory);
            if(book.Staged!=null)File.Move(book.Staged,Path.Combine(LinkDirectory,LinkFileName(e.Number-1,previous)));
            var stage=Path.Combine(LinkDirectory,e.Id+".stage");
            string final=Path.Combine(LinkDirectory,LinkFileName(e.Number,e.Id));
            Codec.NewFile(stage,bytes);
            if(ObjectLinkBoundary!=null)ObjectLinkBoundary("prepared");
            // A valid pointer on its own does not establish that its ancestors
            // and a worktree's inherited snapshot still exist after staging.
            // Reload under the already-held lease. A damaged predecessor must
            // not turn a rejected write into a newly published broken chain.
            ExpectLinks(LoadLinks(),project.Id,previous);
            VerifySnapshot(pair);
            Codec.Require(!Pending&&Head().Id==project.Id&&ReadLinkTip(project.Series)==previous&&
                !File.Exists(final)&&!Directory.Exists(final),"关联确认期间项目有变化。");
            DecodeLink(stage,e.Id);
            var next=Path.Combine(Meta,"links-"+Guid.NewGuid().ToString("N")+".tmp");
            Codec.NewFile(next,TipBytes(project.Series,e.Id));
            File.Replace(next,LinkTip,null);
            if(ObjectLinkBoundary!=null)ObjectLinkBoundary("published");
            // A temporarily locked stage is still a committed, readable record.
            try{File.Move(stage,final);}
            catch(IOException){DecodeLink(stage,e.Id);}
            catch(UnauthorizedAccessException){DecodeLink(stage,e.Id);}
            return e;
        }
    }
}
