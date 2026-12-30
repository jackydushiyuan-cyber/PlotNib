using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using Host=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception=System.Exception;

namespace PlotNib {
    public sealed partial class Commands {
        internal sealed class ProjectRequest {
            public Document Doc; public string Command,Head,File;public ProjectStamp Stamp;
        }
        internal static ProjectRequest ProjectButton;
        sealed class SetAction {
            public Document Doc; public History History; public ProjectStore Store;
            public ProjectStamp Last,Selected;public bool Gui;
            public void Report(string title,string text){
                Say(Current,title+"\n"+text);
                if(Gui)ProjectUI.Text(title,text);
            }
            public ProjectStamp Pick(string title,bool acceptRow=true){
                if(acceptRow&&Selected!=null){
                    var selected=Store.Get(Selected.Number);
                    Codec.Require(selected.Id==Selected.Id,"所选版本的内容发生变化。");return selected;
                }
                if(Gui){
                    var available=Store.Versions();available.Reverse();
                    var i=WorkUI.Index(title,available.Select(s=>s.Description).ToList());
                    return i<0?null:available[i];
                }
                var n=Ask(Doc,title+"，输入项目版本号");if(String.IsNullOrWhiteSpace(n))return null;
                int at;Codec.Require(Int32.TryParse(n.TrimStart('p','P'),out at)&&at>0,"请输入正确的项目版本号。");
                return Store.Get(at);
            }
            public TreeLink Tree(){
                Codec.Require(Last.Origin==null,"请回到项目主图接收工作副本。");
                var names=Store.TreeNames();
                Codec.Require(names.Length!=0,"没有找到工作副本，请先用 DWGWTNEW 建立。");
                var entries=new List<string>();
                var presented=new Dictionary<string,string>(ProjectStore.Names);
                foreach(var label in names){
                    try{
                        var link=Store.Link(label);presented.Add(label,link.Tip.Id);
                        entries.Add(link.Description);
                    }
                    catch(Exception e){entries.Add(label+"    不可用    "+e.Message);}
                }
                var i=PickIndex(Doc,Gui,"选择工作副本的最新整套提交",entries);
                if(i<0)return null;
                var chosen=Store.Link(names[i]);
                string shown;
                Codec.Require(presented.TryGetValue(names[i],out shown)&&chosen.Tip.Id==shown,
                    "选取期间副本的最新提交已改变，请重新选择。");
                return chosen;
            }
        }
        static void ProjectRun(string command,Action<SetAction> fn){
            var req=ProjectButton;ProjectButton=null;
            var gui=Desktop&&(req!=null||Dialogs);
            Run((d,h)=>{
                try{
                    var p=new ProjectStore(Path.GetDirectoryName(h.FilePath));var last=p.Head();
                    Codec.Require(req==null||(req.Command==command&&req.Doc==d&&ProjectStore.Same(req.File,h.FilePath)&&
                        req.Head==(last==null?null:last.Id)),"图纸或项目已切换，请刷新后再操作。");
                    if(command!="DWGPINIT"){
                        Codec.Require(last!=null,"请先在项目页勾选图纸，或输入 DWGPINIT。");last.Sheet(h.Name);
                    }
                    Codec.Require(!p.Pending||command=="DWGPRECOVER","上一次项目回退未结束，请先执行 DWGPRECOVER。");
                    fn(new SetAction{Doc=d,History=h,Store=p,Last=last,Gui=gui,Selected=req==null?null:req.Stamp});
                }catch(Exception e){
                    if(gui)ProjectUI.Text("操作未完成",e.Message);
                    throw;
                }
            });
        }
        // Only target saved versions. A locked or known dirty editor is never force-saved.
        static void SavedOnly(SetAction a,IEnumerable<string> names){
            var paths=new HashSet<string>(names.Select(n=>a.Store.Sheet(n).FilePath),StringComparer.OrdinalIgnoreCase);
            SavedPathsOnly(a,paths);
        }
        static void SavedPathsOnly(SetAction a,HashSet<string> paths){
            Clean(a.Doc);
            foreach(var watch in docs.Values.ToList()){
                if(watch.Doc==a.Doc||!paths.Contains(watch.Doc.Name))continue;
                if(watch.Pending)Flush(watch,true);
                Codec.Require(!watch.Pending&&(watch.Space==null||(!watch.Space.Pending&&watch.Space.Count==0)),
                    "另一张图有未提交到磁盘的编辑，请先核对并保存 "+Path.GetFileName(watch.Doc.Name));
            }
        }
        [CommandMethod("DWGPROJECT",CommandFlags.Session)]
        public static void ProjectHome(){
            if(Desktop){try{Panel.ShowProject();}catch(Exception e){Say(Current,e.Message);}return;}
            ProjectStatus();
        }
        [CommandMethod("DWGPINIT",CommandFlags.NoUndoMarker)]
        public static void ProjectStart(){
            ProjectRun("DWGPINIT",a=>{
                var p=a.Store;
                Codec.Require(a.Last==null,"当前文件夹已有项目，请使用 DWGPSTATUS。");
                Clean(a.Doc);
                var files=Directory.GetFiles(p.DirectoryPath,"*.dwg",SearchOption.TopDirectoryOnly)
                    .Where(s=>Path.GetExtension(s).Equals(".dwg",StringComparison.OrdinalIgnoreCase))
                    .Select(s=>Path.GetFileName(s)).OrderBy(s=>s,ProjectStore.Names).ToArray();
                string[] picked;
                if(a.Gui)picked=ProjectUI.ChooseSheets(p.DirectoryPath,a.History.Name,files);
                else{
                    Say(a.Doc,"PLOTNIB_CANDIDATES "+files.Length);
                    foreach(var name in files)Say(a.Doc,name);
                    var answer=Ask(a.Doc,"输入文件名，用 | 分隔，或输入 ALL 纳入以上所有图纸");
                    if(String.IsNullOrWhiteSpace(answer))return;
                    picked=ProjectStore.Same(answer,"ALL")?files:answer.Split('|').Select(s=>s.Trim()).ToArray();
                    if(!ProjectStore.Same(Ask(a.Doc,"为 "+picked.Length+" 张图启用历史，输入 CREATE 确认"),"CREATE"))return;
                }
                if(picked==null)return;
                Codec.Require(picked.Contains(a.History.Name,ProjectStore.Names)&&picked.All(n=>files.Contains(n,ProjectStore.Names)),
                    "请包含当前图，且只选本文件夹中列出的图纸。");
                SavedOnly(a,picked);
                var stamp=p.Create(picked,"首个整套版本");
                OpenWork(docs[a.Doc.Database],a.History,a.History.EnsureCurrent());
                Say(a.Doc,"PLOTNIB_PROJECT "+stamp.Code+" sheets="+stamp.Sheets.Length+"    各图保存后，可用 DWGPCOMMIT 提交整套。");
            });
        }
        [CommandMethod("DWGPSTATUS",CommandFlags.NoUndoMarker)]
        public static void ProjectStatus(){
            ProjectRun("DWGPSTATUS",a=>{
                var rows=a.Store.ReviewExternal(a.Last);var all=a.Store.Versions();all.Reverse();
                var edits=rows.Count(r=>r.Changed);var blocked=rows.Count(r=>r.Issue!=null);
                var outside=rows.Count(r=>r.External&&r.Issue==null);
                Say(a.Doc,"PLOTNIB_SET_STATUS "+a.Last.Code+" changed="+edits+" issues="+blocked+" external="+outside);
                if(outside>0&&!a.Gui)PrintImport(a,rows);
                a.Report(a.Last.Code+"    "+rows.Count+" 张    "+edits+" 张更新    "+outside+" 张外部改动    "+blocked+" 张待核对",
                    "按各图磁盘中的最近保存版本核对，不含编辑器里的未保存操作。\r\n"+
                    SetReport.Scope+"\r\n"+
                    a.Store.DirectoryPath+"\r\n\r\n"+String.Join("\r\n",rows.Select(r=>r.Caption))+
                    "\r\n\r\n"+String.Join("\r\n",all.Select(r=>r.Description)));
            });
        }
        static string PrintImport(SetAction a,List<SheetStatus> rows){
            var key=Codec.Hash(System.Text.Encoding.UTF8.GetBytes(a.Last.Id+"\n"+
                String.Join("\n",rows.Select(s=>s.Last.Id+" "+(s.Local==null?"":s.Local.Id)+" "+s.DiskSha))));
            Say(a.Doc,"PLOTNIB_IMPORT_REVIEW "+key);
            foreach(var s in rows.Where(x=>x.Changed))Say(a.Doc,s.Caption);
            return key;
        }
        static void CheckImportEditors(SetAction a,List<SheetStatus> rows){
            foreach(var row in rows.Where(s=>s.External)){
                var path=a.Store.Sheet(row.Last.Name).FilePath;
                foreach(var d in Host.DocumentManager.Cast<Document>().Where(x=>ProjectStore.Same(x.Name,path))){
                    Watch watch;
                    // A drawing already tracked in memory may still be showing the old file.
                    Codec.Require(d==a.Doc&&docs.TryGetValue(d.Database,out watch)&&watch.Space==null&&!watch.Pending,
                        row.Last.Name+" 仍在编辑器中打开，请保留未保存的内容，核对后关闭并重新打开图纸。");
                }
            }
        }
        [CommandMethod("DWGPCOMMIT",CommandFlags.NoUndoMarker)]
        public static void ProjectCommit(){
            ProjectRun("DWGPCOMMIT",a=>{
                var names=a.Last.Sheets.Select(s=>s.Name).ToArray();SavedOnly(a,names);
                var rows=a.Store.ReviewExternal(a.Last);
                var issues=rows.Where(r=>r.Issue!=null).Select(r=>r.Caption).ToArray();
                if(issues.Length!=0)throw new IOException("以下图纸需先核对，尚未提交。\r\n"+String.Join("\r\n",issues));
                int count=rows.Count(x=>x.Changed);
                bool external=rows.Any(r=>r.External);
                string note;
                if(a.Gui){
                    note=ProjectUI.ReviewCommit(a.Last,rows,row=>ProjectPage.PreviewDisk(a.Store,a.Last,row));
                }else{
                    if(external){
                        var key=PrintImport(a,rows);
                        var answer=Ask(a.Doc,"发现外部改动。核对后输入 IMPORT 接入并提交，其他输入取消");
                        if(!ProjectStore.Same(answer,"IMPORT")&&!ProjectStore.Same(answer,"IMPORT "+key)){
                            Say(a.Doc,"PLOTNIB_IMPORT_CANCELLED 已取消，未接入外部图纸。");return;
                        }
                    }
                    note=TextInput(a.Doc,false,"整套提交说明，按各图已保存版本留档",140);
                }
                if(note==null)return;
                if(external){
                    CheckImportEditors(a,rows);
                    foreach(var row in rows.Where(s=>s.External))ProjectPage.PreflightDisk(a.Store,row);
                }
                SavedOnly(a,names);
                if(external)CheckImportEditors(a,rows);
                var done=external?a.Store.CommitExternal(a.Last.Id,note,rows,
                    new HashSet<string>(Host.DocumentManager.Cast<Document>().Where(d=>d.IsNamedDrawing&&!d.IsReadOnly)
                        .Select(d=>d.Name),StringComparer.OrdinalIgnoreCase)):
                    a.Store.Commit(a.Last.Id,note,rows.Select(s=>s.Local.Id).ToArray());
                Say(a.Doc,"PLOTNIB_PROJECT "+done.Code+" sheets="+done.Sheets.Length+" changed="+count+"   "+done.Note);
                if(external){
                    Say(a.Doc,"PLOTNIB_IMPORTED "+rows.Count(s=>s.External));
                    if(rows.Any(s=>s.External&&ProjectStore.Same(s.Last.Name,a.History.Name))){
                        try{OpenWork(docs[a.Doc.Database],a.History,a.History.EnsureCurrent());}
                        catch(Exception e){Say(a.Doc,"已提交，请重开当前图以继续记录。"+e.Message);}
                    }
                }
            });
        }
        [CommandMethod("DWGPDIFF",CommandFlags.NoUndoMarker)]
        public static void ProjectDiff(){
            ProjectRun("DWGPDIFF",a=>{
                var from=a.Pick("选择对照起点");if(from==null)return;
                var to=a.Pick("选择对照终点",false);if(to==null)return;
                foreach(var s in from.Sheets.Concat(to.Sheets))a.Store.Resolve(s);
                Say(a.Doc,"PLOTNIB_SET_DIFF "+from.Code+" "+to.Code+" changed="+to.Sheets.Count(s=>s.Sha!=from.Sheet(s.Name).Sha));
                a.Report("项目对照    "+from.Code+" → "+to.Code,
                    "按 DWG 文件内容摘要比较。布局、样式和文件属性也可能引起变化。\r\n\r\n"+
                    String.Join("\r\n",ProjectStore.Compare(from,to)));
            });
        }
        [CommandMethod("DWGPVERIFY",CommandFlags.NoUndoMarker)]
        public static void ProjectVerify(){
            ProjectRun("DWGPVERIFY",a=>{
                if(a.Gui){WorkUI.Verify(null,a.Store);return;}
                var r=a.Store.Verify(CancellationToken.None);
                Say(a.Doc,"PLOTNIB_SET_VERIFY "+r.Projects+" sheets="+r.Sheets+" issues="+r.Issues.Count+" chunks="+r.Chunks+" stored="+r.Stored+
                    " links="+r.ActiveLinks+" stale="+r.StaleLinks+" inherited="+r.InheritedLinks);
                Say(a.Doc,r.Summary());
            });
        }
        [CommandMethod("DWGPEXPORT",CommandFlags.NoUndoMarker)]
        public static void ProjectExport(){CopySet(false);}
        [CommandMethod("DWGWTNEW",CommandFlags.NoUndoMarker)]
        public static void NewTree(){CopySet(true);}
        static void CopySet(bool tree){
            ProjectRun(tree?"DWGWTNEW":"DWGPEXPORT",a=>{
                var version=a.Pick(tree?"选择副本起点":"选择要导出的项目版本");if(version==null)return;
                var label=TextInput(a.Doc,a.Gui,(tree?"新副本名称":"导出目录名")+"    "+version.Code+"    "+version.Sheets.Length+" 张图",40,
                    tree?"试改-"+version.Code:version.Code);
                if(label==null)return;
                string folder=a.Store.Checkout(version,label,tree);
                Say(a.Doc,(tree?"PLOTNIB_TREE ":"PLOTNIB_SET_EXPORT ")+version.Code+"   "+folder);
                if(a.Gui)ProjectUI.Text(tree?"工作副本已建立":"已导出已选版本的 DWG",folder+"\r\n\r\n"+
                    (tree?"在副本里改图并保存，再提交整套。\r\n在主稿打开同名图纸，点“接收当前图改动”。\r\n请保留主项目与副本的完整目录结构。":
                    "仅含所选 DWG 文件。图签等原图内容会保留，不会随附历史。\r\n请单独核对外参、字体、打印样式和其他交付材料。")+
                    "\r\n\r\n"+String.Join("\r\n",version.Sheets.Select(s=>s.Name+"   "+s.Code)));
            });
        }
        [CommandMethod("DWGWTSTATUS",CommandFlags.NoUndoMarker)]
        public static void TreeStatus(){
            ProjectRun("DWGWTSTATUS",a=>{
                var link=a.Tree();if(link==null)return;
                Say(a.Doc,"PLOTNIB_TREE_STATUS "+link.Tip.Code+" changed="+link.Edited);
                a.Report("副本对照    "+link.Label,link.Description+"\r\n"+link.Other.DirectoryPath+"\r\n\r\n"+
                    String.Join("\r\n",link.Preview(a.Last))+"\r\n\r\n接收只针对打开的同名图纸，使用副本已提交的版本。");
            });
        }
        [CommandMethod("DWGWTDIFF")]
        public static void TreeDiff(){
            ProjectRun("DWGWTDIFF",a=>{
                var link=a.Tree();if(link==null)return;
                var s=link.Tip.Sheet(a.History.Name);link.Other.Resolve(s);
                var copy=link.Other.Sheet(s.Name).Copy(s.Version);
                Codec.Require(Codec.HashFile(copy)==s.Sha,"副本已变化，未能比较。");
                Say(a.Doc,"PLOTNIB_TREE_DIFF "+link.Tip.Code+" "+copy);
                if(Desktop)a.Doc.Editor.Command("_.-COMPARE",copy);
            });
        }
        [CommandMethod("DWGWTMERGE")]
        public static void TreeMerge(){
            ProjectRun("DWGWTMERGE",a=>{
                var d=a.Doc;var h=a.History;
                Codec.Require(!d.IsReadOnly,"请打开可写的主图。");
                var local=h.EnsureCurrent();var w=docs[d.Database];
                if(w.Space!=null&&w.Space.Work.Base.Id!=local.Id)Clean(d);
                var space=OpenWork(w,h,local);
                space.Reconcile();Codec.Require(space.MergeId==null,"上一批合并还未提交，请先保存或撤回。");
                var link=a.Tree();if(link==null)return;
                var foreign=link.Other.Sheet(h.Name);
                var sheet=link.Tip.Sheet(h.Name);var source=link.Other.Resolve(sheet);
                Codec.Require(foreign.EnsureCurrent().Id==source.Id,"副本中这张图有更新版本，请先在副本执行 DWGPCOMMIT 再接收。");
                var graph=new RevisionGraph(foreign.Recent(Int32.MaxValue,true));
                var start=link.Baseline(h,local,foreign,graph);
                var summary="接收 "+link.Label+" "+link.Tip.Code+"    "+start.Code+" → "+source.Code;
                if(start.Id==source.Id){Say(d,"PLOTNIB_TREE_CURRENT "+source.Code);if(a.Gui)ProjectUI.Text(summary,"此图没有新的副本提交。");return;}
                var baseline=Workspace.Historical(foreign,start,d.Database);
                var proposed=Workspace.Historical(foreign,source,d.Database);
                var changes=graph.Changes(start,baseline,source,proposed);
                Codec.Require(link.Other.Head().Id==link.Tip.Id&&a.Store.Head().Id==a.Last.Id,"核对时出现新项目提交，请重试。");
                Say(d,"PLOTNIB_TREE_PATCH "+changes.Count+" base="+start.Code+" source="+source.Code);
                if(changes.Count==0){
                    var note="没有可区分的顶层模型变化。布局、图层定义、关联对象请用 DWGWTDIFF 核对。";
                    Say(d,note);if(a.Gui)ProjectUI.Text(summary,note);return;
                }
                Integrate(d,space,a.Gui,summary,changes,false,link.Receipt(sheet),link,a.Last);
            });
        }
        [CommandMethod("DWGPRESTORE",CommandFlags.Session)]
        public static void ProjectRestore(){RestoreSet(false);}
        [CommandMethod("DWGPRECOVER",CommandFlags.Session)]
        public static void ProjectRecover(){RestoreSet(true);}
        static void RestoreSet(bool recovery){
            ProjectRun(recovery?"DWGPRECOVER":"DWGPRESTORE",a=>{
                var p=a.Store;var d=a.Doc;var path=a.History.FilePath;
                var chosen=recovery?null:a.Pick("选择更早的项目版本");
                if(!recovery&&chosen==null)return;
                var changed=recovery?p.RecoveryNames():p.RestoreNames(a.Last,chosen);
                var dm=Host.DocumentManager;
                if(!Desktop){
                    Say(d,"PLOTNIB_SET_PREVIEW "+changed.Length+"   后台不替换正在使用的项目。请在 AutoCAD 桌面中操作。");return;
                }
                Codec.Require(dm.IsApplicationContext,"请结束当前命令后在 CAD 桌面执行。");
                Clean(d);
                var others=dm.Cast<Document>().Where(x=>x!=d&&changed.Any(name=>ProjectStore.Same(x.Name,p.Sheet(name).FilePath))).ToArray();
                Codec.Require(others.Length==0,"请先保存并关闭下面这些参与替换的图纸，其他图纸可保留打开。\r\n"+String.Join("\r\n",others.Select(x=>x.Name)));
                if(!recovery)SavedOnly(a,a.Last.Sheets.Select(s=>s.Name));
                var close=changed.Contains(a.History.Name,ProjectStore.Names);
                var question=(recovery?"根据本机中断记录恢复一致状态。":a.Last.Code+" → "+chosen.Code+"，保留原有历史并追加回退记录。")+
                    "\r\n"+(close?"当前图已保存，将关闭后自动重开。":"当前图不会关闭。")+
                    "\r\n\r\n"+(changed.Length==0?"仅完成版本登记。":"拟替换 "+changed.Length+" 张图\r\n"+String.Join("\r\n",changed));
                if(!ProjectUI.Text(recovery?"恢复上次中断的回退":"确认整套图纸回退",question,recovery?"按记录恢复":"整套回退"))return;
                Clean(d);Codec.Require(ProjectStore.Same(d.Name,path),"文件名已变化。");
                bool closed=false;
                try{
                    Action release=()=>{
                        if(!close)return;
                        Clean(d);
                        Codec.Require(ProjectStore.Same(d.Name,path),"确认时图纸路径已变更。");
                        d.CloseAndDiscard();closed=!dm.Cast<Document>().Any(x=>ProjectStore.Same(x.Name,path));
                        Codec.Require(closed,"未确认图纸已经关闭，已停止。");
                    };
                    if(recovery)release();
                    var res=recovery?p.Recover():p.Restore(a.Last,chosen,release);
                    Say(Current,"PLOTNIB_SET_RESTORED "+res.Code);
                }finally{
                    if(closed){
                        var opened=dm.Open(path,false);if(opened!=null)dm.MdiActiveDocument=opened;
                    }
                    Notify();
                }
            });
        }
    }
}
