// Import known, simple definitions from a local drawing that the operator selects.
// Never import the source model, title, text, applications, materials, or symbol tables.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace PlotNib {
    internal sealed class CourseLibrary {
        internal sealed class Slot {
            internal string Name;
            internal double Width,Depth;
            internal int Count;
        }
        internal string File,Sha;
        internal readonly Dictionary<string,Slot> Imported=new Dictionary<string,Slot>();
        internal readonly List<string> Lines=new List<string>();
        internal byte[] Manifest(){
            return Encoding.UTF8.GetBytes("图库 SHA256 "+Sha+"\r\n仅复用平面外形，未移入连接点和专业数据。\r\n"+
                String.Join("\r\n",Lines)+"\r\n");
        }
        internal string Name(string original){
            return Imported.ContainsKey(original)?"图库-"+original.Substring(3):original;
        }
    }
    internal static partial class OfficeFurniture {
        static void Match(CourseLibrary kit,BlockTable blocks,string role,double w,double d,params string[] names){
            string key="示意-"+role;
            var found=names.FirstOrDefault(n=>blocks.Has(n));
            if(found==null){
                kit.Lines.Add(role+"  保留分件示意块，图库无匹配定义");
                return;
            }
            kit.Imported.Add(key,new CourseLibrary.Slot{Name=found,Width=w,Depth=d});
            kit.Lines.Add(role+"  "+found);
        }
        internal static CourseLibrary ResolveCourse(string file){
            var path=Local(file);
            var kit=new CourseLibrary{File=path,Sha=Codec.HashFile(path)};
            using(var pin=Pin(path,kit.Sha)){
                Read(path,true,db=>{
                    using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                        var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                        Match(kit,bt,"办公桌",1400,700,"OF01-办公桌","图库-办公桌","办公桌");
                        Match(kit,bt,"办公椅",500,500,"OF02-办公椅","图库-办公椅","办公椅");
                        Match(kit,bt,"咨询桌",1700,750,"OF03-长方桌","图库-咨询桌","咨询桌");
                        Match(kit,bt,"洽谈桌",1400,750,"OF03-长方桌","图库-洽谈桌","洽谈桌");
                        Match(kit,bt,"文件柜",1500,450,"OF04-文件柜","图库-文件柜","文件柜");
                        Match(kit,bt,"储物柜",1500,450,"OF05-储物柜","图库-储物柜","储物柜");
                        Match(kit,bt,"沙发",1800,850,"OF06-双人沙发","图库-沙发","双人沙发");
                        Match(kit,bt,"蹲便器",430,650,"洁具277-蹲便器02","洁具204-蹲便器(延迟自闭)","图库-蹲便器","蹲便器");
                        Match(kit,bt,"小便器",450,400,"洁具223-小便器自闭式02","洁具220-小便器(自闭式)01","图库-小便器","小便器");
                        Match(kit,bt,"地漏",150,150,"洁具172-方形地漏","图库-地漏","地漏");
                        Match(kit,bt,"台盆",600,450,"洁具195-台上式洗脸盆4","洁具193-台上式洗脸盆2","图库-台盆","台盆");
                        Match(kit,bt,"茶水槽",1050,600,"洁具258-洗涤盆08","洁具189-洗涤盆06","图库-茶水槽","茶水槽");
                        Match(kit,bt,"会议桌",8800,1800,"图库-会议桌","长会议桌");
                        Match(kit,bt,"指北针",1400,1400,"实心指北针","图库-指北针");
                        tx.Commit();
                    }
                    return true;
                });
            }
            Need(kit.Imported.Count>0,"图中没有可复用的课设图块，请重新选库或使用分件示意。");
            return kit;
        }
        // Copy graphics only. Recreate any tagged polyline without source data.
        static Entity Outline(Entity e){
            if(e is Line){
                var l=(Line)e;return new Line(l.StartPoint,l.EndPoint);
            }
            if(e is Arc){
                var a=(Arc)e;return new Arc(a.Center,a.Normal,a.Radius,a.StartAngle,a.EndAngle);
            }
            if(e is Circle){
                var c=(Circle)e;return new Circle(c.Center,c.Normal,c.Radius);
            }
            if(e is Solid){
                var s=(Solid)e;
                return new Solid(s.GetPointAt(0),s.GetPointAt(1),s.GetPointAt(2),s.GetPointAt(3));
            }
            var src=(Polyline)e;
            Need(src.NumberOfVertices>=2&&src.NumberOfVertices<=2000,"轻量多段线顶点数不合适。");
            var dest=new Polyline(src.NumberOfVertices);
            dest.Normal=src.Normal;
            for(int i=0;i<src.NumberOfVertices;i++)
                dest.AddVertexAt(i,src.GetPoint2dAt(i),src.GetBulgeAt(i),src.GetStartWidthAt(i),src.GetEndWidthAt(i));
            dest.Closed=src.Closed;
            return dest;
        }
        static void CopySlot(Transaction tx,BlockTableRecord from,CourseLibrary.Slot slot,
                             Database dest,Transaction writer,BlockTableRecord to){
            Simple(from);
            Need(!from.IsAnonymous&&!from.IsDynamicBlock&&!from.HasAttributeDefinitions&&!from.IsDependent&&
                 !from.IsLayout&&!from.IsFromExternalReference&&!from.IsFromOverlayReference,"请使用普通静态块。");
            var parts=new List<Entity>();
            var box=new Extents3d();
            foreach(ObjectId id in from){
                Need(parts.Count<500,"图库定义过于复杂。");
                var part=tx.GetObject(id,OpenMode.ForRead) as Entity;
                Need(part!=null&&!part.IsAProxy&&!part.HasFields&&part.ExtensionDictionary.IsNull&&
                     part.GetPersistentReactorIds().Count==0&&part.Annotative!=AnnotativeStates.True,
                     "不支持代理、字段、字典、注释性或关联对象。");
                var kind=part.GetRXClass().Name;
                if(kind=="AcDbPoint")continue;
                Need((kind=="AcDbLine"||kind=="AcDbArc"||kind=="AcDbCircle"||kind=="AcDbPolyline"||
                    kind=="AcDbSolid")&&part.Visible&&part.Layer=="0"&&part.OwnerId==from.ObjectId,
                    "仅复用 0 层可见的直线、轻量多段线、圆弧、圆与二维实填。");
                using(var x=part.XData)if(x!=null){
                    var tags=x.AsArray().Where(t=>t.TypeCode==1001).Select(t=>t.Value as string).ToList();
                    Need(kind=="AcDbPolyline"&&tags.Count==1&&Eq(tags[0],"AcDbBlockRepETag"),
                        "图块成员有未识别的专业数据。");
                }
                Need((Eq(part.Linetype,"ByLayer")||Eq(part.Linetype,"ByBlock")||Eq(part.Linetype,"Continuous"))
                     &&(Eq(part.Material,"ByLayer")||Eq(part.Material,"ByBlock"))&&
                     (part.Color.IsByBlock||part.Color.IsByLayer)&&part.Transparency.IsByLayer,
                     "需先在图库副本中核对块内颜色、材质、透明度或线型。");
                parts.Add(part);
                box.AddExtents(part.GeometricExtents);
            }
            slot.Count=parts.Count;
            Need(slot.Count>0,"图库定义为空。");
            var size=box.MaxPoint-box.MinPoint;
            Need(size.X>0&&size.Y>0&&size.X<50000&&size.Y<50000&&Math.Abs(box.MinPoint.Z)<1e-6&&
                 Math.Abs(box.MaxPoint.Z)<1e-6,"请选用毫米制平面图块。");
            bool turn=size.X<size.Y&&slot.Width>slot.Depth*2;
            var rot=Matrix3d.Rotation(turn?Math.PI/2:0,Vector3d.ZAxis,Point3d.Origin);
            if(turn)box.TransformBy(rot);
            size=box.MaxPoint-box.MinPoint;
            double k=Math.Min(slot.Width/size.X,slot.Depth/size.Y);
            Need(k>.1&&k<8&&size.X*k>=slot.Width*.6&&size.Y*k>=slot.Depth*.6,
                "图块长宽比或等比缩放范围不适合已确认的家具位置。");
            var matrix=Matrix3d.Scaling(k,Point3d.Origin)*Matrix3d.Displacement(Point3d.Origin-Center(box))*rot;
            foreach(var part in parts){
                using(var copy=Outline(part)){
                    copy.TransformBy(matrix);
                    copy.SetDatabaseDefaults(dest);copy.LayerId=dest.LayerZero;
                    copy.ColorIndex=256;copy.LinetypeId=dest.ByLayerLinetype;copy.LineWeight=LineWeight.ByLayer;
                    to.AppendEntity(copy);writer.AddNewlyCreatedDBObject(copy,true);
                }
            }
        }
        internal static void CopyCourse(CourseLibrary kit,Database dest,Transaction writer,Dictionary<string,ObjectId> ids){
            using(var pin=Pin(kit.File,kit.Sha)){
                Read(kit.File,true,db=>{
                    using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                        var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                        Visible((LayerTableRecord)tx.GetObject(db.LayerZero,OpenMode.ForRead));
                        foreach(var pair in kit.Imported){
                            if(!ids.ContainsKey(pair.Key))continue;
                            var slot=pair.Value;
                            var to=(BlockTableRecord)writer.GetObject(ids[pair.Key],OpenMode.ForWrite);
                            var from=(BlockTableRecord)tx.GetObject(bt[slot.Name],OpenMode.ForRead);
                            try{CopySlot(tx,from,slot,dest,writer,to);}
                            catch(Exception e){throw new InvalidDataException("图库 "+slot.Name+" "+e.Message,e);}
                        }
                        tx.Commit();
                    }
                    return true;
                });
            }
        }
        internal static void VerifyCourse(CourseLibrary kit,Transaction tx,Database db){
            var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
            foreach(var pair in kit.Imported){
                var slot=pair.Value;
                if(slot.Count==0)continue;
                var def=(BlockTableRecord)tx.GetObject(table[kit.Name(pair.Key)],OpenMode.ForRead);
                var box=Bounds(tx,def,Matrix3d.Identity);
                var size=box.MaxPoint-box.MinPoint;
                Need(def.Cast<ObjectId>().Count()==slot.Count&&Center(box).DistanceTo(Point3d.Origin)<.01&&
                     size.X<=slot.Width+.01&&size.Y<=slot.Depth+.01,"重开后图库部件外框或成员数量不符 "+slot.Name);
            }
        }
    }
}
