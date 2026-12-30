using System;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.Runtime;
using Forms=System.Windows.Forms;
using Exception=System.Exception;

namespace PlotNib {
    public sealed partial class Commands {
        static string[] TrialPick(SetAction a,string[] names,bool inspect){
            if(a.Gui)return ProjectUI.ChooseSheets(a.Store.DirectoryPath,a.History.Name,names,
                inspect?ProjectUI.PickMode.Inspect:ProjectUI.PickMode.Baseline);
            var entry=Ask(a.Doc,"输入图纸文件名，用 | 分隔，或输入 ALL 选择全部图纸");
            if(String.IsNullOrWhiteSpace(entry))return null;
            return ProjectStore.Same(entry,"ALL")?names:entry.Split('|').Select(s=>s.Trim()).ToArray();
        }
        [CommandMethod("DWGWTSCAN",CommandFlags.NoUndoMarker)]
        public static void InspectTrialBase(){
            ProjectRun("DWGWTSCAN",a=>{
                Codec.Require(a.Last.Origin==null,"请从主稿选择准备试改的图纸。");
                var all=a.Last.Sheets.Select(s=>s.Name).ToArray();
                var picked=TrialPick(a,all,true);
                if(picked==null)return;
                SavedOnly(a,all);
                var basis=a.Store.TrialBaseBytes(a.Last,picked);
                var info=new StringBuilder();int ok=0;
                foreach(string name in picked){
                    var sheet=a.Last.Sheet(name);
                    try{
                        var file=a.Store.Sheet(sheet.Name).Copy(sheet.Version);
                        var result=TrialDrawing.Inspect(file,sheet.Sha);
                        info.AppendLine("可继续检查清单    "+sheet.Name+"    "+result);ok++;
                    }catch(Exception e){info.AppendLine("需处理    "+sheet.Name+"    "+e.Message);}
                }
                SavedOnly(a,all);
                Codec.Require(basis.SequenceEqual(a.Store.TrialBaseBytes(a.Last,picked)),"检查期间项目变化，请重试。");
                Say(a.Doc,"PLOTNIB_TRIAL_SCAN "+a.Last.Code+" sheets="+picked.Length+" compatible="+ok);
                a.Report("试改兼容性    "+ok+" / "+picked.Length+" 张可继续",
                    info.ToString()+"\r\n检查使用历史中的已提交内容，本机保留比较副本。执行时还需逐项验证目标和保存结果。");
            });
        }
        [CommandMethod("DWGWTBASE",CommandFlags.NoUndoMarker)]
        public static void ExportTrialBase(){
            ProjectRun("DWGWTBASE",a=>{
                Codec.Require(a.Last.Origin==null,"请回到主稿导出试改基线。");
                var all=a.Last.Sheets.Select(s=>s.Name).ToArray();
                var picked=TrialPick(a,all,false);
                if(picked==null)return;
                SavedOnly(a,all);
                var bytes=a.Store.TrialBaseBytes(a.Last,picked);
                var dir=Path.Combine(a.Store.Meta,"tasks");ProjectStore.PlainChain(dir);Codec.DirectoryAt(dir);
                var file=TaskPageExport.Cache(Path.Combine(dir,"trial-base-"+a.Last.Code+"-"),".json",bytes);
                Say(a.Doc,"PLOTNIB_TRIAL_BASE "+file);
                var note=picked.Length+" 张图，仅含图名、摘要和项目版本。需要选图元时另用 DWGCONTEXT。文件保存在本机。";
                Say(a.Doc,note);
                if(a.Gui)ProjectUI.Text("试改基线已导出",file+"\r\n\r\n"+note);
            });
        }

        static string TrialPrompt(SetAction a,TrialPlan plan,string label){
            var text=new StringBuilder();
            text.AppendLine("主稿 "+a.Last.Code+"    在新副本「"+label+"」中试改 "+plan.Items.Length+" / "+
                a.Last.Sheets.Length+" 张图，共 "+plan.Items.Sum(i=>i.Plan.Ops.Count)+" 项。");
            text.AppendLine("主稿保持不变。全部验证通过后才发布副本，接收修改另行确认。");
            text.AppendLine("清单标题    "+plan.Title);
            foreach(var item in plan.Items){
                text.AppendLine();
                text.AppendLine("图纸    "+a.Last.Sheet(item.Sheet).Name+"    "+item.Plan.Base.Substring(0,12)+"    "+item.Plan.Title);
                foreach(var op in item.Plan.Ops)text.AppendLine("    "+op);
            }
            return text.ToString();
        }
        static string RunTrial(SetAction a){
            Codec.Require(a.Last.Origin==null,"请从主稿创建独立试改副本。");
            string source;
            if(a.Gui){
                using(var dlg=new Forms.OpenFileDialog{Title="选择多图试改清单",Filter="试改清单 (*.json)|*.json",
                    Multiselect=false,CheckFileExists=true,RestoreDirectory=true}){
                    if(dlg.ShowDialog()!=Forms.DialogResult.OK)return null;
                    source=dlg.FileName;
                }
            }else source=Ask(a.Doc,"输入本机多图试改 JSON 的完整路径");
            if(String.IsNullOrWhiteSpace(source))return null;
            var path=OfficeLocal(source);
            Codec.Require(ProjectStore.Same(Path.GetExtension(path),".json"),"请选择多图试改 JSON 文件。");
            var plan=TrialPlan.Read(path);plan.Check(a.Last);
            var all=a.Last.Sheets.Select(s=>s.Name).ToArray();
            SavedOnly(a,all);
            var label=a.Gui?TextInput(a.Doc,true,"试改副本名称",40,"试改-"+a.Last.Code):Ask(a.Doc,"输入新试改副本名称，最多 40 字");
            if(String.IsNullOrWhiteSpace(label))return null;
            ProjectStore.SimpleName(label,false);
            var summary=TrialPrompt(a,plan,label);
            if(a.Gui){
                if(!ProjectUI.Text("核对多图试改内容",summary,"创建试改副本"))return null;
            }else{
                Say(a.Doc,summary);
                if(!ProjectStore.Same(Ask(a.Doc,"输入 CREATE 仅创建独立副本，其他输入取消"),"CREATE"))return null;
            }
            SavedOnly(a,all);
            // Reject unsupported targets before copying any of the sheets.
            // Other drawings in this project can still be reviewed untouched.
            foreach(var target in plan.Items){
                var sheet=a.Last.Sheet(target.Sheet);
                try{TrialDrawing.Preflight(a.Store.Sheet(sheet.Name).FilePath,target.Plan);}
                catch(Exception ex){throw new IOException(sheet.Name+"    "+ex.Message,ex);}
            }
            return a.Store.CreateTrial(a.Last,label,plan,TrialDrawing.Render);
        }
        [CommandMethod("DWGWTAPPLY",CommandFlags.NoUndoMarker)]
        public static void ApplyTrial(){
            ProjectRun("DWGWTAPPLY",a=>{
                string folder;
                try{folder=RunTrial(a);}
                catch(Exception){Say(a.Doc,"PLOTNIB_TRIAL_REJECTED");throw;}
                if(folder==null){Say(a.Doc,"PLOTNIB_TRIAL_CANCELLED");return;}
                Say(a.Doc,"PLOTNIB_TRIAL_CREATED "+folder);
                const string next="副本 p0001 为起点，p0002 为已验证的试改。请打开副本检查，再从主稿按图选择要接收的修改。";
                Say(a.Doc,next);
                if(a.Gui)ProjectUI.Text("试改副本已建立",folder+"\r\n\r\n"+next);
            });
        }
    }
}
