using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Exception=System.Exception;
using Forms=System.Windows.Forms;

namespace PlotNib {
    public sealed partial class Commands {
        static string PickLibraryFile(Document doc,bool gui,bool json){
            var title=json?"选择办公桌椅的选型 JSON":"选择受信的本机毫米制 DWG 图库（只读）";
            string path;
            if(gui)using(var dialog=new Forms.OpenFileDialog{Title=title,Multiselect=false,CheckFileExists=true,
                RestoreDirectory=true,Filter=json?"工位选型 (*.json)|*.json":"本机图库 (*.dwg)|*.dwg"}){
                path=dialog.ShowDialog()==Forms.DialogResult.OK?dialog.FileName:null;
            }else path=Ask(doc,title);
            if(String.IsNullOrWhiteSpace(path)||ProjectStore.Same(path,"CANCEL"))return null;
            path=OfficeLocal(path);
            Codec.Require(ProjectStore.Same(Path.GetExtension(path),json?".json":".dwg")&&File.Exists(path),
                "请选择已有的 "+(json?"JSON 选型清单。":"DWG 图库。"));
            return path;
        }
        static FileStream LibraryGuard(string path){
            var current=HostApplicationServices.WorkingDatabase;
            Codec.Require(current==null||!ProjectStore.Same(current.Filename,path),"请在其他图纸中操作，并先关闭原图库。");
            var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            try{
                Codec.Require(file.Length>=6&&file.Length<=128L*1024*1024,"请选择不超过 128 MiB 的本机 DWG 图库。");
                var header=new byte[6];
                Codec.Require(file.Read(header,0,6)==6&&new[]{"AC1027","AC1032"}.Contains(Encoding.ASCII.GetString(header)),
                    "仅支持 DWG 2013 或 DWG 2018 格式的图库，请另存兼容副本。");
                return file;
            }catch{file.Dispose();throw;}
        }
        static DrawingContext LibraryRead(string path){
            using(var guard=LibraryGuard(path)){
                var sha=Codec.HashFile(path);DrawingContext data;
                var previous=HostApplicationServices.WorkingDatabase;
                using(var db=new Database(false,true)){
                    try{
                        db.ReadDwgFile(path,FileOpenMode.OpenForReadAndReadShare,true,"");db.CloseInput(true);
                        Codec.Require(db.SecurityParameters==null&&db.Insunits==UnitsValue.Millimeters&&
                            (db.OriginalFileVersion==DwgVersion.AC1027||db.OriginalFileVersion==DwgVersion.AC1032),
                            "只读取未加密的毫米制 DWG 图库。");
                        HostApplicationServices.WorkingDatabase=db;
                        data=TaskPageExport.ReadDatabase(db,Path.GetFileName(path),sha,null);
                    }finally{HostApplicationServices.WorkingDatabase=previous;}
                }
                Codec.Require(Codec.HashFile(path)==sha,"图库在读取时变化，请重新选择。");
                // This local page is a catalogue of references. Do not include
                // unrelated geometry, free text, project history or source paths.
                data.rows.RemoveAll(r=>r.type!="INSERT"||String.IsNullOrEmpty(r.block));
                var layers=new System.Collections.Generic.HashSet<string>(data.rows.Select(r=>r.layer));
                data.layers.RemoveAll(l=>!layers.Contains(l.name));
                data.incomplete=data.rows.Count(r=>r.partial);
                Codec.Require(data.rows.Count>0,"图库模型空间中没有可列出的块参照。");
                data.library=true;
                return data;
            }
        }
        [CommandMethod("DWGLIBRARY",CommandFlags.NoUndoMarker)]
        public static void OfficeLibrary(){
            var d=Current;if(d==null)return;
            var gui=Desktop&&Dialogs;
            try{
                string input=PickLibraryFile(d,gui,false);
                if(input==null){Say(d,"DWGLIBRARY_CANCELLED");return;}
                string folder;
                if(gui)using(var picker=new Forms.FolderBrowserDialog{
                    Description="选择保存本机选型页的目录。页面含图块轮廓和名称，请留在本地。"}){
                    folder=picker.ShowDialog()==Forms.DialogResult.OK?picker.SelectedPath:null;
                }else folder=Ask(d,"本机选型页将含图块轮廓和名称，请输入已有的本地保存目录");
                if(String.IsNullOrWhiteSpace(folder)||ProjectStore.Same(folder,"CANCEL")){
                    Say(d,"DWGLIBRARY_CANCELLED");return;
                }
                folder=OfficeLocal(folder);
                Codec.Require(Directory.Exists(folder),"选型页保存目录不存在。");
                var context=LibraryRead(input);
                var raw=Codec.Encode(context);
                Codec.Require(raw.Length<=45*1024*1024,"图库快照超过 45 MiB，请在 CAD 中另存局部图库后重试。");
                var page=TaskPageExport.Page(Path.Combine(folder,"library-"),raw);
                Say(d,"DWGLIBRARY_READY blocks="+context.rows.Count+" placements="+context.rows.Count(r=>r.placement!=null));
                Say(d,"DWGLIBRARY_PAGE "+page);
                Say(d,"本机选型页含图块轮廓。导出选型后，在 DWGOFFICE 选择使用图库创建。");
                if(gui)try{Process.Start(new ProcessStartInfo(page){UseShellExecute=true});}
                    catch{ProjectUI.Text("打开本机选型页",page);}
            }catch(Exception e){
                LastError=e.Message;Say(d,"DWGLIBRARY_REJECTED "+e.Message);
                if(gui)ProjectUI.Text("图库读取未完成",e.Message);
            }
        }
    }
}
