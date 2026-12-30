using System;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Colors;

namespace PlotNib {
    // One cache per read/edit transaction. Explode and WBLOCK may omit proxy
    // members entirely, so inspect the original definition before either the
    // browser projection or an edit can treat a wrapper as an ordinary block.
    internal sealed class ProfessionalGuard {
        readonly Transaction tx;
        // A definition inspected at the top level has a larger remaining
        // traversal budget than the same definition reached several levels in.
        readonly Dictionary<ObjectId,string>[] byDepth=new Dictionary<ObjectId,string>[12];
        int remaining=450000;
        internal ProfessionalGuard(Transaction t){tx=t;}

        // Only a short technical type is exported. ApplicationDescription can
        // contain prose, URLs or arbitrary data supplied by the drawing.
        internal static string Tag(bool proxy,string name,string dxf){
            if(!proxy&&!Professional(name)&&!Professional(dxf))return null;
            // Both TDbOpening and TDbGroupOpening use the same TCH_OPENING
            // DXF type. Never label a composite door as an individual opening.
            if(String.Equals(name,"TDbGroupOpening",StringComparison.OrdinalIgnoreCase))dxf="TDBGROUPOPENING";
            if(String.IsNullOrEmpty(dxf)||dxf.Length>64||dxf.Any(c=>!(c>='a'&&c<='z'||c>='A'&&c<='Z'||
                c>='0'&&c<='9'||c=='_'||c=='-')))dxf="UNKNOWN";
            return (proxy?"proxy:":"native:")+dxf.ToUpperInvariant();
        }
        static bool Professional(string s){
            if(String.IsNullOrEmpty(s))return false;
            const StringComparison cmp=StringComparison.OrdinalIgnoreCase;
            return s.StartsWith("TDb",cmp)||s.StartsWith("TCH",cmp)||s.StartsWith("TARCH",cmp)||
                s.StartsWith("TANGENT",cmp)||s.StartsWith("Aec",cmp);
        }
        static string Direct(Entity e){
            if(e.IsAProxy){
                var p=e as ProxyEntity;
                if(p!=null)try{return Tag(true,p.OriginalClassName,p.OriginalDxfName);}catch{}
                return "proxy:UNKNOWN";
            }
            var rx=e.GetRXClass();
            return Tag(false,rx.Name,rx.DxfName);
        }
        internal string Inspect(Entity e){
            try{
                var tag=Direct(e);
                var br=e as BlockReference;
                return tag!=null||br==null?tag:Definition(br.BlockTableRecord);
            }catch{return "unverified";}
        }
        internal string Definition(ObjectId id,int depth=0){
            string known;
            if(depth>=byDepth.Length)return "unverified";
            var definitions=byDepth[depth]??(byDepth[depth]=new Dictionary<ObjectId,string>());
            if(definitions.TryGetValue(id,out known))return known;
            definitions[id]="unverified"; // fail closed if the definition cannot be read
            try{
                var def=tx.GetObject(id,OpenMode.ForRead) as BlockTableRecord;
                if(def==null||def.IsAProxy||def.IsLayout||def.IsDependent||
                   def.IsFromExternalReference||def.IsFromOverlayReference)return "unverified";
                foreach(ObjectId child in def){
                    if(child.IsErased)continue;
                    if(--remaining<0)return "unverified";
                    var e=tx.GetObject(child,OpenMode.ForRead) as Entity;
                    if(e==null||e.OwnerId!=id)return "unverified";
                    var tag=Direct(e);
                    if(tag!=null)return definitions[id]="nested-"+tag;
                    var br=e as BlockReference;
                    if(br==null)continue;
                    tag=Definition(br.BlockTableRecord,depth+1);
                    if(tag!=null)return definitions[id]=tag;
                }
                return definitions[id]=null;
            }catch{return "unverified";}
        }
        internal static void RequireEditable(string guard,string target){
            if(guard!=null)throw new System.IO.InvalidDataException(target+
                (guard=="unverified"?" 的块定义无法完整核对。":" 含专业或代理对象 "+guard+"。")+
                "请在原专业宿主中修改，或另存并核对普通 CAD 兼容副本。");
        }
    }

