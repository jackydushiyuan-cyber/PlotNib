using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Host=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception=System.Exception;
[assembly: ExtensionApplication(typeof(PlotNib.Commands))]
[assembly: CommandClass(typeof(PlotNib.Commands))]
namespace PlotNib {
    public sealed partial class Commands:IExtensionApplication {
        sealed class Watch {
            public Document Doc; public Database Db;
            public string Path,Note; public bool Pending;public int Retries;
            public DateTime Next;
            public Workspace Space;
            public string Commit;
            public Revision Corrects;
            public string Probed;
        }
        static readonly Dictionary<Database,Watch> docs=new Dictionary<Database,Watch>();
        public static event Action Changed;
        public static event Action StepsChanged;
        internal static void WorkChanged(){var h=StepsChanged;if(h!=null)try{h();}catch(Exception ex){LastError=ex.Message;}}
        internal static Workspace CurrentSpace {
            get{Watch w;var d=Current;return d!=null&&docs.TryGetValue(d.Database,out w)?w.Space:null;}
        }
        public static Document Current {get{return Host.DocumentManager.MdiActiveDocument;}}
        // Core Console has a document manager but cannot close/reopen its input
        // document as an MDI desktop does. Check the actual host, not FILEDIA.
        static readonly bool Desktop=DesktopHost();
        static bool DesktopHost(){
            using(var proc=System.Diagnostics.Process.GetCurrentProcess())
                return proc.ProcessName.Equals("acad",StringComparison.OrdinalIgnoreCase);
        }
        public static string LastError="";
        public static void Notify(){var h=Changed;if(h!=null)try{h();}catch(Exception ex){LastError=ex.Message;}}
        public static void Say(Document doc,string s){
            try{if(doc!=null)doc.Editor.WriteMessage("\n[PlotNib] "+s+"\n");}catch{}
        }
        public void Initialize(){
            var dm=Host.DocumentManager;
            dm.DocumentCreated+=Opened;dm.DocumentToBeDestroyed+=Closing;dm.DocumentActivated+=Activated;
            foreach(Document d in dm)Hook(d);
            Host.Idle+=Idle;
        }
        public void Terminate(){
            Studio.Close(null);
            Host.Idle-=Idle;
            var dm=Host.DocumentManager;
            dm.DocumentCreated-=Opened;dm.DocumentToBeDestroyed-=Closing;dm.DocumentActivated-=Activated;
            foreach(var w in docs.Values.ToList())Unhook(w);
        }
        static void Opened(object a,DocumentCollectionEventArgs e){Hook(e.Document);}
        static void Activated(object a,DocumentCollectionEventArgs e){Hook(e.Document);Notify();}
        static void Closing(object a,DocumentCollectionEventArgs e){
            Studio.Close(e.Document);
            Navigation.Closed(e.Document);
            if(DialogDocument==e.Document)DialogDocument=null;
            var w=docs.Values.FirstOrDefault(x=>x.Doc==e.Document);
            if(w!=null)Unhook(w);
            Notify();
        }
        static void Hook(Document d){
            try{
                if(d==null||d.Database==null||docs.ContainsKey(d.Database))return;
                var w=new Watch{Doc=d,Db=d.Database};docs.Add(w.Db,w);
                w.Db.BeginSave+=BeginSave;w.Db.SaveComplete+=Saved;w.Db.AbortSave+=Aborted;
                d.CommandWillStart+=Start;
                d.CommandEnded+=End;d.CommandFailed+=End;d.CommandCancelled+=End;
            }catch(Exception ex){LastError=ex.Message;}
        }
        static void Unhook(Watch w) {
            if(w.Pending)Flush(w,true);
            docs.Remove(w.Db);
            try{
                Drop(w);w.Doc.CommandWillStart-=Start;
                w.Db.BeginSave-=BeginSave;w.Db.SaveComplete-=Saved;w.Db.AbortSave-=Aborted;
                w.Doc.CommandEnded-=End;w.Doc.CommandFailed-=End;w.Doc.CommandCancelled-=End;
            }catch(Exception ex){LastError=ex.Message;}
        }
        static void Drop(Watch w){
            if(w.Space!=null){var s=w.Space;w.Space=null;s.Dispose();}
        }
        static Workspace OpenWork(Watch w,History h,Revision head){
            if(w.Space!=null&&(w.Space.Work.Base.Id!=head.Id||!String.Equals(w.Space.History.FilePath,h.FilePath,StringComparison.OrdinalIgnoreCase)))Drop(w);
            if(w.Space==null){w.Space=new Workspace(w.Doc,h,head);w.Probed=h.FilePath;}
            return w.Space;
        }
        static Watch FindWatch(object sender){
            var d=sender as Document;Watch w;
            return d!=null&&docs.TryGetValue(d.Database,out w)?w:null;
        }
        static void Start(object sender,CommandEventArgs e){
            try{
                if(String.Equals(e.GlobalCommandName,"DWGPXREF",StringComparison.OrdinalIgnoreCase))return;
                var w=FindWatch(sender);
                if(w==null||w.Doc.IsReadOnly||!w.Doc.IsNamedDrawing)return;
                if(w.Pending)Flush(w,true);
                if(w.Space!=null&&(!w.Space.History.Active||!String.Equals(w.Space.History.FilePath,w.Doc.Name,StringComparison.OrdinalIgnoreCase)))Drop(w);
                if(w.Space==null){
                    if(!w.Doc.Name.EndsWith(".dwg",StringComparison.OrdinalIgnoreCase)||e.GlobalCommandName=="DWGTRACK")return;
                    var h=new History(w.Doc.Name);
                    if(h.Active)OpenWork(w,h,h.EnsureCurrent());
                }else if(w.Space.Pending)w.Space.Capture("属性变化");
            }catch(Exception ex){LastError=ex.Message;}
        }
        static void BeginSave(object sender,DatabaseIOEventArgs e){
            Watch w;
            if(sender is Database&&docs.TryGetValue((Database)sender,out w)&&w.Pending)Flush(w,true);
        }
        static void Saved(object sender,DatabaseIOEventArgs e) {
            // AutoCAD may still be replacing the old on-disk file here. Read at command end/idle.
            try {
                Watch w;
                if(!(sender is Database)||!docs.TryGetValue((Database)sender,out w))return;
                if(String.IsNullOrWhiteSpace(e.FileName)||!e.FileName.EndsWith(".dwg",StringComparison.OrdinalIgnoreCase))return;
                var h=new History(e.FileName);
                if(!h.Active)return;
                w.Path=h.FilePath;w.Pending=true;w.Retries=0;w.Next=DateTime.MinValue;
            }catch(Exception ex){LastError=ex.Message;}
        }
        static void Aborted(object sender,EventArgs e){
            Watch w;if(sender is Database&&docs.TryGetValue((Database)sender,out w)){w.Pending=false;w.Note=null;}
        }
        static void End(object sender,CommandEventArgs e) {
            try{
                if(String.Equals(e.GlobalCommandName,"DWGPXREF",StringComparison.OrdinalIgnoreCase))return;
                var w=FindWatch(sender);if(w==null)return;
                if(w.Space!=null){
                    if(!String.Equals(w.Space.History.FilePath,w.Doc.Name,StringComparison.OrdinalIgnoreCase))Drop(w);
                    else w.Space.Capture(e.GlobalCommandName);
                }
                if(w.Pending)Flush(w,false);
            }catch(Exception ex){LastError=ex.Message;}
        }
        static void Idle(object o,EventArgs e){
            Studio.Pump();
            foreach(var w in docs.Values.ToList()){
                if(w.Pending&&DateTime.UtcNow>=w.Next)Flush(w,false);
                try{
                    if(w.Space==null&&w.Doc==Current&&!w.Doc.IsReadOnly&&w.Doc.IsNamedDrawing&&w.Probed!=w.Doc.Name&&
                       w.Doc.Editor.IsQuiescent&&String.IsNullOrEmpty(w.Doc.CommandInProgress)){
                        w.Probed=w.Doc.Name;
                        if(w.Probed.EndsWith(".dwg",StringComparison.OrdinalIgnoreCase)){
                            var h=new History(w.Probed);
                            if(h.Active){OpenWork(w,h,h.EnsureCurrent());Notify();}
                        }
                    }
                    if(w.Space!=null&&w.Space.Pending&&w.Doc==Current&&w.Doc.Editor.IsQuiescent&&String.IsNullOrEmpty(w.Doc.CommandInProgress))
                        w.Space.Capture("属性变化");
                }catch(Exception ex){LastError=ex.Message;}
            }
        }
        static Revision CommitSaved(Watch w,History h){
            var s=w.Space;
            if(s!=null&&(!String.Equals(s.History.FilePath,h.FilePath,StringComparison.OrdinalIgnoreCase)||h.Head().Id!=s.Work.Base.Id))s=null;
            string action=w.Note!=null?"AI 协作":w.Commit!=null?"提交":"保存";
            string note=w.Note??w.Commit??"";
            if(s!=null){
                if(s.Pending)s.Capture("属性变化");
                if(s.MergeId!=null){
                    try{s.Reconcile();}catch(Exception){s.Merge.Clear();s.Operation=null;s.Error="合并结果未能复核，只保留整图版本。";}
                }
                if(note==""){
                    try{note=s.Operation??s.Summary;}catch(Exception){note="局部记录不完整，请用整图比较。";}
                }
                if(s.Error!=""){Say(w.Doc,s.Error);note=(note.Length>130?note.Substring(0,130):note)+"  [请核对整图]";}
            }
            var rev=h.Capture(action,note,true,s==null?null:s.Work.Reference,s==null?null:s.MergeId,s==null?null:s.Links(),w.Corrects);
            if(s!=null)s.Reset(rev);
            else Drop(w);
            w.Commit=null;w.Corrects=null;return rev;
        }
        static void Flush(Watch w,bool final) {
            if(!w.Pending)return;
            try{
                var h=new History(w.Path);
                if(h.Active&&String.Equals(Path.GetFullPath(w.Doc.Name),h.FilePath,StringComparison.OrdinalIgnoreCase)) {
                    var rev=CommitSaved(w,h);
                    LastError="";Say(w.Doc,rev.Code+"   "+rev.Action+"   "+rev.Sha256.Substring(0,10));
                }
                w.Pending=false;w.Note=null;Notify();
            }catch(Exception ex){
                if(!final&&++w.Retries<=3){w.Next=DateTime.UtcNow.AddMilliseconds(550);return;}
                LastError="记录未完成　"+ex.Message;w.Pending=false;w.Note=null;Say(w.Doc,LastError);Notify();
            }
        }
        public static History For(Document doc){
            Codec.Require(doc!=null&&doc.IsNamedDrawing&&File.Exists(doc.Name),"请先保存一张 DWG 再操作。");
            return new History(doc.Name);
        }
        public static void Clean(Document d){
            Codec.Require(Current==d&&d!=null&&!d.IsReadOnly,"确认当前图纸可写。");
            int mod=Convert.ToInt32(Host.GetSystemVariable("DBMOD"));
            Codec.Require((mod&~(8|16))==0,"当前图有未保存的更改，请先 Ctrl+S。");
        }
        static void Run(Action<Document,History> body){
            var d=Current;
            try {
                var h=For(d);Hook(d);
                Watch w;if(docs.TryGetValue(d.Database,out w)&&w.Pending)Flush(w,true);
                LastError="";
                body(d,h);
            }catch(Exception ex){LastError=ex.Message;Say(d,LastError);}
            Notify();
        }
        public static bool Dialogs {get{return Convert.ToInt32(Host.GetSystemVariable("FILEDIA"))!=0;}}
        static string Ask(Document d,string prompt){
            var r=d.Editor.GetString(new PromptStringOptions("\n"+prompt+" "){AllowSpaces=true});
            return r.Status==PromptStatus.OK?r.StringResult.Trim().Trim('"'):null;
        }
        public static void Print(Document d,Revision r){
            Say(d,r.Code+"   "+r.LocalTime+"   "+r.Action+"   "+r.Note+"   "+r.Sha256.Substring(0,12));
        }
        // Verify the module selected by AutoCAD, including on machines with an older bundle.
        [CommandMethod("PLOTNIBBUILD")]
        public static void BuildIdentity(){
            var assembly=typeof(Commands).Assembly;
            try{
                using(var hash=System.Security.Cryptography.SHA256.Create())
                using(var stream=File.OpenRead(assembly.Location)){
                    var digest=BitConverter.ToString(hash.ComputeHash(stream)).Replace("-","").ToLowerInvariant();
                    Say(Current,"PN_BUILD "+assembly.GetName().Version+" "+(Desktop?"desktop":"core")+
                        "\nPN_SHA256 "+digest);
                }
            }catch(Exception ex){Say(Current,"PN_BUILD_ERROR "+ex.Message);}
        }
        [CommandMethod("PLOTNIB",CommandFlags.Session|CommandFlags.UsePickSet|CommandFlags.Redraw)]
        public static void Team(){
            if(!Desktop||Current==null){Navigate();return;}
            var result=Studio.Open(Current,true);
            Say(Current,result.message);
            if(!result.ok)Navigate();
        }
        [CommandMethod("DWGSTUDIO",CommandFlags.Session|CommandFlags.UsePickSet|CommandFlags.Redraw)]
        public static void OpenStudio(){Team();}
        [CommandMethod("DWGNAV",CommandFlags.Session|CommandFlags.UsePickSet|CommandFlags.Redraw)]
        public static void Navigate(){
            if(!Desktop){Say(Current,"无界面宿主仅列出记录。请在 AutoCAD 桌面版打开面板。");Versions();return;}
            try{Panel.ShowNavigation();}catch(Exception ex){Say(Current,ex.Message);}
        }
        [CommandMethod("DWGTRACK")]
        public static void Track(){
            Run((d,h)=>{Clean(d);var head=h.Enroll();Print(d,head);OpenWork(docs[d.Database],h,head);Say(d,"已启用工作区，改图时自动记步骤，保存时留版本。");});
        }
        [CommandMethod("DWGPAUSE")]
        public static void Pause(){Run((d,h)=>{h.Pause();Drop(docs[d.Database]);Say(d,"已暂停本图记录。历史仍然保留。");});}
        [CommandMethod("DWGVERSIONS")]
        public static void Versions(){Run((d,h)=>{
            Say(d,h.Active?"记录中":"未启用");foreach(var x in h.Recent(30))Print(d,x);
        });}
        [CommandMethod("DWGTAG")]
        public static void Tag(){
            Run((d,h)=>{Clean(d);h.EnsureCurrent();var s=Ask(d,"为当前版本输入标签");
                if(!String.IsNullOrWhiteSpace(s)){var v=h.Capture("标签",s,true);Print(d,v);OpenWork(docs[d.Database],h,v);}});
        }
        [CommandMethod("DWGTASK",CommandFlags.UsePickSet)]
        public static void TaskPage(){
            Run((d,h)=>{
                Clean(d);var r=h.EnsureCurrent();
                if(Desktop)TaskPageExport.Launch(d,h,r);
                else Say(d,"PLOTNIB_PAGE "+TaskPageExport.Save(d,h,r,true));
            });
        }
        [CommandMethod("DWGCONTEXT",CommandFlags.UsePickSet)]
        public static void SaveContext(){
            Run((d,h)=>{Clean(d);var file=TaskPageExport.Save(d,h,h.EnsureCurrent(),false);Say(d,"PLOTNIB_CONTEXT "+file);});
        }
        internal static Document DialogDocument;
        [CommandMethod("DWGAPPLY")]
        public static void Apply(){
            var requested=DialogDocument;DialogDocument=null;
            Run((d,h)=>{
                Codec.Require(requested==null||requested==d,"图纸已切换，请在当前图纸重新选择清单。");
                Clean(d);
                var before=h.EnsureCurrent();
                string file;
                bool interactive=Desktop&&(requested!=null||Dialogs);
                if(interactive&&requested!=null)file=Panel.PickPlan();
                else if(interactive){
                    var f=d.Editor.GetFileNameForOpen(new PromptOpenFileOptions("选择 PlotNib 方案清单"){Filter="PlotNib (*.json)|*.json"});
                    if(f.Status!=PromptStatus.OK)return;
                    file=f.StringResult;
                }else file=Ask(d,"选择本机 JSON 清单");
                if(String.IsNullOrWhiteSpace(file))return;
                Codec.Require(Path.IsPathRooted(file)&&!Path.GetFullPath(file).StartsWith(@"\\")&&Path.GetExtension(file).Equals(".json",StringComparison.OrdinalIgnoreCase),"请选择本机 JSON 文件。");
                var plan=Proposal.Read(file);
                EditPlan.Run(d.Database,plan,before.Sha256,false);
                if(interactive){if(!Panel.Confirm(d,plan))return;}
                else{
                    Say(d,plan.Title+" / "+plan.Ops.Count);
                    foreach(var step in plan.Ops)Say(d,step.ToString());
                    if(!String.Equals(Ask(d,"输入 APPLY 确认执行并保存，其他输入取消"),"APPLY",StringComparison.OrdinalIgnoreCase))return;
                }
                Clean(d);
                Codec.Require(h.EnsureCurrent().Id==before.Id,"审批期间版本已更新。");
                EditPlan.Run(d.Database,plan,before.Sha256,true);
                Watch w=docs[d.Database];w.Note=plan.Title;
                try{
                    if(w.Space!=null)w.Space.Capture("DWGAPPLY");
                    d.Editor.Regen();
                    if(plan.Base=="NEW")d.Editor.Command("_.ZOOM","_Extents");
                    d.Editor.Command("_.QSAVE");
                    if(w.Pending)Flush(w,true);
                    var after=h.Head();
                    if(after.Id==before.Id&&Codec.HashFile(h.FilePath)!=before.Sha256)after=CommitSaved(w,h);
                    Codec.Require(after.Id!=before.Id&&after.Sha256!=before.Sha256,"磁盘保存尚未确认。");
                    Print(d,after);Say(d,"PLOTNIB_APPLIED "+plan.Ops.Count);
                }catch(Exception ex){throw new IOException("图元已写入编辑器，请核对是否保存成功，勿重复导入。"+ex.Message);}
                finally{w.Note=null;}
            });
        }
        internal static Pick Choice;
        public sealed class Pick {public string Path,Head,Id;public int Number;}
        static Revision Select(History h,bool previous){
            var p=Choice;Choice=null;
            if(p==null)return previous?h.Previous():null;
            Codec.Require(String.Equals(p.Path,h.FilePath,StringComparison.OrdinalIgnoreCase)&&h.Head().Id==p.Head,"已切换图纸或版本，请重新选择。");
            var r=h.Get(p.Number);Codec.Require(p.Id==r.Id,"选择的历史记录已变化。");return r;
        }
        [CommandMethod("DWGDIFF")]
        public static void Diff(){Run((d,h)=>{
            var v=Select(h,true);Codec.Require(v!=null,"没有可比较的上一个版本。");
            string copy=h.Copy(v.Number);Say(d,"PLOTNIB_COMPARE "+copy);
            if(Desktop)d.Editor.Command("_.-COMPARE",copy);
        });}
        [CommandMethod("DWGBACK",CommandFlags.Session)]
        public static void Previous(){Choice=null;Restore(true);}
        [CommandMethod("DWGRESTORE",CommandFlags.Session)]
        public static void RestoreSelected(){Restore(false);}
        static void Restore(bool previous){
            Run((d,h)=>{
                Clean(d);
                var head=h.EnsureCurrent();var v=Select(h,previous);
                Codec.Require(v!=null,"没有可回退的版本，请从 PLOTNIB 选择。");
                if(!Desktop){
                    Say(d,"无界面宿主未回滚。已导出校验副本，请在 AutoCAD 桌面中恢复。");
                    Say(d,"PLOTNIB_COPY "+h.Copy(v.Number));return;
                }
                Panel.Restore(d,h,head,v);
            });Choice=null;
        }
    }
}
