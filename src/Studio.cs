using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.AutoCAD.ApplicationServices;
using Host=Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace PlotNib {
    // Transient projection. A session is bound to one live Document, not its basename.
    public sealed class StudioSheet { public int version; public DrawingContext drawing; }
    public sealed class StudioSnapshot {
        public string format="plotnib/studio/1",project,code;
        public StudioSheet[] drawings;
    }
    public sealed class StudioReply {
        public bool ok;
        public string code,message;
        public string image,stamp;
        public string[] selection;
    }
    internal sealed class Studio {
        sealed class Job {
            internal string Handle;
            internal string Frame;
            internal DateTime Deadline=DateTime.UtcNow.AddSeconds(7);
            internal TaskCompletionSource<StudioReply> Done=new TaskCompletionSource<StudioReply>();
        }
        static volatile Studio current;
        readonly HttpListener server=new HttpListener();
        readonly string origin,path,file,layout,digest;
        readonly byte[] html;
        readonly HashSet<string> handles;
        readonly Document doc;
        readonly object gate=new object();
        Job pending;
        long lastVisible;
        string viewKey,stamp;
        long commandSerial;
        DateTime lastCapture;
        string[] jump;
        DateTime expires=DateTime.UtcNow.AddHours(2);
        static DrawingContext Capture(Document d,string layout){
            var ctx=TaskPageExport.ReadDatabase(d.Database,Path.GetFileName(d.Name),"",null,layout);
            ctx.trialBlock="space";
            ctx.sha=Codec.Hash(Codec.Encode(ctx));
            return ctx;
        }
        Studio(Document d,string tab,DrawingContext ctx){
            doc=d;file=d.Name;layout=tab;digest=ctx.sha;
            handles=new HashSet<string>(ctx.rows.Where(r=>r.parts.Count>0).Select(r=>r.h));
            var data=new StudioSnapshot{project=digest,code=tab,drawings=new[]{new StudioSheet{drawing=ctx}}};
            html=SetView.Page(Encoding.UTF8.GetBytes(TaskPageExport.SafeJson(Codec.Encode(data))),true);
            var socket=new TcpListener(IPAddress.Loopback,0);
            try{
                socket.Start();
                origin="http://127.0.0.1:"+((IPEndPoint)socket.LocalEndpoint).Port;
            }finally{socket.Stop();}
            path="/"+Guid.NewGuid().ToString("N")+"/";
            try{
                server.Prefixes.Add(origin+path);
                server.Start();
                server.BeginGetContext(Receive,null);
                d.CommandEnded+=Invalidate;
                d.CommandCancelled+=Invalidate;
                d.CommandFailed+=Invalidate;
            }catch{server.Close();throw;}
        }
        internal static NavAnswer Open(Document d,bool show){
            var a=new NavAnswer{pid=Process.GetCurrentProcess().Id,action="studio",file=d.Name};
            try{
                Codec.Require(d==Host.DocumentManager.MdiActiveDocument&&d.IsNamedDrawing,"请先保存并激活要查看的 DWG。");
                a.layout=Navigation.CurrentLayout();
                var ctx=Capture(d,a.layout);
                var s=current;
                if(s==null||s.doc!=d||s.layout!=a.layout||s.file!=d.Name||s.digest!=ctx.sha||DateTime.UtcNow>=s.expires){
                    var next=new Studio(d,a.layout,ctx);
                    Close(null);current=s=next;
                }else a.reused=true;
                s.expires=DateTime.UtcNow.AddHours(2);
                a.selection=Navigation.Pick(d).Select(x=>x.Handle.ToString()).Where(s.handles.Contains).ToArray();
                a.url=s.origin+s.path;
                if(a.selection.Length==1)a.url+="#handle="+a.selection[0];
                var visible=DateTime.UtcNow.Ticks-Interlocked.Read(ref s.lastVisible)<TimeSpan.FromSeconds(5).Ticks;
                if(show&&visible)lock(s.gate){s.jump=a.selection;}
                if(show&&!visible)Process.Start(new ProcessStartInfo(a.url){UseShellExecute=true});
                a.ok=true;a.code="ok";a.message=visible?"已复用图纸快查页面。":"图纸快查已就绪。原图保持不变。";
            }catch(Exception ex){a.code="studio_unavailable";a.message="未能打开图纸快查。"+ex.Message;}
            return a;
        }
        internal static void Close(Document d){
            var s=current;if(s==null||(d!=null&&s.doc!=d))return;
            current=null;
            s.doc.CommandEnded-=s.Invalidate;
            s.doc.CommandCancelled-=s.Invalidate;
            s.doc.CommandFailed-=s.Invalidate;
            lock(s.gate){
                if(s.pending!=null)s.pending.Done.TrySetResult(Error("expired","此页面已过期。"));
                s.pending=null;
            }
            try{s.server.Close();}catch{}
        }
        static StudioReply Error(string code,string why){return new StudioReply{code=code,message=why};}
        void Receive(IAsyncResult ar){
            HttpListenerContext c;
            try{c=server.EndGetContext(ar);server.BeginGetContext(Receive,null);}
            catch(ObjectDisposedException){return;}catch(HttpListenerException){return;}
            try{
                var r=c.Request;var res=c.Response;
                res.Headers["Cache-Control"]="no-store";res.Headers["Referrer-Policy"]="no-referrer";
                res.Headers["X-Content-Type-Options"]="nosniff";res.Headers["X-Frame-Options"]="DENY";
                if(current!=this||!r.IsLocal||"http://"+r.Headers["Host"]!=origin||!r.RawUrl.StartsWith(path,StringComparison.Ordinal)){
                    res.StatusCode=403;return;
                }
                var route=r.RawUrl.Substring(path.Length);
                if(route==""&&r.HttpMethod=="GET"){
                    res.ContentType="text/html; charset=utf-8";res.ContentLength64=html.Length;
                    res.OutputStream.Write(html,0,html.Length);return;
                }
                if(r.HttpMethod!="POST"||r.Headers["Origin"]!=origin||r.Headers["X-PlotNib"]!="studio"||r.HasEntityBody){
                    res.StatusCode=403;return;
                }
                StudioReply reply;
                if(route=="visible"){
                    Interlocked.Exchange(ref lastVisible,DateTime.UtcNow.Ticks);
                    lock(gate){reply=new StudioReply{ok=true,selection=jump};jump=null;}
                }else if(route=="state")reply=Enqueue(null);
                else if(route=="frame")reply=Enqueue(null,r.Headers["X-PlotNib-Frame"]??"");
                else if(route.StartsWith("locate/",StringComparison.Ordinal)&&handles.Contains(route.Substring(7)))
                    reply=Enqueue(route.Substring(7));
                else{res.StatusCode=404;return;}
                var bytes=Codec.Encode(reply);
                res.ContentType="application/json; charset=utf-8";res.ContentLength64=bytes.Length;
                res.OutputStream.Write(bytes,0,bytes.Length);
            }catch(Exception){try{c.Response.StatusCode=500;}catch{}}
            finally{try{c.Response.Close();}catch{}}
        }
        StudioReply Enqueue(string handle,string frame=null){
            var job=new Job{Handle=handle,Frame=frame};
            lock(gate){
                if(current!=this||pending!=null)return Error("busy","请等上次请求完成后重试。");
                pending=job;
            }
            if(job.Done.Task.Wait(8000))return job.Done.Task.Result;
            lock(gate){if(pending==job)pending=null;}
            return Error("timeout","CAD 未及时响应，请检查命令行并读取选择。");
        }
        void Invalidate(object sender,CommandEventArgs args){commandSerial++;}
        // Use the active document's own graphics pipeline, never a desktop screenshot.
        // A new command, camera, viewport or an explicit refresh invalidates the frame.
        StudioReply Preview(string known){
            var px=(Autodesk.AutoCAD.Geometry.Point2d)Host.GetSystemVariable("SCREENSIZE");
            // A minimized AutoCAD 2024 window can still report a nonzero 152x53
            // viewport. Never publish a thumbnail as a replacement for a good frame.
            if(!(px.X>=260&&px.Y>=140))
                return Error("small_view","请恢复或放大 AutoCAD 绘图区，随后会自动刷新。");
            var ratio=Math.Min(1.0,2400.0/Math.Max(px.X,px.Y));
            uint w=(uint)Math.Max(1,Math.Round(px.X*ratio)),h=(uint)Math.Max(1,Math.Round(px.Y*ratio));
            string key;
            using(var v=doc.Editor.GetCurrentView()){
                key=String.Join("|",new double[]{px.X,px.Y,v.CenterPoint.X,v.CenterPoint.Y,v.Width,v.Height,
                    v.Target.X,v.Target.Y,v.Target.Z,v.ViewDirection.X,v.ViewDirection.Y,v.ViewDirection.Z,
                    v.ViewTwist,Convert.ToDouble(Host.GetSystemVariable("CVPORT")),commandSerial}
                    .Select(x=>x.ToString("R",CultureInfo.InvariantCulture)));
            }
            if(known==stamp&&key==viewKey&&known.Length!=0)
                return new StudioReply{ok=true,code="unchanged",stamp=stamp};
            if(DateTime.UtcNow-lastCapture<TimeSpan.FromMilliseconds(350))
                return Error("busy","正在同步 CAD 视图。");
            lastCapture=DateTime.UtcNow;
            try{
                using(var bitmap=DocumentExtension.CapturePreviewImage(doc,w,h))
                using(var stream=new MemoryStream()){
                    if(bitmap==null)return Error("no_view","CAD 未返回视图，请手动刷新。");
                    bitmap.Save(stream,System.Drawing.Imaging.ImageFormat.Png);
                    var bytes=stream.ToArray();
                    viewKey=key;stamp=Codec.Hash(bytes);
                    return new StudioReply{ok=true,code="frame",stamp=stamp,image=Convert.ToBase64String(bytes)};
                }
            }catch(Exception){return Error("no_view","CAD 无法生成当前视图。图元预览仍可使用。");}
        }
        // The listener never touches AutoCAD objects. No arbitrary commands, file paths,
        // layout changes or writes are accepted. Re-read the projection before navigation.
        internal static void Pump(){
            var s=current;if(s==null)return;
            if(DateTime.UtcNow>=s.expires){Close(null);return;}
            Job job;
            lock(s.gate){job=s.pending;if(job==null)return;s.pending=null;}
            try{job.Done.TrySetResult(s.Apply(job));}
            catch(Exception){job.Done.TrySetResult(Error("unavailable","无法核对图纸，请在 CAD 重新运行 PLOTNIB。"));}
        }
        StudioReply Apply(Job job){
            if(Host.DocumentManager.MdiActiveDocument!=doc||doc.Name!=file||Navigation.CurrentLayout()!=layout)
                return Error("document_changed","当前图纸或布局已经切换。请回到原布局后重试。");
            if(!Navigation.Ready(doc))return Error("busy","请先完成当前 CAD 命令。");
            if(job.Frame!=null){
                if(DateTime.UtcNow>job.Deadline)return Error("timeout","请求已过期，请重试。");
                return Preview(job.Frame);
            }
            if(Capture(doc,layout).sha!=digest)
                return Error("stale","图纸已修改。请在 CAD 重新运行 PLOTNIB 查看最新内容。");
            if(DateTime.UtcNow>job.Deadline)return Error("timeout","请求已过期，请重试。");
            var a=Navigation.Run(new NavRequest{action=job.Handle==null?"state":"locate",file=file,expectedFile=file,layout=layout,handle=job.Handle});
            return new StudioReply{ok=a.ok,code=a.code,message=a.ok?null:"无法定位，请核对 CAD 的当前空间与图层。",selection=(a.selection??new string[0]).Where(handles.Contains).ToArray()};
        }
    }
}
