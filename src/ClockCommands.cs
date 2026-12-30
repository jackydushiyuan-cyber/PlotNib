using System;
using System.Linq;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;


namespace PlotNib {
    public sealed partial class Commands {
        static string ClockSummary(CollaborationLog log){
            return "最早记录  "+(log.Earliest==""?"暂无":log.Earliest)+
                "\r\n已结束  "+log.Rows.Count+" 段，去重合计 "+log.Total+
                "\r\n"+(log.Running==null?"未在计时":"进行中（未计入）  "+log.Running.Task+"   "+log.Running.Start);
        }
        static bool ConfirmClock(Document d,bool gui,string message,string action){
            if(gui)return ProjectUI.Text("协作计时",message,action,true);
            Say(d,message);
            return String.Equals(Ask(d,action+"请输入 YES，回车取消"),"YES",StringComparison.OrdinalIgnoreCase);
        }
        [CommandMethod("DWGTIME")]
        public static void ShowCollaborationTime(){
            Run((d,h)=>{
                var store=new CollaborationClock(h.Root);
                var log=store.Read(DateTimeOffset.Now);
                bool gui=Desktop&&Dialogs;
                string name=Path.GetDirectoryName(h.FilePath);
                var choice=PickIndex(d,gui,"协作计时  ·  "+log.Total+(log.Running==null?"":"  ·  计时中"),new[]{
                    "查看本目录的协作时段","开始计时","结束并记录本段","取消未结束的计时",
                    "导入项目协作时间 JSON","写入当前图的自定义属性"});
                if(choice<0)return;
                if(choice==0){
                    var message=name+"\r\n"+ClockSummary(log)+"\r\n不改变 AutoCAD TIME。以下是协作区间，可能包含等待。\r\n\r\n"+
                      String.Join("\r\n",log.Rows.OrderByDescending(r=>r.Begin).Select(r=>r.Start+"  至  "+r.End+"   "+r.Source+"   "+r.Task));
                    if(gui)ProjectUI.Text("协作时间明细",message,null,true);else Say(d,message);
                    return;
                }
                if(choice==1){
                    Codec.Require(log.Running==null,"已有计时，开始于 "+(log.Running==null?"":log.Running.Start));
                    string task=gui?WorkUI.TextInput("开始协作计时 · 输入任务名称",180):Ask(d,"输入任务名，回车取消");
                    if(String.IsNullOrWhiteSpace(task))return;
                    log=store.Start(task,DateTimeOffset.Now);
                }else if(choice==2||choice==3){
                    Codec.Require(log.Running!=null,"没有进行中的计时。");
                    var now=DateTimeOffset.Now;
                    var duration=now-log.Running.Begin;
                    string question=name+"\r\n"+ClockSummary(log)+"\r\n本段约 "+duration.ToString(@"d\.hh\:mm\:ss");
                    if(!ConfirmClock(d,gui,question,choice==2?"计入本段":"放弃本段"))return;
                    log=store.Finish(log.Running,choice==3,now);
                }else if(choice==4){
                    string file=null;
                    if(gui){
                        using(var dialog=new System.Windows.Forms.OpenFileDialog{Title="选择项目协作时间记录（北京时间）",InitialDirectory=name,Filter="项目协作记录 (*.json)|*.json",RestoreDirectory=true}){
                            if(dialog.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
                            file=dialog.FileName;
                        }
                    }else file=Ask(d,"项目协作时间 JSON 完整路径");
                    if(String.IsNullOrWhiteSpace(file))return;
                    var report=CollaborationClock.ImportFile(file,DateTimeOffset.Now);
                    if(!ConfirmClock(d,gui,"来源  "+file+"\r\n目标  "+name+"\r\n最早记录  "+report.First+"（北京时间）\r\n"+report.Rows.Length+" 段，重叠时间只算一次。","导入记录"))return;
                    log=store.Import(report,DateTimeOffset.Now);
                }else{
                    Codec.Require(log.Rows.Count>0,"尚无已结束的协作时段。");
                    if(!ConfirmClock(d,gui,h.FilePath+"\r\n"+ClockSummary(log)+"\r\n将更新 PlotNib 的项目起点、协作时长和时段数。只写当前图的自定义属性，保存由你决定。","写入属性"))return;
                    Codec.Require(Current==d&&!d.IsReadOnly&&For(d).FilePath==h.FilePath,"当前图纸已切换或只读。");
                    var db=d.Database;
                    var edit=new DatabaseSummaryInfoBuilder(db.SummaryInfo);
                    edit.CustomPropertyTable["PlotNib项目最早记录"]=log.Earliest;
                    edit.CustomPropertyTable["PlotNib协作时长"]=log.Total;
                    edit.CustomPropertyTable["PlotNib协作时段数"]=log.Rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    db.SummaryInfo=edit.ToDatabaseSummaryInfo();
                    Say(d,"已写入自定义属性，可在 DWGPROPS 查看。请自行保存。");
                }
                Say(d,ClockSummary(log));
            });
        }
    }
}
