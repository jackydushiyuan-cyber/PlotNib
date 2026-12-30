// Local, read-only projection of one committed drawing set. No WBLOCK,
// comparison DWGs, saved edits or history records are created here.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text;
using System.Threading;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Forms=System.Windows.Forms;
using UI=Autodesk.AutoCAD.ApplicationServices.Application;

namespace PlotNib {
    internal static class SetView {
        internal const int MaxSheets=8,MaxBytes=45*1024*1024;
        static readonly Encoding Utf8=new UTF8Encoding(false,true);
        const string Slot="<script type=\"application/json\" id=\"set-snapshot\">null</script>";
        const string Meta="<meta name=\"set-sha256\" content=\"\">";

        internal static SheetRef[] Choose(ProjectStamp head,string[] names){
            Codec.Require(head!=null&&Codec.IsSha(head.Id)&&head.Number>0,"没有有效项目版本。");
            Codec.Require(names!=null&&names.Length>0&&names.Length<=MaxSheets&&
                names.Distinct(ProjectStore.Names).Count()==names.Length,"请选择 1 至 8 张不同的项目图纸。");
            foreach(string name in names)ProjectStore.SimpleName(name,true);
            var chosen=names.Select(head.Sheet).ToArray();
            foreach(var member in chosen){
                ProjectStore.SimpleName(member.Name,true);
                Codec.Require(member.Version>0&&Codec.IsSha(member.Sha)&&!member.Name.Any(c=>
                    (c>='\u202a'&&c<='\u202e')||(c>='\u2066'&&c<='\u2069')),"图纸名称或版本不适合网页预览。");
            }
            return chosen;
        }
        static void Add(MemoryStream output,string text){
            Codec.Require(output.Length+Utf8.GetByteCount(text)<=MaxBytes,
                "整套预览超过 45 MiB，请减少所选图纸或在 CAD 中查看。");
            byte[] data=Utf8.GetBytes(text);
            output.Write(data,0,data.Length);
        }
        // Encode one sheet at a time. Bound the final HTML-safe UTF-8 bytes,
        // including the wrapper and the expansion of every escaped character.
        internal static byte[] Encode(ProjectStamp head,SheetRef[] sheets,Func<SheetRef,DrawingContext> read,SetViewCache cache=null){
            using(var output=new MemoryStream()){
                Add(output,"{\"format\":\"plotnib/set-view/1\",\"project\":\""+head.Id+"\",\"code\":\""+head.Code+"\",\"drawings\":[");
                for(int i=0;i<sheets.Length;i++){
                    var timer=Stopwatch.StartNew();
                    var sheet=sheets[i];
                    if(i>0)Add(output,",");
                    Add(output,"{\"version\":"+sheet.Version.ToString(CultureInfo.InvariantCulture)+",\"drawing\":");
                    DrawingContext ctx=null;
                    byte[] piece;
                    if(cache==null||!cache.Fetch(sheet,out piece)){
                        ctx=read(sheet);
                        if(cache!=null)cache.Parsed();
                        Codec.Require(ctx!=null&&ctx.format=="dwg-context/1"&&ctx.name==sheet.Name&&ctx.sha==sheet.Sha,
                            "投影与项目图名或版本不一致。");
                        Codec.Require(ctx.layers.Count<=10000&&ctx.rows.Count<=100000&&
                            ctx.rows.Sum(r=>r.parts.Sum(p=>(long)p.Length))<=4000000,"图纸超出单图预览容量。");
                        var raw=Codec.Encode(ctx);
                        Codec.Require(output.Length+raw.Length<=MaxBytes,"整套预览超过 45 MiB，请减少所选图纸或在 CAD 中查看。");
                        piece=Utf8.GetBytes(TaskPageExport.SafeJson(raw));
                    }
                    Codec.Require(output.Length+piece.Length<=MaxBytes,"整套预览超过 45 MiB，请减少所选图纸或在 CAD 中查看。");
                    if(cache!=null)cache.Record(sheet,ctx,piece,(int)output.Length,timer);
                    output.Write(piece,0,piece.Length);
                    Add(output,"}");
                }
                Add(output,"]}");
                return output.ToArray();
            }
        }
        internal static byte[] Render(byte[] json,string template){
            foreach(var token in new[]{Slot,Meta}){
                int n=template.IndexOf(token,StringComparison.Ordinal);
                Codec.Require(n>=0&&n==template.LastIndexOf(token,StringComparison.Ordinal),"整套查看模板占位符不正确。");
            }
            string data=Utf8.GetString(json);
            Codec.Require(json.Length<=MaxBytes&&data.IndexOfAny(new[]{'<','>','&'})<0,"整套快照格式异常。");
            template=template.Replace(Meta,Meta.Replace("\"\"","\""+Codec.Hash(json)+"\""));
            return Utf8.GetBytes(template.Replace(Slot,Slot.Replace("null",data)));
        }
        internal static byte[] Page(byte[] json,bool studio=false){
            using(var stream=typeof(Commands).Assembly.GetManifestResourceStream("PlotNib.SetView")){
                Codec.Require(stream!=null&&stream.Length>0&&stream.Length<=4*1024*1024,
                    "插件缺少整套查看页，请重新构建。");
                using(var reader=new StreamReader(stream,Utf8,false)){
                    var template=reader.ReadToEnd();
                    if(studio)template=template.Replace("connect-src 'none'","connect-src 'self'");
                    return Render(json,template);
                }
            }
        }
        static bool SelfContained(Database db){
            try{
                return (db.OriginalFileVersion==DwgVersion.AC1027||db.OriginalFileVersion==DwgVersion.AC1032)
                    &&db.SecurityParameters==null;
            }catch(Autodesk.AutoCAD.Runtime.Exception){return false;}
        }
        static bool PlainGeometry(Transaction tx,ObjectId id,bool model){
            try{
                var rx=id.ObjectClass;
                if(!SetViewCache.PlainType(rx.DxfName)||!rx.Name.StartsWith("AcDb",StringComparison.Ordinal))return false;
                // The model rows already carry lock, field and proxy flags.
                // Check nested content here: exploded parts have no such flags.
                if(model)return true;
                var item=tx.GetObject(id,OpenMode.ForRead) as Entity;
                if(item==null||item.IsAProxy||item.HasFields)return false;
                var insert=item as BlockReference;
                return insert==null||(!insert.IsDynamicBlock&&insert.AttributeCollection.Count==0);
            }catch(Autodesk.AutoCAD.Runtime.Exception){return false;}
        }
        internal static DrawingContext Read(History h,SheetRef sheet,SetViewCache cache){
            // A side database preserves the active editor, layout and selection.
            using(var db=new Database(false,true)){
                db.ReadDwgFile(h.FilePath,FileOpenMode.OpenForReadAndAllShare,true,"");
                db.CloseInput(true);
                var prior=HostApplicationServices.WorkingDatabase;
                try{
                    HostApplicationServices.WorkingDatabase=db;
                    using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                        bool ordinary=SelfContained(db);
                        var model=SymbolUtilityServices.GetBlockModelSpaceId(db);
                        foreach(ObjectId id in (BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead)){
                            var record=(BlockTableRecord)tx.GetObject(id,OpenMode.ForRead);
                            Codec.Require(!record.IsFromExternalReference&&!record.IsFromOverlayReference,
                                "图纸带有未单独核对的外部参照，无法整套查看。请在该图运行 DWGPXREF 查看依赖；检查不会解除此限制。");
                            if(ordinary&&(!record.IsLayout||id==model)){
                                foreach(ObjectId obj in record){
                                    if(obj.IsErased)continue;
                                    if(!PlainGeometry(tx,obj,id==model)){ordinary=false;break;}
                                }
                            }
                        }
                        if(!ordinary)cache.Exclude(sheet);
                        tx.Commit();
                    }
                    // Model-space geometry alone cannot reveal a legacy file
                    // header, a paper-space object, or an unused unsafe block.
                    // Inspect this side database only, never the active editor.
                    string blocked=TrialDrawing.ReviewBlock(db,h.FilePath);
                    var drawing=TaskPageExport.ReadDatabase(db,sheet.Name,sheet.Sha,null);
                    drawing.trialBlock=blocked;
                    return drawing;
                }finally{HostApplicationServices.WorkingDatabase=prior;}
            }
        }
        internal static string Publish(string meta,ProjectStamp head,byte[] json,byte[] html,Action check,SetViewCache cache=null){
            string dir=Path.Combine(meta,"tasks");
            ProjectStore.PlainChain(dir);
            Codec.Require(!File.Exists(dir),"预览目录被同名文件占用。");
            byte[][] bytes={json,html};
            bool[] created={false,false};
            string[] hashes={Codec.Hash(json),Codec.Hash(html)};
            string prefix;
            string[] files;
            for(int segment=0;;segment++){
                prefix=Path.Combine(dir,"set-view-"+head.Code+"-"+hashes[1].Substring(16*segment,16));
                Codec.Require(prefix.Length<245,"项目路径太长，无法保存整套预览。");
                files=new[]{prefix+".json",prefix+".html"};
                bool changed=false;
                for(int i=0;i<files.Length;i++){
                    Codec.Plain(files[i]);
                    Codec.Require(!Directory.Exists(files[i]),"预览路径被目录占用。");
                    if(File.Exists(files[i])&&(new FileInfo(files[i]).Length!=bytes[i].Length||Codec.HashFile(files[i])!=hashes[i]))changed=true;
                }
                if(!changed)break;
                Codec.Require(cache!=null&&segment<3,"此预览文件已被改动，请先移走对应文件。");
                cache.Recovered=true;
            }
            check();
            Codec.DirectoryAt(dir);
            try{
                for(int i=0;i<files.Length;i++){
                    ProjectStore.PlainChain(files[i]);
                    if(!File.Exists(files[i])){
                        Codec.NewFile(files[i],bytes[i]);
                        created[i]=true;
                        if(cache!=null)cache.OutputWritten+=bytes[i].Length;
                    }
                }
                check();
                for(int i=0;i<files.Length;i++){
                    ProjectStore.PlainChain(files[i]);
                    Codec.Require(Codec.HashFile(files[i])==hashes[i],"预览文件写入校验失败。");
                }
                return prefix;
            }catch{
                // Only undo a file created by this invocation, still intact.
                for(int i=0;i<files.Length;i++)if(created[i]){
                    ProjectStore.PlainChain(files[i]);
                    if(File.Exists(files[i])&&Codec.HashFile(files[i])==hashes[i])File.Delete(files[i]);
                }
                throw;
            }
        }
    }

    public sealed partial class ProjectStore {
        internal string ViewSet(ProjectStamp selected,string[] chosen,Action ensureEditorsClean,Action<string> report=null,
                                Action<int,string> progress=null){
            if(progress==null)progress=(n,text)=>{};
            var sheets=SetView.Choose(selected,chosen);
            var cache=new SetViewCache(Meta,selected);
            cache.Verify.Start();
            ensureEditorsClean();
            Codec.Require(File.Exists(Path.Combine(Root,"writer.lock")),"项目锁文件缺失，请先运行 DWGPVERIFY。");
            // Full historical audit before taking the lease; recheck the selected head under it.
            var verified=Verify(CancellationToken.None,(n,text)=>progress(n/4,text));
            Codec.Require(verified.Issues.Count==0,"项目核验未通过。"+String.Join(" ",verified.Issues.Take(3)));
            string prefix;
            using(Lease()){
                var last=Head();
                Codec.Require(last!=null&&last.Id==selected.Id,"项目版本已变化，请刷新重试。");
                sheets=SetView.Choose(last,chosen);
                cache.Verify.Stop();
                int pass=0;
                Action verify=()=>{
                    cache.Verify.Start();
                    int start=pass==0?25:pass==1?60:80;
                    string phase=pass==0?"读取前复核":pass==1?"发布前复核":"发布后复核";
                    pass++;
                    progress(start,phase);
                    ensureEditorsClean();
                    Codec.Require(!Pending&&Head().Id==last.Id,"读取期间项目提交已发生变化。");
                    VerifyViewSnapshot(last.Sheets,n=>progress(start+n*19/100,phase));
                    ensureEditorsClean();
                    Codec.Require(!Pending&&Head().Id==last.Id,"核对期间项目提交已发生变化。");
                    cache.Verify.Stop();
                };
                verify();
                cache.Load(sheets);
                cache.Project.Start();
                int index=0;
                var json=SetView.Encode(last,sheets,s=>{
                    progress(45+index++*15/sheets.Length,"读取 "+s.Name);
                    var h=Sheet(s.Name);
                    Codec.Require(Codec.HashFile(h.FilePath)==s.Sha,"图纸已变化。");
                    var drawing=SetView.Read(h,s,cache);
                    Codec.Require(Codec.HashFile(h.FilePath)==s.Sha,"读取时图纸已变化。");
                    return drawing;
                },cache);
                cache.Project.Stop();
                cache.Render.Start();
                var html=SetView.Page(json);
                cache.Render.Stop();
                cache.Publish.Start();
                prefix=SetView.Publish(Meta,last,json,html,()=>{
                    cache.Publish.Stop();verify();cache.Publish.Start();
                },cache);
                cache.Publish.Stop();
                cache.Save(prefix,json);
            }
            cache.Report(report);
            return prefix;
        }
    }

    public sealed partial class Commands {
        // Keep AcMgd desktop dialog references out of the Core Console JIT path.
        static string[] PickSetViewDialog(SetAction a,string[] names){
            using(var f=WorkUI.FormFor("查看整套图纸    "+a.Last.Code,670,485)){
                var list=new Forms.CheckedListBox{Dock=Forms.DockStyle.Fill,CheckOnClick=true,
                    HorizontalScrollbar=true,IntegralHeight=false};
                foreach(var name in names)list.Items.Add(name,names.Length<=SetView.MaxSheets||ProjectStore.Same(name,a.History.Name));
                var note=new Forms.Label{Dock=Forms.DockStyle.Top,Height=58,UseMnemonic=false,
                    AutoEllipsis=true,
                    Text="选 1 至 8 张图打开本机预览。仅查看整套最新提交。页面含图纸文字和图签，请勿误传。\r\n"+a.Store.DirectoryPath};
                Forms.Button ok;
                var panel=WorkUI.Buttons(f,"打开预览",out ok);
                var all=WorkUI.Button("全选");var one=WorkUI.Button("仅当前图");
                all.Size=one.Size=new System.Drawing.Size(92,34);
                all.Enabled=names.Length<=SetView.MaxSheets;
                panel.Controls.Add(one);panel.Controls.Add(all);
                Action<int> status=n=>{ok.Enabled=n>0&&n<=SetView.MaxSheets;ok.Text="查看 "+n+" 张";};
                status(list.CheckedItems.Count);
                list.ItemCheck+=(o,e)=>status(list.CheckedItems.Count+(e.NewValue==e.CurrentValue?0:e.NewValue==Forms.CheckState.Checked?1:-1));
                all.Click+=(o,e)=>{for(int i=0;i<names.Length;i++)list.SetItemChecked(i,true);};
                one.Click+=(o,e)=>{for(int i=0;i<names.Length;i++)list.SetItemChecked(i,ProjectStore.Same(names[i],a.History.Name));};
                f.Controls.Add(list);f.Controls.Add(note);f.Controls.Add(panel);
                return UI.ShowModalDialog(f)==Forms.DialogResult.OK?list.CheckedItems.Cast<string>().ToArray():null;
            }
        }

        [CommandMethod("DWGSETVIEW",CommandFlags.NoUndoMarker)]
        public static void OpenSetView(){OpenSetViewCore(false);}

        [CommandMethod("DWGLIVE",CommandFlags.NoUndoMarker)]
        public static void OpenLive(){OpenSetViewCore(true);}

        static void LaunchLive(string project,string view){
            // Never resolve an executable from an untrusted project or snapshot.
            using(var chooser=new Forms.OpenFileDialog{Title="选择已解压、来源可信的 PlotNib.exe",CheckFileExists=true,
                   Filter="PlotNib 直连|PlotNib.exe",RestoreDirectory=true,
                   InitialDirectory=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)}){
                if(chooser.ShowDialog()!=Forms.DialogResult.OK)return;
                string path=chooser.FileName;
                string name=Path.GetFileName(path);
                Codec.Require(ProjectStore.Same(name,"PlotNib.exe")&&
                    !path.StartsWith(@"\\")&&!project.Contains("\"")&&!view.Contains("\""),"请指定本机的直连启动器。");
                Process.Start(new ProcessStartInfo(path,"\""+project+"\" \""+view+"\""){
                    WorkingDirectory=Path.GetDirectoryName(path),UseShellExecute=false});
            }
        }
        static void OpenSetViewCore(bool live){
            Watch current;
            if(Current!=null&&docs.TryGetValue(Current.Database,out current)&&current.Pending){
                ProjectButton=null;
                LastError="当前图纸正在记录保存，请稍后重试。";Say(Current,LastError);return;
            }
            ProjectRun(live?"DWGLIVE":"DWGSETVIEW",a=>{
                if(live)Codec.Require(a.Last.Origin==null,"请从主工程发起直连会审。");
                var names=a.Last.Sheets.Select(s=>s.Name).ToArray();
                var chosen=a.Gui?PickSetViewDialog(a,names):TrialPick(a,names,true);
                if(chosen==null)return;
                var files=new HashSet<string>(names.Select(n=>a.Store.Sheet(n).FilePath),ProjectStore.Names);
                Action clean=()=>{
                    foreach(var w in docs.Values.ToList())if(files.Contains(w.Doc.Name)){
                        Codec.Require(!w.Pending&&(w.Space==null||(!w.Space.Pending&&w.Space.Count==0)),
                            "项目中有未保存或正在记录的图纸，请先核对并保存。");
                    }
                    SavedPathsOnly(a,files);
                };
                int shown=-1;
                Action<int,string> progress=(n,text)=>{
                    if(Desktop&&HostApplicationServices.Current.UserBreak())
                        throw new OperationCanceledException("已取消本次会审。");
                    if(names.Length>=16&&n/10!=shown){
                        shown=n/10;
                        Say(a.Doc,"会审 "+n+"%  "+text+(Desktop?"  (Esc 取消)":""));
                    }
                };
                string prefix=a.Store.ViewSet(a.Last,chosen,clean,line=>Say(a.Doc,line),progress);
                Say(a.Doc,"PLOTNIB_SET_VIEW "+a.Last.Code+" sheets="+chosen.Length);
                Say(a.Doc,"PLOTNIB_SET_VIEW_JSON "+prefix+".json");
                Say(a.Doc,"PLOTNIB_SET_VIEW_HTML "+prefix+".html");
                if(a.Gui&&live)LaunchLive(a.Store.DirectoryPath,prefix+".json");
                else if(a.Gui)Process.Start(new ProcessStartInfo(prefix+".html"){UseShellExecute=true});
            });
        }
    }
}
