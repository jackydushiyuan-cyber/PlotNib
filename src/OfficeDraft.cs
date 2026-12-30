// The only drawing input is a finite choice of dimensions and design variants. No template,
// script execution, active document or external drawing is needed for generation.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadColor=Autodesk.AutoCAD.Colors.Color;
using CadColorMethod=Autodesk.AutoCAD.Colors.ColorMethod;

namespace PlotNib {
    public sealed class OfficeDraftSheet {
        public string File, FirstHandle, EditHandle, Sha256;
        public int EntityCount, WindowCount;
        internal string[] DoorHandles;
    }
    public sealed class OfficeDraftResult {
        public string[] Files;
        public string PlanAxis, FrontAxis, PlanHandle, FrontHandle;
        public int WindowWidth, FloorHeight, Setback, EntityCount, Matches;
        public int Entry, Canopy;
        public bool Paired;
        public OfficeDraftSheet[] Sheets;
    }

    public static class OfficeDraft {
        static readonly string[] Names={"plan.dwg","section.dwg","front.dwg","stair.dwg","roof.dwg"};
        static readonly string[] Layers={"0","A-CUT","A-EDGE","A-OPEN","A-GRID","A-NOTE","A-ITEM"};
        static readonly string[] Blocks={"C1","C1_E"};
        const string Resource="PlotNib.OfficeData";
        static void Require(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
        static void Check(bool ok){Require(ok,"内置办公楼几何数据不完整或版本不符，请重新构建插件。");}

        public static bool Valid(int windowWidth,int floorHeight,int setback){
            return windowWidth>=1500&&windowWidth<=2100&&windowWidth%100==0&&
                (floorHeight==3360||floorHeight==3600||floorHeight==3840)&&
                setback>=900&&setback<=1800&&setback%100==0;
        }

        // Fixed records shared with tests/office/pack.py. There is deliberately no
        // generic command, path, DXF property or object type in this small format.
        internal sealed class Shape {
            internal int Code,Layer,Block;
            internal double X,Y,A,B,C;
            internal string Label;
            internal Point3d Start {get{return new Point3d(X,Y,0);}}
            internal Point3d End {get{return new Point3d(A,B,0);}}
            internal Point2d Corner(int i){
                return new Point2d(i==0||i==3?X:A,i<2?Y:B);
            }
        }
        sealed class Sheet {
            internal int Slot,Edit;
            internal Shape[] Members,Model;
            internal string Block {get{return Slot==0?Blocks[0]:Slot==2?Blocks[1]:null;}}
        }
        sealed class Data {
            internal byte[] Colors=new byte[Layers.Length],Weights=new byte[Layers.Length];
            internal Sheet[] Views=new Sheet[Names.Length];
        }

        static double Number(BinaryReader reader){
            double value=reader.ReadDouble();Check(Math.Abs(value)<100000);return value;
        }
        static Shape Primitive(BinaryReader reader){
            var s=new Shape{Code=reader.ReadByte(),Layer=reader.ReadByte()};
            Check(s.Code>=1&&s.Code<=6&&s.Layer<Layers.Length);
            s.X=Number(reader);s.Y=Number(reader);
            if(s.Code==6){s.Block=reader.ReadByte();Check(s.Block<Blocks.Length);return s;}
            s.A=Number(reader);
            if(s.Code!=3)s.B=Number(reader);
            if(s.Code==4)s.C=Number(reader);
            if(s.Code==1)Check(s.Start.DistanceTo(s.End)>0);
            if(s.Code==2)Check(s.X<s.A&&s.Y<s.B);
            if(s.Code>=3)Check(s.A>0);
            if(s.Code==5){
                int n=reader.ReadByte();Check(n>=1&&n<=96);
                var raw=reader.ReadBytes(n);
                Check(raw.Length==n&&raw.All(v=>(v>='0'&&v<='9')||(v>='A'&&v<='Z')||
                    (v>='a'&&v<='z')||" .,+%()/_-".IndexOf((char)v)>=0));
                s.Label=Encoding.ASCII.GetString(raw);
            }
            return s;
        }
        static Shape[] Group(BinaryReader reader,Shape[] table,int max){
            int count=reader.ReadUInt16();Check(count<=max);
            var items=new Shape[count];
            for(int i=0;i<count;i++){
                int id=reader.ReadUInt16();Check(id<table.Length);items[i]=table[id];
            }
            return items;
        }
        static Data Read(int windowWidth,int floorHeight,int setback,int entry,int canopy,bool paired){
            var data=new Data();
            // Index 4 is the original office family. Only choose among embedded resources.
            int index=(entry+1)*4+(canopy==4200?2:0)+(paired?1:0);
            string resource=index==4?Resource:"PlotNib.Concept"+index.ToString(CultureInfo.InvariantCulture);
            using(var stream=typeof(OfficeDraft).Assembly.GetManifestResourceStream(resource)){
                Require(stream!=null&&stream.Length<=262144,"缺少内置办公楼资源，请使用完整构建。");
                using(var gz=new GZipStream(stream,CompressionMode.Decompress))
                using(var bin=new BinaryReader(gz)){
                    Check(bin.ReadBytes(5).SequenceEqual(new byte[]{68,84,79,70,2}));
                    for(int i=1;i<Layers.Length;i++){
                        data.Colors[i]=bin.ReadByte();data.Weights[i]=bin.ReadByte();
                        Check(data.Colors[i]>0&&data.Weights[i]<=211);
                    }
                    int n=bin.ReadUInt16();Check(n>0&&n<=10000);
                    var shapes=new Shape[n];
                    for(int i=0;i<n;i++)shapes[i]=Primitive(bin);
                    n=bin.ReadUInt16();Check(n>0&&n<=1050);
                    var views=new Sheet[n];
                    for(int i=0;i<n;i++){
                        var s=new Sheet{Slot=bin.ReadByte(),Edit=bin.ReadUInt16()};
                        Check(s.Slot<Names.Length);
                        s.Members=Group(bin,shapes,32);s.Model=Group(bin,shapes,1024);
                        Check(s.Edit<s.Model.Length&&s.Model[s.Edit].Code==1&&s.Model[s.Edit].Layer==6);
                        Check((s.Block==null)==(s.Members.Length==0)&&s.Members.All(v=>v.Layer==0&&v.Code<=2));
                        Check(s.Model.All(v=>v.Layer>0&&(v.Code!=6||Blocks[v.Block]==s.Block)));
                        ReadDimensions(bin,s);
                        views[i]=s;
                    }
                    Check(bin.ReadUInt16()==210);
                    var keys=new HashSet<int>();
                    for(int i=0;i<210;i++){
                        int w=bin.ReadUInt16(),h=bin.ReadUInt16(),d=bin.ReadUInt16();
                        Check(Valid(w,h,d)&&keys.Add(((w/100)*4000+h)*20+d/100));
                        for(int j=0;j<Names.Length;j++){
                            int id=bin.ReadUInt16();
                            Check(id<views.Length&&views[id].Slot==j);
                            if(w==windowWidth&&h==floorHeight&&d==setback)data.Views[j]=views[id];
                        }
                    }
                    Check(gz.ReadByte()==-1&&data.Views.All(v=>v!=null));
                }
            }
            // Detect swapped resources before writing even the first temporary DWG.
            // The independent DWG re-open then checks every entity against this geometry.
            int center=14400+entry*4800;
            var ground=data.Views[0].Model;
            var front=data.Views[2].Model;
            foreach(int x in new[]{center-1050,center+1050})
                Check(ground.Count(v=>v.Code==1&&v.Layer==3&&Near(v.X,x)&&Near(v.A,x)&&
                    Near(v.Y,setback)&&Near(v.B,setback-1050))==1);
            Check(front.Count(v=>v.Code==2&&v.Layer==3&&Near(v.X,center-1050)&&Near(v.A,center+1050)&&
                Near(v.Y,0)&&Near(v.B,2700))==1);
            Check(front.Count(v=>v.Code==2&&v.Layer==2&&Near(v.X,center-canopy/2)&&Near(v.A,center+canopy/2)&&
                Near(v.Y,2760)&&Near(v.B,2960))==1);
            // The first pair has no downpipe between the two openings in any variant.
            for(int level=1;level<5;level++)
                foreach(int y in new[]{level*floorHeight+900,level*floorHeight+2700})
                    Check(front.Count(v=>v.Code==1&&v.Layer==2&&Near(v.X,2400+windowWidth/2)&&
                        Near(v.A,7200-windowWidth/2)&&Near(v.Y,y)&&Near(v.B,y))==(paired?1:0));
            return data;
        }

        // The resource carries both the preview strokes and their measured chains.
        // Keep the original MOVE target by identity, never by its shifted index.
        static void ReadDimensions(BinaryReader bin,Sheet sheet){
            var output=new List<Shape>();
            int next=0,edit=-1,count=bin.ReadUInt16();
            Check(count>=1&&count<=32);
            for(int k=0;k<count;k++){
                int first=bin.ReadUInt16(),stop=bin.ReadUInt16(),n=bin.ReadByte(),direction=bin.ReadByte();
                Check(first>=next&&stop<=sheet.Model.Length&&n>=2&&n<=64&&stop-first==3*n&&direction<=1);
                double origin=Number(bin),row=Number(bin),height=Number(bin);
                Check(!Near(origin,row)&&height>=100&&height<=500);
                for(;next<first;next++){
                    if(next==sheet.Edit)edit=output.Count;
                    output.Add(sheet.Model[next]);
                }
                for(;next<stop;next++)Check(sheet.Model[next].Layer==5&&next!=sheet.Edit);
                double left=Number(bin);
                for(int j=1;j<n;j++){
                    double right=Number(bin);
                    var label=sheet.Model[stop-n+j];
                    Check(right>left&&label.Code==5&&Near(label.A,height)&&
                        label.Label==(right-left).ToString(CultureInfo.InvariantCulture));
                    output.Add(new Shape{Code=7,Layer=5,X=left,Y=origin,A=right,B=row,C=height,Block=direction});
                    left=right;
                }
            }
            for(;next<sheet.Model.Length;next++){
                if(next==sheet.Edit)edit=output.Count;
                output.Add(sheet.Model[next]);
            }
            Check(edit>=0);
            sheet.Edit=edit;sheet.Model=output.ToArray();
        }
        static Point3d DimPoint(Shape s,double along,double across){
            return s.Block==1?new Point3d(across,along,0):new Point3d(along,across,0);
        }
        static string StyleName(Shape s){return "PN-MM-"+s.C.ToString(CultureInfo.InvariantCulture);}
        static void DrawingStyles(Database db,Transaction tx,Sheet sheet){
            var styles=(DimStyleTable)tx.GetObject(db.DimStyleTableId,OpenMode.ForWrite);
            foreach(var s in sheet.Model.Where(v=>v.Code==7).GroupBy(StyleName).Select(g=>g.First())){
                using(var rec=new DimStyleTableRecord()){
                    rec.Name=StyleName(s);rec.Dimtxsty=db.Textstyle;
                    rec.Dimscale=1;rec.Dimtxt=s.C;rec.Dimgap=95;rec.Dimdec=0;
                    rec.Dimtad=1;rec.Dimtih=false;rec.Dimtoh=false;
                    rec.Dimexe=100;rec.Dimexo=120;rec.Dimdle=60;
                    rec.Dimtsz=100;rec.Dimasz=100;rec.Dimtmove=1;
                    var id=styles.Add(rec);tx.AddNewlyCreatedDBObject(rec,true);
                    if(s.C==215)db.Dimstyle=id;
                }
            }
            if(!sheet.Model.Any(v=>v.Layer==4&&v.Code==1))return;
            var lines=(LinetypeTable)tx.GetObject(db.LinetypeTableId,OpenMode.ForWrite);
            using(var axis=new LinetypeTableRecord()){
                axis.Name="PN-AXIS";axis.AsciiDescription="Center line";
                axis.NumDashes=4;axis.PatternLength=2400;
                axis.SetDashLengthAt(0,1800);axis.SetDashLengthAt(1,-200);
                axis.SetDashLengthAt(2,200);axis.SetDashLengthAt(3,-200);
                lines.Add(axis);tx.AddNewlyCreatedDBObject(axis,true);
            }
        }
        static Entity Make(Shape s,ObjectId block){
            switch(s.Code){
                case 1:return new Line(s.Start,s.End);
                case 2:
                    var p=new Polyline(4);
                    for(int i=0;i<4;i++)p.AddVertexAt(i,s.Corner(i),0,0,0);
                    p.Closed=true;return p;
                case 3:return new Circle(s.Start,Vector3d.ZAxis,s.A);
                case 4:return new Arc(s.Start,s.A,s.B,s.C);
                case 5:return new DBText();
                case 6:return new BlockReference(s.Start,block);
                case 7:return new RotatedDimension();
                default:throw new InvalidDataException("不支持的教学图元。");
            }
        }
        static string Add(Database db,Transaction tx,BlockTableRecord owner,ObjectId[] layers,ObjectId block,Shape s){
            using(var e=Make(s,block)){
                e.SetDatabaseDefaults(db);
                e.LayerId=layers[s.Layer];
                if(s.Code==1&&s.Layer==4)e.Linetype="PN-AXIS";
                var dim=e as RotatedDimension;
                if(dim!=null){
                    var styles=(DimStyleTable)tx.GetObject(db.DimStyleTableId,OpenMode.ForRead);
                    dim.DimensionStyle=styles[StyleName(s)];
                    dim.Rotation=s.Block==1?Math.PI/2:0;
                    dim.XLine1Point=DimPoint(s,s.X,s.Y);dim.XLine2Point=DimPoint(s,s.A,s.Y);
                    dim.DimLinePoint=DimPoint(s,(s.X+s.A)/2,s.B);
                    dim.DimensionText="";
                }
                var text=e as DBText;
                if(text!=null){
                    text.TextStyleId=db.Textstyle;text.TextString=s.Label;
                    text.Height=s.A;text.Rotation=s.B;
                    text.HorizontalMode=TextHorizontalMode.TextCenter;
                    text.VerticalMode=TextVerticalMode.TextVerticalMid;
                    text.Position=s.Start;text.AlignmentPoint=s.Start;
                }
                var id=owner.AppendEntity(e);
                tx.AddNewlyCreatedDBObject(e,true);
                if(text!=null)text.AdjustAlignment(db);
                if(dim!=null)dim.RecomputeDimensionBlock(true);
                return id.Handle.ToString();
            }
        }
        internal static void View(Database db,Transaction tx){
            db.UpdateExt(true);
            var a=db.Extmin;var b=db.Extmax;
            Check(b.X>a.X&&b.Y>a.Y&&b.X-a.X<100000&&b.Y-a.Y<100000);
            var table=(ViewportTable)tx.GetObject(db.ViewportTableId,OpenMode.ForRead);
            var v=(ViewportTableRecord)tx.GetObject(table["*Active"],OpenMode.ForWrite);
            double aspect=v.Width/v.Height;
            if(!(aspect>0.25&&aspect<5))aspect=1.5;
            v.ViewDirection=Vector3d.ZAxis;v.Target=Point3d.Origin;
            v.CenterPoint=new Point2d((a.X+b.X)/2,(a.Y+b.Y)/2);
            double height=1.12*Math.Max(b.Y-a.Y,(b.X-a.X)/aspect);
            v.Height=height;v.Width=aspect*height;
        }
        internal static bool SelectFont(Database db,Transaction tx,string stockDirectory){
            // Reference the stock SHX by filename, never a machine-specific path.
            // With a minimal host installation keep its original Standard style.
            const string name="simplex.shx";
            if(String.IsNullOrEmpty(stockDirectory)||!File.Exists(Path.Combine(stockDirectory,name)))return false;
            var style=(TextStyleTableRecord)tx.GetObject(db.Textstyle,OpenMode.ForWrite);
            style.FileName=name;
            return true;
        }
        static string[] Write(Data data,Sheet sheet,string path){
            var handles=new string[sheet.Model.Length];
            using(var db=new Database(true,true)){
                db.Insunits=UnitsValue.Millimeters;
                db.Measurement=MeasurementValue.Metric;
                db.TileMode=true;
                using(var tx=db.TransactionManager.StartTransaction()){
                    var lt=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForWrite);
                    var layers=new ObjectId[Layers.Length];layers[0]=lt["0"];
                    foreach(int slot in sheet.Model.Select(v=>v.Layer).Distinct().OrderBy(i=>i)){
                        var layer=new LayerTableRecord{Name=Layers[slot],
                            Color=CadColor.FromColorIndex(CadColorMethod.ByAci,data.Colors[slot]),
                            LineWeight=(LineWeight)data.Weights[slot]};
                        layers[slot]=lt.Add(layer);tx.AddNewlyCreatedDBObject(layer,true);
                    }
                    var block=ObjectId.Null;
                    if(sheet.Block!=null){
                        var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
                        var def=new BlockTableRecord{Name=sheet.Block,Origin=Point3d.Origin};
                        block=bt.Add(def);tx.AddNewlyCreatedDBObject(def,true);
                        foreach(var member in sheet.Members)Add(db,tx,def,layers,ObjectId.Null,member);
                    }
                    var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
                    // AdjustAlignment needs this side database to be current. Otherwise
                    // the insertion point stays at the centre mark even after reopening.
                    var previous=HostApplicationServices.WorkingDatabase;
                    try{
                        HostApplicationServices.WorkingDatabase=db;
                        string install=Path.GetDirectoryName(typeof(Database).Assembly.Location);
                        SelectFont(db,tx,String.IsNullOrEmpty(install)?null:Path.Combine(install,"Fonts"));
                        DrawingStyles(db,tx,sheet);
                        for(int i=0;i<sheet.Model.Length;){
                            int size=OfficeSymbols.Count(sheet.Slot,sheet.Model,i);
                            if(size==0){handles[i]=Add(db,tx,model,layers,block,sheet.Model[i]);i++;continue;}
                            handles[i]=OfficeSymbols.Add(db,tx,model,layers,sheet.Slot,sheet.Model,i);
                            i+=size;
                        }
                    }finally{
                        HostApplicationServices.WorkingDatabase=previous;
                    }
                    tx.Commit();
                }
                using(var tx=db.TransactionManager.StartTransaction()){View(db,tx);tx.Commit();}
                db.SaveAs(path,DwgVersion.Current);
            }
            return handles;
        }

