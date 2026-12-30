using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PlotNib {
    // Only a committed project snapshot enters an inter-sheet review. Reload on any token change.
    internal sealed class WindowReviewSession {
        readonly ProjectStore store;
        readonly Func<string,List<WindowInput>> reader;
        readonly Dictionary<string,Dictionary<string,WindowInput>> cache=
            new Dictionary<string,Dictionary<string,WindowInput>>(ProjectStore.Names);
        public readonly ObjectLinkState State;
        public ProjectStamp Project {get{return State.Project;}}
        internal WindowReviewSession(ProjectStore project,string expected,Func<string,List<WindowInput>> read){
            store=project;reader=read;State=store.ObjectLinks();
            Codec.Require(Project.Id==expected,"项目版本变化，请重新核对。");
        }
        internal Dictionary<string,WindowInput> Load(string name){
            Dictionary<string,WindowInput> saved;
            if(cache.TryGetValue(name,out saved))return saved;
            var sheet=Project.Sheet(name);var history=store.Sheet(sheet.Name);
            store.Resolve(sheet);
            var path=Path.Combine(history.Folder,Guid.NewGuid().ToString("N")+".dwg");
            history.Export(sheet.Version,path);
            try{
                Codec.Require(Codec.HashFile(path)==sheet.Sha,"导出的项目版本校验失败。");
                var values=reader(path);
                Codec.Require(values.Count<=100000,"单图观测超过十万项，请拆分视图后再试。");
                saved=new Dictionary<string,WindowInput>(StringComparer.OrdinalIgnoreCase);
                foreach(var v in values){
                    Codec.Require(Change.ValidId(v.Handle)&&!saved.ContainsKey(v.Handle),"发现无效或重复图元号，已停止配对。");
                    saved.Add(v.Handle,v);
                }
                cache[sheet.Name]=saved;
                return saved;
            }finally{if(File.Exists(path))File.Delete(path);}
        }
        internal WindowInput Find(string name,string handle){
            WindowInput item;
            return Load(name).TryGetValue(handle,out item)?item:null;
        }
        internal void Verify(bool mustBeCurrent){
            Codec.Require(!store.Pending,"项目回退尚未完成，请先恢复。");
            var now=store.ObjectLinks();
            Codec.Require(now.Project.Id==Project.Id&&now.HeadId==State.HeadId,
                "核对时有新的项目提交或关联记录，请重新读取。");
            // A save, pause or damaged worktree import can change the trust placed in
            // an endpoint without changing either of the two append-only heads.
            Codec.Require(now.HasInheritanceSnapshot==State.HasInheritanceSnapshot&&now.InheritanceIssue==State.InheritanceIssue&&
                now.Active.Length==State.Active.Length&&now.Active.Zip(State.Active,(a,b)=>
                    a.Record.Id==b.Record.Id&&a.Current==b.Current&&a.Issue==b.Issue&&
                    a.Inherited==b.Inherited&&a.SourceHeadId==b.SourceHeadId).All(ok=>ok),
                "核对期间图纸保存状态或继承来源已变化，请重新核对。");
            if(mustBeCurrent)foreach(var name in cache.Keys)
                Codec.Require(Project.Sheet(name).Matches(store.Sheet(name).EnsureCurrent()),
                    name+" 另有保存版本，请先执行 DWGPCOMMIT 提交整套。");
        }
        WindowReviewReport Report(string mode){
            return new WindowReviewReport{Mode=mode,Code=Project.Code,ProjectId=Project.Id,LinkHead=State.HeadId};
        }
        internal WindowReviewReport Preview(string plan,string front,WindowRegistration context){
            Codec.Require(!ProjectStore.Same(plan,front),"请选择不同的平面和立面文件。");
            var report=Report("suggestions");
            var p=Load(plan).Values.ToList();var f=Load(front).Values.ToList();
            report.Sheets[plan]=Project.Sheet(plan).Sha;report.Sheets[front]=Project.Sheet(front).Sha;
            report.Rows=WindowReviewModel.Suggest(plan,front,context,p,f,report.Warnings);
            Verify(true);
            return report;
        }
        // Do not trust caller-provided widths, IDs in XDATA or HTML sent by an agent.
        internal WindowRegistration MeasurePair(string plan,string front,string hp,string hf,WindowRegistration axes){
            axes.ValidateAxes();
            Codec.Require(!ProjectStore.Same(plan,front),"两张图纸必须不同。");
            var p=Find(plan,hp);var f=Find(front,hf);
            Codec.Require(p!=null&&f!=null,"请在两张图中各选一个有效图元号。");
            Codec.Require(p.Fits(true)&&f.Fits(false),"图元表达与所选平立面相反，请检查图纸顺序。");
            var a=axes.MeasurePlan(p);var b=axes.MeasureFront(f);
            Codec.Require(a!=null&&b!=null,"请核对基准、分格、图层可见性与图元类型，当前证据不足。");
            return new WindowRegistration{Scope=axes.Scope,PlanAxis=axes.PlanRow(p),FrontAxis=axes.FrontAxis,Plan=a,Front=b};
        }
        internal ObjectLinkRecord Confirm(string plan,string front,string hp,string hf,WindowRegistration axes,string note,string replaces=null){
            var actual=MeasurePair(plan,front,hp,hf,axes);
            Verify(true);
            return store.ConfirmObjectLink(Project.Id,State.HeadId,plan,Project.Sheet(plan).Sha,hp,
                front,Project.Sheet(front).Sha,hf,note,actual.Save(),replaces);
        }
        internal ObjectLinkRecord Revoke(string id,string note){
            return store.RevokeObjectLink(Project.Id,State.HeadId,id,note);
        }
        internal WindowReviewReport Audit(){
            var report=Report("links");
            if(!String.IsNullOrEmpty(State.InheritanceIssue))report.Warnings.Add(State.InheritanceIssue);
            foreach(var view in State.Active){
                var e=view.Record;
                report.Sheets[e.PlanName]=Project.Sheet(e.PlanName).Sha;
                report.Sheets[e.FrontName]=Project.Sheet(e.FrontName).Sha;
                var p=Find(e.PlanName,e.PlanHandle);
                var f=Find(e.FrontName,e.FrontHandle);
                WindowRegistration reg=null;
                try{reg=WindowRegistration.Read(e.Context);}
                catch(System.Runtime.Serialization.SerializationException){}
                catch(InvalidDataException){}
                var row=reg==null?new WindowRow{Status="unsupported",Stale=true,Reason="缺少可验证的基准与分格，请重新确认。"}:
                    WindowReviewModel.Compare(reg,p,f,!view.Current);
                row.Link=e.Id;row.PlanName=e.PlanName;row.FrontName=e.FrontName;
                row.Inherited=view.Inherited;row.SourceHeadId=view.SourceHeadId;
                row.PlanLabel=p==null?null:p.Name;row.FrontLabel=f==null?null:f.Name;
                row.PlanHandle=e.PlanHandle;row.FrontHandle=e.FrontHandle;
                if(!view.Current)row.Reason+=" "+view.Issue;
                report.Rows.Add(row);
            }
            if(State.Active.Length==0)report.Warnings.Add("没有已确认关联，可在平面图中执行 DWGWINLINK。");
            Verify(false);return report;
        }
    }
}