    // Runs only in the host document command context. One transaction, no command strings.
    public static class EditPlan {
        static Point3d P(double[] x) { return new Point3d(x[0],x[1],0); }
        static double Rad(double d) { return d*Math.PI/180; }
        static ObjectId Layer(Transaction t,LayerTable layers,string name,bool create) {
            SymbolUtilityServices.ValidateSymbolName(name,false);
            if(!layers.Has(name)){
                if(!create)return ObjectId.Null;
                if(!layers.IsWriteEnabled)layers.UpgradeOpen();
                using(var row=new LayerTableRecord()){
                    row.Name=name;row.Color=Color.FromColorIndex(ColorMethod.ByAci,7);
                    var id=layers.Add(row);t.AddNewlyCreatedDBObject(row,true);return id;
                }
            }
            var r=(LayerTableRecord)t.GetObject(layers[name],OpenMode.ForRead);
            Codec.Require(!r.IsDependent&&!r.IsLocked&&!r.IsOff&&!r.IsFrozen,"图层不可用、锁定或隐藏　"+name);
            return r.ObjectId;
        }
        static BlockTableRecord Block(Transaction t,ObjectId id,bool inserting) {
            var b=(BlockTableRecord)t.GetObject(id,OpenMode.ForRead);
            Codec.Require(!b.IsDependent&&!b.IsFromExternalReference&&!b.IsFromOverlayReference&&!b.IsLayout&&!b.IsAnonymous&&!b.IsDynamicBlock
                &&(!inserting||!b.HasAttributeDefinitions),"不支持外参、匿名、动态图块或新插入含属性的图块。");
            return b;
        }
        static Entity Target(Transaction t,Database db,LayerTable layers,Op op,ProfessionalGuard guard) {
            ObjectId id;
            var h=new Handle(Int64.Parse(op.Handle,NumberStyles.HexNumber,CultureInfo.InvariantCulture));
            Codec.Require(db.TryGetObjectId(h,out id)&&!id.IsNull&&id.IsValid&&!id.IsErased,"找不到图元 #"+op.Handle);
            var e=t.GetObject(id,OpenMode.ForRead) as Entity;
            Codec.Require(e!=null&&e.OwnerId==SymbolUtilityServices.GetBlockModelSpaceId(db)&&e.Visible,
                "不允许修改布局、隐藏对象或块内图元 #"+op.Handle);
            ProfessionalGuard.RequireEditable(guard.Inspect(e),"图元 #"+op.Handle);
            Codec.Require(!(e is Line&&e.Linetype=="PN-AXIS"),"定位轴线须与相关构件统一调整 #"+op.Handle);
            Codec.Require(!e.HasFields,"不允许修改含字段的图元 #"+op.Handle);
            var type=e.GetRXClass().DxfName;
            Codec.Require(new[]{"LINE","LWPOLYLINE","ARC","CIRCLE","TEXT","INSERT"}.Contains(type),"此对象需在原专业工具中修改　"+type);
            Layer(t,layers,e.Layer,false);
            if(e is BlockReference) {
                var br=(BlockReference)e;Block(t,br.BlockTableRecord,false);
                Codec.Require(br.AttributeCollection.Count==0,"含属性图块请在 CAD 内编辑。");
            }
            if(op.Kind=="setText")Codec.Require(e is DBText,"只可替换普通单行文字。");
            return e;
        }
        static Entity NewEntity(Transaction t,Database db,BlockTable bt,Op o) {
            switch(o.Kind){
                case "line":return new Line(P(o.A),P(o.B));
                case "circle":return new Circle(P(o.A),Vector3d.ZAxis,o.Radius);
                case "arc":return new Arc(P(o.A),o.Radius,Rad(o.Start),Rad(o.End));
                case "polyline":
                    var pl=new Polyline(o.Points.Count);
                    for(int i=0;i<o.Points.Count;i++)pl.AddVertexAt(i,new Point2d(o.Points[i][0],o.Points[i][1]),0,0,0);
                    pl.Closed=o.Closed;return pl;
                case "text":
                    var text=new DBText();
                    text.TextStyleId=db.Textstyle;text.Position=P(o.A);text.TextString=o.Text;text.Height=o.Height;text.Rotation=Rad(o.Rotation);
                    return text;
                case "insert":
                    var refId=bt[o.Block];
                    return new BlockReference(P(o.A),refId){ScaleFactors=new Scale3d(o.Scale),Rotation=Rad(o.Rotation)};
                default:throw new InvalidOperationException("操作无法创建实体。");
            }
        }
        public static void Run(Database db,Proposal plan,string savedHash,bool apply) {
            Codec.Require(plan.Base=="NEW"||savedHash==plan.Base,"图纸在交接后已更改，请重新发起协作。");
            var modelId=SymbolUtilityServices.GetBlockModelSpaceId(db);
            Codec.Require(db.CurrentSpaceId==modelId&&db.TileMode,"请切回模型空间再执行。");
            using(var t=db.TransactionManager.StartTransaction()) {
                var model=(BlockTableRecord)t.GetObject(modelId,OpenMode.ForRead);
                if(plan.Base=="NEW"){
                    Codec.Require(db.Insunits==UnitsValue.Millimeters,"新建任务仅接受毫米单位的已保存空图。");
                    foreach(ObjectId id in model)Codec.Require(id.IsErased,"NEW 只能用于空白模型，当前图已有内容。");
                }
                var lt=(LayerTable)t.GetObject(db.LayerTableId,OpenMode.ForRead);
                var bt=(BlockTable)t.GetObject(db.BlockTableId,OpenMode.ForRead);
                var guard=new ProfessionalGuard(t);
                foreach(var o in plan.Ops) {
                    if(o.Layer!=null)Layer(t,lt,o.Layer,false);
                    if(o.Handle!=null)Target(t,db,lt,o,guard);
                    if(o.Block!=null){
                        Codec.Require(bt.Has(o.Block),"当前图没有这个块定义　"+o.Block);
                        Block(t,bt[o.Block],true);
                        ProfessionalGuard.RequireEditable(guard.Definition(bt[o.Block]),"块 "+o.Block);
                    }
                }
                if(!apply){t.Commit();return;}
                model.UpgradeOpen();
                foreach(var o in plan.Ops){
                    var layer=o.Layer==null?ObjectId.Null:Layer(t,lt,o.Layer,true);
                    if(o.Handle==null){
                        using(var item=NewEntity(t,db,bt,o)){
                            item.SetDatabaseDefaults(db);
                            if(o.Kind=="text")((DBText)item).Height=o.Height;
                            item.LayerId=layer;model.AppendEntity(item);t.AddNewlyCreatedDBObject(item,true);
                        }
                    } else {
                        var target=Target(t,db,lt,o,guard);
                        if(o.Kind=="copy"){
                            using(var copy=(Entity)target.Clone()){
                                copy.TransformBy(Matrix3d.Displacement(new Vector3d(o.A[0],o.A[1],0)));
                                model.AppendEntity(copy);t.AddNewlyCreatedDBObject(copy,true);
                            }
                        }else{
                            target.UpgradeOpen();
                            if(o.Kind=="move")target.TransformBy(Matrix3d.Displacement(new Vector3d(o.A[0],o.A[1],0)));
                            else if(o.Kind=="setLayer")target.LayerId=layer;
                            else if(o.Kind=="setText"){
                                var txt=(DBText)target;txt.TextString=o.Text;txt.AdjustAlignment(db);
                            }else throw new InvalidOperationException("未支持的原位修改。");
                        }
                    }
                }
                t.Commit();
            }
        }
    }
}
