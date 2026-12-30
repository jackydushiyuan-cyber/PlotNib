using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using Exception=System.Exception;
using Forms=System.Windows.Forms;

namespace PlotNib {
    public sealed partial class Commands {
        // Never interpret an input file as commands, a template or a destination.
        static string OfficeLocal(string path){
            Codec.Require(!String.IsNullOrWhiteSpace(path)&&path.Length>2&&path[1]==':'&&
                (path[2]=='\\'||path[2]=='/')&&path.IndexOf(':',2)<0&&
                !path.Any(Char.IsControl),"请选择本机普通目录或文件的完整路径。");
            var full=Path.GetFullPath(path);
            Codec.Require(!full.StartsWith(@"\\")&&new DriveInfo(Path.GetPathRoot(full)).DriveType!=DriveType.Network&&
                !full.Split('\\').Any(s=>ProjectStore.Same(s,".plotnib")),"请使用历史目录以外的本机路径。");
            ProjectStore.PlainChain(full);
            return full;
        }
        static OfficeBrief OfficeInput(string value){
            if(ProjectStore.Same(value,"DEFAULT"))return OfficeBrief.Create(1800,3600,1500);
            var path=OfficeLocal(value);
            Codec.Require(ProjectStore.Same(Path.GetExtension(path),".json"),"请选择五图起步页导出的参数 JSON。");
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                Codec.Require(stream.Length>0&&stream.Length<=OfficeBrief.MaxBytes,"参数文件为空或超过 32 KiB。");
                var data=new byte[(int)stream.Length];
                int pos=0;
                while(pos<data.Length){
                    int n=stream.Read(data,pos,data.Length-pos);
                    Codec.Require(n>0,"参数文件读取中断。");pos+=n;
                }
                return OfficeBrief.Read(data);
            }
        }
        sealed class LibraryRequest {
            internal string File;
            internal FurnitureSelection Selected;
        }
        static LibraryRequest ChooseSeats(Document d,bool gui){
            string file=PickLibraryFile(d,gui,true);
            if(file==null)return null;
            var seats=FurnitureSelection.Parse(Proposal.ReadSource(file));
            string library=PickLibraryFile(d,gui,false);
            if(library==null)return null;
            using(var guard=LibraryGuard(library))
                Codec.Require(Codec.HashFile(library)==seats.library,"选型清单与所选 DWG 图库不一致，请重新选型。");
            return new LibraryRequest{File=library,Selected=seats};
        }
        static string ConceptSummary(OfficeBrief brief){
            if(!brief.HasConcept)return "";
            return "入口"+(brief.Entry<0?"左移一跨":brief.Entry>0?"右移一跨":"居中")+
                "    雨棚宽 "+brief.Canopy+" mm    二至五层"+(brief.Paired?"两窗一组":"独立窗");
        }
        static string[] Furnish(string staging,OfficeDraftSheet plan,LibraryRequest request,int entry){
            if(request==null)return new string[0];
            var source=Path.Combine(staging,"plan.dwg");
            var candidate=Path.Combine(staging,"seated-"+Guid.NewGuid().ToString("N")+".dwg");
            var s=request.Selected;
            var result=OfficeFurniture.Render(source,candidate,plan.Sha256,request.File,s.library,
                new LibrarySeat(s.desk.name,s.desk.handle),new LibrarySeat(s.chair.name,s.chair.handle),entry);
            var handles=result.DeskHandles.Concat(result.ChairHandles).ToArray();
            ProjectStore.PlainChain(staging);Codec.Plain(source);Codec.Plain(candidate);
            Codec.Require(plan.File=="plan.dwg"&&result.PairCount==10&&result.EntityCount==plan.EntityCount&&
                handles.Length==20&&handles.Distinct().Count()==20&&Codec.HashFile(source)==plan.Sha256&&
                Codec.HashFile(candidate)==result.Sha256&&Codec.HashFile(request.File)==s.library&&
                !Directory.Exists(Path.Combine(staging,".plotnib")),"工位复核或草图状态已变化，未创建项目。");
            // Both files were just created in the unpublished draft. The
            // original library and the user's active drawing are never targets.
            System.IO.File.Replace(candidate,source,null);
            plan.Sha256=result.Sha256;
            Codec.Require(Codec.HashFile(source)==plan.Sha256,"布置后的首层文件校验未通过。");
            Codec.NewFile(Path.Combine(staging,"office-furniture.json"),Codec.Encode(s));
            return handles;
        }
        static string OfficeBuild(string parent,OfficeBrief brief,LibraryRequest seats){
            // Publish the entire verified set in one rename on the same local volume.
            var id=Guid.NewGuid().ToString("N").Substring(0,14);
            var staging=Path.Combine(parent,".draft-"+id);
            var target=Path.Combine(parent,"Office-"+id);
            Codec.Require(!Directory.Exists(staging)&&!Directory.Exists(target)&&!File.Exists(staging)&&!File.Exists(target),
                "目标位置已有内容，未进行改动。请重试。");
            var store=new ProjectStore(staging);
            // Check the longest per-sheet log path before writing a single DWG.
            store.Sheet("section.dwg");
            Codec.DirectoryAt(staging);
            try{
                var draft=OfficeDraft.Create(staging,brief.WindowWidth,brief.FloorHeight,brief.LobbySetback,
                    brief.Entry,brief.Canopy,brief.Paired);
                var furniture=Furnish(staging,draft.Sheets[0],seats,draft.Entry);
                var bytes=brief.Bytes();
                var briefPath=Path.Combine(staging,"office-brief.json");
                Codec.NewFile(briefPath,bytes);
                var stamp=store.Create(draft.Files,"五层办公楼教学草图    窗宽 "+brief.WindowWidth+
                    "    层高 "+brief.FloorHeight+"    门厅退距 "+brief.LobbySetback+" mm"+
                    (brief.HasConcept?"    "+ConceptSummary(brief):"")+
                    (seats==null?"":"    图库工位 10 组"));
                var session=new WindowReviewSession(store,stamp.Id,ReadWindows);
                var axes=WindowRegistration.Setup("L1-SOUTH",draft.PlanAxis,draft.FrontAxis);
                var report=session.Preview("plan.dwg","front.dwg",axes);
                // Other storeys and the rear facade legitimately fall outside L1-SOUTH.
                // Verify the entire inventory and six expected pairs; retain range notices in the page.
                var items=session.Load("plan.dwg");
                Codec.Require(furniture.All(i=>items.ContainsKey(i)&&!items[i].Usable&&!items[i].Proxy),
                    "工位图块与窗表达冲突，请更换图块。");
                var doors=draft.Sheets[0].DoorHandles;
                Codec.Require(doors.All(i=>items.ContainsKey(i)&&!items[i].Usable&&!items[i].Proxy&&!furniture.Contains(i)),
                    "首层门块缺失或与窗、工位表达冲突。");
                var plan=items.Values.Where(w=>!furniture.Contains(w.Handle)&&!doors.Contains(w.Handle)).ToArray();
                var front=session.Load("front.dwg").Values;
                Codec.Require(plan.Length==12&&front.Count==30&&plan.All(w=>w.Usable&&!w.Proxy&&w.Fits(true))&&
                    front.All(w=>w.Usable&&!w.Proxy&&w.Fits(false))&&draft.Matches==6&&report.Count("exact")==6&&
                    report.Rows.Count==6&&report.Rows.OrderBy(r=>r.Plan.Left).Select((row,i)=>
                        Math.Abs(row.Plan.Left-(2400+4800*i-brief.WindowWidth/2))<.001&&
                        Math.Abs(row.Plan.Width-brief.WindowWidth)<.001&&Math.Abs(row.Front.Width-brief.WindowWidth)<.001).All(ok=>ok),
                    "平面与立面窗复核未通过，请核对图纸数据。");
                var data=WindowReportData(report);
                Codec.NewFile(Path.Combine(staging,"review.json"),data);
                Codec.NewFile(Path.Combine(staging,"review.html"),TaskPageExport.PageBytes(data));
                var check=store.Verify(CancellationToken.None);
                Codec.Require(check.Issues.Count==0&&check.Sheets==5&&check.Projects==1&&check.LinkEvents==0&&
                    Codec.HashFile(briefPath)==Codec.Hash(bytes),"草图项目复核失败。");
                if(seats!=null)Codec.Require(Codec.HashFile(Path.Combine(staging,"office-furniture.json"))==
                    Codec.Hash(Codec.Encode(seats.Selected)),"工位选型记录不一致，未发布。");
                foreach(var file in draft.Sheets){
                    var h=store.Sheet(file.File);
                    Codec.Require(stamp.Sheet(file.File).Sha==file.Sha256&&Codec.HashFile(h.FilePath)==file.Sha256,
                        "生成中的图纸发生了变化，未发布。");
                }
                ProjectStore.PlainChain(staging);
                Codec.Require(ProjectStore.Same(Path.GetDirectoryName(staging),Path.GetDirectoryName(target))&&
                    ProjectStore.Same(new DirectoryInfo(staging).Parent.FullName,new DirectoryInfo(parent).FullName),
                    "项目目录已变化。");
                Directory.Move(staging,target);
                return target;
            }catch(Exception e){
                // Leave a failed staging area untouched. Never delete a path that may now contain user data.
                throw new InvalidDataException(e.Message+"  未发布，临时目录 "+staging,e);
            }
        }
        static string OfficePickBrief(){
            using(var input=new Forms.OpenFileDialog{Title="选择五图起步参数",Filter="五图参数 (*.json)|*.json",
                Multiselect=false,CheckFileExists=true,RestoreDirectory=true}){
                return input.ShowDialog()==Forms.DialogResult.OK?input.FileName:null;
            }
        }
        static string OfficePickParent(){
            using(var output=new Forms.FolderBrowserDialog{Description="选择存放新项目的本机父目录。将新建独立子目录。"}){
                return output.ShowDialog()==Forms.DialogResult.OK?output.SelectedPath:null;
            }
        }
        static string OfficePage(){
            using(var stream=typeof(Commands).Assembly.GetManifestResourceStream("PlotNib.OfficePage"))
            using(var copy=new MemoryStream()){
                Codec.Require(stream!=null&&stream.Length>0&&stream.Length<=4*1024*1024,"缺少五图起步页，请重新构建插件。");
                stream.CopyTo(copy);
                var folder=OfficeLocal(Path.Combine(Path.GetTempPath(),"PlotNib-pages"));
                Codec.DirectoryAt(folder);
                return TaskPageExport.Cache(Path.Combine(folder,"office-"),".html",copy.ToArray());
            }
        }
        static string OfficePrompt(Document doc,bool gui,string input){
            bool usingLibrary=ProjectStore.Same(input,"SEATS");
            if(usingLibrary)input=gui?OfficePickBrief():Ask(doc,"输入五图参数 JSON 路径，或输入 DEFAULT 使用默认尺寸");
            if(String.IsNullOrWhiteSpace(input)||ProjectStore.Same(input,"CANCEL"))return null;
            var brief=OfficeInput(input);
            var seats=usingLibrary?ChooseSeats(doc,gui):null;
            if(usingLibrary&&seats==null)return null;
            var chooser=gui?OfficePickParent():Ask(doc,"选择已有本机父目录，将在其中创建独立子目录");
            if(String.IsNullOrWhiteSpace(chooser)||ProjectStore.Same(chooser,"CANCEL"))return null;
            var parent=OfficeLocal(chooser);
            Codec.Require(Directory.Exists(parent),"父目录不存在。");
            var details="父目录    "+parent+"\r\n\r\n窗宽 "+brief.WindowWidth+"    层高 "+brief.FloorHeight+"    门厅退距 "+brief.LobbySetback+" mm"+
                (brief.HasConcept?"\r\n"+ConceptSummary(brief):"")+
                "\r\n"+(brief.SourceSha256==null?"未附规范来源。":"关联条目 "+brief.Entries.Length+" 项，来源摘要 "+brief.SourceSha256.Substring(0,12)+"。")+
                "\r\n参数用于教学草图，尚未经过工程合规审查。"+
                (seats==null?"":"\r\n\r\n仅在新建首层布置 10 组独立桌椅，沿用 A-ITEM 层。"+
                    "\r\n选用图库    "+seats.File+"\r\n图库摘要    "+seats.Selected.library.Substring(0,12)+
                    "\r\n办公桌    "+seats.Selected.desk.name+"    #"+seats.Selected.desk.handle+
                    "\r\n办公椅    "+seats.Selected.chair.name+"    #"+seats.Selected.chair.handle+
                    "\r\n保留方向，等比适配预留范围。请核对用途与方向。")+
                "\r\n\r\n将生成首层、剖面、立面、楼梯和屋面五张 DWG，启用这五张新图的本地历史。"+
                "\r\n当前图保持原样。窗关联须另行确认。";
            if(gui){if(!ProjectUI.Text("确认创建独立五图项目",details,"创建五图",true))return null;}
            else{
                Say(doc,details);
                if(!ProjectStore.Same(Ask(doc,"输入 CREATE 创建，其他输入取消"),"CREATE"))return null;
            }
            return OfficeBuild(parent,brief,seats);
        }
        [CommandMethod("DWGOFFICE",CommandFlags.NoUndoMarker)]
        public static void OfficeStart(){
            var doc=Current;if(doc==null)return;
            bool gui=Desktop&&Dialogs;
            string project;
            try{
                string input;
                if(gui){
                    var choice=ProjectUI.OfficeChoice();
                    input=choice==0?"PAGE":choice==1?OfficePickBrief():choice==2?"DEFAULT":
                        choice==3?"LIBRARY":choice==4?"SEATS":null;
                }else input=Ask(doc,"输入 PAGE 起步、DEFAULT 默认参数、LIBRARY 选型、SEATS 使用图库，或输入本机五图参数 JSON 路径");
                if(ProjectStore.Same(input,"LIBRARY")){OfficeLibrary();return;}
                if(ProjectStore.Same(input,"PAGE")){
                    var path=OfficePage();
                    Say(doc,"DWGOFFICE_PAGE "+path);
                    Say(doc,"在起步页选参并导出 JSON，再次输入 DWGOFFICE 导入参数。");
                    if(gui)Process.Start(new ProcessStartInfo(path){UseShellExecute=true});
                    return;
                }
                project=OfficePrompt(doc,gui,input);
            }
            catch(Exception e){
                LastError=e.Message;Say(doc,"DWGOFFICE_REJECTED "+e.Message);
                if(gui)ProjectUI.Text("未创建项目",e.Message);
                return;
            }
            if(project==null){Say(doc,"DWGOFFICE_CANCELLED");return;}
            Say(doc,"DWGOFFICE_CREATED "+project);
            Say(doc,"打开 plan.dwg 后，可用 DWGWTNEW 创建工作副本。review.html 记录初始六对候选。");
            if(gui)try{
                if(ProjectUI.Text("五图已生成    p0001",project+
                    "\r\n\r\n打开 plan.dwg，在 DWGPROJECT 中新建独立工作副本。"+
                    "\r\nreview.html 展示首层南向六对候选窗，尚未登记。"+
                    "\r\noffice-brief.json 保存本次参数。","打开文件夹",true))
                    Process.Start(new ProcessStartInfo(project){UseShellExecute=true});
            }catch(Exception e){Say(doc,"已生成，请手动打开文件夹。"+e.Message);}
        }
    }
}
