using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Host=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception=System.Exception;

namespace PlotNib {
    public sealed partial class Commands {
        internal sealed class Request {
            public Document Doc;
            public string Command,Head,Key;
            public int Step;
        }
        internal static Request Button;
        static void WithWork(string command,Action<Document,History,Workspace,bool,Request> action){
            var request=Button;Button=null;
            Run((d,h)=>{
                if(request!=null)Codec.Require(request.Doc==d&&request.Command==command,"图纸或操作已切换，请重新选择。");
                Codec.Require(!d.IsReadOnly,"请使用可写的本机副本。");
                var head=h.EnsureCurrent();var w=docs[d.Database];
                if(w.Space!=null&&w.Space.Work.Base.Id!=head.Id)Clean(d);
                var s=OpenWork(w,h,head);
                if(request!=null)Codec.Require(request.Head==head.Id,"当前版本已变化，请刷新。");
                s.Reconcile();
                action(d,h,s,Desktop&&(request!=null||Dialogs),request);
            });
        }
        static string TextInput(Document d,bool gui,string title,int max,string suggestion=null){
            var input=gui?WorkUI.TextInput(title,max,suggestion):Ask(d,title);
            if(String.IsNullOrWhiteSpace(input))return null;
            return Codec.Text(input,max);
        }
        static int PickIndex(Document d,bool gui,string title,IList<string> labels){
            Codec.Require(labels.Count>0,"当前没有可选记录。");
            if(gui)return WorkUI.Index(title,labels);
            for(int i=0;i<labels.Count;i++)Say(d,(i+1)+"  "+labels[i]);
            string s=Ask(d,title+"，输入序号");int n;
            if(String.IsNullOrEmpty(s))return -1;
            Codec.Require(Int32.TryParse(s,out n)&&n>=1&&n<=labels.Count,"序号超出范围。");return n-1;
        }
        static Revision SelectVersion(Document d,History h,bool gui,Request req,string title){
            if(req!=null&&req.Key!=null){
                var found=h.Recent(Int32.MaxValue).FirstOrDefault(x=>x.Id==req.Key);
                Codec.Require(found!=null,"找不到所选版本。");return found;
            }
            if(!gui){
                var s=Ask(d,title+"，输入版本号");
                if(String.IsNullOrEmpty(s))return null;
                int n;Codec.Require(Int32.TryParse(s.TrimStart('v','V'),out n)&&n>0,"请输入正整数版本号。");
                return h.Get(n);
            }
            var list=h.Recent(Int32.MaxValue);
            int i=PickIndex(d,gui,title,list.Select(r=>r.Code+"   "+r.Lane+"   "+r.Action+"   "+r.Note).ToList());
            return i<0?null:list[i];
        }
        [CommandMethod("DWGWORK",CommandFlags.NoUndoMarker)]
        public static void WorkStatus(){
            WithWork("DWGWORK",(d,h,s,gui,req)=>{
                if(Desktop){Panel.ShowWorkspace();return;}
                Say(d,"PLOTNIB_WORK "+s.Count+"  "+s.Work.Base.Lane+"  "+s.Work.Base.Code+"  "+s.Summary);
                foreach(var e in s.Work.Steps.Skip(Math.Max(0,s.Count-100)))Say(d,e.Number+"  "+e.Command+"  "+Step.Summary(e.Items));
                if(s.Error!="")Say(d,s.Error);
            });
        }
        [CommandMethod("DWGTRACE",CommandFlags.UsePickSet|CommandFlags.NoUndoMarker)]
        public static void TraceObject(){
            WithWork("DWGTRACE",(d,h,s,gui,req)=>{
                var pick=d.Editor.SelectImplied();string key=null;
                if(pick.Status==Autodesk.AutoCAD.EditorInput.PromptStatus.OK&&pick.Value.Count==1)
                    key=pick.Value.GetObjectIds()[0].Handle.ToString();
                if(key==null)key=TextInput(d,gui,"输入要追溯的图元号，例如 144",17);
                if(key==null)return;
                key=key.TrimStart('#').ToUpperInvariant();Codec.Require(Change.ValidId(key),"请输入十六进制图元号。");
                var all=h.Recent(Int32.MaxValue,true);var graph=new RevisionGraph(all);
                var origins=s.Origins(graph);var origin=RevisionGraph.Identity(origins,key);
                var lines=new List<string>();int gaps=0;
                var candidates=new HashSet<string>{key};
                foreach(var rev in all)if(rev.Links!=null)foreach(var link in rev.Links)
                    if(link.EndsWith(":"+origin,StringComparison.Ordinal))candidates.Add(link.Split(':')[0]);
                if(origin.StartsWith("#"))candidates.Add(origin.Substring(1));
                var known=new Dictionary<string,Dictionary<string,string>>();
                foreach(var rev in all.AsEnumerable().Reverse()){
                    Dictionary<string,string> values;
                    if(String.IsNullOrEmpty(rev.First))values=new Dictionary<string,string>();
                    else values=known[rev.First];
                    if(rev.Links!=null){
                        values=new Dictionary<string,string>(values);
                        foreach(var link in rev.Links){var pair=link.Split(':');if(candidates.Contains(pair[0]))values[pair[0]]=pair[1];}
                    }
                    known[rev.Id]=values;
                }
                Action<Journal,string> collect=(j,label)=>{
                    var ids=known[j.Base.Id];
                    foreach(var row in j.Steps.AsEnumerable().Reverse())foreach(var change in row.Items){
                        if(change.Origin==null&&!candidates.Contains(change.Handle))continue;
                        var link=change.Origin??RevisionGraph.Identity(ids,change.Handle);
                        if(link==origin)lines.Add(label+"   "+row.When+"   "+Workspace.Title(row.Command)+"   "+change.Label);
                    }
                };
                collect(s.Work,"工作区");
                foreach(var v in all){
                    if(v.Journal==null){if(v.Action=="保存"||v.Action=="提交"||v.Action=="AI 协作"||v.Action=="修正")gaps++;continue;}
                    try{collect(Journal.OfVersion(h,v,graph.ById(v.Parent)),v.Code+"  "+v.Lane);}catch(Exception){gaps++;}
                }
                var caption="#"+key+"  逐步记录 "+lines.Count+" 条    无逐步记录 "+gaps+" 版";
                if(gui){if(lines.Count==0)lines.Add("尚未记录该对象的改动。");WorkUI.Index(caption,lines);}
                else{Say(d,"PLOTNIB_TRACE "+lines.Count+"  "+caption);foreach(var line in lines)Say(d,line);}
            });
        }
        [CommandMethod("DWGAIMERGE")]
        public static void AIReview(){
            WithWork("DWGAIMERGE",(d,h,s,gui,req)=>{
                string path=gui?Panel.PickPlan():Ask(d,"选择基于本图历史版本的 AI 清单");
                if(String.IsNullOrWhiteSpace(path))return;
                Codec.Require(Path.IsPathRooted(path)&&!Path.GetFullPath(path).StartsWith(@"\\")&&
                    Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase),"请选择本机 JSON 文件。");
                var f=new FileInfo(path);Codec.Require(f.Exists&&f.Length<=Proposal.Max,"清单不存在或过大。");
                var bytes=File.ReadAllBytes(path);var plan=Proposal.Parse(bytes);
                Codec.Require(plan.Base!="NEW","新图任务请使用空白图上的 DWGAPPLY。");
                var all=h.Recent(Int32.MaxValue,true);var source=all.FirstOrDefault(x=>x.Sha256==plan.Base);
                Codec.Require(source!=null,"找不到清单对应的已保存底图，请重新发起协作。");
                var graph=new RevisionGraph(all);var from=graph.Origins(source);var here=s.Origins(graph);
                var a=Workspace.Historical(h,source,d.Database);
                var b=Workspace.Historical(h,source,d.Database,plan);
                var patch=Step.Diff(a,b);
                var hash=Codec.Hash(bytes);
                foreach(var change in patch){
                    if(change.Before==null){
                        change.Origin=Codec.Hash(Encoding.UTF8.GetBytes(hash+"/"+change.Handle)).Substring(0,32);
                    }else change.Origin=RevisionGraph.Identity(from,change.Handle);
                }
                // A clone of a changed source could silently recreate stale geometry.
                // Do not guess which copy depends on which change. Keep independent edits reviewable.
                var copySources=plan.Ops.Where(o=>o.Kind=="copy").Select(o=>o.Handle).Distinct()
                    .Select(k=>new Change{Before=a[k],Handle=k,Origin=RevisionGraph.Identity(from,k)}).ToList();
                if(RevisionGraph.Route(copySources,here,s.Seen).Any(x=>x.Foreign||!Shape.Same(x.Before,Step.Lookup(s.Seen,x.Handle)))){
                    foreach(var c in patch.Where(x=>x.Before==null))c.After.Reason="复制源已变，新增项请重新交接";
                }
                Say(d,"AI 清单依据 "+source.Code+"，仅应用本次勾选的修改。");
                Integrate(d,s,gui,"AI 协作 "+source.Code+" "+plan.Title,patch);
            });
        }
        static Revision CommitCurrent(Document d,History h,Workspace s,string note,Revision corrects=null){
            var head=h.EnsureCurrent();var w=docs[d.Database];
            Codec.Require(Current==d&&!d.IsReadOnly&&head.Id==s.Work.Base.Id,"当前图纸或版本已变化，请重新操作。");
            w.Commit=note;w.Corrects=corrects;
            try{
                int mod=Convert.ToInt32(Host.GetSystemVariable("DBMOD"));
                if((mod&~(8|16))!=0||s.Count!=0){
                    d.Editor.Command("_.QSAVE");
                    if(w.Pending)Flush(w,true);
                    if(h.Head().Id==head.Id&&Codec.HashFile(h.FilePath)!=head.Sha256)CommitSaved(w,h);
                }else CommitSaved(w,h);
                var after=h.EnsureCurrent();
                Codec.Require(after.Parent==head.Id&&after.Action==(corrects==null?"提交":"修正")&&
                   (corrects==null||after.Source==corrects.Id)&&after.Note.StartsWith((corrects==null?"":corrects.Code+"  ")+note,StringComparison.Ordinal),
                   "未确认提交，请检查当前图和历史列表。");
                Print(d,after);Say(d,"PLOTNIB_COMMIT "+after.Number);
                return after;
            }finally{w.Commit=null;w.Corrects=null;}
        }
        [CommandMethod("DWGCOMMIT")]
        public static void Commit(){
            WithWork("DWGCOMMIT",(d,h,s,gui,req)=>{
                var note=TextInput(d,gui,"提交当前整图，填写本次修改说明",120,gui?s.Operation??s.Summary:null);
                if(note!=null)CommitCurrent(d,h,s,note);
            });
        }
        [CommandMethod("DWGFIX")]
        public static void Fix(){
            WithWork("DWGFIX",(d,h,s,gui,req)=>{
                var target=SelectVersion(d,h,gui,req,"选择需要补充或修正的版本");if(target==null)return;
                var graph=new RevisionGraph(h.Recent(Int32.MaxValue,true));
                Codec.Require(graph.Common(s.Work.Base,target).Id==target.Id,"该版本不在当前方案的历史中，请先切换或回迁。");
                var note=TextInput(d,gui,"修正 "+target.Code+"，将当前整图和说明另存为新版本",120);
                if(note!=null)CommitCurrent(d,h,s,note,target);
            });
        }
        [CommandMethod("DWGCHANGES",CommandFlags.NoUndoMarker)]
        public static void ShowNet(){
            WithWork("DWGCHANGES",(d,h,s,gui,req)=>{
                var net=Step.Net(s.Work.Steps);
                var title=s.Work.Base.Code+" 至当前工作区    "+s.Count+" 步    "+Step.Summary(net);
                if(gui){WorkUI.ViewChanges(title,net);return;}
                Say(d,"PLOTNIB_NET "+net.Count+"  "+title);
                foreach(var item in net.Take(500))Say(d,item.Label+"  "+Shape.Differences(item.Before,item.After));
                if(net.Count>500)Say(d,"仅列出前 500 项。请在面板中检索。");
            });
        }
        [CommandMethod("DWGLOG",CommandFlags.NoUndoMarker)]
        public static void BrowseHistory(){
            Run((d,h)=>{
                var versions=h.Recent(Int32.MaxValue);
                Codec.Require(versions.Count>0,"这张图还没有保存的版本。");
                var rows=History.LogRows(versions);
                if(Desktop&&(Button!=null||Dialogs)){
                    Button=null;
                    var i=WorkUI.Index("查找版本、方案或修改说明    ← 来源版本    + 合并版本",rows);
                    if(i>=0&&Current==d&&h.Head().Id==versions[0].Id)Panel.Locate(versions[i]);
                }else{
                    Say(d,"PLOTNIB_LOG "+versions.Count);
                    foreach(var row in rows)Say(d,row);
                }
            });
        }
        [CommandMethod("DWGVERIFY",CommandFlags.NoUndoMarker)]
        public static void VerifyHistory(){
            Run((d,h)=>{
                if(Desktop&&(Button!=null||Dialogs)){Button=null;WorkUI.Verify(h);return;}
                var r=h.Verify(System.Threading.CancellationToken.None);
                Say(d,"PLOTNIB_VERIFY "+r.Versions+" issues="+r.Issues.Count+" bytes="+r.Total);
                Say(d,r.Summary());
            });
        }
        [CommandMethod("DWGBRANCH")]
        public static void Branch(){
            WithWork("DWGBRANCH",(d,h,s,gui,req)=>{
                Clean(d);
                var label=TextInput(d,gui,"从当前保存版本新建方案并切入",36);
                if(label==null)return;
                var head=h.BranchFromHead(label);s.Reset(head);Print(d,head);Say(d,"PLOTNIB_BRANCH "+head.Lane);
            });
        }
        [CommandMethod("DWGSWITCH",CommandFlags.Session)]
        public static void SwitchBranch(){
            WithWork("DWGSWITCH",(d,h,s,gui,req)=>{
                Clean(d);
                var head=h.EnsureCurrent();
                var others=h.Recent(Int32.MaxValue).GroupBy(x=>x.Lane).Select(g=>g.First()).Where(x=>x.Lane!=head.Lane).ToList();
                int i=PickIndex(d,gui,"切换到已保存的方案",others.Select(x=>x.Lane+"   "+x.Code+"   "+x.Note).ToList());
                if(i<0)return;
                var v=others[i];
                if(!Desktop){Say(d,"PLOTNIB_COPY "+h.Copy(v.Number));return;}
                Panel.Restore(d,h,head,v,true);
                if(Current==d)s.Reset(h.Head());
            });
        }
        static List<Review> SelectRows(Document d,bool gui,string title,List<Review> rows,bool stage,bool partial=false){
            Codec.Require(rows.Count>0,"这次比较没有模型图元变化。");
            if(gui)return WorkUI.Choose(title,rows,stage,partial);
            Say(d,"PLOTNIB_REVIEW "+rows.Count+" ready="+rows.Count(r=>r.Status==Decision.Ready)+" conflict="+rows.Count(r=>r.Status==Decision.Conflict)+" blocked="+rows.Count(r=>r.Status==Decision.Blocked));
            foreach(var r in rows.Take(500))Say(d,r.Details);
            if(rows.Count>500)Say(d,"仅列出前 500 项，请输入具体图元号。");
            if(!rows.Any(r=>r.Status==Decision.Ready||r.Status==Decision.Conflict))return null;
            var answer=Ask(d,title+(partial?"，输入本次提交的图元号，用逗号分隔。非模型更改会一并保存，回车取消":"，输入 ALL 选可用项，或输入逗号分隔的图元号。冲突项需加 +，回车取消"));
            if(String.IsNullOrWhiteSpace(answer))return null;
            var chosen=new List<Review>();
            if(answer.ToUpperInvariant()=="ALL"&&rows.Count<=500)chosen.AddRange(rows.Where(x=>x.Status==Decision.Ready));
            else{
                foreach(string token in answer.ToUpperInvariant().Split(',','，')){
                    var target=Review.Pick(rows,token.Trim());
                    Codec.Require(!chosen.Contains(target),"请勿重复选择同一图元。");
                    chosen.Add(target);
                }
            }
            if(chosen.Count==0)return null;
            int omitted=rows.Count(r=>r.Status!=Decision.Same)-chosen.Count;
            if(!stage&&omitted>0)Say(d,"本次仅应用选中的 "+chosen.Count+" 项，另有 "+omitted+" 项未选或需手动处理。");
            var code=partial?"COMMIT":stage?"STORE":chosen.Any(x=>x.Status==Decision.Conflict)?"RESOLVE":"APPLY";
            return String.Equals(Ask(d,"确认 "+chosen.Count+" 项，输入 "+code+"，其他输入取消"),code,StringComparison.OrdinalIgnoreCase)?chosen:null;
        }
        static void Integrate(Document d,Workspace s,bool gui,string title,List<Change> changes,bool revive=false,string merge=null,
            TreeLink reviewed=null,ProjectStamp project=null){
            var local=s.Origins(new RevisionGraph(s.History.Recent(Int32.MaxValue,true)));
            if(revive)foreach(var c in changes)c.Origin=RevisionGraph.Identity(local,c.Handle);
            changes=RevisionGraph.Route(changes,local,s.Seen);
            var rows=Workspace.Check(d.Database,changes);
            var selected=SelectRows(d,gui,title,rows,false);
            if(selected==null||selected.Count==0){Say(d,"未写入图纸。");return;}
            Codec.Require(d==Current&&!d.IsReadOnly&&s.History.EnsureCurrent().Id==s.Work.Base.Id,"当前图纸或版本已改变，请重试。");
            int ignored=rows.Count(x=>x.Status!=Decision.Same)-selected.Count;
            Func<List<string>> apply=()=>Workspace.Apply(d.Database,selected,revive);
            var keys=reviewed==null?apply():reviewed.Receive(project,s.Work.Base,apply);
            s.TrackNew(selected,keys);
            s.Capture(title);
            s.Operation=title+"  "+keys.Count+" 项"+(ignored==0?"":"，保留当前 "+ignored+" 项");
            if(merge!=null&&ignored==0&&s.Error==""&&s.Work.Problem=="")s.Merge.Begin(merge,selected,keys,rows);
            Say(d,"PLOTNIB_EDIT "+keys.Count+"  "+s.Operation+"。工作区已更新，尚未保存。");
            for(int i=0;i<keys.Count;i++)if(keys[i]!=selected[i].Handle)
                Say(d,"图元号映射  #"+selected[i].Handle+" → #"+keys[i]);
            d.Editor.Regen();
        }
        [CommandMethod("DWGSTEP")]
        public static void UndoStep(){
            WithWork("DWGSTEP",(d,h,s,gui,req)=>{
                var steps=s.Work.Steps;
                int i=req!=null&&req.Step>0?req.Step-1:PickIndex(d,gui,"选一条工作区操作",steps.Select(x=>x.When+"   "+Workspace.Title(x.Command)+"  "+Step.Summary(x.Items)).ToList());
                if(i<0)return;
                Codec.Require(i<steps.Count,"操作已变化，请重新选择。");
                Integrate(d,s,gui,"撤回第 "+(i+1)+" 步",steps[i].Items.Select(x=>x.Reverse()).ToList(),true);
            });
        }
        [CommandMethod("DWGDETAIL",CommandFlags.NoUndoMarker)]
        public static void Detail(){
            WithWork("DWGDETAIL",(d,h,s,gui,req)=>{
                var v=SelectVersion(d,h,gui,req,"查看已提交步骤");if(v==null)return;
                var j=Journal.OfVersion(h,v);
                var lines=j.Steps.Select(x=>x.Number+"   "+x.When+"   "+Workspace.Title(x.Command)+"   "+Step.Summary(x.Items)).ToList();
                if(!gui){Say(d,"PLOTNIB_DETAIL "+lines.Count);foreach(var line in lines)Say(d,line);return;}
                var i=WorkUI.Index(v.Code+"  查看步骤",lines);if(i>=0)WorkUI.Inspect(j.Steps[i]);
            });
        }
        [CommandMethod("DWGPICK")]
        public static void CherryPick(){VersionChange("DWGPICK");}
        [CommandMethod("DWGREVERT")]
        public static void Revert(){VersionChange("DWGREVERT");}
        [CommandMethod("DWGMERGE")]
        public static void Merge(){VersionChange("DWGMERGE");}
        static void VersionChange(string command){
            WithWork(command,(d,h,s,gui,req)=>{
                bool merge=command=="DWGMERGE",revert=command=="DWGREVERT";
                Codec.Require(!merge||s.MergeId==null,"已有完整合并待提交。请先保存，或在工作区撤回该次合并。");
                string prefix=merge?"合并":revert?"反向撤销":"回迁";
                var v=SelectVersion(d,h,gui,req,prefix+"历史版本");if(v==null)return;
                var graph=new RevisionGraph(h.Recent(Int32.MaxValue,true));
                var ancestor=merge?graph.Common(s.Work.Base,v):graph.Parent(v);
                var a=Workspace.Historical(h,ancestor,d.Database);var b=Workspace.Historical(h,v,d.Database);
                var changes=revert?graph.Changes(v,b,ancestor,a):graph.Changes(ancestor,a,v,b);
                string title=prefix+" "+v.Code+"   "+(merge?"共同起点 ":"对照 ")+ancestor.Code;
                Say(d,title);
                Integrate(d,s,gui,title,changes,false,merge?v.Id:null);
            });
        }
        [CommandMethod("DWGSTAGE")]
        public static void Stage(){Shelf(false);}
        [CommandMethod("DWGSTASH")]
        public static void Stash(){Shelf(true);}
        static void StorePatch(Workspace s,List<Change> patch,string name){
            var h=s.History;
            var shelf=new Journal(h,s.Work.Base,true);
            var ids=s.Origins(new RevisionGraph(h.Recent(Int32.MaxValue,true)));
            foreach(var c in patch)c.Origin=RevisionGraph.Identity(ids,c.Handle);
            shelf.Record(name,patch);Codec.Require(shelf.Problem=="",shelf.Problem);
            Journal.Read(h,shelf.Key,true,shelf.Tail);
        }
        [CommandMethod("DWGPART")]
        public static void PartialCommit(){
            WithWork("DWGPART",(d,h,s,gui,req)=>{
                Codec.Require(s.MergeId==null,"请先提交完整合并，再拆分新的修改。");
                Codec.Require(s.Error==""&&s.Work.Problem=="","操作记录不完整，请先保存整图。");
                var net=Step.Net(s.Work.Steps);
                Codec.Require(net.Count>=2&&net.Count<=10000,"分批提交需要 2 至 10000 个有净变化的模型图元。");
                var rows=Workspace.Check(d.Database,net.Select(c=>c.Reverse()).ToList());
                Codec.Require(rows.All(x=>x.Status==Decision.Ready),"有不能安全暂存的图元。请手动核对或提交整图。");
                foreach(var r in rows){r.Delta=r.Delta.Reverse();r.Why=Shape.Differences(r.Delta.Before,r.Delta.After);}
                var chosen=SelectRows(d,gui,"选择本次提交的模型图元",rows,true,true);
                if(chosen==null||chosen.Count==0)return;
                Codec.Require(chosen.Count<rows.Count,"选中了全部图元，请使用提交版本。");
                var note=TextInput(d,gui,"提交 "+chosen.Count+" 项，其余 "+(rows.Count-chosen.Count)+" 项将留在工作区",110,
                    "分批提交  "+Step.Summary(chosen.Select(x=>x.Delta).ToList()));
                if(note==null)return;
                var basis=s.Work.Base;
                Codec.Require(Current==d&&h.EnsureCurrent().Id==basis.Id,"待提交的图纸或版本已变化。");
                var original=Workspace.Historical(h,basis,d.Database);
                var before=CadShapes.Scan(d.Database);
                var all=Step.Diff(original,before);
                Codec.Require(all.Count==net.Count&&net.All(c=>Shape.Same(c.Before,Step.Lookup(original,c.Handle))&&Shape.Same(c.After,Step.Lookup(before,c.Handle))),
                    "工作区和磁盘底图不匹配，请检查未记录的编辑并保存整图。");
                var selected=new HashSet<string>(chosen.Select(x=>x.Handle));
                var deferred=net.Where(c=>!selected.Contains(c.Handle)).ToList();
                var name="分批提交自动暂存 "+basis.Code+"  "+DateTime.Now.ToString("MM-dd HH:mm:ss");
                StorePatch(s,deferred,name);
                Say(d,"已校验 “"+name+"”。如遇中断，可用 DWGUNSTASH 找回。");
                var remove=Workspace.Check(d.Database,deferred.Select(c=>c.Reverse()).ToList());
                Codec.Require(remove.All(r=>r.Status==Decision.Ready),"图元已变化，未保存。");
                var keys=Workspace.Apply(d.Database,remove,true,true);
                try{
                    s.TrackNew(remove,keys);s.Capture("分批提交前暂存其余修改");s.Reconcile();
                    var remaining=Step.Diff(original,s.Seen);
                    Codec.Require(s.Work.Problem==""&&remaining.Count==selected.Count&&remaining.All(c=>
                        selected.Contains(c.Handle)&&Shape.Same(c.After,Step.Lookup(before,c.Handle))),"暂存后发生了额外编辑，已取消提交。");
                    var committed=CommitCurrent(d,h,s,note);
                    var disk=Workspace.Historical(h,committed,d.Database);
                    Codec.Require(Step.Diff(s.Seen,disk).Count==0,"保存后模型发生变化，请核对版本。");
                }finally{
                    try{
                        Codec.Require(Current==d&&docs[d.Database].Space==s,"图纸已切换。");
                        var putBack=Workspace.Check(d.Database,deferred);
                        Codec.Require(putBack.All(r=>r.Status==Decision.Ready),"暂存图元在保存时又发生了变化。");
                        var ids=Workspace.Apply(d.Database,putBack,true,true);
                        s.TrackNew(putBack,ids);s.Capture("继续未提交的修改");s.Reconcile();
                        Codec.Require(Step.Diff(before,s.Seen).Count==0,"当前模型与提交前不完全相同。");
                        d.Editor.Regen();
                    }catch(Exception ex){
                        throw new InvalidOperationException("请先核对版本列表，剩余修改已在 “"+name+"” 中保留。请用 DWGUNSTASH 核对。"+ex.Message);
                    }
                }
                Say(d,"PLOTNIB_PART "+selected.Count+" pending="+deferred.Count+"  未选的修改已放回工作区，尚未保存。");
            });
        }
        static void Shelf(bool remove){
            WithWork(remove?"DWGSTASH":"DWGSTAGE",(d,h,s,gui,req)=>{
                var net=Step.Net(s.Work.Steps);
                var rows=Workspace.Check(d.Database,net.Select(x=>x.Reverse()).ToList());
                foreach(var r in rows){r.Delta=r.Delta.Reverse();r.Why=Shape.Differences(r.Delta.Before,r.Delta.After);}
                var title=remove?"暂存并从当前图移开":"暂存副本，保留当前修改";
                var chosen=SelectRows(d,gui,title,rows,true);if(chosen==null||chosen.Count==0)return;
                string name=TextInput(d,gui,"为这组修改命名",80);if(name==null)return;
                Codec.Require(Current==d&&h.EnsureCurrent().Id==s.Work.Base.Id,"确认时版本已变化。");
                var patch=chosen.Select(r=>r.Delta).ToList();
                StorePatch(s,patch,name);
                Say(d,"PLOTNIB_STAGED "+patch.Count+"  "+name);
                if(!remove)return;
                var rollback=Workspace.Check(d.Database,patch.Select(c=>c.Reverse()).ToList());
                Codec.Require(rollback.All(r=>r.Status==Decision.Ready),"已保留暂存副本，因状态改变未移开图元。");
                var keys=Workspace.Apply(d.Database,rollback,true);
                s.TrackNew(rollback,keys);
                s.Capture("暂存并移开 "+name);d.Editor.Regen();
            });
        }
        [CommandMethod("DWGUNSTASH")]
        public static void Unstash(){ApplyJournal(true);}
        [CommandMethod("DWGRESUME")]
        public static void Resume(){ApplyJournal(false);}
        static void ApplyJournal(bool shelf){
            WithWork(shelf?"DWGUNSTASH":"DWGRESUME",(d,h,s,gui,req)=>{
                var files=Journal.Files(h,shelf,s.Work.Base,s.Work.Key);
                var choices=new List<string>();
                foreach(string k in files){
                    try{
                        var j=Journal.Read(h,k,shelf);var e=j.Steps.Last();
                        choices.Add(j.Base.Code+"   "+DateTime.Parse(e.Time,CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind).ToLocalTime().ToString("MM-dd HH:mm:ss")+
                            "    "+(shelf?e.Command:j.Steps.Count+" 步")+"   "+j.Problem);
                    }catch(Exception){choices.Add("记录不可用，请核对文件 "+k);}
                }
                int i=PickIndex(d,gui,shelf?"取回暂存，保留原记录":"找回当前底图上的未提交步骤",choices);
                if(i<0)return;
                var source=Journal.Read(h,files[i],shelf);
                var title=shelf?"取回 "+source.Steps[0].Command:"找回未提交步骤";
                var patch=Step.Net(source.Steps);
                var ids=new RevisionGraph(h.Recent(Int32.MaxValue,true)).Origins(source.Base);
                foreach(var c in patch)if(c.Origin==null)c.Origin=RevisionGraph.Identity(ids,c.Handle);
                Integrate(d,s,gui,title,patch);
            });
        }
    }
}
