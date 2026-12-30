using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Host=Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace PlotNib {
    internal static class Navigation {
        static DocumentCollection Docs {get{return Host.DocumentManager;}}
        static Document Active {get{return Docs.MdiActiveDocument;}}
        static bool Same(string a,string b){return NavQuery.Same(a,b);}
        static void Need(bool ok,string code,string why){NavQuery.Need(ok,code,why);}
        internal static string Name(Document d){return d==null?null:d.Name;}
        internal static bool Ready(Document d){return d!=null&&String.IsNullOrEmpty(d.CommandInProgress)&&d.Editor.IsQuiescent;}
        internal static string[] Files(){return Docs.Cast<Document>().Select(d=>d.Name).ToArray();}
        internal static string CurrentLayout(){return LayoutManager.Current.CurrentLayout;}
        internal static string[] Layouts(Database db){
            using(var t=db.TransactionManager.StartOpenCloseTransaction()){
                var dict=(DBDictionary)t.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
                // IEnumerable exposes DictionaryEntry on some AutoCAD releases.
                // Read the native enumerator directly and keep only plain names.
                var names=new List<Layout>();
                using(var entries=dict.GetEnumerator()){
                    while(entries.MoveNext())names.Add((Layout)t.GetObject(dict.GetAt(entries.Key),OpenMode.ForRead));
                }
                return names.OrderBy(x=>x.TabOrder).Select(x=>x.LayoutName).ToArray();
            }
        }
        static string ResolveLayout(Database db,string value){
            var rows=Layouts(db);
            value=NavQuery.LayoutName(value);
            var name=rows.FirstOrDefault(x=>Same(value,x));
            Need(name!=null,"layout_not_found","没有这个布局。可选布局有 "+String.Join("、",rows.Take(8))+"。");
            return name;
        }
        internal static ObjectId[] Pick(Document d){
            var sel=d.Editor.SelectImplied();
            return sel.Status==PromptStatus.OK?sel.Value.GetObjectIds():new ObjectId[0];
        }
        static double[] View(Document d){
            using(var v=d.Editor.GetCurrentView())return new[]{v.CenterPoint.X,v.CenterPoint.Y,v.Width,v.Height};
        }
        static void Read(NavAnswer a){
            a.pid=System.Diagnostics.Process.GetCurrentProcess().Id;
            a.documents=Files();var d=Active;a.file=Name(d);
            if(d==null)return;
            a.layout=CurrentLayout();a.layouts=Layouts(d.Database);
            a.selection=Pick(d).Select(x=>x.Handle.ToString()).ToArray();
            a.view=View(d);
        }
        static Document Resolve(string file,bool allowOpen,NavAnswer a){
            Need(!String.IsNullOrWhiteSpace(file),"file_required","先选择图纸，或给出 DWG 的完整路径。");
            var docs=Docs.Cast<Document>().ToArray();
            var match=docs.Where(x=>Same(x.Name,file)).ToArray();
            if(match.Length==1){a.reused=true;return match[0];}
            Need(match.Length==0,"ambiguous_file","有多张同名图纸，请选完整路径。");
            Need(allowOpen,"wrong_document","目标图纸没有打开，请先打开它。");
            Need(file.Length>3&&Char.IsLetter(file[0])&&file[1]==':'&&file[2]=='\\'&&
                Same(Path.GetExtension(file),".dwg")&&Same(Path.GetFullPath(file),file)&&
                !file.Substring(2).Contains(":")&&File.Exists(file),"file_not_found","找不到这份本机 DWG，请用完整路径重新选择。");
            for(string p=file;p!=null;p=Path.GetDirectoryName(p))Codec.Plain(p);
            Need(!docs.Any(x=>Same(Path.GetFileName(x.Name),Path.GetFileName(file))),"ambiguous_file","另一目录的同名图纸已打开。请先核对完整路径。");
            var opened=Docs.Open(file,false);
            Need(opened!=null&&Same(Name(opened),file),"open_failed","未能打开指定图纸，已停止定位。");
            return opened;
        }
        static void Activate(Document d,string layout){
            if(d!=Active)Docs.MdiActiveDocument=d;
            Need(d==Active,"document_changed","当前图纸已切换，请重新确认。");
            if(layout==null)return;
            if(!Same(CurrentLayout(),layout))LayoutManager.Current.CurrentLayout=layout;
            if(!d.Database.TileMode&&Convert.ToInt32(Host.GetSystemVariable("CVPORT"))>1)d.Editor.SwitchToPaperSpace();
            Need(Same(CurrentLayout(),layout),"layout_changed","布局切换未完成。");
        }

        sealed class Item {
            internal ObjectId Id;
            internal Extents3d Box;
            internal NavHit Hit;
        }
        static Item ItemFor(Transaction t,Entity e,NavQuery query,string layout){
            if(e==null||e is Viewport)return null;
            string kind="object",value=e.GetRXClass().DxfName;
            if(e is DBText){kind="text";value=((DBText)e).TextString;}
            else if(e is MText){kind="text";value=((MText)e).Text;}
            else if(e is BlockReference){
                var b=(BlockReference)e;kind="block";
                var id=b.IsDynamicBlock?b.DynamicBlockTableRecord:b.BlockTableRecord;
                value=((BlockTableRecord)t.GetObject(id,OpenMode.ForRead)).Name;
            }
            if(query.Kind!="handle"&&(kind=="object"||!query.Match(kind,value)))return null;
            var layer=(LayerTableRecord)t.GetObject(e.LayerId,OpenMode.ForRead);
            Need(e.Visible&&!layer.IsOff&&!layer.IsFrozen,"hidden","对象或图层已隐藏、冻结。保留图层状态，请先检查可见性。");
            var box=e.GeometricExtents;
            var m=box.MinPoint;var n=box.MaxPoint;
            Need(new[]{m.X,m.Y,n.X,n.Y}.All(x=>Math.Abs(x)<1e100),"no_bounds","这个对象没有可用的显示范围。");
            return new Item{Id=e.ObjectId,Box=box,Hit=new NavHit{handle=e.Handle.ToString(),name=value,
                layer=e.Layer,layout=layout,kind=kind,x=(m.X+n.X)/2,y=(m.Y+n.Y)/2}};
        }
        static Item Find(Document d,string layout,NavQuery query,NavAnswer a){
            var db=d.Database;
            var hits=new List<Item>();
            using(var t=db.TransactionManager.StartOpenCloseTransaction()){
                var dict=(DBDictionary)t.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
                var owner=((Layout)t.GetObject(dict.GetAt(layout),OpenMode.ForRead)).BlockTableRecordId;
                var space=(BlockTableRecord)t.GetObject(owner,OpenMode.ForRead);
                if(query.Kind=="handle"){
                    var id=CadShapes.Find(db,query.Value);
                    Need(!id.IsNull&&!id.IsErased,"not_found","当前图中没有这个句柄。请核对版本和图纸。");
                    var e=t.GetObject(id,OpenMode.ForRead) as Entity;
                    Need(e!=null&&e.OwnerId==owner,"wrong_layout","对象不属于所选布局。视口内的模型对象请到 Model 定位。");
                    var row=ItemFor(t,e,query,layout);
                    Need(row!=null,"unsupported","无法直接选取视口或非图元。");hits.Add(row);
                }else{
                    int scanned=0;
                    foreach(ObjectId id in space){
                        Need(++scanned<=100000,"too_many","当前空间图元过多，请按 #句柄 精确定位。");
                        var type=id.ObjectClass.DxfName;
                        if(type!="INSERT"&&type!="TEXT"&&type!="MTEXT")continue;
                        var row=ItemFor(t,t.GetObject(id,OpenMode.ForRead) as Entity,query,layout);
                        if(row!=null)hits.Add(row);
                        if(hits.Count>=51)break;
                    }
                }
            }
            a.candidates=hits.Take(50).Select(x=>x.Hit).ToArray();
            foreach(var hit in a.candidates)hit.file=Name(d);
            Need(hits.Count!=0,"not_found","在 "+layout+" 没找到「"+query.Value+"」。请核对完整文字、图块名或换个布局。");
            Need(hits.Count==1,"ambiguous",hits.Count>50?"匹配超过 50 处，列出前 50 处。请选择或输入句柄。":"找到 "+hits.Count+" 处。请按图层和位置选择一行。");
            return hits[0];
        }
        sealed class Spot {
            internal Document Doc;
            internal string Path,Layout;
            internal ObjectId[] Ids;
            internal double[] View;
            internal int Port;
            internal Point3d Target;
            internal Vector3d Direction;
            internal double Twist;
        }
        static Spot previous;
        internal static bool CanReturn {get{return previous!=null;}}
        internal static void Closed(Document d){if(previous!=null&&previous.Doc==d)previous=null;}
        static Spot Capture(Document d){
            if(d==null)return null;
            using(var v=d.Editor.GetCurrentView()){
                return new Spot{Doc=d,Path=Name(d),Layout=CurrentLayout(),View=View(d),Ids=Pick(d),
                    Port=Convert.ToInt32(Host.GetSystemVariable("CVPORT")),Target=v.Target,Direction=v.ViewDirection,Twist=v.ViewTwist};
            }
        }
        static void Restore(Spot s){
            Need(s!=null&&Docs.Cast<Document>().Contains(s.Doc)&&Same(Name(s.Doc),s.Path),"stale","上一个位置已关闭或另存。");
            var d=s.Doc;
            using(d.LockDocument()){
                Activate(d,ResolveLayout(d.Database,s.Layout));
                if(!d.Database.TileMode&&s.Port>1){
                    d.Editor.SwitchToModelSpace();
                    Host.SetSystemVariable("CVPORT",s.Port);
                }
                using(var v=d.Editor.GetCurrentView()){
                    v.Target=s.Target;v.ViewDirection=s.Direction;v.ViewTwist=s.Twist;
                    v.CenterPoint=new Point2d(s.View[0],s.View[1]);v.Width=s.View[2];v.Height=s.View[3];
                    d.Editor.SetCurrentView(v);
                }
                d.Editor.SetImpliedSelection(s.Ids.Where(x=>x.IsValid&&!x.IsErased).ToArray());
            }
        }
        static bool Focus(Document d,Item item){
            var ed=d.Editor;
            Need(Convert.ToInt32(Host.GetSystemVariable("PICKFIRST"))!=0&&Convert.ToInt32(Host.GetSystemVariable("HIGHLIGHT"))!=0,
                 "selection_disabled","请检查 CAD 的先选择后执行和高亮设置。");
            using(var v=ed.GetCurrentView()){
                Need(!v.PerspectiveEnabled&&v.Width>0&&v.Height>0,"view_unsupported","请先切换到平行投影。");
                var matrix=Matrix3d.PlaneToWorld(v.ViewDirection);
                matrix=Matrix3d.Displacement(v.Target-Point3d.Origin)*matrix;
                matrix=Matrix3d.Rotation(-v.ViewTwist,v.ViewDirection,v.Target)*matrix;
                var box=item.Box;box.TransformBy(matrix.Inverse());
                var m=box.MinPoint;var n=box.MaxPoint;double ratio=v.Width/v.Height;
                var center=new Point2d((m.X+n.X)/2,(m.Y+n.Y)/2);
                double h=Math.Max(1,Math.Max((n.X-m.X)/ratio,n.Y-m.Y)*3.2);
                var ids=Pick(d);
                if(ids.Length==1&&ids[0]==item.Id&&v.CenterPoint.GetDistanceTo(center)<h*1e-5&&Math.Abs(v.Height-h)<h*1e-5)return false;
                v.CenterPoint=center;v.Height=h;v.Width=h*ratio;ed.SetCurrentView(v);
                ed.SetImpliedSelection(new[]{item.Id});
                using(var after=ed.GetCurrentView()){
                    Need(after.CenterPoint.GetDistanceTo(center)<h*.05&&Math.Abs(after.Height-h)<h*.05,
                         "view_failed","未能确认缩放位置。");
                }
                var check=Pick(d);
                Need(check.Length==1&&check[0]==item.Id,"selection_failed","未读回目标选择，请检查图层和当前视图。");
                return true;
            }
        }

        internal static NavAnswer Run(NavRequest r){
            var a=new NavAnswer{action=r.action,code="ok"};
            Spot old=null;bool changed=false;Document target=null;
            try{
                Need(Docs.IsApplicationContext,"busy","请从定位面板操作。");
                var start=Active;
                Need(start==null||Ready(start),"busy","请先完成当前 CAD 命令。");
                Need(String.IsNullOrEmpty(r.expectedFile)||Same(r.expectedFile,Name(start)),"document_changed","当前图纸已变化，请重新核对。");
                if(r.action=="state"){a.message="当前视图";}
                else if(r.action=="back"){
                    old=Capture(start);target=previous==null?null:previous.Doc;
                    Restore(previous);previous=old;a.message="已返回上一个位置。";
                }else if(r.action=="clear"){
                    Need(start!=null&&Same(r.file,Name(start)),"wrong_document","请选择当前图纸。");
                    start.Editor.SetImpliedSelection(new ObjectId[0]);a.message="已取消选择。";
                }else{
                    bool focus=r.action=="locate"||r.action=="go";
                    Need(focus||r.action=="open"||r.action=="layout","invalid_action","无法识别操作。");
                    var query=focus?NavQuery.Parse(r):null;
                    var file=focus?query.File:r.file;
                    var layout=focus?query.Layout:r.layout;
                    if(r.action=="layout"){
                        Need(!String.IsNullOrWhiteSpace(layout),"layout_required","请指定布局。");
                        Need(start!=null&&Same(file,Name(start)),"wrong_document","请先切换到目标图纸。");
                    }
                    Need(!focus||!String.IsNullOrWhiteSpace(layout),"layout_required","请先选择布局。");
                    if(r.action=="locate")Need(start!=null&&Same(file,Name(start)),"wrong_document","定位仅使用当前文档，请先打开并选中目标图。");
                    old=Capture(start);
                    target=Resolve(file,r.action=="open"||r.action=="go",a);
                    changed=Active!=start;
                    using(target.LockDocument()){
                        if(layout!=null)layout=ResolveLayout(target.Database,layout);
                        var item=focus?Find(target,layout,query,a):null;
                        changed=changed||target!=Active||(layout!=null&&!Same(CurrentLayout(),layout));
                        Activate(target,layout);
                        if(focus){
                            bool switched=changed;changed=true;
                            var moved=Focus(target,item);a.unchanged=!moved&&!switched;
                            a.target=item.Hit;
                            a.message=(a.unchanged?"已在这里  ":"已选中  ")+item.Hit.name+"  #"+item.Hit.handle;
                        }else a.message=layout==null?(a.reused?"已切到打开的图纸。":"已打开图纸。"):"已切换到 "+layout;
                    }
                    if(changed&&!a.unchanged&&old!=null)previous=old;
                }
                a.ok=true;
            }catch(Exception ex){
                var failure=ex as NavError;
                a.code=failure==null?"cad_error":failure.Code;a.message=ex.Message;
                if(changed&&old!=null&&(Active==target||Active==old.Doc)){
                    try{Restore(old);}catch(Exception){a.message+=" 未能恢复上个视图，请查看当前图纸。";}
                }
            }
            try{Read(a);}catch(Exception ex){a.ok=false;a.code="read_failed";a.message+=" 读取图纸状态失败。"+ex.Message;}
            return a;
        }
    }
}
