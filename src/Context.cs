// Transient drawing projection created inside the running CAD. Does not explode the original block.
using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Text;
using System.Diagnostics;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace PlotNib {
    [DataContract] public sealed class ContextRow {
        [DataMember] public string h,layer,type,block,text;
        [DataMember(EmitDefaultValue=false)] public string origin;
        [DataMember(EmitDefaultValue=false)] public string guard;
        // Only supplied for uncomplicated uniform references whose WCS geometry
        // can be re-placed for a visual preview. This never authorizes an edit.
        [DataMember(EmitDefaultValue=false)] public double[] placement;
        [DataMember] public List<object[]> parts=new List<object[]>();
        [DataMember] public bool locked,partial;
        // Local only. A full, otherwise unlocked row made read-only by our
        // annotation policy is still a complete preview for the view cache.
        internal bool protectedGeometry;
        [DataMember] public double? measure;
    }
    [DataContract] public sealed class ContextLayer {
        [DataMember] public string name,style;
        [DataMember] public int color;
        [DataMember] public bool off,locked;
    }
    [DataContract] public sealed class DrawingContext {
        [DataMember] public string format="dwg-context/1",name,sha,unit;
        // Set review only. A missing code is never permission to write.
        [DataMember(EmitDefaultValue=false)] public string trialBlock;
        [DataMember(EmitDefaultValue=false)] public bool library;
        [DataMember] public List<ContextRow> rows=new List<ContextRow>();
        [DataMember] public List<ContextLayer> layers=new List<ContextLayer>();
        [DataMember] public List<string> selected=new List<string>();
        [DataMember] public int incomplete;
    }
    public static class TaskPageExport {
        // Preserve the existing view but only advertise reusable geometry
        // when there is no additional object state to re-create or bind.
        static bool PlainSymbol(DBObject obj){
            if(obj.HasFields||!obj.ExtensionDictionary.IsNull||obj.GetPersistentReactorIds().Count>0)return false;
            using(var data=obj.XData)return data==null;
        }
        static bool CanPreview(Transaction t,BlockTableRecord def,Dictionary<ObjectId,ContextLayer> layers){
            if(def.IsLayout||def.IsAnonymous||def.IsDynamicBlock||def.HasAttributeDefinitions||def.IsDependent||
               def.IsFromExternalReference||def.IsFromOverlayReference||def.IsAProxy||!PlainSymbol(def)||
               def.Origin.Z!=0||def.Annotative==AnnotativeStates.True||
               (def.Units!=UnitsValue.Undefined&&def.Units!=UnitsValue.Millimeters))return false;
            int count=0;
            foreach(ObjectId id in def){
                if(id.IsErased)continue;
                if(++count>5000)return false;
                var e=t.GetObject(id,OpenMode.ForRead) as Entity;
                ContextLayer layer;
                if(e==null||!e.Visible||e.IsAProxy||e is BlockReference||e is AttributeDefinition||!PlainSymbol(e)||
                   !TrialDrawing.Flat(e)||e.Annotative==AnnotativeStates.True||!layers.TryGetValue(e.LayerId,out layer)||
                   layer.off||layer.locked)return false;
                // The exported TEXT primitive contains neither mirror flags
                // nor obliquing, so it cannot reproduce those attributes.
                var label=e as DBText;
                if(label!=null&&(label.IsMirroredInX||label.IsMirroredInY||label.Oblique!=0))return false;
            }
            return count>0;
        }
        static double[] Placement(Transaction t,BlockReference b,BlockTableRecord def,
            Dictionary<ObjectId,ContextLayer> layers,Dictionary<ObjectId,bool> verified){
            // Some professional objects cannot answer all of these queries.
            // Their existing view remains available without any reusable symbol.
            try{
                var k=b.ScaleFactors;
                if(!PlainSymbol(b)||!TrialDrawing.Flat(b)||!TrialDrawing.Uniform(k.X,k.Y,k.Z)||layers[b.LayerId].off||
                   b.Annotative==AnnotativeStates.True)return null;
                bool ok;
                if(!verified.TryGetValue(def.ObjectId,out ok)){
                    ok=CanPreview(t,def,layers);
                    verified.Add(def.ObjectId,ok);
                }
                if(!ok)return null;
                TrialDrawing.CheckTransform(t,b);
                return new[]{b.Position.X,b.Position.Y,k.X,b.Rotation*180.0/Math.PI};
            }catch{return null;}
        }
        static void Part(ContextRow r,Entity e,int depth,ref int budget) {
            if(!e.Visible)return;
            if(--budget<0||depth>12||r.parts.Count>30000){r.partial=true;return;}
            var l=e as Line;
            if(l!=null){r.parts.Add(new object[]{0,l.StartPoint.X,l.StartPoint.Y,l.EndPoint.X,l.EndPoint.Y});return;}
            var c=e as Circle;
            if(c!=null&&Math.Abs(c.Normal.Z)>.999999){r.parts.Add(new object[]{1,c.Center.X,c.Center.Y,c.Radius});return;}
            var a=e as Arc;
            if(a!=null&&Math.Abs(a.Normal.Z)>.999999){
                var x=a.StartPoint-a.Center;var start=Math.Atan2(x.Y,x.X);
                r.parts.Add(new object[]{2,a.Center.X,a.Center.Y,a.Radius,start,start+a.TotalAngle*Math.Sign(a.Normal.Z)});return;
            }
            var fill=e as Solid;
            if(fill!=null){
                var pts=new List<object>{3};
                foreach(short k in new short[]{0,1,3,2}){var p=fill.GetPointAt(k);pts.Add(p.X);pts.Add(p.Y);}
                r.parts.Add(pts.ToArray());return;
            }
            var t=e as DBText;
            if(t!=null){
                var p=t.IsDefaultAlignment?t.Position:t.AlignmentPoint;
                r.parts.Add(new object[]{4,p.X,p.Y,t.Height,t.Rotation,t.TextString,(int)t.HorizontalMode,(int)t.VerticalMode,t.WidthFactor});
                if(depth==0)r.text=t.TextString;return;
            }
            var m=e as MText;
            if(m!=null){
                int k=Math.Max(0,(int)m.Attachment-1);
                r.parts.Add(new object[]{4,m.Location.X,m.Location.Y,m.TextHeight,m.Rotation,m.Text,k%3,3-k/3,1});
                if(depth==0)r.text=m.Text;return;
            }
            var pl=e as Polyline;
            if(pl!=null&&pl.NumberOfVertices>1){
                var line=new List<object>{0};
                int n=Math.Min(pl.NumberOfVertices,50001);if(n!=pl.NumberOfVertices)r.partial=true;
                for(int i=0;i<n;i++){
                    var p=pl.GetPoint3dAt(i);line.Add(p.X);line.Add(p.Y);
                    if((pl.Closed||i<n-1)&&Math.Abs(pl.GetBulgeAt(i))>0.0000001){
                        int steps=Math.Max(3,(int)Math.Ceiling(Math.Abs(Math.Atan(pl.GetBulgeAt(i))*4)*18));
                        for(int j=1;j<steps;j++){var q=pl.GetPointAtParameter(i+(double)j/steps);line.Add(q.X);line.Add(q.Y);}
                    }
                }
                if(pl.Closed){line.Add(line[1]);line.Add(line[2]);}
                r.parts.Add(line.ToArray());return;
            }
            if(e is DBPoint){if(depth==0){var p=((DBPoint)e).Position;r.parts.Add(new object[]{1,p.X,p.Y,0});}return;}
            var curve=e as Curve;
            if(curve!=null&&!(e is Xline)&&!(e is Ray)){
                var pts=new List<object>{0};
                for(int i=0;i<=72;i++){
                    var p=curve.GetPointAtParameter(curve.StartParam+(curve.EndParam-curve.StartParam)*i/72.0);
                    pts.Add(p.X);pts.Add(p.Y);
                }
                r.parts.Add(pts.ToArray());return;
            }
            if(e.IsAProxy){r.partial=true;return;}
            using(var parts=new DBObjectCollection()){
                try{
                    e.Explode(parts);
                    if(parts.Count==0)r.partial=true;
                    foreach(DBObject o in parts){
                        var child=o as Entity;if(child==null||child is AttributeDefinition)continue;
                        try{Part(r,child,depth+1,ref budget);}catch{r.partial=true;}
                    }
                }finally{foreach(DBObject o in parts)if(o.ObjectId.IsNull)o.Dispose();}
            }
        }
        public static DrawingContext Read(Document doc,History h,Revision v){
            var ctx=ReadDatabase(doc.Database,h.Name,v.Sha256,null);
            var sel=doc.Editor.SelectImplied();
            if(sel.Status==PromptStatus.OK)ctx.selected=sel.Value.GetObjectIds().Select(x=>x.Handle.ToString()).ToList();
            Codec.Require(h.EnsureCurrent().Id==v.Id,"读取时图纸已更新，请重试。");
            return ctx;
        }
        internal static DrawingContext ReadDatabase(Database db,string name,string sha,Dictionary<string,string> origins,string layout=null){
            var ctx=new DrawingContext{name=name,sha=sha,unit=db.Insunits.ToString()};
            int budget=450000;
            using(var t=db.TransactionManager.StartOpenCloseTransaction()){
                var layers=(LayerTable)t.GetObject(db.LayerTableId,OpenMode.ForRead);
                var style=new Dictionary<ObjectId,ContextLayer>();
                var exported=new HashSet<string>(StringComparer.Ordinal);
                var previews=new Dictionary<ObjectId,bool>();
                var professional=new ProfessionalGuard(t);
                foreach(ObjectId id in layers) {
                    var layer=(LayerTableRecord)t.GetObject(id,OpenMode.ForRead);
                    // Some professional files expose several empty-name layer
                    // records to plain AutoCAD. Preserve each database id for
                    // block inspection. A blank name cannot identify a layer in
                    // a JSON projection and must never be folded into layer 0.
                    if(String.IsNullOrWhiteSpace(layer.Name)){
                        style[id]=new ContextLayer{name=layer.Name,locked=true,off=true};
                        continue;
                    }
                    Codec.Require(exported.Add(layer.Name),"图纸含同名图层，请在原宿主检查图层表后重试。");
                    var lt=t.GetObject(layer.LinetypeObjectId,OpenMode.ForRead) as LinetypeTableRecord;
                    var item=new ContextLayer{name=layer.Name,style=lt==null?"":lt.Name,color=layer.Color.ColorIndex,
                        locked=layer.IsLocked||layer.IsDependent,off=layer.IsFrozen||layer.IsOff};
                    style[id]=item;ctx.layers.Add(item);
                }
                var space=SymbolUtilityServices.GetBlockModelSpaceId(db);
                if(layout!=null){
                    var dict=(DBDictionary)t.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
                    space=((Layout)t.GetObject(dict.GetAt(layout),OpenMode.ForRead)).BlockTableRecordId;
                }
                var ms=(BlockTableRecord)t.GetObject(space,OpenMode.ForRead);
                foreach(ObjectId id in ms){
                    Codec.Require(budget>0&&ctx.rows.Count<100000,"当前图纸超出网页预览容量，请用 WBLOCK 导出局部。");
                    var e=t.GetObject(id,OpenMode.ForRead) as Entity;if(e==null||!e.Visible)continue;
                    ContextLayer owner;
                    Codec.Require(style.TryGetValue(e.LayerId,out owner)&&!String.IsNullOrWhiteSpace(owner.name)&&
                        owner.name==e.Layer,"图元 #"+e.Handle+" 引用了无法识别的图层，请在原宿主检查后重新导出。");
                    if(layout!=null&&(owner.off||e is Viewport))continue;
                    var tag=professional.Inspect(e);
                    var row=new ContextRow{h=e.Handle.ToString(),type=e.GetRXClass().DxfName,layer=e.Layer,
                        guard=tag,partial=tag!=null,locked=tag!=null||owner.locked||e.HasFields};
                    if(origins!=null)origins.TryGetValue(row.h,out row.origin);
                    try{
                        var b=e as BlockReference;
                        if(b!=null){
                            row.block=b.Name;var def=(BlockTableRecord)t.GetObject(b.BlockTableRecord,OpenMode.ForRead);
                            row.locked|=def.IsFromExternalReference||def.IsAnonymous||b.IsDynamicBlock||b.AttributeCollection.Count!=0;
                            if(tag=="unverified"||def.IsFromExternalReference||def.IsFromOverlayReference){row.partial=true;}
                            else{
                                Part(row,e,0,ref budget);
                                if(!row.locked&&!row.partial&&row.parts.Count>0&&row.type=="INSERT"&&
                                    db.Insunits==UnitsValue.Millimeters)
                                    row.placement=Placement(t,b,def,style,previews);
                            }
                        }else Part(row,e,0,ref budget);
                        // The Measurement property may demand write access in older hosts.
                        // Read the geometric projection without dirtying the dimension.
                        var rd=e as RotatedDimension;
                        if(rd!=null){
                            var delta=rd.XLine2Point-rd.XLine1Point;
                            row.measure=Math.Abs(delta.X*Math.Cos(rd.Rotation)+delta.Y*Math.Sin(rd.Rotation));
                        }else if(e is AlignedDimension){
                            var ad=(AlignedDimension)e;row.measure=ad.XLine1Point.DistanceTo(ad.XLine2Point);
                        }
                    }catch{row.partial=true;}
                    if(row.parts.Count==0)row.partial=true;
                    if(!row.locked&&!row.partial&&
                        ((e is RotatedDimension&&row.type=="DIMENSION"&&e.Layer=="A-NOTE")||
                         (e is Line&&row.type=="LINE"&&e.Layer=="A-GRID"&&e.Linetype=="PN-AXIS"))){
                        row.protectedGeometry=true;
                        row.locked=true;
                    }
                    if(row.partial)ctx.incomplete++;
                    ctx.rows.Add(row);
                }
                t.Commit();
            }
            return ctx;
        }
        internal static string Cache(string prefix,string extension,byte[] content){
            var hash=Codec.Hash(content);
            var path=prefix+hash.Substring(0,16)+extension;
            Codec.Plain(path);
            if(File.Exists(path))Codec.Require(Codec.HashFile(path)==hash,"本地协作快照已被修改，请先移走对应文件。");
            else Codec.NewFile(path,content);
            return path;
        }
        public static string Save(Document d,History h,Revision r,bool page) {
            var ctx=Read(d,h,r);
            var raw=Codec.Encode(ctx);
            Codec.Require(raw.Length<=45*1024*1024,"图纸投影超出 45 MiB，请按图拆分。");
            var dir=Path.Combine(h.Folder,"tasks");Codec.DirectoryAt(dir);
            var prefix=Path.Combine(dir,"task-"+r.Code+"-");
            if(!page)return Cache(prefix,".json",raw);
            return Page(prefix,raw);
        }
        internal static string SafeJson(byte[] raw){
            return Encoding.UTF8.GetString(raw).Replace("<","\\u003c").Replace(">","\\u003e").Replace("&","\\u0026");
        }
        internal static string Page(string prefix,byte[] raw){
            return Cache(prefix,".html",PageBytes(raw));
        }
        internal static byte[] PageBytes(byte[] raw){
            // A loose file beside the plug-in may belong to an older install.
            // Always attach drawing data to the exact template built into this DLL.
            string template;
            using(var stream=typeof(Commands).Assembly.GetManifestResourceStream("PlotNib.ReviewPage")){
                Codec.Require(stream!=null&&stream.Length>0&&stream.Length<=4*1024*1024,"插件缺少配套协作页，请重新构建。");
                using(var reader=new StreamReader(stream,new UTF8Encoding(false,true)))template=reader.ReadToEnd();
            }
            const string marker="<script type=\"application/json\" id=\"dwg-session\">null</script>";
            // Pin the exported JSON bytes before escaping characters for the HTML
            // script element. Re-serializing inside the browser changes the digest.
            const string witness="<meta name=\"dwg-report-sha256\" content=\"\">";
            foreach(string token in new[]{marker,witness}){
                int first=template.IndexOf(token,StringComparison.Ordinal);
                Codec.Require(first>=0&&first==template.LastIndexOf(token,StringComparison.Ordinal),"协作页模板版本或占位符异常。");
            }
            template=template.Replace(witness,"<meta name=\"dwg-report-sha256\" content=\""+Codec.Hash(raw)+"\">");
            var safe=SafeJson(raw);
            return Encoding.UTF8.GetBytes(template.Replace(marker,marker.Replace("null",safe)));
        }
        public static void Launch(Document d,History h,Revision r){
            var output=Save(d,h,r,true);
            Commands.Say(d,"仅保存在本机 "+output);
            Process.Start(new ProcessStartInfo(output){UseShellExecute=true});
        }
    }
}
