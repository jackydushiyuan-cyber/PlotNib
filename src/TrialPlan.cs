// A trial describes intended edits to saved master sheets. It grants no permission
// to create, modify or merge a worktree. The host still checks live drawing state.
using System;
using System.Collections.Generic;
using System.Linq;

namespace PlotNib {
    public sealed class TrialItem {
        public readonly string Sheet;
        public readonly Proposal Plan;
        internal TrialItem(string sheet,Proposal plan){Sheet=sheet;Plan=plan;}
    }

    public sealed class TrialPlan {
        public const string Format="plotnib/trial/1";
        public const int MaxSheets=32, MaxOperations=500;
        public readonly string Project,Title;
        public readonly TrialItem[] Items;

        TrialPlan(string project,string title,TrialItem[] items){Project=project;Title=title;Items=items;}

        public static TrialPlan Read(string path){return Parse(Proposal.ReadSource(path));}

        public static TrialPlan Parse(byte[] bytes){
            var root=Proposal.JsonRoot(bytes,13); // drawings array, item, nested plan
            Proposal.Fields(root,"format project title drawings");
            Codec.Require(Proposal.S(root,"format",40)==Format,"只接受 plotnib/trial/1 批量试改清单。");
            string project=Proposal.S(root,"project",64),title=Proposal.S(root,"title",140);
            Codec.Require(Codec.IsSha(project),"项目版本标识无效。");
            var drawings=root.Element("drawings");
            Codec.Require(Proposal.Type(drawings,"array")&&drawings.Elements().Any()&&
                !drawings.Elements().Skip(MaxSheets).Any(),"每份试改清单需含 1 至 32 张图。");
            var names=new HashSet<string>(ProjectStore.Names);
            var items=new List<TrialItem>();
            int count=0;
            foreach(var drawing in drawings.Elements()){
                Proposal.Fields(drawing,"sheet plan");
                string sheet=Proposal.S(drawing,"sheet",180);
                ProjectStore.SimpleName(sheet,true);
                Codec.Require(names.Add(sheet),"同一张图只能列出一次。");
                var plan=Proposal.FromObject(drawing.Element("plan"));
                Codec.Require(Codec.IsSha(plan.Base),"批量试改只接受已保存图纸的摘要。");
                count+=plan.Ops.Count;
                Codec.Require(count<=MaxOperations,"全部图纸合计不能超过 500 个操作。");
                items.Add(new TrialItem(sheet,plan));
            }
            return new TrialPlan(project,title,items.ToArray());
        }

        // Use the current verified project head, never a proposed or user-supplied stamp.
        public void Check(ProjectStamp head){
            Codec.Require(head!=null&&head.Origin==null&&head.Label==null&&head.InheritedLinksId==null,
                "请从已登记的项目主稿试改。");
            Codec.Require(head.Id==Project,"主稿项目版本已变化，请重新生成试改清单。");
            Codec.Require(head.Sheets!=null,"主稿缺少图纸清单。");
            foreach(var item in Items){
                var matches=head.Sheets.Where(s=>s!=null&&ProjectStore.Same(s.Name,item.Sheet)).Take(2).ToArray();
                Codec.Require(matches.Length==1,"主稿中找不到唯一的目标图纸 "+item.Sheet+"。");
                Codec.Require(matches[0].Sha==item.Plan.Base,"图纸基线已变化，请核对 "+item.Sheet+"。");
            }
        }
    }
}
