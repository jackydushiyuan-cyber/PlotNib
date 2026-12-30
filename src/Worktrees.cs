using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PlotNib {
    // Working files are always distinct files. No hard links or absolute paths in the manifest.
    public sealed class TreeLink {
        public ProjectStore Owner,Other;
        public ProjectStamp Anchor,Start,Tip;
        public string Label {get{return Tip.Label;}}
        public int Edited {get{return Tip.Sheets.Count(s=>s.Sha!=Anchor.Sheet(s.Name).Sha);}}
        public string Description {get{return Label+"    从 "+Anchor.Code+" 分出    副本 "+Tip.Code+"    "+Edited+" 张内容不同    "+Tip.Note;}}
        public string Receipt(SheetRef incoming){return "wt:"+Tip.Series+":"+incoming.Id;}
        // The user may leave the selection dialog open while another editor commits.
        // Acquire in master -> fork order only for the final check and CAD transaction.
        internal T Receive<T>(ProjectStamp project,Revision local,Func<T> apply){
            Codec.Require(Owner.Exists&&Other.Exists,"主稿或副本已移走，请重新核对。");
            using(History.Acquire(Owner.Root))
            using(History.Acquire(Other.Root)){
                Codec.Require(!Owner.Pending&&!Other.Pending&&Owner.Head().Id==project.Id&&Other.Head().Id==Tip.Id,
                    "确认期间主稿或副本的项目版本已变化，请重新核对。");
                var incoming=Tip.Sheet(local.File);
                Codec.Require(Owner.Sheet(local.File).EnsureCurrent().Id==local.Id&&
                    incoming.Matches(Other.Sheet(local.File).EnsureCurrent()),
                    "确认期间图纸已另存或更新，请重新核对。");
                return apply();
            }
        }
        public Revision Baseline(History primary,Revision local,History incoming,RevisionGraph graph){
            Codec.Require(ProjectStore.Same(primary.Root,Owner.Root)&&ProjectStore.Same(incoming.Root,Other.Root)&&
                ProjectStore.Same(primary.Name,incoming.Name),"请从同名主图接收工作副本。");
            var original=Owner.Resolve(Anchor.Sheet(primary.Name));
            var relation=new RevisionGraph(primary.Recent(Int32.MaxValue,true));
            Codec.Require(relation.Common(local,original).Id==original.Id,"主图已切到工作副本起点之前。请先核对方案来源。");
            var last=relation.LastTreeRevision(local,Tip.Series);
            if(last==null)return Other.Resolve(Start.Sheet(primary.Name));
            return graph.ById(last);
        }
        public string[] Preview(ProjectStamp current){
            var report=new List<string>();
            foreach(var sheet in Tip.Sheets){
                var initial=Anchor.Sheet(sheet.Name);var h=Owner.Sheet(sheet.Name);
                var remote=Other.Sheet(sheet.Name);var incoming=Other.Resolve(sheet);
                var here=h.EnsureCurrent();var there=remote.EnsureCurrent();
                var key=new RevisionGraph(h.Recent(Int32.MaxValue,true)).LastTreeRevision(here,Tip.Series);
                var compared=key==null?initial.Sha:new RevisionGraph(remote.Recent(Int32.MaxValue,true)).ById(key).Sha256;
                var flag=key==incoming.Id?"已接收":here.Sha256==sheet.Sha?"内容一致":
                    compared==sheet.Sha?"副本无新变化":here.Sha256==initial.Sha?"仅副本变化":"需逐项核对";
                report.Add(flag+"    "+sheet.Name+"    主图 "+here.Code+"  /  副本 "+incoming.Code+
                    (here.Id==current.Sheet(sheet.Name).Id?"":"    主图另有已保存修改")+
                    (there.Id==incoming.Id?"":"    副本另有未提交版本"));
            }
            return report.ToArray();
        }
    }

    public sealed partial class ProjectStore {
        public string TreeRoot {get{return Path.Combine(DirectoryPath,"PlotNib副本");}}
        public string ExportRoot {get{return Path.Combine(DirectoryPath,"PlotNib导出");}}
        string NewDestination(string label,bool editable){
            SimpleName(label,false);
            Codec.Require(!label.StartsWith(".dt-",StringComparison.OrdinalIgnoreCase),"该名称保留给临时目录，请换一个。");
            var parent=editable?TreeRoot:ExportRoot;PlainChain(parent);
            var path=Path.GetFullPath(Path.Combine(parent,label));
            Codec.Require(Same(Path.GetDirectoryName(path),parent)&&!File.Exists(path)&&!Directory.Exists(path),"工作副本或导出目录已存在。请使用新名称。");
            return path;
        }
        public string Checkout(ProjectStamp selected,string label,bool editable){
            return CheckoutCore(selected,label,editable,null);
        }
        static KeyValuePair<long,long> WorkingStamp(string path){
            var file=new FileInfo(path);
            Codec.Require(file.Exists&&(file.Attributes&FileAttributes.ReparsePoint)==0,"主稿图纸路径已变化。");
            return new KeyValuePair<long,long>(file.Length,file.LastWriteTimeUtc.Ticks);
        }
        void CheckDestination(string partial,string to,string parent,string label,bool editable){
            PlainChain(partial);PlainChain(parent);
            Codec.Require(Same(Path.GetFullPath(to),NewDestination(label,editable))&&Same(Path.GetDirectoryName(partial),parent),
                "目录在操作期间发生变化。");
        }
        // Only the private, unpublished fork is supplied to a trial writer.
        // Ordinary exports and historical worktrees still use the original path.
        string CheckoutCore(ProjectStamp selected,string label,bool editable,Func<ProjectStore,ProjectStamp,ProjectStamp> prepare){
            var to=NewDestination(label,editable);
            var parent=Path.GetDirectoryName(to);
            var partial=Path.GetFullPath(Path.Combine(parent,".dt-"+Guid.NewGuid().ToString("N").Substring(0,10)));
            using(Lease()){
                var record=Get(selected.Number);
                Codec.Require(record.Id==selected.Id,"选中的项目版本已变化。");
                Codec.Require(!editable||record.Origin==null,"请从项目主目录创建并列的工作副本。");
                if(prepare!=null){
                    Codec.Require(editable&&record.Id==Head().Id,"试改仅支持主项目的当前提交。");
                    VerifySnapshot(record.Sheets);
                }
                var seeds=new Dictionary<string,string[]>(Names);
                foreach(var member in record.Sheets){
                    Codec.Require(Path.Combine(to,member.Name).Length<250&&Path.Combine(partial,member.Name).Length<250,"导出路径太长，请缩短目录。");
                    if(editable)new ProjectStore(to).Sheet(member.Name);
                    var source=Sheet(member.Name);var stamp=Resolve(member);
                    if(editable){
                        var ids=new RevisionGraph(source.Recent(Int32.MaxValue,true)).Origins(stamp);
                        seeds[member.Name]=ids.Select(kv=>kv.Key+":"+kv.Value).OrderBy(s=>s,StringComparer.Ordinal).ToArray();
                    }
                }
                Codec.DirectoryAt(parent);
                Codec.Require(!Directory.Exists(partial)&&!File.Exists(partial)&&Same(Path.GetDirectoryName(partial),parent),"临时目录已存在。");
                Codec.DirectoryAt(partial);
                try{
                    foreach(var member in record.Sheets){
                        var file=Path.Combine(partial,member.Name);
                        Sheet(member.Name).Export(member.Version,file);
                        Codec.Require(Codec.HashFile(file)==member.Sha,"图纸内容在导出时发生变化。");
                    }
                    if(editable){
                        var fork=new ProjectStore(partial);
                        var start=fork.Initialize(record.Sheets.Select(s=>s.Name),
                            label+"    起点 "+record.Code,record,label,seeds,FreezeLinks(record,label));
                        fork.MatchLinkSeed(start,record);
                        if(prepare!=null){
                            var tip=prepare(fork,start);
                            // Pin staged DWGs across the final master pass. Windows cannot
                            // rename a directory with open descendants, so release at the move.
                            var pins=new List<IDisposable>();
                            try{
                                pins.Add(History.Acquire(fork.Root));
                                foreach(var s in tip.Sheets)
                                    pins.Add(new FileStream(fork.Sheet(s.Name).FilePath,FileMode.Open,FileAccess.Read,FileShare.Read));
                                fork.MatchLinkSeed(start,record);
                                Codec.Require(record.Id==Head().Id&&!Pending,"项目已经变化，未发布试改。");
                                // The application may already hold a writable handle to a master.
                                // Keep it writable. Detect an external save after an early hash
                                // while checking later sheets as well as the fork.
                                var clocks=record.Sheets.ToDictionary(s=>Sheet(s.Name).FilePath,
                                    s=>WorkingStamp(Sheet(s.Name).FilePath),Names);
                                VerifySnapshot(record.Sheets);
                                Reached("trial-master-verified",record.Number);
                                fork.VerifySnapshot(tip.Sheets);
                                Codec.Require(!fork.Pending&&fork.Head().Id==tip.Id,"副本版本已变化，未发布试改。");
                                var expected=new HashSet<string>(tip.Sheets.Select(s=>s.Name),Names){".plotnib"};
                                foreach(string entry in Directory.GetFileSystemEntries(partial)){
                                    Codec.Plain(entry);
                                    Codec.Require(expected.Remove(Path.GetFileName(entry)),"副本包含额外文件或目录，未发布。");
                                }
                                Codec.Require(expected.Count==0,"副本内容不全。");
                                CheckDestination(partial,to,parent,label,editable);
                                Codec.Require(clocks.All(kv=>kv.Value.Equals(WorkingStamp(kv.Key))),
                                    "最终核对时主稿发生保存，请刷新后再试。");
                            }finally{for(int i=pins.Count-1;i>=0;i--)pins[i].Dispose();}
                        }
                    }
                    if(prepare==null)CheckDestination(partial,to,parent,label,editable);
                    Directory.Move(partial,to);
                    return to;
                }catch(Exception e){
                    throw new IOException("未发布新目录。保留未完成的临时副本供检查 "+partial+"。"+e.Message,e);
                }
            }
        }
        public TreeLink Link(string label){
            Codec.Require(!Pending,"主图的项目回退尚未完成。");SimpleName(label,false);PlainChain(TreeRoot);
            Codec.Require(!label.StartsWith(".dt-",StringComparison.OrdinalIgnoreCase),"尚未发布的临时副本不能接收。");
            var path=Path.GetFullPath(Path.Combine(TreeRoot,label));
            Codec.Require(Same(Path.GetDirectoryName(path),TreeRoot),"无效的工作副本目录。");
            var other=new ProjectStore(path);
            Codec.Require(other.Exists&&!other.Pending,"找不到工作副本，或副本有未完成的项目回退。");
            var versions=other.Versions();var start=versions.First();var newest=versions.Last();
            var original=Versions().SingleOrDefault(s=>s.Id==start.Origin);
            Codec.Require(original!=null&&original.Origin==null&&Same(label,start.Label)&&SameSet(original,start)
                 &&original.Series!=start.Series&&start.Sheets.All(s=>s.Sha==original.Sheet(s.Name).Sha&&s.Bytes==original.Sheet(s.Name).Bytes&&s.Version==1),
                 "无法核实工作副本的共同起点，已停止。");
            other.MatchLinkSeed(start,original);
            return new TreeLink{Owner=this,Other=other,Anchor=original,Start=start,Tip=newest};
        }
        public string[] TreeNames(){
            PlainChain(TreeRoot);
            if(!Directory.Exists(TreeRoot))return new string[0];
            return Directory.GetDirectories(TreeRoot).Select(p=>Path.GetFileName(p)).Where(n=>!n.StartsWith(".dt-",StringComparison.OrdinalIgnoreCase))
                .OrderBy(n=>n,Names).ToArray();
        }
    }
}
