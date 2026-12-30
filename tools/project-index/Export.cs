// Standalone .NET Framework 4.x utility. Compiled with the storage sources only.
// No AutoCAD, no project mutation, no output path. The payload goes to stdout.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Globalization;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Collections.Generic;

namespace PlotNib {
    [DataContract] sealed class IndexDocument {
        [DataMember] public string Format="plotnib/project-index/1";
        [DataMember] public string Series,ProjectId,LinkHead,Origin,SeedId,SourceSeries,SourceHeadId;
        [DataMember] public bool Historical;
        [DataMember] public int Skipped;
        [DataMember] public IndexSheet[] Sheets;
        [DataMember] public IndexProject[] Projects;
        [DataMember] public IndexEvent[] Events;
    }
    [DataContract] sealed class IndexSheet {
        [DataMember] public string Sheet,Name,RecordedId,Sha,Status;
    }
    [DataContract] sealed class IndexReference {
        [DataMember] public string Sheet,Id,Sha;
        [DataMember] public int Version;
    }
    [DataContract] sealed class IndexProject {
        [DataMember] public string Id,Parent,Time,Action,Restored;
        [DataMember] public int Number;
        [DataMember] public IndexReference[] Sheets;
    }
    [DataContract] sealed class IndexEvent {
        [DataMember] public string Id,Series,ProjectId,Action,Time,Target;
        [DataMember] public int Number;
        [DataMember] public string PlanSheet,PlanHandle,PlanSha,FrontSheet,FrontHandle,FrontSha;
        [DataMember] public bool Inherited;
        [DataMember] public bool? Current;
    }

    public sealed partial class History {
        // A normal write lease creates a missing lock. Never do that on export.
        internal FileStream IndexLease(){
            CheckPaths();
            return new FileStream(mutex,FileMode.Open,FileAccess.Read,FileShare.None);
        }
    }
    public sealed partial class ProjectStore {
        internal IndexDocument IndexSnapshot(){
            Codec.Require(Exists&&!Pending,"No complete project.");
            var nodes=Versions();var head=nodes.Last();
            Codec.Require((long)nodes.Count*head.Sheets.Length<=120000,"Too many indexed references.");
            var cancel=CancellationToken.None;
            var names=new Dictionary<string,string>(Names);
            var recorded=new Dictionary<string,Revision>(Names);
            // Verify actual chunks, journals and references before taking the
            // writer mutex. Never call ProjectStore.Verify inside that lock.
            foreach(var member in head.Sheets){
                var h=Sheet(member.Name);var before=h.Head();
                var report=h.Verify(cancel);
                var history=h.Recent(Int32.MaxValue).ToDictionary(r=>r.Number);
                Codec.Require(report.Issues.Count==0&&before!=null&&before.Number==history.Count&&
                    history[before.Number].Id==before.Id,"Incomplete or changed history.");
                foreach(var node in nodes){
                    var s=node.Sheet(member.Name);
                    Codec.Require(s.Matches(history[s.Version]),"Drawing reference mismatch.");
                }
                names.Add(member.Name,"S"+(names.Count+1).ToString(CultureInfo.InvariantCulture));
                recorded.Add(member.Name,before);
            }
            var result=new IndexDocument{Series=head.Series,ProjectId=head.Id,Origin=head.Origin,SeedId=head.InheritedLinksId,
                Projects=nodes.Select(p=>new IndexProject{Id=p.Id,Parent=p.Parent,Time=p.Time,Action=p.Action,
                    Number=p.Number,Restored=p.Restored,Sheets=p.Sheets.Select(s=>new IndexReference{
                        Sheet=names[s.Name],Id=s.Id,Sha=s.Sha,Version=s.Version}).ToArray()}).ToArray()};
            using(Sheet(head.Sheets[0].Name).IndexLease()){
                Codec.Require(!Pending&&Head().Id==head.Id,"Project changed.");
                var book=LoadLinks(nodes,cancel);
                var seed=ReadLinkSeed(book.Start,cancel);
                var inherited=seed==null?new ObjectLinkRecord[0]:seed.Entries.Select(x=>x.Record).ToArray();
                Codec.Require(inherited.Length+book.Events.Count<=50000,"Too many events.");
                if(seed!=null){
                    result.SourceSeries=seed.SourceSeries;result.SourceHeadId=seed.SourceHeadId;
                    result.Historical=seed.Historical;result.Skipped=seed.Skipped;
                }
                result.LinkHead=book.Head;
                var views=LinkViews(book,true,true,cancel).ToDictionary(x=>x.Record.Id);
                result.Sheets=head.Sheets.Select(s=>{
                    var h=Sheet(s.Name);var r=recorded[s.Name];
                    Codec.Require(h.Head().Id==r.Id&&Codec.HashFile(h.FilePath)==r.Sha256,"Drawing changed.");
                    return new IndexSheet{Sheet=names[s.Name],Name=s.Name,RecordedId=r.Id,Sha=r.Sha256,
                        Status=!h.Active?"paused":s.Matches(r)?"committed":"uncommitted"};
                }).ToArray();
                // Active alone loses the source event when a child revokes an
                // inherited relationship. Keep both original and cancellation.
                result.Events=inherited.Concat(book.Events).Select(e=>new IndexEvent{
                    Id=e.Id,Number=e.Number,Series=e.Series,ProjectId=e.ProjectId,Action=e.Action,Time=e.Time,
                    Target=e.Target,PlanSheet=names[e.PlanName],PlanHandle=e.PlanHandle,PlanSha=e.PlanSha,
                    FrontSheet=names[e.FrontName],FrontHandle=e.FrontHandle,FrontSha=e.FrontSha,
                    Inherited=book.Inherited.Contains(e.Id),Current=views.ContainsKey(e.Id)?(bool?)views[e.Id].Current:null
                }).ToArray();
                Codec.Require(!Pending&&Head().Id==head.Id&&ReadLinkTip(head.Series)==book.Head,"Snapshot changed.");
            }
            return result;
        }
    }
    static class ExportIndex {
        public static int Main(string[] args){
            if(args.Length!=1){Console.Error.WriteLine("Usage: ProjectIndexExport.exe <local-project-folder>");return 2;}
            try{
                var path=Path.GetFullPath(args[0]);
                Codec.Require(!path.StartsWith(@"\\")&&new DriveInfo(Path.GetPathRoot(path)).DriveType==DriveType.Fixed,
                    "Local fixed volume required.");
                var document=new ProjectStore(path).IndexSnapshot();
                // ASCII transport also works with Windows PowerShell 5 pipelines.
                var json=Encoding.UTF8.GetString(Codec.Encode(document));
                json=Regex.Replace(json,@"[^\x00-\x7F]",m=>@"\u"+((int)m.Value[0]).ToString("x4",CultureInfo.InvariantCulture));
                Codec.Require(json.Length<=64*1024*1024,"Snapshot too large.");
                Console.WriteLine(json);return 0;
            }catch(InvalidDataException){
                Console.Error.WriteLine("Project index unavailable. Check limits, local project and DWGPVERIFY.");return 2;
            }catch(Exception){
                Console.Error.WriteLine("Export failed. Check local history, permissions and concurrent saves, then retry.");return 2;
            }
        }
    }
}
