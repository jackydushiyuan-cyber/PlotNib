// Publish only a complete, measured worktree. No renderer receives a master path.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;

namespace PlotNib {
    [DataContract] internal sealed class TrialBaseline {
        [DataMember] public string format="plotnib/trial-base/1",project,code;
        [DataMember] public TrialSource[] drawings;
    }
    [DataContract] internal sealed class TrialSource {
        [DataMember] public string sheet;
        [DataMember(Name="base")] public string Hash;
    }
    internal delegate string TrialRender(string source,string destination,Proposal plan,out List<Change> changes);

    public sealed partial class ProjectStore {
        internal byte[] TrialBaseBytes(ProjectStamp selected,IEnumerable<string> names){
            Codec.Require(selected!=null&&names!=null,"需要选择项目提交和图纸。");
            using(Lease()){
                var head=Head();
                Codec.Require(head!=null&&head.Origin==null&&selected.Id==head.Id,"请从主稿当前的项目提交导出基线。");
                var chosen=names.ToArray();
                Codec.Require(chosen.Length>0&&chosen.Length<=MaxSheets&&chosen.Distinct(Names).Count()==chosen.Length,
                    "请勾选至少一张图纸，图名不能重复。");
                foreach(var name in chosen)SimpleName(name,true);
                var rows=chosen.Select(head.Sheet).Select(s=>new TrialSource{sheet=s.Name,Hash=s.Sha}).ToArray();
                VerifySnapshot(head.Sheets);
                Codec.Require(Head().Id==head.Id&&!Pending,"项目有变化，请刷新再导出。");
                return Codec.Encode(new TrialBaseline{project=head.Id,code=head.Code,drawings=rows});
            }
        }

        static string[] TrialOrigins(Proposal plan,List<Change> changes){
            Codec.Require(changes!=null&&changes.Count==plan.Ops.Count,"重读图纸的变化数量与清单不同。");
            var edited=new HashSet<string>(plan.Ops.Where(o=>o.Handle!=null&&o.Kind!="copy").Select(o=>o.Handle));
            var targets=new HashSet<string>();
            var origins=new List<string>();
            foreach(var item in changes){
                Codec.Require(item!=null&&item.Origin==null&&item.After!=null&&!item.Foreign,
                    "试改包含无法登记的来源或删除。");
                item.Check();
                Codec.Require(targets.Add(item.Handle)&&!Shape.Same(item.Before,item.After),"变化重复或没有实际改动。");
                if(item.Before==null){
                    item.Origin=Guid.NewGuid().ToString("N");
                    origins.Add(item.Handle+":"+item.Origin);
                }else Codec.Require(edited.Remove(item.Handle),"试改触及未指定的图元。");
            }
            Codec.Require(edited.Count==0,"试改缺少指定图元的变化。");
            return origins.Count==0?null:origins.OrderBy(s=>s,StringComparer.Ordinal).ToArray();
        }

        string StageTrialSheet(SheetRef sheet,Proposal plan,TrialRender render){
            var h=Sheet(sheet.Name);
            var prev=h.EnsureCurrent();
            Codec.Require(sheet.Matches(prev)&&prev.Sha256==plan.Base,"副本与基线不符。");
            string temp=Path.Combine(DirectoryPath,".dt-"+Guid.NewGuid().ToString("N")+".dwg");
            PlainChain(temp);
            Codec.Require(temp.Length<250&&!File.Exists(temp)&&!Directory.Exists(temp),"请检查副本目录长度或文件冲突。");
            List<Change> delta;
            string sha=render(h.FilePath,temp,plan,out delta);
            PlainChain(temp);
            Codec.Require(Codec.IsSha(sha)&&sha!=sheet.Sha&&File.Exists(temp)&&Codec.HashFile(temp)==sha,
                "候选图缺失、未改变或摘要不符。");
            var links=TrialOrigins(plan,delta);
            var journal=new Journal(h,prev);
            journal.Record("AI 协作",delta);
            Codec.Require(journal.Reference!=null,"未能保存操作记录。"+journal.Problem);
            // The staged file has its own v0001 and is never a hard link to a master.
            PlainChain(h.FilePath);
            Codec.Require(sheet.Matches(h.EnsureCurrent()),"试改期间副本已变化。");
            File.Replace(temp,h.FilePath,null);
            var changed=h.Capture("AI 协作",plan.Title,true,journal.Reference,null,links);
            Codec.Require(changed.Number==prev.Number+1&&changed.Parent==prev.Id&&changed.Sha256==sha&&
                changed.Journal==journal.Reference&&h.EnsureCurrent().Id==changed.Id,"试改保存后内容或历史不符。");
            return changed.Id;
        }

        internal string CreateTrial(ProjectStamp selected,string label,TrialPlan plan,TrialRender render){
            Codec.Require(selected!=null&&plan!=null&&render!=null,"缺少主稿、试改清单或绘图器。");
            plan.Check(selected);
            return CheckoutCore(selected,label,true,(fork,start)=>{
                Codec.Require(start.Number==1&&start.Origin==plan.Project&&start.Label==label,"试改副本来源不符。");
                var ids=start.Sheets.ToDictionary(s=>s.Name,s=>s.Id,Names);
                foreach(var target in plan.Items){
                    var member=start.Sheet(target.Sheet);
                    try{ids[member.Name]=fork.StageTrialSheet(member,target.Plan,render);}
                    catch(Exception e){throw new IOException(member.Name+"    "+e.Message,e);}
                }
                var tip=fork.Commit(start.Id,plan.Title,start.Sheets.Select(s=>ids[s.Name]).ToArray());
                Codec.Require(tip.Number==2&&tip.Parent==start.Id&&tip.Origin==start.Origin&&
                    tip.Sheets.Count(s=>s.Sha!=start.Sheet(s.Name).Sha)==plan.Items.Length,
                    "副本提交没有覆盖全部试改。");
                var report=fork.Verify(CancellationToken.None);
                Codec.Require(report.Issues.Count==0,"副本历史校验未通过。"+String.Join(" ",report.Issues.Take(3)));
                return tip;
            });
        }
    }
}