        static bool Near(double a,double b){return Math.Abs(a-b)<1e-5;}
        static bool Angle(double a,double b){return Near(Math.IEEERemainder(a-b,2*Math.PI),0);}
        static bool Centered(DBText text,Point3d point,bool simplex){
            // An unadjusted centre-justified string can still contain the
            // alignment point at a corner. Check its actual visible extents.
            var ext=text.GeometricExtents;
            var a=ext.MinPoint;var b=ext.MaxPoint;
            // The slash in the fixed SIMPLEX subtitles extends below the baseline.
            // Its ink centre is 1/14 em lower, while the anchor stays unchanged.
            double drop=simplex&&text.TextString.Contains("/")?text.Height/14:0;
            return a.X<b.X&&a.Y<b.Y&&Math.Abs((a.X+b.X)/2-point.X)<=1&&
                Math.Abs((a.Y+b.Y)/2-point.Y+drop)<=1;
        }
        static bool VerifyShape(Shape s,Entity e,bool simplex=false){
            if(e==null||e.IsAProxy||!e.Visible||e.Layer!=Layers[s.Layer])return false;
            switch(s.Code){
                case 1:
                    var line=e as Line;
                    return line!=null&&(s.Layer!=4||line.Linetype=="PN-AXIS")&&line.StartPoint.DistanceTo(s.Start)<1e-5&&line.EndPoint.DistanceTo(s.End)<1e-5;
                case 2:
                    var box=e as Polyline;
                    if(box==null||!box.Closed||box.NumberOfVertices!=4)return false;
                    for(int i=0;i<4;i++)if(box.GetPoint2dAt(i).GetDistanceTo(s.Corner(i))>=1e-5||box.GetBulgeAt(i)!=0)return false;
                    return true;
                case 3:
                    var circle=e as Circle;
                    return circle!=null&&circle.Center.DistanceTo(s.Start)<1e-5&&Near(circle.Radius,s.A);
                case 4:
                    var arc=e as Arc;
                    return arc!=null&&arc.Center.DistanceTo(s.Start)<1e-5&&Near(arc.Radius,s.A)&&
                        Angle(arc.StartAngle,s.B)&&Angle(arc.EndAngle,s.C);
                case 5:
                    var text=e as DBText;
                    return text!=null&&text.TextStyleId==text.Database.Textstyle&&text.TextString==s.Label&&Near(text.Height,s.A)&&Angle(text.Rotation,s.B)&&
                        text.HorizontalMode==TextHorizontalMode.TextCenter&&text.VerticalMode==TextVerticalMode.TextVerticalMid&&
                        text.AlignmentPoint.DistanceTo(s.Start)<1e-5&&Centered(text,s.Start,simplex);
                case 6:
                    var br=e as BlockReference;
                    return br!=null&&!br.IsDynamicBlock&&br.Name==Blocks[s.Block]&&br.Position.DistanceTo(s.Start)<1e-5&&
                        Near(br.ScaleFactors.X,1)&&Near(br.ScaleFactors.Y,1)&&Angle(br.Rotation,0);
                case 7:
                    var dim=e as RotatedDimension;
                    return dim!=null&&(String.IsNullOrEmpty(dim.DimensionText)||dim.DimensionText=="<>")&&
                        !dim.DimBlockId.IsNull&&Angle(dim.Rotation,s.Block==1?Math.PI/2:0)&&
                        dim.XLine1Point.DistanceTo(DimPoint(s,s.X,s.Y))<1e-5&&
                        dim.XLine2Point.DistanceTo(DimPoint(s,s.A,s.Y))<1e-5&&
                        Near(s.Block==1?dim.DimLinePoint.X:dim.DimLinePoint.Y,s.B);
                default:return false;
            }
        }
        static string Hash(string path){
            using(var input=File.OpenRead(path))using(var sha=SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant();
        }
        static OfficeDraftSheet Verify(Sheet sheet,string[] handles,string path,List<WindowObservation> windows){
            var doors=new List<string>();
            var sha=Hash(path);
            using(var db=new Database(false,true)){
                db.ReadDwgFile(path,FileOpenMode.OpenForReadAndAllShare,true,"");db.CloseInput(true);
                using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                    Require(db.Insunits==UnitsValue.Millimeters&&db.TileMode,"重开的示范图单位或空间不符。");
                    var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForRead);
                    var byId=model.Cast<ObjectId>().ToDictionary(id=>id.Handle.ToString());
                    var style=(TextStyleTableRecord)tx.GetObject(db.Textstyle,OpenMode.ForRead);
                    bool simplex=String.Equals(style.FileName,"simplex.shx",StringComparison.OrdinalIgnoreCase);
                    for(int i=0;i<handles.Length;){
                        ObjectId id;
                        int size=OfficeSymbols.Count(sheet.Slot,sheet.Model,i);
                        Check(handles[i]!=null&&byId.TryGetValue(handles[i],out id));
                        var entity=tx.GetObject(byId[handles[i]],OpenMode.ForRead) as Entity;
                        Require(size==0?VerifyShape(sheet.Model[i],entity,simplex):
                                OfficeSymbols.Verify(tx,entity,sheet.Slot,sheet.Model,i),
                            Names[sheet.Slot]+" 重开后图元与样本不符 #"+handles[i]);
                        // Only door symbols are grouped from strokes on the plan.
                        // Preserve their verified identities for publication checks.
                        if(sheet.Slot==0&&size>0)doors.Add(handles[i]);
                        byId.Remove(handles[i]);
                        i+=Math.Max(1,size);
                    }
                    Require(byId.Count==0,"重开的模型图元数量不符。");
                    if(sheet.Block!=null){
                        var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                        var def=(BlockTableRecord)tx.GetObject(bt[sheet.Block],OpenMode.ForRead);
                        var ids=def.Cast<ObjectId>().ToArray();
                        Require(ids.Length==sheet.Members.Length,"重开后窗块数量不符。");
                        for(int i=0;i<ids.Length;i++)
                            Require(VerifyShape(sheet.Members[i],tx.GetObject(ids[i],OpenMode.ForRead) as Entity),"重开后窗框分格不符。");
                    }
                    if(sheet.Block!=null)
                        windows.AddRange(WindowEvidence.Scan(db,tx).Where(w=>w.Usable&&w.Name==sheet.Block));
                    tx.Commit();
                }
            }
            Require(sha==Hash(path),"重开检查期间示范图已被修改。");
            int count=sheet.Slot==0?12:sheet.Slot==2?30:0;
            Require(windows.Count==count,"示范图中的窗表达数量与设计不符。");
            return new OfficeDraftSheet{File=Names[sheet.Slot],EditHandle=handles[sheet.Edit],
                EntityCount=handles.Count(h=>h!=null),WindowCount=count,Sha256=sha,DoorHandles=doors.ToArray()};
        }

