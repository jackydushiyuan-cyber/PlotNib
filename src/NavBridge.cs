using System;
using System.IO;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.EditorInput;
using Host=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception=System.Exception;

namespace PlotNib {
    public sealed partial class Commands {
        // Only the random ticket goes through the command line. There is no general
        // command dispatcher, listening server or automatic directory watcher.
        [CommandMethod("DWGNAVREQUEST",CommandFlags.NoUndoMarker|CommandFlags.Redraw|CommandFlags.UsePickSet)]
        public static void NavRequestCommand(){
            var start=Current;
            if(!Desktop||start==null)return;
            var token=start.Editor.GetString("\nPlotNib 定位请求编号 ");
            Guid id;
            if(token.Status!=PromptStatus.OK||!Guid.TryParseExact(token.StringResult,"N",out id))return;
            try{
                string parent=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PlotNib");
                string folder=Path.Combine(parent,"Navigation");
                string path=Path.Combine(folder,id.ToString("N")+".request.json");
                var reply=Path.ChangeExtension(path,"result");
                Codec.Plain(parent);Codec.Plain(folder);Codec.Plain(path);
                if(!File.Exists(path)||File.Exists(reply)||new FileInfo(path).Length>16384)return;
                var r=Codec.Decode<NavRequest>(File.ReadAllBytes(path));
                int pid=System.Diagnostics.Process.GetCurrentProcess().Id;
                if(r.pid!=pid||r.expires>DateTime.UtcNow.AddMinutes(1).Ticks||String.IsNullOrWhiteSpace(r.expectedFile))return;
                EventHandler run=null;
                run=(s,e)=>{
                    Host.Idle-=run;
                    try{
                        if(!File.Exists(path)||File.Exists(reply)||r.expires<DateTime.UtcNow.Ticks)return;
                        if(r.action=="studio"&&start==Current&&NavQuery.Same(Navigation.Name(Current),r.expectedFile)){
                            var page=Studio.Open(start,r.show);
                            Codec.Plain(parent);Codec.Plain(folder);
                            if(File.Exists(path))Codec.NewFile(reply,Codec.Encode(page));
                            return;
                        }
                        if(r.show&&r.action!="state"&&start==Current&&NavQuery.Same(Navigation.Name(Current),r.expectedFile))
                            try{Panel.RevealNavigation();}catch(Exception ex){Say(start,ex.Message);}
                        var a=start==Current&&NavQuery.Same(Navigation.Name(Current),r.expectedFile)
                            ? Navigation.Run(r) : new NavAnswer{code="document_changed",pid=pid,message="本次请求对应的图纸已切换，未执行。"};
                        if(r.show&&r.action!="state"&&a.code!="document_changed"){
                            try{
                                Panel.ShowNavigation(a);
                                if(a.ok&&a.target!=null)Current.Window.Focus();
                            }catch(Exception ex){a.message+=" 面板未能显示。"+ex.Message;}
                        }
                        Codec.Plain(parent);Codec.Plain(folder);
                        if(File.Exists(path))Codec.NewFile(reply,Codec.Encode(a));
                    }catch(Exception ex){if(Current!=null)Say(Current,ex.Message);}
                };
                Host.Idle+=run;
            }catch(Exception ex){Say(start,ex.Message);}
        }
    }
}
