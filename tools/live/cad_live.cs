// Compiled in a fresh directory for an isolated Core Console job. No user text
// enters the command line. Never loads a project drawing into the desktop.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Collections.Generic;
using System.Runtime.Serialization.Json;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace PlotNibLive {
    public class Operation {
        public string op,handle,block,text;
        public int lib;
        public int[] by;
    }
    public class Geometry {
        public List<double[]> before,after;
    }
    public class Change {
        public string handle,target,op,before,after;
        public Geometry geometry;
    }
    public class Proof {
        public bool ok;
        public List<Change> changes=new List<Change>();
        public int modelBefore,modelAfter;
        public bool reopened;
    }

    public class EditCommand {
        static void Need(bool ok,string reason) {
            if(!ok)throw new InvalidDataException(reason);
        }
        static string N(double d) {
            Need(Math.Abs(d)<1e10,"图元参数超出范围。");
            return d.ToString("0.######",CultureInfo.InvariantCulture);
        }
        static string Point(Point3d p) {return N(p.X)+","+N(p.Y)+","+N(p.Z);}
        static bool Plane(double z) {return Math.Abs(z)<1e-6;}

        static T Read<T>(string path,Func<Database,T> action) {
            Database old=HostApplicationServices.WorkingDatabase;
            using(var db=new Database(false,true)){
                try {
                    db.ReadDwgFile(path,FileOpenMode.OpenForReadAndReadShare,true,"");
                    db.CloseInput(true);
                    HostApplicationServices.WorkingDatabase=db;
                    Need(db.SecurityParameters==null&&
                        (db.OriginalFileVersion==DwgVersion.AC1027||db.OriginalFileVersion==DwgVersion.AC1032)&&
                        db.Insunits==UnitsValue.Millimeters,"仅支持无保护的毫米制 AC1027 或 AC1032 图纸。");
                    return action(db);
                } finally {HostApplicationServices.WorkingDatabase=old;}
            }
        }
        static string Tags(DBObject e,bool member){
            using(var data=e.XData){
                if(data==null)return "";
                var values=data.AsArray();
                var tag=values.Length>0?values[0].Value as string:null;
                var codes=String.Join(",",values.Select(x=>x.TypeCode.ToString(CultureInfo.InvariantCulture)));
                // Only previously verified non-executable metadata from the local
                // sanitary library. Copy intact and compare again after saving.
                Need(member&&((tag=="AcDbBlockRepETag"&&codes=="1001,1070,1071,1005"&&values[3].Value.ToString()=="0")||
                    (e is DBPoint&&(tag=="SANITARYDRAIN"||tag=="SANITARYFEED")&&codes=="1001,1000,1000,1040,1040")),
                    "图元含未支持的扩展数据，需使用原宿主编辑。");
                return String.Join("|",values.Select(v=>Convert.ToString(v.Value,CultureInfo.InvariantCulture)));
            }
        }
        static void Plain(DBObject e,bool member=false) {
            Need(e!=null&&!e.IsAProxy&&!e.HasFields&&e.ExtensionDictionary.IsNull&&
                 e.GetPersistentReactorIds().Count==0&&e.Annotative!=AnnotativeStates.True,
                 "不支持代理、关联、注释性、扩展字典或字段对象。");
            Tags(e,member);
        }
        static string Kind(Entity e) {
            return e.GetRXClass().DxfName;
        }
        static void Flat(Entity e) {
            if(e is Line){var a=(Line)e;Need(Plane(a.StartPoint.Z)&&Plane(a.EndPoint.Z)&&Plane(a.Thickness),"需要平面直线。");}
            else if(e is Arc){var a=(Arc)e;Need(Plane(a.Center.Z)&&a.Normal==Vector3d.ZAxis&&Plane(a.Thickness),"需要平面圆弧。");}
            else if(e is Circle){var a=(Circle)e;Need(Plane(a.Center.Z)&&a.Normal==Vector3d.ZAxis&&Plane(a.Thickness),"需要平面圆。");}
            else if(e is Polyline){var a=(Polyline)e;Need(Plane(a.Elevation)&&a.Normal==Vector3d.ZAxis&&Plane(a.Thickness),"需要平面多段线。");}
            else if(e is DBPoint){var a=(DBPoint)e;Need(Plane(a.Position.Z)&&Plane(a.Thickness),"需要平面点。");}
            else if(e.GetType()==typeof(DBText)){var a=(DBText)e;Need(Plane(a.Position.Z)&&a.Normal==Vector3d.ZAxis&&Plane(a.Thickness),"需要平面文字。");}
            else if(e.GetType()==typeof(BlockReference)){
                var a=(BlockReference)e;
                Need(Plane(a.Position.Z)&&a.Normal==Vector3d.ZAxis&&!a.IsDynamicBlock&&a.AttributeCollection.Count==0&&
                    a.ScaleFactors.X>0&&a.ScaleFactors.Y>0&&a.ScaleFactors.Z>0,"仅支持正比例普通二维块参照。");
            }else throw new InvalidDataException("不支持此类图元。");
        }
        static void Editable(Transaction tx,Entity e,bool member=false) {
            Plain(e,member);Flat(e);
            var layer=(LayerTableRecord)tx.GetObject(e.LayerId,OpenMode.ForRead);
            Need(e.Visible&&layer.IsPlottable&&!layer.IsLocked&&!layer.IsOff&&!layer.IsFrozen&&!layer.IsDependent,
                "图元或图层不可见、已锁定、已冻结或不可打印。");
        }
        static BlockTableRecord Block(Transaction tx,ObjectId id) {
            return (BlockTableRecord)tx.GetObject(id,OpenMode.ForRead);
        }
        static string Describe(Entity e) {
            var a=new StringBuilder();
            a.Append(Kind(e)).Append("|").Append(e.Layer).Append("|").Append(e.Linetype).Append("|")
                .Append(e.ColorIndex).Append("|").Append(e.LineWeight).Append("|").Append(e.Visible).Append("|");
            if(e is Line){
                var c=(Line)e;a.Append(Point(c.StartPoint)).Append("/").Append(Point(c.EndPoint));
            }else if(e is Circle){
                var c=(Circle)e;a.Append(Point(c.Center)).Append("/").Append(N(c.Radius));
            }else if(e is Arc){
                var c=(Arc)e;a.Append(Point(c.Center)).Append("/").Append(N(c.Radius)).Append("/")
                    .Append(N(c.StartAngle)).Append("/").Append(N(c.EndAngle));
            }else if(e is DBPoint)a.Append(Point(((DBPoint)e).Position));
            else if(e is Polyline){
                var c=(Polyline)e;a.Append(c.Closed);
                Need(c.NumberOfVertices<=20000,"多段线顶点过多。");
                for(int j=0;j<c.NumberOfVertices;j++){
                    a.Append("|").Append(Point(c.GetPoint3dAt(j))).Append("/").Append(N(c.GetBulgeAt(j)))
                        .Append("/").Append(N(c.GetStartWidthAt(j))).Append("/").Append(N(c.GetEndWidthAt(j)));
                }
            }else if(e is BlockReference){
                var b=(BlockReference)e;
                a.Append(b.Name).Append("/").Append(Point(b.Position)).Append("/").Append(N(b.Rotation)).Append("/")
                    .Append(N(b.ScaleFactors.X)).Append("/").Append(N(b.ScaleFactors.Y)).Append("/").Append(N(b.ScaleFactors.Z));
            }else if(e is DBText){
                var t=(DBText)e;a.Append(t.TextString).Append("/").Append(N(t.Height)).Append("/")
                    .Append(N(t.Rotation)).Append("/").Append(Point(t.IsDefaultAlignment?t.Position:t.AlignmentPoint));
            }else if(e is Dimension){
                // Measurement can request regeneration and a write lock. Never touch
                // the unselected dimension; read the definition points directly.
                var d=(Dimension)e;a.Append(d.DimensionText).Append("/").Append(d.GetRXClass().Name);
                if(d is RotatedDimension){
                    var r=(RotatedDimension)d;
                    a.Append(Point(r.XLine1Point)).Append(Point(r.XLine2Point)).Append(Point(r.DimLinePoint)).Append(N(r.Rotation));
                }else if(d is AlignedDimension){
                    var r=(AlignedDimension)d;
                    a.Append(Point(r.XLine1Point)).Append(Point(r.XLine2Point)).Append(Point(r.DimLinePoint));
                }
            }
            return a.ToString();
        }
        static string Definition(Transaction tx,BlockTableRecord def) {
            Plain(def);
            Need(!def.IsDynamicBlock&&!def.IsAnonymous&&!def.IsLayout&&!def.IsFromExternalReference&&
                 !def.IsFromOverlayReference&&!def.HasAttributeDefinitions&&!def.IsDependent&&Plane(def.Origin.Z)&&
                 (def.Units==UnitsValue.Millimeters||def.Units==UnitsValue.Undefined),"只接受普通静态、无属性、非外参的毫米或无单位块。");
            var parts=new List<string>{def.Name,Point(def.Origin),def.Units.ToString()};
            foreach(ObjectId id in def){
                var e=tx.GetObject(id,OpenMode.ForRead) as Entity;
                Need(e!=null&&parts.Count<2000&&e.Layer=="0"&&
                    (e is Line||e is Circle||e is Arc||e is Polyline||e is DBPoint),
                    "仅支持 0 层基础线弧、圆、点和轻量多段线组成的非嵌套图块。");
                Editable(tx,e,true);
                parts.Add(Describe(e)+"|"+Tags(e,true));
            }
            Need(parts.Count>3,"不能使用空图块。");
            return string.Join("\n",parts);
        }
        static ObjectId GetDefinition(Database db,string name,out string signature) {
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                var blocks=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                ObjectId id=blocks.Has(name)?blocks[name]:ObjectId.Null;
                signature=id.IsNull?null:Definition(tx,Block(tx,id));
                tx.Commit();
                return id;
            }
        }
        static Dictionary<string,string> Import(Database db,Operation[] plan,string dir) {
            var defs=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var group in plan.Where(x=>x.op=="replaceBlock").GroupBy(x=>x.lib)){
                Need(group.Key>=0&&group.Key<32,"图库编号超出范围。");
                Read(Path.Combine(dir,"library"+group.Key+".dwg"),lib=>{
                    foreach(string name in group.Select(x=>x.block).Distinct()){
                        string source,target;
                        var id=GetDefinition(lib,name,out source);
                        Need(!id.IsNull,"图库中没有所选图块。");
                        if(GetDefinition(db,name,out target).IsNull){
                            using(var map=new IdMapping()){
                                lib.WblockCloneObjects(new ObjectIdCollection(new[]{id}),db.BlockTableId,map,
                                    DuplicateRecordCloning.Ignore,false);
                                Need(map[id].IsCloned,"无法导入新定义。");
                            }
                            GetDefinition(db,name,out target);
                        }
                        Need(source==target,"同名图块定义有差异，拒绝覆盖或误用。");
                        defs[name]=source;
                    }
                    return true;
                });
            }
            return defs;
        }

        static Dictionary<string,string> Inventory(Database db) {
            Need(db.Handseed.Value<1000000,"图纸对象数量超过轻量审核上限。");
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                var all=new Dictionary<string,string>();
                var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                foreach(ObjectId id in table){
                    var b=Block(tx,id);
                    Need(!b.IsFromExternalReference&&!b.IsFromOverlayReference,"含外参图纸请在专业宿主内编辑。");
                    foreach(ObjectId member in b){
                        var e=(Entity)tx.GetObject(member,OpenMode.ForRead);
                        Need(!e.IsAProxy&&e.GetRXClass().Name.StartsWith("AcDb",StringComparison.Ordinal),
                             "图纸含代理或专业图元，请用原宿主编辑。");
                        if(id==SymbolUtilityServices.GetBlockModelSpaceId(db)){
                            all.Add(e.Handle.ToString(),Describe(e));
                        }
                    }
                }
                tx.Commit();
                return all;
            }
        }

        // Approximate only for the browser. All replacements and comparisons use native geometry.
        static void Trace(List<double[]> output,Entity e,Matrix3d m){
            if(output.Count>=600)return;
            var c=e as Curve;
            if(c==null){
                if(!(e is DBText))return;
                var ext=e.GeometricExtents;
                var a=ext.MinPoint;var b=ext.MaxPoint;
                output.Add(new[]{a.X,a.Y,b.X,a.Y});output.Add(new[]{b.X,a.Y,b.X,b.Y});
                output.Add(new[]{b.X,b.Y,a.X,b.Y});output.Add(new[]{a.X,b.Y,a.X,a.Y});
                return;
            }
            var poly=e as Polyline;
            int parts=poly==null?1:poly.NumberOfVertices-(poly.Closed?0:1);
            for(int i=0;i<parts&&output.Count<600;i++){
                double start=poly==null?c.StartParam:i,end=poly==null?c.EndParam:i+1;
                int count=poly!=null?(Math.Abs(poly.GetBulgeAt(i))>1e-7?10:1):e is Line?1:e is Circle?36:18;
                var p=c.GetPointAtParameter(start).TransformBy(m);
                for(int j=1;j<=count&&output.Count<600;j++){
                    var q=c.GetPointAtParameter(j==count?end:start+(end-start)*j/count).TransformBy(m);
                    output.Add(new[]{Math.Round(p.X,4),Math.Round(p.Y,4),Math.Round(q.X,4),Math.Round(q.Y,4)});
                    p=q;
                }
            }
        }
        static List<double[]> Lines(Transaction tx,Entity e){
            var output=new List<double[]>();
            if(e is BlockReference){
                var b=(BlockReference)e;
                foreach(ObjectId id in Block(tx,b.BlockTableRecord)){
                    Trace(output,(Entity)tx.GetObject(id,OpenMode.ForRead),b.BlockTransform);
                }
            }else Trace(output,e,Matrix3d.Identity);
            return output;
        }

        static Point3d Center(Entity e){
            var bounds=e.GeometricExtents;
            var p=bounds.MinPoint;var q=bounds.MaxPoint;
            return new Point3d((p.X+q.X)/2,(p.Y+q.Y)/2,0);
        }
        static string Label(Entity e){
            if(e is DBText)return ((DBText)e).TextString;
            var p=Center(e);
            return (e is BlockReference?((BlockReference)e).Name:Kind(e))+" · "+
                Math.Round(p.X,2).ToString(CultureInfo.InvariantCulture)+", "+
                Math.Round(p.Y,2).ToString(CultureInfo.InvariantCulture);
        }
        static Entity Select(Database db,Transaction tx,string handle) {
            ObjectId id;
            var h=new Handle(long.Parse(handle,NumberStyles.HexNumber,CultureInfo.InvariantCulture));
            Need(db.TryGetObjectId(h,out id)&&id.IsValid&&!id.IsErased,"无法找到指定图元 #"+handle);
            var e=tx.GetObject(id,OpenMode.ForRead) as Entity;
            Need(e!=null&&e.OwnerId==SymbolUtilityServices.GetBlockModelSpaceId(db)&&
                 (e is BlockReference||e is Line||e is Polyline||e is Arc||e is Circle||e is DBText),
                 "仅能修改模型空间的普通二维几何、文字或静态图块。");
            Editable(tx,e);
            if(e is BlockReference)Definition(tx,Block(tx,((BlockReference)e).BlockTableRecord));
            return e;
        }
        static Change RunOne(Database db,Transaction tx,Operation op){
            var e=Select(db,tx,op.handle);
            var change=new Change{handle=op.handle,op=op.op,before=Label(e),geometry=new Geometry{before=Lines(tx,e)}};
            var layer=e.Layer;
            if(op.op=="copy"){
                var owner=(BlockTableRecord)tx.GetObject(e.OwnerId,OpenMode.ForWrite);
                var clone=(Entity)e.Clone();
                owner.AppendEntity(clone);tx.AddNewlyCreatedDBObject(clone,true);e=clone;
            }else e=(Entity)tx.GetObject(e.ObjectId,OpenMode.ForWrite);
            if(op.op=="move"||op.op=="copy"){
                var old=Center(e);
                var v=new Vector3d(op.by[0],op.by[1],0);
                e.TransformBy(Matrix3d.Displacement(v));
                Need((old+v).DistanceTo(Center(e))<1e-5,"位移核对失败。");
            }else if(op.op=="replaceBlock"){
                var b=e as BlockReference;
                Need(b!=null&&b.Name!=op.block,"仅可换用另一种静态块。");
                var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                var center=Center(b);var before=b.ScaleFactors;double angle=b.Rotation;
                b.BlockTableRecord=table[op.block];
                b.Position+=center-Center(b);
                Need((center-Center(b)).Length<1e-5&&before.Equals(b.ScaleFactors)&&angle==b.Rotation&&
                      b.Name==op.block,"图块中心、方向、缩放或名称核对失败。");
            }else if(op.op=="setText"){
                var t=e as DBText;
                Need(t!=null&&t.TextString!=op.text,"仅能修改内容不同的普通单行文字。");
                t.TextString=op.text;t.AdjustAlignment(db);
                Need(t.TextString==op.text,"文字内容写入不完整。");
            }else throw new InvalidDataException("未知操作。");
            Need(e.Layer==layer,"图层不应改变。");
            change.target=e.Handle.ToString();
            change.after=Label(e);
            change.geometry.after=Lines(tx,e);
            return change;
        }
        static void CheckChanges(Dictionary<string,string> start,Dictionary<string,string> end,Proof proof){
            var targets=new HashSet<string>();
            int copies=0;
            foreach(var c in proof.changes){
                Need(targets.Add(c.target)&&end.ContainsKey(c.target)&&start.ContainsKey(c.handle),"编辑目标丢失或重复。");
                if(c.op=="copy"){
                    Need(!start.ContainsKey(c.target),"副本图元编号冲突。");copies++;
                }else Need(c.handle==c.target&&start[c.handle]!=end[c.target],"没有完成指定修改。");
            }
            Need(start.Count+copies==end.Count&&start.All(p=>targets.Contains(p.Key)||
                 (end.ContainsKey(p.Key)&&end[p.Key]==p.Value)),"存在清单之外的模型空间变更。");
        }

        [CommandMethod("PLOTNIBLIVEEDIT",CommandFlags.Modal)]
        public static void Run(){
            string dir=Path.GetDirectoryName(typeof(EditCommand).Assembly.Location);
            string host=Path.Combine(dir,"host.dwg");
            if(!String.Equals(host,HostApplicationServices.WorkingDatabase.Filename,StringComparison.OrdinalIgnoreCase))return;
            try{
                Operation[] plan;
                using(var f=File.OpenRead(Path.Combine(dir,"plan.json")))
                    plan=(Operation[])new DataContractJsonSerializer(typeof(Operation[])).ReadObject(f);
                Need(plan.Length>0&&plan.Length<=500,"试改项数量不合适。");
                var proof=new Proof();var path=Path.Combine(dir,"output.dwg");
                Dictionary<string,string> defs=null;
                var written=Read(Path.Combine(dir,"input.dwg"),db=>{
                    var original=Inventory(db);proof.modelBefore=original.Count;
                    Need(plan.All(op=>original.ContainsKey(op.handle)),"图元已失效或不在模型空间。");
                    defs=Import(db,plan,dir);
                    using(var tx=db.TransactionManager.StartTransaction()){
                        foreach(var op in plan)proof.changes.Add(RunOne(db,tx,op));
                        tx.Commit();
                    }
                    var now=Inventory(db);CheckChanges(original,now,proof);
                    db.SaveAs(path,db.OriginalFileVersion);
                    return now;
                });
                Read(path,db=>{
                    var reopened=Inventory(db);
                    Need(written.Count==reopened.Count&&written.All(p=>reopened.ContainsKey(p.Key)&&
                         reopened[p.Key]==p.Value),"重开后模型空间核对失败。");
                    foreach(var def in defs){
                        string sig;
                        GetDefinition(db,def.Key,out sig);
                        Need(sig==def.Value,"重开后图块定义发生变化。");
                    }
                    proof.modelAfter=reopened.Count;
                    using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                        foreach(var c in proof.changes){
                            var e=Select(db,tx,c.target);
                            Need(Label(e)==c.after,"重开后目标核对失败。");
                            c.geometry.after=Lines(tx,e);
                        }
                        tx.Commit();
                    }
                    return true;
                });
                proof.reopened=true;proof.ok=true;
                using(var f=File.Open(Path.Combine(dir,"result.json"),FileMode.CreateNew,FileAccess.Write)){
                    new DataContractJsonSerializer(typeof(Proof),new DataContractJsonSerializerSettings{MaxItemsInObjectGraph=5000000}).WriteObject(f,proof);
                }
            }catch(System.Exception e){
                string reason=e is InvalidDataException?e.Message:
                    e is Autodesk.AutoCAD.Runtime.Exception?"AutoCAD 未完成操作："+((Autodesk.AutoCAD.Runtime.Exception)e).ErrorStatus:
                    "CAD 副本生成失败，请检查图元、图库与可用磁盘空间。";
                File.WriteAllText(Path.Combine(dir,"error.txt"),reason,Encoding.UTF8);
            }
        }
    }
}
