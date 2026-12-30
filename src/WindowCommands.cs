using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using Exception=System.Exception;

namespace PlotNib {
    public sealed partial class Commands {
        static WindowInput Sample(WindowObservation v){
            return new WindowInput{Handle=v.Handle,Name=v.Name,Layer=v.Layer,Kind=v.Kind,Reason=v.Reason,
                ViewHint=v.ViewHint,Proxy=v.IsProxy,Mirrored=v.Mirrored,Usable=v.Usable,Divisions=v.Divisions,
                X1=v.X1,Y1=v.Y1,X2=v.X2,Y2=v.Y2};
        }
        static List<WindowInput> ReadWindows(string path){
            // The path always comes from a freshly verified export. Do not promote a side
            // database to a live Tianzheng document, even if a matching editor is open.
            using(var db=new Database(false,true)){
                db.ReadDwgFile(path,FileOpenMode.OpenForReadAndAllShare,true,"");
                db.CloseInput(true);
                Codec.Require(db.Insunits==UnitsValue.Millimeters,"仅支持已声明毫米单位的图纸，请核对 INSUNITS。");
                using(var tx=db.TransactionManager.StartTransaction()){
                    var result=WindowEvidence.Scan(db,tx).Select(Sample).ToList();tx.Commit();return result;
                }
            }
        }
        [CommandMethod("DWGWINSCAN",CommandFlags.NoUndoMarker)]
        public static void WindowScan(){
            var d=Current;if(d==null)return;
            try{
                List<WindowObservation> all;
                using(var tx=d.Database.TransactionManager.StartTransaction()){
                    all=WindowEvidence.Scan(d.Database,tx);tx.Commit();
                }
                string title="当前模型    "+all.Count+" 项    可量取 "+all.Count(w=>w.Usable)+" 项    代理 "+all.Count(w=>w.IsProxy)+" 项";
                Say(d,"PLOTNIB_WINDOW_SCAN total="+all.Count+" measured="+all.Count(w=>w.Usable)+" proxy="+all.Count(w=>w.IsProxy));
                var rows=all.OrderByDescending(w=>w.Usable).ThenBy(w=>w.Handle).ToList();
                var labels=rows.Select(w=>Sample(w).Description+(w.Usable?"    宽 "+ReviewAxis.Num(w.Width)+" mm":"")+
                    (w.Height.HasValue?"    高 "+ReviewAxis.Num(w.Height.Value):"")+
                    (w.Sill.HasValue?"    窗台 "+ReviewAxis.Num(w.Sill.Value):"")).ToList();
                if(Desktop&&Dialogs){
                    if(rows.Count==0){ProjectUI.Text(title,"未读到独立图块或专业对象。可用 DWGWINLINES 手选一组线测量。");return;}
                    int at=WorkUI.Index(title+"    选择后在当前图中高亮",labels);
                    if(at>=0){
                        var id=CadShapes.Find(d.Database,rows[at].Handle);
                        Codec.Require(!id.IsNull&&Current==d,"图纸或图元已变化，请重新读取。");
                        d.Editor.SetImpliedSelection(new[]{id});Say(d,labels[at]);
                    }
                }else{
                    foreach(var label in labels.Take(200))Say(d,label);
                    if(rows.Count>200)Say(d,"命令行只显示前 200 项。");
                }
            }catch(Exception ex){LastError=ex.Message;Say(d,ex.Message);}
        }
        [CommandMethod("DWGWINLINES",CommandFlags.NoUndoMarker|CommandFlags.UsePickSet)]
        public static void WindowLines(){
            var d=Current;if(d==null)return;
            try{
                var selection=d.Editor.GetSelection(new PromptSelectionOptions{
                    MessageForAdding="\n选择一扇窗的轮廓与分格线，宽度沿世界 X 轴，不含尺寸和文字 "});
                if(selection.Status!=PromptStatus.OK)return;
                WindowObservation o;
                using(var tx=d.Database.TransactionManager.StartTransaction()){
                    o=WindowEvidence.ReadLines(d.Database,tx,selection.Value.GetObjectIds());tx.Commit();
                }
                var message=o.Usable?"PLOTNIB_WINDOW_LINES width="+ReviewAxis.Num(o.Width)+" mm    中挺 "+
                    (o.Divisions==null?"未知":o.Divisions.Length.ToString())+"    仅测量，未建立跨图关联。":"线组待核。"+o.Reason;
                Say(d,message);
                if(Desktop&&Dialogs)ProjectUI.Text("手选线组测量",message);
            }catch(Exception ex){LastError=ex.Message;Say(d,ex.Message);}
        }
        static WindowRegistration WindowInputs(SetAction a,string plan,string front,WindowReviewSession session,WindowRegistration prior){
            var p=session.Load(plan).Values.ToList();var f=session.Load(front).Values.ToList();
            if(a.Gui)return WindowUI.Setup(plan,front,p,f,prior);
            if(prior!=null){
                var reuse=Ask(a.Doc,"原范围 "+prior.Scope+"，平面 "+prior.PlanAxis+"，立面 "+prior.FrontAxis+"。输入 KEEP 沿用或 NEW 重填");
                if(ProjectStore.Same(reuse,"KEEP"))return prior;
                if(!ProjectStore.Same(reuse,"NEW"))return null;
            }
            var name=TextInput(a.Doc,false,"楼层与立面范围，例如 L1-SOUTH",64);if(name==null)return null;
            var axis=Ask(a.Doc,"平面基准 X,Y,角度，平行墙用 | 分隔，共用第一条基准的零点");if(String.IsNullOrEmpty(axis))return null;
            var elevation=Ask(a.Doc,"立面基准 X,Y,角度");if(String.IsNullOrEmpty(elevation))return null;
            return WindowRegistration.Setup(name,axis,elevation);
        }
        static byte[] WindowReportData(WindowReviewReport report){
            // Use the exact same UTF-8 bytes for the JSON and the offline page.
            var data=System.Text.Encoding.UTF8.GetBytes(TaskPageExport.SafeJson(Codec.Encode(report)));
            Codec.Require(data.Length<=24*1024*1024,"核查结果超过 24 MiB，请缩小所选范围。");
            return data;
        }
        static void SaveWindowReport(SetAction a,WindowReviewReport report){
            var data=WindowReportData(report);
            var dir=Path.Combine(a.Store.Meta,"reviews");ProjectStore.PlainChain(dir);Codec.DirectoryAt(dir);
            var prefix=Path.Combine(dir,"windows-"+report.Code+"-");
            var json=TaskPageExport.Cache(prefix,".json",data);
            Say(a.Doc,"PLOTNIB_WINDOW_JSON "+json);
            var html=TaskPageExport.Page(prefix,data);
            Say(a.Doc,"PLOTNIB_WINDOW_PAGE "+html);
            if(a.Gui&&ProjectUI.Text("跨图窗核查    "+report.Code,
                "范围为已提交的模型空间，不含当前未保存的编辑。\r\n"+
                (report.Mode=="links"?"已登记 "+report.Rows.Count+" 对，当前吻合 "+report.Count("current")+" 对，待核 "+
                    (report.Rows.Count-report.Count("current"))+" 对。":
                    "几何吻合 "+report.Count("exact")+" 对，仅核窗边 "+report.Count("boundary")+" 对，差异候选 "+
                    report.Count("review")+" 对。\r\n如需登记，回 CAD 执行 DWGWINLINK。")+
                "\r\n\r\n"+String.Join("\r\n",report.Warnings.Take(4))+
                "\r\n\r\n本机离线结果包含图名、句柄和坐标。\r\n"+html+"\r\n"+json,"查看对照页"))
                Process.Start(new ProcessStartInfo(html){UseShellExecute=true});
        }
        [CommandMethod("DWGWINREVIEW",CommandFlags.NoUndoMarker)]
        public static void WindowPreview(){WindowPairing(false);}
        [CommandMethod("DWGWINLINK",CommandFlags.NoUndoMarker)]
        public static void WindowLink(){WindowPairing(true);}
        [CommandMethod("DWGWINRELINK",CommandFlags.NoUndoMarker)]
        public static void WindowRelink(){WindowPairing(true,true);}
        static void WindowPairing(bool link,bool replace=false){
            ProjectRun(replace?"DWGWINRELINK":link?"DWGWINLINK":"DWGWINREVIEW",a=>{
                var plan=a.History.Name;
                var other=a.Last.Sheets.Select(s=>s.Name).Where(s=>!ProjectStore.Same(s,plan)).ToArray();
                Codec.Require(other.Length>0,"整套项目至少需要两张图。请在平面图上执行命令。");
                var session=new WindowReviewSession(a.Store,a.Last.Id,ReadWindows);
                string front;ObjectLinkRecord old=null;WindowRegistration prior=null;
                if(replace){
                    var targets=session.State.Active.Where(v=>ProjectStore.Same(v.Record.PlanName,plan)).ToArray();
                    Codec.Require(targets.Length>0,"当前平面图没有可重新确认的关联。");
                    var labels=targets.Select(v=>(v.Current?"已登记    ":"待核    ")+v.Record.Note+"    #"+v.Record.PlanHandle+
                        " ↔ "+v.Record.FrontName+" #"+v.Record.FrontHandle).ToList();
                    int k=PickIndex(a.Doc,a.Gui,"选择当前平面中要重新核实的一对窗",labels);if(k<0)return;
                    old=targets[k].Record;front=old.FrontName;
                    try{prior=WindowRegistration.Read(old.Context);}
                    catch(InvalidDataException){}
                    catch(System.Runtime.Serialization.SerializationException){}
                }else if(a.Gui){
                    int pos=WorkUI.Index("以当前图为平面，选择一张立面图",other);
                    if(pos<0)return;front=other[pos];
                }else{
                    var text=Ask(a.Doc,"立面文件名（含 .dwg）");if(String.IsNullOrEmpty(text))return;
                    front=other.FirstOrDefault(s=>ProjectStore.Same(s,text));
                    Codec.Require(front!=null,"请指定同一项目中另一张立面图。");
                }
                var names=new[]{plan,front};
                SavedOnly(a,names);
                var context=WindowInputs(a,plan,front,session,prior);if(context==null)return;
                var report=session.Preview(plan,front,context);
                Say(a.Doc,"PLOTNIB_WINDOW_SUGGEST rows="+report.Rows.Count+" exact="+report.Count("exact")+
                    " review="+report.Count("review")+" ambiguous="+report.Count("ambiguous")+" boundary="+report.Count("boundary"));
                if(!link){SaveWindowReport(a,report);return;}
                string hp,hf;
                if(a.Gui){
                    var picked=WindowUI.Choose(report,session.Load(plan).Values,session.Load(front).Values,context);
                    if(picked==null)return;hp=picked[0];hf=picked[1];
                }else{
                    foreach(var row in report.Rows.Take(100))Say(a.Doc,row.Description);
                    hp=Ask(a.Doc,"平面图元号");if(String.IsNullOrEmpty(hp))return;
                    hf=Ask(a.Doc,"立面图元号");if(String.IsNullOrEmpty(hf))return;
                }
                hp=hp.TrimStart('#').ToUpperInvariant();hf=hf.TrimStart('#').ToUpperInvariant();
                var pair=session.MeasurePair(plan,front,hp,hf,context);
                var note=pair.Scope+"    "+plan+" #"+hp+" ↔ "+front+" #"+hf;
                var details=note+"\r\n平面    "+pair.Plan+"    基准 "+pair.PlanAxis+"\r\n立面    "+pair.Front+"    基准 "+pair.FrontAxis+
                    "\r\n\r\n请确认同一楼层、墙面、窗实例与轴向。仅登记两端的身份关系，不替换图纸。";
                var confirm=replace?"RELINK":"LINK";
                if(replace)details="原关联    #"+old.PlanHandle+" ↔ #"+old.FrontHandle+
                    (prior==null?"":"    原宽度 "+ReviewAxis.Num(prior.Plan.Width)+" / "+ReviewAxis.Num(prior.Front.Width)+" mm")+
                    "\r\n将用下方测量值重新登记，保留原始记录。\r\n\r\n"+details;
                if(a.Gui){if(!ProjectUI.Text("确认一对窗的对应关系",details,replace?"重新确认":"确认关联"))return;}
                else{Say(a.Doc,details);if(!ProjectStore.Same(Ask(a.Doc,"输入 "+confirm+" 确认以上对应关系"),confirm))return;}
                SavedOnly(a,names);
                var done=session.Confirm(plan,front,hp,hf,context,context.Scope,old==null?null:old.Id);
                Say(a.Doc,(replace?"PLOTNIB_WINDOW_RELINK ":"PLOTNIB_WINDOW_LINK ")+done.Number+" "+done.Id);
                if(a.Gui)ProjectUI.Text("已登记    "+a.Last.Code,note+"\r\n\r\n调整图纸并提交整套后，可执行 DWGWINCHECK 复核。");
            });
        }
        [CommandMethod("DWGWINCHECK",CommandFlags.NoUndoMarker)]
        public static void WindowCheck(){
            ProjectRun("DWGWINCHECK",a=>{
                var session=new WindowReviewSession(a.Store,a.Last.Id,ReadWindows);
                var names=session.State.Active.SelectMany(s=>new[]{s.Record.PlanName,s.Record.FrontName}).Distinct(ProjectStore.Names).ToArray();
                if(names.Length>0)SavedOnly(a,names);
                var report=session.Audit();
                Say(a.Doc,"PLOTNIB_WINDOW_CHECK total="+report.Rows.Count+" current="+report.Count("current")+
                    " drift="+report.Count("drift")+" conflict="+report.Count("conflict")+" stale="+report.Rows.Count(s=>s.Stale));
                SaveWindowReport(a,report);
            });
        }
        [CommandMethod("DWGWINUNLINK",CommandFlags.NoUndoMarker)]
        public static void WindowUnlink(){
            ProjectRun("DWGWINUNLINK",a=>{
                var session=new WindowReviewSession(a.Store,a.Last.Id,ReadWindows);
                var links=session.State.Active;
                var labels=links.Select(l=>(l.Inherited?"继承    ":"")+l.Record.Note+"    "+l.Record.PlanName+" #"+l.Record.PlanHandle+" ↔ "+
                    l.Record.FrontName+" #"+l.Record.FrontHandle+(l.Current?"":"    需重新核对")).ToList();
                int i=PickIndex(a.Doc,a.Gui,"选择要撤销的关联",labels);if(i<0)return;
                if(a.Gui){if(!ProjectUI.Text("撤销关联，保留历史",labels[i]+"\r\n仅撤销对应关系，两张 DWG 都不会被修改。","撤销关联"))return;}
                else if(!ProjectStore.Same(Ask(a.Doc,"输入 UNLINK 撤销这条关联"),"UNLINK"))return;
                var e=links[i].Record;SavedOnly(a,new[]{e.PlanName,e.FrontName});
                var record=session.Revoke(e.Id,"人工撤销");
                Say(a.Doc,"PLOTNIB_WINDOW_UNLINK "+record.Number);
            });
        }
    }
}
