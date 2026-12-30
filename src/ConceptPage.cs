using System.Diagnostics;
using System.IO;
using Autodesk.AutoCAD.Runtime;

namespace PlotNib {
    public sealed partial class Commands {
        [CommandMethod("DWGCONCEPT",CommandFlags.NoUndoMarker)]
        public static void ConceptPreview(){
            var doc=Current;
            if(doc==null)return;
            try{
                string page;
                using(var stream=typeof(Commands).Assembly.GetManifestResourceStream("PlotNib.ConceptPage"))
                using(var copy=new MemoryStream()){
                    Codec.Require(stream!=null&&stream.Length>0&&stream.Length<8*1024*1024,
                        "未找到方案推敲页，请检查插件版本。");
                    stream.CopyTo(copy);
                    var folder=OfficeLocal(Path.Combine(Path.GetTempPath(),"PlotNib-pages"));
                    Codec.DirectoryAt(folder);
                    page=TaskPageExport.Cache(Path.Combine(folder,"concept-"),".html",copy.ToArray());
                }
                Say(doc,"DWGCONCEPT_PAGE "+page);
                Say(doc,"选用方案并导出参数后，输入 DWGOFFICE 导入 JSON，创建新的独立工程。");
                if(Desktop&&Dialogs){
                    try{using(Process.Start(new ProcessStartInfo(page){UseShellExecute=true,Verb="open"})){}}
                    catch(System.Exception){Say(doc,"请在浏览器打开上面的本机页面。");}
                }
            }catch(System.Exception e){LastError=e.Message;Say(doc,"DWGCONCEPT_REJECTED "+e.Message);}
        }
    }
}
