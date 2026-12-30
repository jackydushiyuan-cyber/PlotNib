// An immutable project checkpoint refers to saved DWG versions in one directory.
// The checkpoint is published last, under the SAME directory lock as individual saves.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;

namespace PlotNib {
    [DataContract]
    public sealed class SheetRef {
        [DataMember] public string Name,Id,Sha;
        [DataMember] public int Version;
        [DataMember] public long Bytes;
        public string Code {get{return "v"+Version.ToString("0000",CultureInfo.InvariantCulture);}}
        public static SheetRef Of(Revision r){
            return new SheetRef{Name=r.File,Id=r.Id,Sha=r.Sha256,Version=r.Number,Bytes=r.Bytes};
        }
        public bool Matches(Revision r){
            return r!=null&&r.Id==Id&&r.Number==Version&&r.Bytes==Bytes&&r.Sha256==Sha&&ProjectStore.Same(Name,r.File);
        }
    }
    [DataContract]
    public sealed class ProjectStamp {
        [DataMember] public int Number;
        [DataMember] public string Format,Series,Time,Parent,Note,Action;
        [DataMember(EmitDefaultValue=false)] public string Origin,Label,Restored;
        [DataMember(EmitDefaultValue=false)] public string InheritedLinksId;
        [DataMember] public SheetRef[] Sheets;
        public string Id;
        public string Code {get{return "p"+Number.ToString("0000",CultureInfo.InvariantCulture);}}
        public string Date {get{return DateTime.ParseExact(Time,"o",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind).ToLocalTime().ToString("MM-dd HH:mm");}}
        public SheetRef Sheet(string name){
            var found=Sheets.FirstOrDefault(s=>ProjectStore.Same(s.Name,name));
            Codec.Require(found!=null,"当前图纸不在这套项目中。");return found;
        }
        public string Description {get{return Code+"    "+Date+"    "+Action+"    "+Note;}}
    }
    public sealed class SheetStatus {
        public SheetRef Last;
        public Revision Local;
        public string Issue;
        internal string ReviewedProject;
        internal string[] ExternalLinks {get;set;}
        public string DiskSha {get;internal set;}
        public bool External {get{return Issue==null&&DiskSha!=null&&Local!=null&&DiskSha!=Local.Sha256;}}
        public bool Changed {get{return Issue==null&&Local!=null&&(External||Last.Id!=Local.Id);}}
        public string Caption {get{
            string prefix=Last.Name+"   "+Last.Code+"   ";
            if(Issue!=null)return prefix+Issue;
            if(External)return prefix+"外部改动，待接入   "+Last.Sha.Substring(0,9)+" → "+DiskSha.Substring(0,9);
            if(!Changed)return prefix+"已提交";
            return prefix+"→ "+Local.Code+(Local.Sha256==Last.Sha?"  仅记录变化":Local.Action==History.ExternalAction?"  已接入，待提交":"  图纸已变");
        }}
    }
    public sealed class SetReport {
        public int Projects,Sheets,Revisions,Chunks;
        public int LinkEvents,ActiveLinks,StaleLinks,InheritedLinks;
        public long Stored,Index,Work;
        public long ChunkReads,ChunkReuses,ChunkReadBytes,ChunkReuseBytes;
        public long Raw,PeakBlockReferences;
        public readonly List<string> Issues=new List<string>();
        internal const string Scope="只核对已登记图纸，未核对外部参照。请在引用它们的图中另行运行 DWGPXREF。";
        public string Summary(){
            return Projects+" 个项目版本，"+Sheets+" 张图，"+Revisions+" 条单图记录\r\n"+
                Scope+"\r\n"+
                StorageReport.Usage(Raw,Stored,Chunks,PeakBlockReferences)+
                StorageReport.Audit(ChunkReads,ChunkReuses)+
                "项目与单图索引 "+StorageReport.Size(Index)+"，操作与暂存 "+StorageReport.Size(Work)+"\r\n"+
                "跨图关联 "+ActiveLinks+" 对，其中继承 "+InheritedLinks+" 对，待核 "+StaleLinks+" 对，本地记录 "+LinkEvents+" 条。\r\n"+
                "不含工作图、比较文件、导出文件和独立工作副本。\r\n"+
                (Issues.Count==0?"版本关系、已登记图纸内容和步骤均通过校验。":String.Join("\r\n",Issues.Take(24)));
        }
    }
    public sealed partial class History {
        internal const string ExternalAction="外部接入";
        internal string ReviewDisk(){
            CheckPaths();
            using(var input=Codec.Reader(FilePath))using(var sha=SHA256.Create()){
                var length=input.Length;
                Codec.Require(length>=64&&length<=MaxFile,Name+" 文件过小或超过 4 GiB。");
                var header=new byte[64];
                Codec.Require(input.Read(header,0,header.Length)==header.Length,Name+" 文件读取不完整。");
                Header(header);input.Position=0;
                var digest=Codec.Hex(sha.ComputeHash(input));
                Codec.Require(input.Length==length&&input.Position==length,Name+" 正在写入，请稍后重新核对。");
                return digest;
            }
        }
        // Called under the existing project lease. Enroll/Capture acquire the same lock.
        internal Revision StageExternal(string digest){
            CheckPaths();
            var candidate=Store();
            Codec.Require(candidate.Sha256==digest,Name+" 在接入期间被修改，请重新核对。");
            return candidate;
        }
        internal Revision IndexExternal(Revision candidate,Revision previous,string note,string[] links){
            CheckPaths();
            Codec.Require(Active&&Head().Id==previous.Id,Name+" 的单图记录已变化，请重新核对。");
            return Append(candidate,previous,ExternalAction,note,"",links:links);
        }
        // Caller holds the directory lease. Never substitute the bytes of a stale enrolled file.
        internal Revision JoinProject(string[] initialLinks){
            CheckPaths();
            foreach(var p in new[]{Root,objects,Folder,log})Codec.DirectoryAt(p);
            var v=Head();
            if(v==null)v=Append(Store(),null,"起点",initialLinks==null?"项目起点":"工作副本起点","",null,null,null,initialLinks);
            else Codec.Require(initialLinks==null&&v.Sha256==Codec.HashFile(FilePath),Name+" 与原历史不一致。请先单独核对该图。");
            if(!File.Exists(flag))Codec.NewFile(flag,System.Text.Encoding.ASCII.GetBytes("plotnib/1\n"));
            return v;
        }
        internal void VerifyBytes(Revision r,HashSet<string> verified){
            CheckPaths();
            if(!verified.Add(r.Id))return;
            long size=0;
            using(var digest=SHA256.Create()){
                var bytes=new byte[(int)Math.Min(Chunk,r.Bytes)];
                foreach(var key in r.Parts){
                    int count=(int)Math.Min(r.Bytes-size,Chunk);
                    ReadChunk(key,bytes,count,r.Code);
                    if(size==0)Header(bytes);
                    digest.TransformBlock(bytes,0,count,null,0);size+=count;
                }
                digest.TransformFinalBlock(new byte[0],0,0);
                Codec.Require(Codec.Hex(digest.Hash)==r.Sha256&&size==r.Bytes,Name+" 历史内容校验失败。");
            }
        }
        internal Revision SetRollback(Revision was,Revision goal,string note){
            CheckPaths();
            Codec.Require(Active&&Head().Id==was.Id&&Get(goal.Number).Id==goal.Id&&Codec.HashFile(FilePath)==goal.Sha256,
                Name+" 的状态已改变，不能写入回退记录。");
            return Append(goal,was,"回滚",note,goal.Id);
        }
    }
    public sealed partial class ProjectStore {
        public readonly string DirectoryPath,Root,Meta,Log;
        public const int MaxSheets=500;
        const string Schema="plotnib/project/1";
        internal static readonly StringComparer Names=StringComparer.OrdinalIgnoreCase;
        public static bool Same(string a,string b){return Names.Equals(a,b);}
        public static void PlainChain(string path){
            var p=new DirectoryInfo(Path.GetFullPath(path));
            while(p!=null){Codec.Plain(p.FullName);p=p.Parent;}
        }
        public ProjectStore(string path){
            Codec.Require(!String.IsNullOrWhiteSpace(path)&&Path.IsPathRooted(path)&&!path.StartsWith(@"\\",StringComparison.Ordinal),"请选择本机项目文件夹。");
            DirectoryPath=new DirectoryInfo(path).FullName;
            Codec.Require(!DirectoryPath.StartsWith(@"\\")&&!DirectoryPath.Split('\\').Any(s=>Same(s,".plotnib")),"请使用历史目录以外的本机文件夹。");
            Root=Path.Combine(DirectoryPath,".plotnib");Meta=Path.Combine(Root,"project");Log=Path.Combine(Meta,"log");
            CheckRoot();
        }
        void CheckRoot(){
            PlainChain(Log);
            Codec.Require(Path.Combine(Log,new string('x',78)).Length<260,"项目路径过长，建议使用较短的项目目录。");
            Codec.Plain(Path.Combine(Root,"writer.lock"));
        }
        public static void SimpleName(string s,bool drawing){
            Codec.Require(!String.IsNullOrWhiteSpace(s)&&s.Length<=(drawing?180:40)&&s==s.Trim()&&!s.Any(Char.IsControl)&&
                s.IndexOfAny(Path.GetInvalidFileNameChars())<0&&s!="."&&s!=".."&&!s.EndsWith(".")&&!Same(s,".plotnib")&&
                !Regex.IsMatch(s,@"\A(?:con|prn|aux|nul|clock\$|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³])\s*(?:\.|\z)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)
                &&(!drawing||(s.Length>4&&s.EndsWith(".dwg",StringComparison.OrdinalIgnoreCase))),drawing?"请选择同文件夹中的 DWG 文件。":"工作副本名称不可作为本地目录名。");
        }
        public History Sheet(string name){
            SimpleName(name,true);
            var h=new History(Path.Combine(DirectoryPath,name));
            Codec.Require(Same(h.Root,Root)&&h.FilePath.Length<250&&Path.Combine(h.Folder,"log",new string('x',78)).Length<260,"图纸路径过长或离开项目目录。");
            Codec.Plain(h.FilePath);return h;
        }
        public bool Exists {get{return Directory.Exists(Log)&&Directory.GetFiles(Log,"*.json").Length>0;}}
        public bool Pending {get{return Directory.Exists(Meta)&&Directory.GetFiles(Meta,"tx-*.json").Length>0;}}
        IDisposable Lease(bool allowInterrupted=false){
            CheckRoot();Codec.Require(Directory.Exists(DirectoryPath),"找不到项目文件夹。");
            var lease=History.Acquire(Root);
            try{
                CheckRoot();Codec.DirectoryAt(Meta);Codec.DirectoryAt(Log);
                Codec.Require(allowInterrupted||!Pending,"上次项目回退没有结束，请执行 DWGPRECOVER。");
                return lease;
            }catch{lease.Dispose();throw;}
        }
        static string FileId(string f){return Path.GetFileNameWithoutExtension(f).Substring(9);}
        string[] Files(){
            CheckRoot();if(!Directory.Exists(Log))return new string[0];
            var all=Directory.GetFiles(Log,"*.json");Array.Sort(all,StringComparer.Ordinal);
            for(int i=0;i<all.Length;i++){
                var s=Path.GetFileNameWithoutExtension(all[i]);
                Codec.Require(s.Length==73&&s.StartsWith((i+1).ToString("D8",CultureInfo.InvariantCulture)+"-",StringComparison.Ordinal)&&
                    Codec.IsSha(FileId(all[i])),"项目历史编号不连续或文件名异常。");
            }
            return all;
        }
        static void CheckSet(IEnumerable<string> names){
            var a=names.ToArray();
            Codec.Require(a.Length>0&&a.Length<=MaxSheets&&a.Distinct(Names).Count()==a.Length,"请选择 1 至 500 张不同的图纸。");
            foreach(var s in a)SimpleName(s,true);
        }
        static void Validate(ProjectStamp item){
            DateTime dt;
            Codec.Require(item!=null&&item.Format==Schema&&item.Number>0&&item.Number<100000000&&
                item.Series!=null&&Regex.IsMatch(item.Series,@"\A[0-9a-f]{32}\z")&&
                DateTime.TryParseExact(item.Time,"o",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out dt)&&
                item.Note!=null&&Codec.Text(item.Note,160).Length>0&&!String.IsNullOrEmpty(item.Action)&&Codec.Text(item.Action,24)==item.Action&&
                ((item.Number==1&&item.Parent=="")||(item.Number>1&&Codec.IsSha(item.Parent)))&&
                (item.Origin==null?item.Label==null:Codec.IsSha(item.Origin)&&item.Label!=null)&&
                (item.InheritedLinksId==null||(item.Origin!=null&&Codec.IsSha(item.InheritedLinksId)))&&
                (item.Restored==null||Codec.IsSha(item.Restored))&&item.Sheets!=null&&item.Sheets.All(x=>x!=null&&x.Version>0&&x.Bytes>=64&&Codec.IsSha(x.Id)&&Codec.IsSha(x.Sha)),
                "项目记录格式错误。");
            if(item.Origin!=null)SimpleName(item.Label,false);
            CheckSet(item.Sheets.Select(s=>s.Name));
        }
        static bool SameSet(ProjectStamp left,ProjectStamp right){
            return left.Sheets.Select(s=>s.Name).SequenceEqual(right.Sheets.Select(s=>s.Name),Names);
        }
        static ProjectStamp Read(string[] paths,int i){
            Codec.Require(i>=0&&i<paths.Length,"没有这个项目版本。");
            var p=paths[i];Codec.Plain(p);
            Codec.Require(new FileInfo(p).Length<=2*1024*1024,"项目清单过大。");
            var bytes=File.ReadAllBytes(p);
            Codec.Require(Codec.Hash(bytes)==FileId(p),"项目清单摘要错误。");
            var result=Codec.Decode<ProjectStamp>(bytes);Validate(result);
            Codec.Require(result.Number==i+1&&result.Parent==(i==0?"":FileId(paths[i-1])),"项目历史关系异常。");
            result.Id=FileId(p);return result;
        }
        public List<ProjectStamp> Versions(){
            var files=Files();var items=new List<ProjectStamp>();var seen=new HashSet<string>();
            for(int i=0;i<files.Length;i++){
                var r=Read(files,i);
                Codec.Require(i==0||(items[0].Series==r.Series&&items[0].Origin==r.Origin&&items[0].Label==r.Label&&
                    items[0].InheritedLinksId==r.InheritedLinksId&&SameSet(r,items[0])),"项目归属或成员被改变。");
                Codec.Require(r.Restored==null||seen.Contains(r.Restored),"缺少项目回退来源。");
                items.Add(r);seen.Add(r.Id);
            }
            return items;
        }
        public ProjectStamp Head(){var fs=Files();return fs.Length==0?null:Read(fs,fs.Length-1);}
        public ProjectStamp Get(int n){return Read(Files(),n-1);}
        public Revision Resolve(SheetRef source){
            var h=Sheet(source.Name);var target=h.Get(source.Version);
            Codec.Require(source.Matches(target),"项目与单图版本不符，已停止处理 "+source.Name);return target;
        }
        ProjectStamp Publish(ProjectStamp last,string action,string note,SheetRef[] contents,string restored=null,string origin=null,string label=null,string inheritedLinksId=null){
            var item=new ProjectStamp{Format=Schema,Number=last==null?1:last.Number+1,Parent=last==null?"":last.Id,
                Series=last==null?Guid.NewGuid().ToString("N"):last.Series,Origin=last==null?origin:last.Origin,Label=last==null?label:last.Label,
                InheritedLinksId=last==null?inheritedLinksId:last.InheritedLinksId,
                Time=DateTime.UtcNow.ToString("o",CultureInfo.InvariantCulture),Action=action,Note=Codec.Text(note,160),Sheets=contents,Restored=restored};
            Validate(item);
            var current=Head();
            Codec.Require(last==null?current==null:current!=null&&current.Id==last.Id&&SameSet(item,current),"项目已有新记录，请刷新。");
            byte[] bytes=Codec.Encode(item);item.Id=Codec.Hash(bytes);
            Codec.NewFile(Path.Combine(Log,item.Number.ToString("D8",CultureInfo.InvariantCulture)+"-"+item.Id+".json"),bytes);
            return item;
        }
        internal static string Message(string text){
            var note=Codec.Text(text,140);Codec.Require(note.Length>0,"请填写项目说明。");return note;
        }
        public ProjectStamp Create(IEnumerable<string> names,string title){
            return Initialize(names,title,null,null,null);
        }
        ProjectStamp Initialize(IEnumerable<string> names,string title,ProjectStamp source,string label,Dictionary<string,string[]> seeds,byte[] inheritedLinks=null){
            var files=names.OrderBy(s=>s,Names).ToArray();CheckSet(files);title=Message(title);
            using(Lease()){
                Codec.Require(!Exists,"本目录已有图纸项目。");
                var histories=files.Select(Sheet).ToArray();
                // Check all candidates before enabling any of them.
                foreach(var h in histories){
                    Codec.Require(File.Exists(h.FilePath),"找不到图纸 "+h.Name);
                    var old=h.Head();
                    if(old!=null)Codec.Require(source==null&&Codec.HashFile(h.FilePath)==old.Sha256,"磁盘与单图历史不符，请先核对 "+h.Name);
                    using(var f=Codec.Reader(h.FilePath)){
                        var b=new byte[6];Codec.Require(f.Length>=64&&f.Length<=4294967296L&&f.Read(b,0,6)==6&&Regex.IsMatch(System.Text.Encoding.ASCII.GetString(b),@"^AC10\d\d$"),h.Name+" 文件头或大小异常。");
                    }
                }
                var refs=new List<SheetRef>();
                foreach(var h in histories){
                    var v=h.JoinProject(seeds==null?null:seeds[h.Name]);
                    if(source!=null)Codec.Require(source.Sheet(h.Name).Sha==v.Sha256,"复制后图纸校验失败。");
                    refs.Add(SheetRef.Of(v));
                }
                VerifySnapshot(refs);
                var inheritedLinksId=InstallLinkSeed(source,label,inheritedLinks);
                return Publish(null,source==null?"建立项目":"独立工作副本",title,refs.ToArray(),null,source==null?null:source.Id,label,inheritedLinksId);
            }
        }
        void CheckMember(SheetRef s,HashSet<string> checkedBytes){
            var h=Sheet(s.Name);var actual=h.EnsureCurrent();
            Codec.Require(s.Matches(actual),"检查时版本已变化，请重新提交 "+s.Name);
            var manifest=h.Get(actual.Number);
            Codec.Require(s.Matches(manifest),"核对时索引已变化，请重试 "+s.Name);
            h.VerifyBytes(manifest,checkedBytes);
        }
        void CheckDisk(SheetRef s){
            Codec.Require(Codec.HashFile(Sheet(s.Name).FilePath)==s.Sha,"提交期间有图纸保存，请重新核对 "+s.Name);
        }
        void VerifySnapshot(IEnumerable<SheetRef> sheets){
            var checkedBytes=new HashSet<string>();
            foreach(var s in sheets)CheckMember(s,checkedBytes);
            foreach(var s in sheets)CheckDisk(s);
        }
        // Only read-only previews use concurrent file I/O. Keep the second disk
        // sweep separate; never carry checked bytes across sheets or passes.
        internal void VerifyViewSnapshot(SheetRef[] sheets,Action<int> progress){
            int count=sheets.Length,step=count>=16?8:1;
            var options=new System.Threading.Tasks.ParallelOptions{MaxDegreeOfParallelism=4};
            foreach(bool disk in new[]{false,true}){
                Action<int> check=i=>{
                    if(disk)CheckDisk(sheets[i]);else CheckMember(sheets[i],new HashSet<string>());
                };
                for(int start=0;start<count;start+=step){
                    int end=Math.Min(start+step,count);
                    if(step==1)check(start);
                    else try{System.Threading.Tasks.Parallel.For(start,end,options,check);}
                    catch(AggregateException e){throw new InvalidDataException(e.Flatten().InnerExceptions[0].Message,e);}
                    // Progress (including host cancellation) runs on the caller only.
                    progress(((disk?count:0)+end)*50/count);
                }
            }
        }
        public List<SheetStatus> Status(ProjectStamp basis,bool hash=true){
            var changes=new List<SheetStatus>();
            foreach(var s in basis.Sheets){
                var row=new SheetStatus{Last=s};changes.Add(row);
                try{
                    var h=Sheet(s.Name);
                    Codec.Require(h.Active&&File.Exists(h.FilePath),"未启用记录或文件缺失");
                    row.Local=hash?h.EnsureCurrent():h.Head();
                    Codec.Require(row.Local!=null&&row.Local.Number>=s.Version,"找不到已提交的单图版本");
                    if(hash)Resolve(s);
                }catch(Exception ex){row.Issue=ex.Message;}
            }
            return changes;
        }
        // Read-only. The stricter Status/Commit pair remains unchanged for existing clients.
        public List<SheetStatus> ReviewExternal(ProjectStamp basis){
            var last=Head();
            Codec.Require(!Pending&&basis!=null&&last!=null&&last.Id==basis.Id,"项目状态已变化，请先刷新。");
            var rows=Status(last,false);
            foreach(var row in rows){
                if(row.Issue!=null)continue;
                try{
                    Resolve(row.Last);
                    row.DiskSha=Sheet(row.Last.Name).ReviewDisk();
                    Codec.Require(!row.External||row.Last.Id==row.Local.Id,
                        "单图已有新版本 "+row.Local.Code+"，磁盘又被改写。请先核对两个版本。");
                    row.ReviewedProject=last.Id;
                }catch(Exception ex){row.Issue=ex.Message;}
            }
            return rows;
        }
        static string[] CheckedLinks(string name,string[] links){
            if(links==null)return null;
            var copy=(string[])links.Clone();
            var handles=new HashSet<string>();var origins=new HashSet<string>();long size=0;
            foreach(var entry in copy){
                var pair=(entry??"").Split(':');
                Codec.Require(pair.Length==2&&Change.ValidId(pair[0])&&Change.ValidOrigin(pair[1])&&
                    handles.Add(pair[0])&&origins.Add(pair[1]),name+" 图元来源缺失或重复，请重新核对。");
                size+=entry.Length+1;
            }
            Codec.Require(size<=64L*1024*1024,name+" 图元来源索引过大。");
            return copy;
        }
        // Only the project stamp publishes the set. A crash before Publish can leave
        // ordinary uncommitted single-sheet versions; the next review reuses them.
        // Neither this path nor its retry replaces or writes any DWG.
        public ProjectStamp CommitExternal(string expected,string note,IList<SheetStatus> confirmed){
            return CommitExternal(expected,note,confirmed,null);
        }
        // Only the CAD command can vouch for a drawing open in this editor.
        // The synchronous command holds the current document lock. A DWG opened
        // read/write by AutoCAD cannot also be pinned with FileShare.Read alone.
        internal ProjectStamp CommitExternal(string expected,string note,IList<SheetStatus> confirmed,
                                            ISet<string> editorPaths){
            note=Message(note);
            using(Lease()){
                var last=Versions().Last();
                Codec.Require(last.Id==expected,"项目已有新提交，请刷新。");
                var sheets=last.Sheets;
                Codec.Require(confirmed!=null&&confirmed.Count==sheets.Length&&
                    confirmed.All(r=>r!=null&&r.Issue==null&&r.ReviewedProject==expected&&r.Last!=null&&r.Local!=null&&Codec.IsSha(r.DiskSha))&&
                    confirmed.Any(r=>r.External),"请核对整套图纸并确认外部改动。");
                var histories=sheets.Select(s=>Sheet(s.Name)).ToArray();
                var tips=new Revision[sheets.Length];
                var staged=new Revision[sheets.Length];
                var digests=new string[sheets.Length];
                var links=new string[sheets.Length][];
                var pins=new List<FileStream>();
                try{
                    // writer.lock only coordinates PlotNib. Keep outside writers and
                    // renames out of the verification-to-publication window as well.
                    foreach(var h in histories){
                        try{
                            var share=editorPaths!=null&&editorPaths.Contains(h.FilePath)?FileShare.ReadWrite:FileShare.Read;
                            pins.Add(File.Open(h.FilePath,FileMode.Open,FileAccess.Read,share));
                        }
                        catch(IOException e){throw new IOException("无法稳定读取 "+h.Name+"，请确认文件存在并已完成保存。",e);}
                    }
                    var verified=new HashSet<string>();
                    for(int i=0;i<sheets.Length;i++){
                        var s=sheets[i];var row=confirmed[i];var h=histories[i];
                        var tip=tips[i]=h.Head();var digest=digests[i]=row.DiskSha;
                        Codec.Require(s.Id==row.Last.Id&&Same(s.Name,row.Last.Name)&&h.Active&&tip!=null&&tip.Number>=s.Version&&
                            (!row.External||row.Local.Id==s.Id),h.Name+" 的记录与确认清单不符，请重新核对。");
                        bool resumed=row.External&&tip.Parent==s.Id&&tip.Action==History.ExternalAction&&tip.Note==note&&tip.Sha256==digest;
                        Codec.Require((tip.Id==row.Local.Id||resumed)&&(tip.Sha256==digest||tip.Id==s.Id&&row.External)&&
                            h.ReviewDisk()==digest,h.Name+" 在确认期间发生变化，请重新核对。");
                        if(tip.Sha256!=digest)links[i]=CheckedLinks(h.Name,row.ExternalLinks);
                        h.VerifyBytes(Resolve(s),verified);
                        if(tip.Id!=s.Id)h.VerifyBytes(h.Get(tip.Number),verified);
                    }
                    // Stage the complete set before adding the first revision.
                    for(int i=0;i<sheets.Length;i++)
                        if(tips[i].Sha256!=digests[i])staged[i]=histories[i].StageExternal(digests[i]);
                    for(int i=0;i<sheets.Length;i++)if(staged[i]!=null){
                        tips[i]=histories[i].IndexExternal(staged[i],tips[i],note,links[i]);
                        Reached("external-indexed",i);
                    }
                    var refs=tips.Select(SheetRef.Of).ToArray();
                    VerifySnapshot(refs);
                    return Publish(last,"接入并提交",note,refs);
                }finally{foreach(var pin in pins)pin.Dispose();}
            }
        }
        public ProjectStamp Commit(string expected,string note,string[] confirmed=null){
            note=Message(note);
            using(Lease()){
                var last=Versions().Last();
                Codec.Require(last.Id==expected,"项目已有新提交，请刷新。");
                var refs=last.Sheets.Select(s=>{
                    Resolve(s);var r=Sheet(s.Name).EnsureCurrent();
                    Codec.Require(r.Number>=s.Version,"单图历史缺失，请检查 "+s.Name);return SheetRef.Of(r);
                }).ToArray();
                Codec.Require(confirmed==null||refs.Select(s=>s.Id).SequenceEqual(confirmed),"确认期间有图纸更新，请重新核对。");
                VerifySnapshot(refs);
                return Publish(last,refs.Any(s=>last.Sheet(s.Name).Id!=s.Id)?"提交":"节点",note,refs);
            }
        }
        public static string[] Compare(ProjectStamp a,ProjectStamp b){
            Codec.Require(SameSet(a,b),"项目成员不一致。");
            return a.Sheets.Select(s=>{
                var next=b.Sheet(s.Name);
                return (s.Sha!=next.Sha?"图纸变化":s.Id!=next.Id?"内容相同":"未变")+"   "+s.Name+"   "+s.Code+" → "+next.Code+"   "+s.Sha.Substring(0,9)+" → "+next.Sha.Substring(0,9);
            }).ToArray();
        }
        public SetReport Verify(CancellationToken cancel){
            return Verify(cancel,null);
        }
        public SetReport Verify(CancellationToken cancel,Action<int,string> progress){
            cancel.ThrowIfCancellationRequested();
            Codec.Require(!Pending,"回退尚未结束，请先用 DWGPRECOVER 完成。");
            var all=Versions();Codec.Require(all.Count>0,"还没有项目记录。");
            var last=all.Last();var report=new SetReport{Projects=all.Count,Sheets=last.Sheets.Length};
            var usage=new History.BlockUsage();
            foreach(var f in Files())report.Index+=new FileInfo(f).Length;
            for(int i=0;i<last.Sheets.Length;i++){
                cancel.ThrowIfCancellationRequested();
                var member=last.Sheets[i];
                if(progress!=null)progress(i*95/report.Sheets,"核对已登记图纸 "+(i+1)+" / "+report.Sheets+"  "+member.Name);
                cancel.ThrowIfCancellationRequested();
                try{
                    var history=Sheet(member.Name);
                    List<Revision> revs;
                    var checkedHistory=history.VerifyHistory(cancel,null,out revs);
                    report.Revisions+=checkedHistory.Versions;report.Work+=checkedHistory.Work+checkedHistory.Staged;report.Index+=checkedHistory.Index;
                    report.ChunkReads+=checkedHistory.ChunkReads;report.ChunkReadBytes+=checkedHistory.ChunkReadBytes;
                    report.ChunkReuses+=checkedHistory.ChunkReuses;report.ChunkReuseBytes+=checkedHistory.ChunkReuseBytes;
                    report.Issues.AddRange(checkedHistory.Issues.Select(x=>member.Name+"  "+x));
                    // Versions() checks SameSet, including member order. Use the
                    // exact, contiguous manifests that were just verified.
                    foreach(var set in all){
                        var s=set.Sheets[i];
                        Codec.Require(s.Version<=revs.Count&&s.Matches(revs[s.Version-1]),set.Code+" 的图纸引用异常。");
                    }
                    foreach(var rev in revs){
                        cancel.ThrowIfCancellationRequested();
                        usage.Add(rev);
                    }
                }catch(OperationCanceledException){throw;}
                catch(Exception ex){report.Issues.Add(member.Name+"  "+ex.Message);}
            }
            if(progress!=null)progress(95,"核对跨图关联与项目版本");
            cancel.ThrowIfCancellationRequested();
            try{
                var links=VerifyObjectLinks(all,report.Issues.Count==0,cancel);
                report.LinkEvents=links.Events;report.ActiveLinks=links.Active;report.StaleLinks=links.Stale;report.InheritedLinks=links.Inherited;
                report.Index+=links.IndexBytes;
            }catch(OperationCanceledException){throw;}
            catch(Exception ex){report.Issues.Add("关联历史  "+ex.Message);}
            Codec.Require(!Pending&&Head().Id==last.Id,"校验时有新版本，请重新检查。");
            cancel.ThrowIfCancellationRequested();
            report.Chunks=usage.Count;report.Stored=usage.Stored;
            report.Raw=usage.Raw;report.PeakBlockReferences=usage.Peak;return report;
        }
    }
}
