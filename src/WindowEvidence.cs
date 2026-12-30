using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace PlotNib {
    // Evidence for a human or a matcher, never proof that a rectangle is a window.
    // Only millimetre model space is supported. No Entity/Transaction escapes the read.
    public sealed class WindowObservation {
        public string Handle="", Name="", Layer="", Kind="Unsupported", Reason="", Source="";
        // Geometric view hint only. Neither names nor the aspect ratio identify a view.
        public string ViewHint="unknown";
        public string[] Handles = new string[0];
        public bool Usable, Mirrored, IsProxy, HasRatio;
        public int WrapperDepth;
        public double X1,Y1,X2,Y2,Width,Ratio;
        // null = unknown, [] = verified unpartitioned, otherwise measured from endpoint 1.
        public double[] Divisions;
        public string HostHandle="";
        public double? Height, Sill;
        internal WindowObservation Stop(string why) {
            Usable=false;Reason=why;HasRatio=false;Divisions=null;return this;
        }
    }

    public static class WindowEvidence {
        const double Tolerance=.01;
        const int MaxEdges=1024;
        static bool Finite(double v) { return !Double.IsInfinity(v)&&!Double.IsNaN(v); }
        // Topology is parsed in definition coordinates. A 1-unit library symbol can
        // be scaled to several metres, so .01 model millimetres is NOT its join tolerance.
        static bool Near(double a,double b) {return Math.Abs(a-b)<=1e-8;}
        static bool Millimetres(double a,double b) {return Math.Abs(a-b)<=Tolerance;}
        static void Require(bool ok,string reason) { if(!ok)throw new ArgumentException(reason); }
        static string Error(Exception ex) {
            return ex is ArgumentException && ex.GetType()==typeof(ArgumentException)
                ? ex.Message : "图元读取失败，待核 ("+ex.GetType().Name+")";
        }
        static WindowObservation Blank(ObjectId id) {
            var r=new WindowObservation();
            try{if(!id.IsNull&&id.IsValid){r.Handle=id.Handle.ToString();r.Handles=new[]{r.Handle};}}catch(Exception){}
            return r;
        }
        static bool Opening(string cls) {return cls=="TDbOpening"||cls=="TDbGroupOpening";}
        static ObjectId Model(Database db) {return SymbolUtilityServices.GetBlockModelSpaceId(db);}
        static Entity Get(Database db, Transaction tx,ObjectId id,ObjectId model) {
            Require(!id.IsNull&&id.IsValid&&!id.IsErased&&!id.IsEffectivelyErased&&id.Database==db,"图元不属于当前数据库或已删除");
            var e=tx.GetObject(id,OpenMode.ForRead) as Entity;
            Require(e!=null&&e.OwnerId==model,"仅支持模型空间直接图元");
            return e;
        }
        static bool IsVisible(Entity e,Transaction tx) {
            if(!e.Visible)return false;
            var layer=tx.GetObject(e.LayerId,OpenMode.ForRead) as LayerTableRecord;
            return layer!=null&&!layer.IsOff&&!layer.IsFrozen&&!layer.IsDependent;
        }
        static void Visible(Entity e,Transaction tx) {
            Require(IsVisible(e,tx),"图元不可见、已关闭、冻结或来自外部参照");
        }
        static void Metric(Database db) {Require(db.Insunits==UnitsValue.Millimeters,"图纸未声明毫米单位，须先核对比例");}

        // Pass the caller's current read transaction, never run from a DBObject event handler.
        public static List<WindowObservation> Scan(Database db, Transaction tx) {
            var model=Model(db);
            var space=(BlockTableRecord)tx.GetObject(model,OpenMode.ForRead);
            var list=new List<WindowObservation>();
            var profiles=new Dictionary<ObjectId,Profile>();
            var loose=new LooseFrames();
            List<Wall> walls=null;
            foreach(ObjectId id in space){
                if(id.IsNull||id.IsErased)continue;
                try{
                    var e=Get(db,tx,id,model);
                    if(!e.IsAProxy&&db.Insunits==UnitsValue.Millimeters&&(e is Line||e is Polyline)){
                        loose.Collect(e);continue;
                    }
                    if(!e.IsAProxy&&!(e is BlockReference)&&!Opening(e.GetRXClass().Name))continue;
                    var row=Inspect(db,tx,e,profiles,ref walls);
                    // A table or column can have the very same outer rectangle as
                    // an undivided pane. Keep it available only on explicit Read.
                    if(row.Usable&&row.Source=="PlainRectangle")
                        row.Stop("仅有矩形轮廓，无法认定为窗。请手选图元核对用途");
                    list.Add(row);
                }catch(Exception ex){list.Add(Blank(id).Stop(Error(ex)));}
            }
            list.AddRange(loose.Find(db,tx));
            return list;
        }
        public static WindowObservation Read(Database db,Transaction tx,ObjectId id){
            try{
                List<Wall> walls=null;
                var e=Get(db,tx,id,Model(db));
                if(e is Polyline&&!e.IsAProxy&&((Polyline)e).Closed){
                    var group=Scan(db,tx).FirstOrDefault(row=>row.Handle==id.Handle.ToString()&&row.Kind=="LineGroup");
                    if(group!=null)return group;
                }
                return Inspect(db,tx,e,new Dictionary<ObjectId,Profile>(),ref walls);
            }catch(Exception ex){return Blank(id).Stop(Error(ex));}
        }
        static WindowObservation Inspect(Database db,Transaction tx,Entity e,Dictionary<ObjectId,Profile> cache,ref List<Wall> walls){
            var r=Blank(e.ObjectId);
            try {
                r.IsProxy=e.IsAProxy;
                if(r.IsProxy){r.Kind="Proxy";r.Source="Proxy";}
                r.Name=e.GetRXClass().Name;
                r.Layer=e.Layer;
                if(r.IsProxy){
                    // The two opening classes can share one DXF name. The
                    // original class identifies the proxy, never its geometry.
                    var proxy=e as ProxyEntity;
                    if(proxy!=null)try{
                        string cls=proxy.OriginalClassName;
                        if(!String.IsNullOrEmpty(cls)&&cls.Length<=64&&cls.All(c=>c>='A'&&c<='Z'||
                            c>='a'&&c<='z'||c>='0'&&c<='9'||c=='_'||c=='-'))r.Name=cls;
                    }catch{} // retain the CAD runtime label if unavailable
                    return r.Stop("代理对象未读取专业属性，须在原专业宿主中核对");
                }
                if(Opening(r.Name)){
                    r.Kind="NativeOpening";r.Source="T30";
                    Metric(db);Visible(e,tx);
                    if(r.Name!="TDbOpening")return r.Stop("组合洞口不能直接认作单扇窗");
                    return Native(db,tx,e,r,ref walls);
                }
                var br=e as BlockReference;
                if(br==null||r.Name!="AcDbBlockReference")return r.Stop("请选取独立块参照或手工指定组成窗的线组");
                r.Kind="StaticBlock";r.Source="BlockDefinition";r.Name=br.Name;
                Metric(db);
                bool visible=IsVisible(e,tx);
                var mat=Transform(br,tx,out r.Mirrored);
                Profile p;
                if(!cache.TryGetValue(br.BlockTableRecord,out p)){
                    p=Definition(tx,br.BlockTableRecord);
                    cache.Add(br.BlockTableRecord,p);
                }
                if(p.Error!=null)return r.Stop(p.Error);
                r.WrapperDepth=p.Depth;
                r.Mirrored|=p.Mirrored;
                mat=mat*p.Transform;
                var axes=mat.CoordinateSystem3d;
                Require(Math.Abs(axes.Xaxis.GetNormal().DotProduct(axes.Yaxis.GetNormal()))<=1e-9,
                    "嵌套变换导致窗框斜切，须核对实际轮廓");
                Finish(r,p,p.A.TransformBy(mat),p.B.TransformBy(mat));
                return visible&&!p.Hidden?r:r.Stop("图块或成员不可见，核对图层状态");
            }catch(Exception ex){return r.Stop(Error(ex));}
        }

        // For exploded windows require an explicit selection. Pass a known width axis for rotated details.
        public static WindowObservation ReadLines(Database db,Transaction tx,IEnumerable<ObjectId> ids){
            return ReadLines(db,tx,ids,Vector3d.XAxis);
        }
        public static WindowObservation ReadLines(Database db,Transaction tx,IEnumerable<ObjectId> ids,Vector3d widthDirection){
            var r=new WindowObservation{Kind="LineGroup",Source="SelectedLines"};
            try{
                Metric(db);
                Require(ids!=null,"需要选取线组");
                var selected=ids.Take(MaxEdges+1).ToArray();
                Require(selected.Length>0&&selected.Length<=MaxEdges&&selected.Distinct().Count()==selected.Length,
                    "线组为空、重复或超过读取上限");
                Require(Finite(widthDirection.Length)&&widthDirection.Length>1e-9&&Math.Abs(widthDirection.Z)<1e-9,"宽度方向必须位于 XY 平面");
                var x=new Vector3d(widthDirection.X,widthDirection.Y,0).GetNormal();
                var y=Vector3d.ZAxis.CrossProduct(x);
                var world=Matrix3d.AlignCoordinateSystem(Point3d.Origin,Vector3d.XAxis,Vector3d.YAxis,Vector3d.ZAxis,Point3d.Origin,x,y,Vector3d.ZAxis);
                var local=world.Inverse();
                var edges=new List<Edge>();
                var model=Model(db);
                bool hidden=false;
                foreach(var id in selected){
                    var e=Get(db,tx,id,model);
                    if(e.IsAProxy){r.IsProxy=true;return r.Stop("线组含代理对象");}
                    if(!IsVisible(e,tx))hidden=true;
                    if(r.Layer=="")r.Layer=e.Layer;
                    else if(r.Layer!=e.Layer)r.Layer="*";
                    AddGeometry(e,edges,local);
                }
                r.Handles=selected.Select(id=>id.Handle.ToString()).ToArray();
                r.Handle=r.Handles[0];
                var p=Measure(edges);
                Finish(r,p,p.A.TransformBy(world),p.B.TransformBy(world));
                return hidden?r.Stop("窗线成员不可见，核对图层状态"):r;
            }catch(Exception ex){return r.Stop(Error(ex));}
        }

        sealed class Edge {
            public bool Horizontal; public double At,Lo,Hi;
            public ObjectId Poly;public bool Closed;
        }
        sealed class Profile {
            public string Error,Source,Note;public bool Hidden,Mirrored;
            public string ViewHint="unknown";
            public Point3d A,B;public double[] Splits;
            public Matrix3d Transform=Matrix3d.Identity;
            public int Depth;
        }
        static Matrix3d Transform(BlockReference br,Transaction tx,out bool mirror){
            Require(br.GetRXClass().Name=="AcDbBlockReference"&&!br.IsDynamicBlock&&br.AttributeCollection.Count==0,
                "动态块、阵列或带属性块需专门核对");
            if(!br.ExtensionDictionary.IsNull){
                var ext=(DBDictionary)tx.GetObject(br.ExtensionDictionary,OpenMode.ForRead);
                Require(!ext.Contains("ACAD_FILTER"),"块带裁剪或显示过滤器，须核对可见范围");
            }
            var mat=br.BlockTransform;
            var axes=mat.CoordinateSystem3d;
            var x=axes.Xaxis;var y=axes.Yaxis;
            Require(Finite(x.Length)&&Finite(y.Length)&&x.Length>1e-9&&y.Length>1e-9,"块比例不可用");
            Require(Math.Abs(x.GetNormal().Z)<=1e-9&&Math.Abs(y.GetNormal().Z)<=1e-9&&Near(axes.Origin.Z,0),
                "仅支持位于 XY 平面的块");
            // MIRROR can flip the extrusion normal instead of recording a negative scale.
            mirror=x.CrossProduct(y).Z<0;
            return mat;
        }
        static Profile Definition(Transaction tx,ObjectId id){
            try{
                var mat=Matrix3d.Identity;
                bool hidden=false,mirrored=false;
                for(int depth=0;depth<=8;depth++){
                    var def=(BlockTableRecord)tx.GetObject(id,OpenMode.ForRead);
                    Require(!def.IsLayout&&!def.IsDependent&&!def.IsFromExternalReference&&!def.IsFromOverlayReference,
                        "布局、外参或外部依赖块不可作为本地窗");
                    Require(!def.IsDynamicBlock&&!def.HasAttributeDefinitions,"动态块或含属性定义，待核");
                    var edges=new List<Edge>();
                    BlockReference wrapper=null;
                    foreach(ObjectId child in def){
                        var e=tx.GetObject(child,OpenMode.ForRead) as Entity;
                        Require(e!=null&&!e.IsAProxy,"块含专业代理或不支持的成员");
                        if(!IsVisible(e,tx))hidden=true;
                        // One model-space handle must still denote a single opening.
                        Require(wrapper==null&&(!(e is BlockReference)||edges.Count==0),"混合嵌套块无法唯一定位单窗");
                        wrapper=e as BlockReference;
                        if(wrapper==null)AddGeometry(e,edges,Matrix3d.Identity);
                    }
                    if(wrapper==null){
                        var p=Measure(edges);
                        p.Hidden=hidden;p.Mirrored=mirrored;p.Transform=mat;p.Depth=depth;return p;
                    }
                    bool flip;
                    mat=mat*Transform(wrapper,tx,out flip);
                    mirrored|=flip;
                    id=wrapper.BlockTableRecord;
                }
                return new Profile{Error="静态块嵌套超过八层"};
            }catch(Exception ex){return new Profile{Error=Error(ex)};}
        }
        static void AddGeometry(Entity e,List<Edge> edges,Matrix3d m) {
            var line=e as Line;
            if(line!=null){
                Require(Math.Abs(line.Thickness)<1e-9,"线段有三维厚度");
                Add(edges,line.StartPoint.TransformBy(m),line.EndPoint.TransformBy(m));return;
            }
            var poly=e as Polyline;
            Require(poly!=null,"含嵌套块、文字、曲线或其他未支持成员");
            var count=poly.NumberOfVertices;
            int n=poly.Closed?count:count-1;
            Require(n>=1&&edges.Count+n<=MaxEdges&&Math.Abs(poly.Thickness)<1e-9,"多段线为空、过长或带厚度");
            for(int i=0;i<n;i++){
                Require(Math.Abs(poly.GetBulgeAt(i))<1e-9&&Math.Abs(poly.GetStartWidthAt(i))<1e-9&&Math.Abs(poly.GetEndWidthAt(i))<1e-9,
                    "多段线含圆弧或实体宽度");
                Add(edges,poly.GetPoint3dAt(i).TransformBy(m),poly.GetPoint3dAt((i+1)%count).TransformBy(m));
                edges[edges.Count-1].Poly=poly.ObjectId;
                edges[edges.Count-1].Closed=poly.Closed;
            }
        }
        static void Add(List<Edge> edges,Point3d a,Point3d b){
            Require(edges.Count<MaxEdges&&Near(a.Z,0)&&Near(b.Z,0),"仅支持零标高二维线组且线段数有限");
            bool h=Near(a.Y,b.Y),v=Near(a.X,b.X);
            Require(h!=v&&Finite(a.X)&&Finite(b.X)&&Finite(a.Y)&&Finite(b.Y),"线段过短、非正交或坐标异常");
            double start=h?a.X:a.Y,end=h?b.X:b.Y;
            edges.Add(new Edge{Horizontal=h,At=h?a.Y:a.X,Lo=Math.Min(start,end),Hi=Math.Max(start,end)});
        }
        // Require complete continuous linework. A box alone never verifies a T30 object.
        static List<double> Runs(IEnumerable<Edge> group,double min,double max){
            var coords=new List<double>();
            double at=0,last=0;
            foreach(var seg in group.OrderBy(a=>a.At).ThenBy(a=>a.Lo)){
                if(coords.Count==0||!Near(seg.At,at)){
                    Require(coords.Count==0||Near(last,max),"线段未贯通");
                    at=seg.At;coords.Add(at);last=min;
                }
                Require(Near(last,seg.Lo),"线段间断或重叠");
                last=seg.Hi;
            }
            Require(coords.Count==0||Near(last,max),"线段端部缺失");
            return coords;
        }
        static Profile Measure(List<Edge> edges){
            Require(edges.Count>=4,"窗线证据不足");
            var closed=edges.Where(e=>e.Closed).GroupBy(e=>e.Poly).ToArray();
            if(closed.Length==2)return Framed(edges,closed[0].ToList(),closed[1].ToList());
            var hs=edges.Where(v=>v.Horizontal).ToArray();
            var vs=edges.Where(v=>!v.Horizontal).ToArray();
            Require(hs.Length>=2,"缺少上下窗框线");
            double lo=hs.Min(q=>q.Lo),hi=hs.Max(q=>q.Hi),bot=hs.Min(q=>q.At),top=hs.Max(q=>q.At);
            Require(hi-lo>Tolerance&&top-bot>Tolerance,"窗轮廓退化");
            var horizontal=Runs(hs,lo,hi);
            var vertical=Runs(vs,bot,top);
            bool left=vertical.Any(x=>Near(x,lo)), right=vertical.Any(x=>Near(x,hi));
            Require((left&&right)||(!left&&!right&&horizontal.Count==4),"仅识别完整矩形或四线窗");
            Require(vertical.All(x=>(x>=lo||Near(x,lo))&&(x<=hi||Near(x,hi))),"中挺超出边界");
            var inner=vertical.Where(x=>!Near(x,lo)&&!Near(x,hi)).Select(x=>(x-lo)/(hi-lo)).ToArray();
            var p=new Profile{A=new Point3d(lo,bot,0),B=new Point3d(hi,bot,0),Splits=inner};
            // Four continuous parallel strokes with open ends, or the equally
            // spaced closed-end library symbol. A generic framed grid is ambiguous.
            if(horizontal.Count==4&&(!left||(inner.Length==0&&Near(horizontal[1],bot+(top-bot)/3)&&
                Near(horizontal[2],top-(top-bot)/3))))p.ViewHint="plan";
            if(inner.Length==0&&horizontal.Count==4){
                p.Splits=null;p.Source="FourLineSymbol";p.Note="四线符号仅量取窗宽，立面分格待核";
            }else if(inner.Length==0){
                p.Source="PlainRectangle";p.Note="仅量取单框几何，请核对实际构件类型";
            }
            return p;
        }
        static WindowObservation Finish(WindowObservation r,Profile p,Point3d a,Point3d b){
            var width=a.DistanceTo(b);
            Require(Near(a.Z,0)&&Near(b.Z,0)&&Finite(width)&&width>Tolerance,"块定位或标高异常");
            r.X1=a.X;r.Y1=a.Y;r.X2=b.X;r.Y2=b.Y;r.Width=width;
            if(r.Mirrored)return r.Stop("镜像块须核对朝向与身份");
            r.ViewHint=p.ViewHint;
            if(p.Source!=null)r.Source=p.Source;
            if(p.Note!=null)r.Reason=p.Note;
            r.Divisions=p.Splits==null?null:(double[])p.Splits.Clone();
            r.HasRatio=r.Divisions!=null&&r.Divisions.Length==1;
            if(r.HasRatio)r.Ratio=r.Divisions[0];
            r.Usable=true;return r;
        }

        // Two orthogonal frame loops with a transom. The outside rectangle is the
        // opening. An overhanging sill or an opening arrow is not part of its width.
        sealed class Frame {
            public ObjectId Id,Layer;
            public double Left,Right,Bottom,Top;
            public static Frame From(List<Edge> edges){
                var h=edges.Where(e=>e.Horizontal).OrderBy(e=>e.At).ToArray();
                var v=edges.Where(e=>!e.Horizontal).OrderBy(e=>e.At).ToArray();
                Require(h.Length==2&&v.Length==2&&
                    h.All(e=>Near(e.Lo,v[0].At)&&Near(e.Hi,v[1].At))&&
                    v.All(e=>Near(e.Lo,h[0].At)&&Near(e.Hi,h[1].At)),"窗框不闭合");
                return new Frame{Id=h[0].Poly,Left=v[0].At,Right=v[1].At,Bottom=h[0].At,Top=h[1].At};
            }
        }
        static bool Inset(Frame outer,Frame inner){
            double pad=inner.Left-outer.Left;
            return pad>Tolerance&&Near(outer.Right-inner.Right,pad)&&Near(inner.Bottom-outer.Bottom,pad)&&
                Near(outer.Top-inner.Top,pad)&&pad*3<Math.Min(outer.Right-outer.Left,outer.Top-outer.Bottom);
        }
        static void Sill(Frame frame,List<Edge> sill){
            if(sill.Count==0)return;
            var h=sill.Where(e=>e.Horizontal).OrderBy(e=>e.Lo).ThenBy(e=>e.Hi).ToArray();
            var v=sill.Where(e=>!e.Horizontal).OrderBy(e=>e.At).ToArray();
            Require(sill.Select(s=>s.Poly).Distinct().Count()==1&&h.Length==3&&v.Length==2&&
                Near(h[0].At,frame.Bottom)&&Near(h[2].At,frame.Bottom)&&Near(h[0].Hi,frame.Left)&&Near(h[2].Lo,frame.Right)&&
                Near(h[0].Lo,v[0].At)&&Near(h[2].Hi,v[1].At)&&Near(h[1].Lo,v[0].At)&&Near(h[1].Hi,v[1].At)&&
                h[1].At<frame.Bottom&&v.All(e=>Near(e.Lo,h[1].At)&&Near(e.Hi,frame.Bottom)),"窗台外挑线未能独立验证");
        }
        static Profile Framed(List<Edge> edges,List<Edge> one,List<Edge> two){
            var a=Frame.From(one);var b=Frame.From(two);
            var outer=a.Left<b.Left?a:b;
            var inner=outer==a?b:a;
            Require(Inset(outer,inner),"内外框净距不一致");
            Sill(outer,edges.Where(e=>!e.Closed&&!e.Poly.IsNull).ToList());
            var h=edges.Where(e=>e.Poly.IsNull&&e.Horizontal).OrderBy(e=>e.Lo).ToArray();
            var v=edges.Where(e=>e.Poly.IsNull&&!e.Horizontal).OrderBy(e=>e.At).ToArray();
            Require(h.Length>=2&&v.Length>0,"双框窗缺少可验证的横档或中挺");
            double lo=h.Min(e=>e.At),hi=h.Max(e=>e.At);
            var lower=h.Where(e=>Near(e.At,lo)).ToArray();
            var upper=h.Where(e=>Near(e.At,hi)).ToArray();
            Require(lo>inner.Bottom&&hi<inner.Top&&hi-lo>Tolerance&&lower.Length==upper.Length&&
                lower.Length*2==h.Length&&Near(lower[0].Lo,inner.Left)&&Near(lower.Last().Hi,inner.Right)&&
                lower.Zip(upper,(l,u)=>Near(l.Lo,u.Lo)&&Near(l.Hi,u.Hi)).All(q=>q),"窗横档错位或不完整");
            var mids=new List<double>();
            if(lower.Length==1){
                // A single-stroke lower mullion may stop at the horizontal transom.
                var high=new List<double>();
                foreach(var e in v){
                    Require(e.At>inner.Left&&e.At<inner.Right,"中挺超出内框");
                    if(Near(e.Lo,inner.Bottom)&&Near(e.Hi,lo))mids.Add(e.At);
                    else if(Near(e.Lo,hi)&&Near(e.Hi,inner.Top))high.Add(e.At);
                    else throw new ArgumentException("中挺与横档不相接");
                }
                Require(mids.Count>0&&high.All(x=>mids.Any(y=>Near(x,y)))&&
                    high.Zip(high.Skip(1),(x,y)=>y-x>Tolerance).All(x=>x),"上亮分隔线重复或与下部分格不符");
            }else{
                // Each interruption in both transom lines must have both sides
                // of its mullion. Neither edge alone is the centre.
                Require(v.Length==2*(lower.Length-1)&&v.All(e=>Near(e.Lo,inner.Bottom)&&Near(e.Hi,inner.Top)),"双线中挺缺边");
                for(int i=1;i<lower.Length;i++){
                    double x=lower[i-1].Hi,y=lower[i].Lo;
                    Require(y-x>Tolerance&&Near(v[2*i-2].At,x)&&Near(v[2*i-1].At,y),"中挺宽度与横档中断不符");
                    mids.Add((x+y)/2);
                }
            }
            Require(mids.Zip(mids.Skip(1),(x,y)=>y-x>Tolerance).All(x=>x),"下部中挺重叠");
            return new Profile{A=new Point3d(outer.Left,outer.Bottom,0),B=new Point3d(outer.Right,outer.Bottom,0),
                Source="FrameWithTransom",ViewHint="front",Note="按外框与下部中挺量取，上亮及开启方式另核",
                Splits=mids.Select(x=>(x-outer.Left)/(outer.Right-outer.Left)).ToArray()};
        }
        // Conservative discovery of loose elevation linework. Only complete pairs of
        // concentric frames are eligible. Include the outer frame from another layer
        // but require the mullions and transom on the same layer as the inner one.
        sealed class LooseFrames {
            sealed class Segment {public ObjectId Id,Layer; public double Left,Right,Bottom,Top;}
            readonly List<Segment> lines=new List<Segment>();
            readonly Dictionary<Tuple<double,double>,List<Frame>> frames=new Dictionary<Tuple<double,double>,List<Frame>>();
            public void Collect(Entity e){
                var line=e as Line;
                if(line!=null){
                    var a=line.StartPoint;var b=line.EndPoint;
                    if(!Near(a.Z,0)||!Near(b.Z,0))return;
                    lines.Add(new Segment{Id=e.ObjectId,Layer=e.LayerId,Left=Math.Min(a.X,b.X),Right=Math.Max(a.X,b.X),
                        Bottom=Math.Min(a.Y,b.Y),Top=Math.Max(a.Y,b.Y)});
                    return;
                }
                var poly=e as Polyline;
                if(poly==null||!poly.Closed||poly.NumberOfVertices!=4)return;
                var edges=new List<Edge>(4);
                Frame r;
                try{AddGeometry(e,edges,Matrix3d.Identity);r=Frame.From(edges);}
                catch(ArgumentException){return;}
                r.Layer=e.LayerId;
                var center=Tuple.Create(Math.Round((r.Left+r.Right)*.5,3),Math.Round((r.Bottom+r.Top)*.5,3));
                List<Frame> bucket;
                if(!frames.TryGetValue(center,out bucket))frames.Add(center,bucket=new List<Frame>());
                bucket.Add(r);
            }
            public IEnumerable<WindowObservation> Find(Database db,Transaction tx){
                if(!frames.Any(x=>x.Value.Count==2))yield break;
                lines.Sort((x,y)=>x.Left.CompareTo(y.Left));
                foreach(var pair in frames.Values){
                    if(pair.Count!=2)continue;
                    Frame outer=pair[0].Left<pair[1].Left?pair[0]:pair[1],inner=outer==pair[0]?pair[1]:pair[0];
                    if(!Inset(outer,inner))continue;
                    int lo=0,hi=lines.Count;
                    while(lo<hi){int mid=lo+(hi-lo)/2;if(lines[mid].Left<inner.Left-Tolerance)lo=mid+1;else hi=mid;}
                    var ids=new List<ObjectId>{outer.Id,inner.Id};
                    int visited=0;
                    for(int i=lo;i<lines.Count&&lines[i].Left<=inner.Right+Tolerance;i++){
                        if(++visited>16384)break;
                        var line=lines[i];
                        if(line.Layer==inner.Layer&&line.Bottom>=inner.Bottom-Tolerance&&line.Top<=inner.Top+Tolerance&&
                            line.Right<=inner.Right+Tolerance)ids.Add(line.Id);
                    }
                    if(visited>16384||ids.Count<5)continue;
                    var row=ReadLines(db,tx,ids);
                    if(row.Source=="FrameWithTransom"){
                        row.Name="双框窗线组";yield return row;
                    }
                }
            }
        }

        // These read-only DISPIDs are from the installed T30 V1.0 type library.
        // Query only an existing native object in its owning active document.
        [ComImport,Guid("DA04939F-4516-45B0-B4F3-70105DC1A560"),InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        interface IOpening {
            [DispId(1024)] string Handle{get;}
            [DispId(3)] string GetKind{get;}
            [DispId(110)] string GetSubKind{get;}
            [DispId(2)] double Width{get;}
            [DispId(10)] double Height{get;}
            [DispId(1)] double WinSill{get;}
            [DispId(11)] string Label{get;}
        }
        [ComImport,Guid("698D524D-5B02-4F6C-8F83-BDDA9110B6D5"),InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        interface IWall {
            [DispId(1024)] string Handle{get;}
            [DispId(2)] double LeftWidth{get;}
            [DispId(3)] double RightWidth{get;}
            [DispId(31)] double TotalWidth{get;}
            [DispId(4)] double Height{get;}
            [DispId(11)] string IsArc{get;}
        }
        internal sealed class Wall {
            public string Handle;
            public Extents3d Box;
            public double Left,Right,Thickness,Height;
            public string Form;
        }
        static List<Wall> GetWalls(Database db,Transaction tx){
            var list=new List<Wall>();
            var model=Model(db);
            var space=(BlockTableRecord)tx.GetObject(model,OpenMode.ForRead);
            foreach(ObjectId id in space){
                if(id.IsNull||id.IsErased||id.ObjectClass.Name!="TDbWall")continue;
                var e=Get(db,tx,id,model);
                Require(!e.IsAProxy,"原生宿主墙不可读取");
                Visible(e,tx);
                var w=e.AcadObject as IWall;
                Require(w!=null&&String.Equals(w.Handle,id.Handle.ToString(),StringComparison.OrdinalIgnoreCase),"原生墙接口不可用或句柄不符");
                list.Add(new Wall{Handle=w.Handle,Box=e.GeometricExtents,Left=w.LeftWidth,Right=w.RightWidth,
                    Thickness=w.TotalWidth,Height=w.Height,Form=w.IsArc});
            }
            return list;
        }
        internal static bool OrdinaryWindow(string kind,string subtype){return kind=="窗"&&subtype=="普通窗";}
        static WindowObservation Native(Database db,Transaction tx,Entity e,WindowObservation r,ref List<Wall> walls){
            var doc=Autodesk.AutoCAD.ApplicationServices.Core.Application.DocumentManager.MdiActiveDocument;
            Require(doc!=null&&doc.Database==db,"仅在原生天正活动文档核对专业属性");
            var o=e.AcadObject as IOpening;
            Require(o!=null&&String.Equals(o.Handle,r.Handle,StringComparison.OrdinalIgnoreCase),"天正门窗接口不可用或句柄不符");
            Require(OrdinaryWindow(o.GetKind,o.GetSubKind),"门或特殊洞口不作为普通窗候选");
            if(walls==null)walls=GetWalls(db,tx);
            return NativeSpan(r,e.GeometricExtents,o.Width,o.Height,o.WinSill,!String.IsNullOrEmpty(o.Label),walls);
        }
        internal static WindowObservation NativeSpan(WindowObservation r,Extents3d bounds,double width,double height,double sill,bool labelled,IEnumerable<Wall> walls){
            if(!Finite(width)||!Finite(height)||!Finite(sill)||width<=Tolerance||height<=0||sill<0)return r.Stop("原生门窗属性无效");
            var p=bounds.MinPoint;var q=bounds.MaxPoint;
            if(!Millimetres(p.Z,0)||!Millimetres(q.Z,0))return r.Stop("非零标高洞口需在原生宿主核对");
            Wall match=null;
            bool vertical=false;
            foreach(var w in walls){
                var a=w.Box.MinPoint;var b=w.Box.MaxPoint;
                if(!Millimetres(w.Left,w.Right)||w.Left<=0||!Millimetres(w.Left+w.Right,w.Thickness)||w.Form!="直墙"||
                   !Millimetres(a.Z,0)||!Millimetres(b.Z,w.Height)||height+sill>w.Height+Tolerance)continue;
                bool v=b.Y-a.Y>b.X-a.X;
                double depth=v?b.X-a.X:b.Y-a.Y, length=v?b.Y-a.Y:b.X-a.X;
                if(!Millimetres(depth,w.Thickness)||length<=depth)continue;
                double x=v?p.Y:p.X,end=v?q.Y:q.X;
                if(!Millimetres(end-x,width)||x<(v?a.Y:a.X)-Tolerance||end>(v?b.Y:b.X)+Tolerance)continue;
                double front=(v?p.X:p.Y)-(v?a.X:a.Y),back=(v?q.X:q.Y)-(v?b.X:b.Y);
                if(!((Millimetres(front,0)&&Millimetres(back,0))||
                     (labelled&&(Millimetres(front,0)||Millimetres(back,0))&&front<=Tolerance&&back>=-Tolerance)))continue;
                if(match!=null)return r.Stop("多个可能的原生宿主墙");
                match=w;vertical=v;
            }
            if(match==null)return r.Stop("缺少匹配宽度和墙厚的唯一居中直墙");
            var origin=match.Box.MinPoint;
            r.X1=vertical?origin.X:p.X; r.X2=vertical?origin.X:q.X;
            r.Y1=vertical?p.Y:origin.Y; r.Y2=vertical?q.Y:origin.Y;
            r.HostHandle=match.Handle;r.Height=height;r.Sill=sill;r.Width=width;r.Usable=true;
            // The COM opening category does not report the current view mode.
            r.ViewHint="unknown";
            r.Reason="洞宽与宿主墙已核，原生分格未知";
            return r;
        }
    }
}
