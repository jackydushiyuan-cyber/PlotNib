// Convert only the known, contiguous recipes in the generated office model.
// Never infer a door or consume arbitrary geometry in an existing drawing.
using System;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace PlotNib {
    using SymbolPart = PlotNib.OfficeDraft.Shape;
    internal static class OfficeSymbols {
        const int OpenLayer = 3;
        const double Epsilon = 1e-6;

        sealed class Symbol {
            internal readonly string Name;
            internal readonly int Size;
            internal readonly Point3d Base;
            internal Symbol(string name,int size,double x,double y) {
                Name=name; Size=size; Base=new Point3d(x,y,0);
            }
        }
        static bool Near(double a,double b) { return Math.Abs(a-b)<Epsilon; }
        static bool Angle(double a,double b) { return Near(Math.IEEERemainder(a-b,2*Math.PI),0); }
        static bool Stroke(SymbolPart s,double x,double y,double u,double v) {
            return s.Layer==OpenLayer&&s.Code==1&&Near(s.X,x)&&Near(s.Y,y)&&Near(s.A,u)&&Near(s.B,v);
        }
        static bool Swing(SymbolPart s,double x,double y,double radius,int firstQuadrant) {
            return s.Layer==OpenLayer&&s.Code==4&&Near(s.X,x)&&Near(s.Y,y)&&Near(s.A,radius)&&
                Angle(s.B,firstQuadrant*Math.PI/2)&&Angle(s.C,(firstQuadrant+1)*Math.PI/2);
        }
        static Symbol Match(int slot,SymbolPart[] items,int i) {
            var s=items[i];
            if(s.Layer!=OpenLayer) return null;
            double x=s.X,y=s.Y;
            if(slot==4&&s.Code==3&&Near(s.A,125)&&i+2<items.Length&&
                Stroke(items[i+1],x-80,y,x+80,y)&&Stroke(items[i+2],x,y-80,x,y+80))
                return new Symbol("YS_250",3,x,y);
            if((slot!=0&&slot!=3)||s.Code!=1||i+1>=items.Length) return null;
            // A single door rotates about its hinge. A double door moves as one
            // assembly about the centre of its opening, never about one leaf.
            if(slot==0&&Stroke(s,x,y,x-700,y)&&Swing(items[i+1],x,y,700,2))
                return new Symbol("M1_0700",2,x,y);
            if(Near(s.A,x)) {
                bool north=s.B>y;
                int direction=north?1:-1;
                if(slot==0&&Stroke(s,x,y,x,y+direction*900)&&Swing(items[i+1],x,y,900,north?0:3))
                    return new Symbol(north?"M1_0900_N":"M1_0900_S",2,x,y);
                double r=north?750:1050;
                if(i+3<items.Length&&Stroke(s,x,y,x,y+direction*r)&&
                   Swing(items[i+1],x,y,r,north?0:3)&&
                   Stroke(items[i+2],x+2*r,y,x+2*r,y+direction*r)&&
                   Swing(items[i+3],x+2*r,y,r,north?1:2))
                    return new Symbol(north?"M2_1500":"M2_2100",4,x+r,y);
            }
            if(slot==3&&i+4<items.Length&&Near(s.B,y)&&s.A>x) {
                double w=s.A-x,mid=x+w/2;
                if(w<1500||w>2100||!Near(w/100,Math.Round(w/100))) return null;
                for(int j=1;j<4;j++)
                    if(!Stroke(items[i+j],x,y+80*j,s.A,y+80*j)) return null;
                if(Stroke(items[i+4],mid,y,mid,y+240)) return new Symbol("C1_ST",5,mid,y);
            }
            return null;
        }
        internal static int Count(int slot,SymbolPart[] items,int i) {
            var symbol=Match(slot,items,i);
            return symbol==null?0:symbol.Size;
        }
        static Entity Local(SymbolPart s,Point3d origin) {
            var start=Point3d.Origin+(s.Start-origin);
            if(s.Code==1) return new Line(start,Point3d.Origin+(s.End-origin));
            if(s.Code==3) return new Circle(start,Vector3d.ZAxis,s.A);
            if(s.Code==4) return new Arc(start,s.A,s.B,s.C);
            throw new InvalidDataException("Invalid office symbol primitive.");
        }
        internal static string Add(Database db,Transaction tx,BlockTableRecord model,ObjectId[] layers,
                                   int slot,SymbolPart[] items,int i) {
            var symbol=Match(slot,items,i);
            if(symbol==null) throw new InvalidDataException("Unknown office symbol.");
            var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
            ObjectId id;
            if(table.Has(symbol.Name)) id=table[symbol.Name];
            else {
                var definition=new BlockTableRecord{Name=symbol.Name,Origin=Point3d.Origin,Units=UnitsValue.Millimeters};
                id=table.Add(definition);
                tx.AddNewlyCreatedDBObject(definition,true);
                for(int j=0;j<symbol.Size;j++) {
                    using(var part=Local(items[i+j],symbol.Base)) {
                        part.SetDatabaseDefaults(db);
                        part.LayerId=layers[0];
                        definition.AppendEntity(part);
                        tx.AddNewlyCreatedDBObject(part,true);
                    }
                }
            }
            using(var reference=new BlockReference(symbol.Base,id)) {
                reference.SetDatabaseDefaults(db);
                reference.LayerId=layers[OpenLayer];
                var placed=model.AppendEntity(reference);
                tx.AddNewlyCreatedDBObject(reference,true);
                return placed.Handle.ToString();
            }
        }
        static bool SameMember(SymbolPart s,Entity part,Matrix3d transform) {
            if(part==null||part.IsAProxy||!part.Visible||part.Layer!="0") return false;
            if(s.Code==1) {
                var line=part as Line;
                return line!=null&&line.StartPoint.TransformBy(transform).DistanceTo(s.Start)<Epsilon&&
                    line.EndPoint.TransformBy(transform).DistanceTo(s.End)<Epsilon;
            }
            if(s.Code==3) {
                var circle=part as Circle;
                return circle!=null&&circle.Center.TransformBy(transform).DistanceTo(s.Start)<Epsilon&&
                    Near(circle.Radius,s.A)&&(circle.Normal-Vector3d.ZAxis).Length<Epsilon;
            }
            var arc=part as Arc;
            return s.Code==4&&arc!=null&&arc.Center.TransformBy(transform).DistanceTo(s.Start)<Epsilon&&
                Near(arc.Radius,s.A)&&Angle(arc.StartAngle,s.B)&&Angle(arc.EndAngle,s.C)&&
                (arc.Normal-Vector3d.ZAxis).Length<Epsilon;
        }
        internal static bool Verify(Transaction tx,Entity entity,int slot,SymbolPart[] items,int i) {
            var symbol=Match(slot,items,i);
            var br=entity as BlockReference;
            if(symbol==null||br==null||br.IsAProxy||!br.Visible||br.Layer!="A-OPEN"||
               br.Name!=symbol.Name||br.IsDynamicBlock||br.AttributeCollection.Count!=0||
               br.Position.DistanceTo(symbol.Base)>=Epsilon||!Angle(br.Rotation,0)||
               (br.Normal-Vector3d.ZAxis).Length>=Epsilon) return false;
            var scale=br.ScaleFactors;
            if(!Near(scale.X,1)||!Near(scale.Y,1)||!Near(scale.Z,1)) return false;
            var def=(BlockTableRecord)tx.GetObject(br.BlockTableRecord,OpenMode.ForRead);
            if(def.IsLayout||def.Units!=UnitsValue.Millimeters||def.Origin.DistanceTo(Point3d.Origin)>=Epsilon)
                return false;
            var ids=def.Cast<ObjectId>().ToArray();
            if(ids.Length!=symbol.Size) return false;
            var transform=br.BlockTransform;
            for(int j=0;j<ids.Length;j++)
                if(!SameMember(items[i+j],tx.GetObject(ids[j],OpenMode.ForRead) as Entity,transform))
                    return false;
            return true;
        }
    }
}