        static List<WindowSpan> South(List<WindowObservation> input,bool plan,OfficeDraftResult result){
            var spans=new List<WindowSpan>();
            double width=result.WindowWidth;
            var seen=new HashSet<int>();
            foreach(var w in input.OrderBy(v=>v.X1)){
                int bay=(int)Math.Round((w.X1+width/2-2400)/4800);
                int level=plan?(Near(w.Y1,17760)?1:0):(int)Math.Round((w.Y1-900)/result.FloorHeight);
                bool recessed=bay==2+result.Entry||bay==3+result.Entry;
                double y=plan?(level==1?17760:recessed?result.Setback:0):900+level*result.FloorHeight;
                Require(w.Usable&&w.ViewHint==(plan?"plan":"front")&&w.HasRatio&&Near(w.Ratio,.5)&&
                    bay>=0&&bay<6&&level>=0&&level<(plan?2:5)&&Near(w.X1,2400+4800*bay-width/2)&&
                    Near(w.X2-w.X1,width)&&Near(w.Y1,y)&&Near(w.Y2,y)&&seen.Add(level*6+bay),
                    "示范窗的定位、宽度、层高或分格不符。");
                if(level!=0)continue;
                if(bay==0){
                    if(plan)result.PlanHandle=w.Handle;else result.FrontHandle=w.Handle;
                }
                spans.Add(WindowSpan.Project("L1-SOUTH",0,y,1,0,w.X1,w.Y1,w.X2,w.Y2,w.Divisions));
            }
            return spans;
        }
        static void Plain(DirectoryInfo folder){
            for(var dir=folder;dir!=null;dir=dir.Parent)
                Require(dir.Exists&&(dir.Attributes&FileAttributes.ReparsePoint)==0,"示范图使用本地普通目录，不沿目录链接写入。");
        }
        public static OfficeDraftResult Create(string folder,int windowWidth=1800,int floorHeight=3600,int setback=1500){
            return Create(folder,windowWidth,floorHeight,setback,0,2900,false);
        }
        public static OfficeDraftResult Create(string folder,int windowWidth,int floorHeight,int setback,int entry,int canopy,bool paired){
            Require(Valid(windowWidth,floorHeight,setback),"请选择支持的窗宽、层高和门厅内退尺寸。");
            Require(entry>=-1&&entry<=1&&(canopy==2900||canopy==4200),"请选择支持的门厅位置和雨棚宽度。");
            Require(!String.IsNullOrWhiteSpace(folder)&&folder.Length>=3&&folder[1]==':'&&
                (folder[2]=='\\'||folder[2]=='/'),"请输入新建空目录的完整路径。");
            string root=Path.GetFullPath(folder);
            Require(!root.StartsWith(@"\\",StringComparison.Ordinal)&&new DriveInfo(Path.GetPathRoot(root)).DriveType!=DriveType.Network,
                "请在本地目录创建示范图。");
            Plain(new DirectoryInfo(root));
            Require(!Directory.EnumerateFileSystemEntries(root).Any(),"目标目录必须为空，已有内容不会被覆盖。");
            var data=Read(windowWidth,floorHeight,setback,entry,canopy,paired);
            var result=new OfficeDraftResult{Files=(string[])Names.Clone(),Sheets=new OfficeDraftSheet[Names.Length],
                PlanAxis="0,0,0|0,"+setback.ToString(CultureInfo.InvariantCulture)+",0",FrontAxis="0,900,0",
                WindowWidth=windowWidth,FloorHeight=floorHeight,Setback=setback,Entry=entry,Canopy=canopy,Paired=paired};
            var staging=new string[Names.Length];
            var all=new List<WindowObservation>[Names.Length];
            for(int i=0;i<Names.Length;i++){
                Plain(new DirectoryInfo(root));
                staging[i]=Path.Combine(root,"draft-"+Guid.NewGuid().ToString("N")+".dwg");
                var handles=Write(data,data.Views[i],staging[i]);
                all[i]=new List<WindowObservation>();
                result.Sheets[i]=Verify(data.Views[i],handles,staging[i],all[i]);
                result.EntityCount+=result.Sheets[i].EntityCount;
            }
            var plan=South(all[0],true,result);var front=South(all[2],false,result);
            result.Matches=WindowMatching.Suggest(plan,front).Exact.Length;
            Require(result.Matches==6&&result.PlanHandle!=null&&result.FrontHandle!=null,"平立面六对示范窗核对失败。");
            result.Sheets[0].FirstHandle=result.PlanHandle;result.Sheets[2].FirstHandle=result.FrontHandle;
            Plain(new DirectoryInfo(root));
            Require(Directory.EnumerateFileSystemEntries(root).Count()==Names.Length,"核查期间示范目录发生变化。");
            for(int i=0;i<Names.Length;i++){
                Require(Hash(staging[i])==result.Sheets[i].Sha256,"示范图在发布前发生变化。");
                File.Move(staging[i],Path.Combine(root,Names[i]));
            }
            return result;
        }
    }
}
