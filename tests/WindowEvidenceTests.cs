using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using PlotNib;
using AcApp=Autodesk.AutoCAD.ApplicationServices.Core.Application;

// Compiled ONLY into a test DLL. The host runner places fixtures in a fresh local folder.
public static class WindowEvidenceTests {
    static int count;
    static void Check(bool ok,string message){
        if(!ok)throw new InvalidDataException(message);
        count++;
    }
    static bool Close(double a,double b){return Math.Abs(a-b)<.0001;}
    static void Fresh(string file,object value) {
        using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            new DataContractJsonSerializer(value.GetType()).WriteObject(stream,value);
        }
    }
    static ObjectId Add(BlockTableRecord owner,Entity e,Transaction tx){
        var id=owner.AppendEntity(e);tx.AddNewlyCreatedDBObject(e,true);return id;
    }
    static Line L(double a,double b,double c,double d){
        return new Line(new Point3d(a,b,0),new Point3d(c,d,0));
    }
    static Polyline P(bool closed,params double[] v){
        var p=new Polyline();
        for(int i=0;i<v.Length;i+=2)p.AddVertexAt(i/2,new Point2d(v[i],v[i+1]),0,0,0);
        p.Closed=closed;
        return p;
    }
    static ObjectId Box(Database db,Transaction tx,BlockTableRecord model,string name,bool arc,
                        double angle,double xscale,double[] divs,bool closed=true){
        var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
        var def=new BlockTableRecord{Name=name};
        def.Origin=new Point3d(50,100,0);
        var did=bt.Add(def);tx.AddNewlyCreatedDBObject(def,true);
        var p=new Polyline();
        foreach(var pt in new[]{new Point2d(50,100),new Point2d(1550,100),new Point2d(1550,350),new Point2d(50,350)})
            p.AddVertexAt(p.NumberOfVertices,pt,0,0,0);
        if(arc)p.SetBulgeAt(0,.5);
        p.Closed=closed;
        Add(def,p,tx);
        foreach(var x in divs)Add(def,L(50+x,100,50+x,350),tx);
        var br=new BlockReference(new Point3d(500,700,0),did);
        br.Rotation=angle;br.ScaleFactors=new Scale3d(xscale,1,1);
        return Add(model,br,tx);
    }
    // Geometry controls in an unsaved database. The transaction is rolled back at disposal.
    static void Controls() {
        using(var db=new Database(true,true))using(var tx=db.TransactionManager.StartTransaction()){
            db.Insunits=UnitsValue.Millimeters;
            var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
            var a=Box(db,tx,model,"*U",false,Math.PI/2,1.2,new double[]{300,750,1200});
            var b=Box(db,tx,model,"Empty",false,0,1,new double[0]);
            var c=Box(db,tx,model,"Mirror",false,0,-1,new double[]{600});
            var d=Box(db,tx,model,"Arc",true,0,1,new double[]{550});
            var e=Box(db,tx,model,"MissingJamb",false,0,1,new double[0],false);
            var g=Box(db,tx,model,"Double",false,0,1,new double[]{500,500});
            var observations=WindowEvidence.Scan(db,tx).ToDictionary(w=>w.Handle);
            Check(observations.Count==6,"Expected 6 block observations");
            var r=observations[a.Handle.ToString()];
            Check(r.Usable&&r.Name.StartsWith("*U")&&r.ViewHint=="unknown","Anonymous block "+r.Reason);
            Check(Close(r.X1,500)&&Close(r.Y1,700)&&Close(r.X2,500)&&Close(r.Y2,2500)&&Close(r.Width,1800),"Rotated/scaled block with nonzero base");
            Check(!r.HasRatio&&r.Divisions.Length==3&&Close(r.Divisions[0],.2)&&Close(r.Divisions[1],.5)&&Close(r.Divisions[2],.8),"Multiple mullions");
            r=observations[b.Handle.ToString()];
            Check(!r.Usable&&r.Source=="PlainRectangle","Ordinary furniture rectangle not proposed");
            r=WindowEvidence.Read(db,tx,b);
            Check(r.Usable&&!r.HasRatio&&r.Divisions!=null&&r.Divisions.Length==0,"Known empty divisions");
            r=observations[c.Handle.ToString()];
            Check(!r.Usable&&r.Mirrored&&r.Divisions==null,"Mirrored geometry pending");
            foreach(var id in new[]{d,e,g})Check(!observations[id.Handle.ToString()].Usable,"Reject curved, incomplete and duplicated runs");
            var lines=new[]{L(0,0,0,1500),L(-80,0,-80,1500),L(-170,0,-170,1500),L(-250,0,-250,1500),L(0,600,-250,600)}
                .Select(line=>Add(model,line,tx)).ToList();
            r=WindowEvidence.ReadLines(db,tx,lines.Take(4),Vector3d.YAxis);
            Check(r.Usable&&r.ViewHint=="plan"&&r.Divisions==null&&r.Source=="FourLineSymbol","Four-line symbol without mullion does not prove absence");
            Check(!WindowEvidence.ReadLines(db,tx,lines).Usable,"Vertical group needs an explicit width axis");
            r=WindowEvidence.ReadLines(db,tx,lines,Vector3d.YAxis);
            Check(r.Usable&&r.ViewHint=="plan"&&r.Handles.Length==5&&r.HasRatio&&Close(r.Ratio,.4)&&Close(r.Y2,1500),"Manual rotated four-line group");
            Check(!WindowEvidence.ReadLines(db,tx,lines.Concat(lines)).Usable,"Duplicate IDs");
            Check(!WindowEvidence.ReadLines(db,tx,lines.Take(3),Vector3d.YAxis).Usable,"Not enough evidence");
            Check(!WindowEvidence.ReadLines(db,tx,lines,Vector3d.ZAxis).Usable,"Reject invalid width axis");
            Check(!WindowEvidence.Read(db,tx,ObjectId.Null).Usable,"Null ID");
            var hidden=new LayerTableRecord{Name="HiddenLayer",IsOff=true};
            var layers=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForWrite);
            layers.Add(hidden);tx.AddNewlyCreatedDBObject(hidden,true);
            var entity=(Entity)tx.GetObject(b,OpenMode.ForWrite);entity.LayerId=hidden.ObjectId;
            r=WindowEvidence.Read(db,tx,b);
            Check(!r.Usable&&Close(r.Width,1500)&&r.Divisions==null,"Off-layer boundary retained only for ambiguity");
            db.Insunits=UnitsValue.Inches;
            Check(!WindowEvidence.Read(db,tx,a).Usable,"Inch model");
        }
    }
    static Extents3d Bounds(double a,double b,double c,double d,double z=0){
        return new Extents3d(new Point3d(a,b,0),new Point3d(c,d,z));
    }
    static ObjectId Wrap(Database db,Transaction tx,BlockTableRecord model,ObjectId id,string name,
                         double angle,double scale,bool duplicate=false){
        var blocks=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
        var wrapper=new BlockTableRecord{Name=name,Origin=new Point3d(10,20,0)};
        var def=blocks.Add(wrapper);tx.AddNewlyCreatedDBObject(wrapper,true);
        var child=new BlockReference(new Point3d(250,300,0),id);
        child.Rotation=angle;child.ScaleFactors=new Scale3d(scale,1,1);
        Add(wrapper,child,tx);
        if(duplicate)Add(wrapper,new BlockReference(new Point3d(5000,0,0),id),tx);
        var instance=new BlockReference(new Point3d(10000,5000,0),def);
        instance.Rotation=-Math.PI/2;instance.ScaleFactors=new Scale3d(2,1,1);
        return Add(model,instance,tx);
    }
    static void TransformationControls(){
        using(var db=new Database(true,true))using(var tx=db.TransactionManager.StartTransaction()){
            db.Insunits=UnitsValue.Millimeters;
            var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
            var id=Box(db,tx,model,"Opening",false,Math.PI/6,1.2,new double[]{450});
            var original=(BlockReference)tx.GetObject(id,OpenMode.ForWrite);
            var def=original.BlockTableRecord;
            var first=WindowEvidence.Read(db,tx,id);
            Check(first.Usable&&Close(first.Ratio,.3)&&Close(first.X1,500)&&Close(first.Y1,700)&&
                  Close(first.X2,500+900*Math.Sqrt(3))&&Close(first.Y2,1600),"30 degree rotation respects local width");
            var clone=Add(model,(BlockReference)original.Clone(),tx);
            var copies=WindowEvidence.Scan(db,tx);
            Check(copies.Count==2&&copies.All(x=>x.Usable&&Close(first.X1,x.X1)&&Close(first.Y2,x.Y2))&&
                  copies[0].Handle!=copies[1].Handle,"Coincident copies must remain distinct for ambiguity detection");
            original.Erase();
            Check(!WindowEvidence.Read(db,tx,id).Usable,"Deleted handle must not resolve to its coincident copy");
            copies=WindowEvidence.Scan(db,tx);
            Check(copies.Count==1&&copies[0].Handle==clone.Handle.ToString()&&copies[0].Handle!=first.Handle,
                "Rebuilt geometry must not inherit old identity");
            var mirror=(BlockReference)((BlockReference)tx.GetObject(clone,OpenMode.ForRead)).Clone();
            using(var plane=new Plane(Point3d.Origin,Vector3d.XAxis))mirror.TransformBy(Matrix3d.Mirroring(plane));
            var mirrored=WindowEvidence.Read(db,tx,Add(model,mirror,tx));
            Check(!mirrored.Usable&&mirrored.Mirrored&&mirrored.Divisions==null&&Close(mirrored.X1,-500)&&
                  Close(mirrored.Y2,1600),"TransformBy mirror keeps only tentative boundary");
            var shell=Wrap(db,tx,model,def,"Wrapper",Math.PI/2,1.5);
            var row=WindowEvidence.Read(db,tx,shell);
            Check(row.Usable&&row.WrapperDepth==1&&row.Handle==shell.Handle.ToString()&&Close(row.Ratio,.3)&&
                  Close(row.X1,10280)&&Close(row.Y1,4520)&&Close(row.X2,12530)&&Close(row.Y2,4520),
                  "Nested block base, rotation and anisotropic scale "+row.Reason);
            var bad=Wrap(db,tx,model,def,"Many",0,1,true);
            Check(!WindowEvidence.Read(db,tx,bad).Usable,"One parent containing several openings");
            var skew=Wrap(db,tx,model,def,"Shear",Math.PI/4,1);
            Check(!WindowEvidence.Read(db,tx,skew).Usable,"Shear produced by rotated nested anisotropic scale");
            var flip=Wrap(db,tx,model,def,"MirroredChild",0,-1);
            row=WindowEvidence.Read(db,tx,flip);
            Check(!row.Usable&&row.Mirrored&&row.Divisions==null,"Mirrored nested child");
            var root=(BlockReference)tx.GetObject(shell,OpenMode.ForWrite);
            var inside=(BlockTableRecord)tx.GetObject(root.BlockTableRecord,OpenMode.ForRead);
            var inner=inside.Cast<ObjectId>().First();
            Check(!WindowEvidence.Read(db,tx,inner).Usable,"Definition object cannot act as model-space identity");
            ((Entity)tx.GetObject(inner,OpenMode.ForWrite)).Visible=false;
            row=WindowEvidence.Read(db,tx,shell);
            Check(!row.Usable&&Close(row.Width,2250)&&row.Divisions==null,"Hidden child reserves only the measured span");
            root.CreateExtensionDictionary();
            var ext=(DBDictionary)tx.GetObject(root.ExtensionDictionary,OpenMode.ForWrite);
            var filters=new DBDictionary();
            ext.SetAt("ACAD_FILTER",filters);tx.AddNewlyCreatedDBObject(filters,true);
            row=WindowEvidence.Read(db,tx,shell);
            Check(!row.Usable&&row.Reason.Contains("裁剪"),"Block filter must prevent measurement");
        }
    }
    static void LegacyControls(){
        using(var db=new Database(true,true))using(var tx=db.TransactionManager.StartTransaction()){
            db.Insunits=UnitsValue.Millimeters;
            var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
            var layers=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForWrite);
            var frameLayer=new LayerTableRecord{Name="F1"};
            layers.Add(frameLayer);tx.AddNewlyCreatedDBObject(frameLayer,true);
            var edge=P(true,800,900,3200,900,3200,2900,800,2900);
            var loose=new[]{Add(model,edge,tx),Add(model,P(true,860,960,3140,960,3140,2840,860,2840),tx),
                Add(model,L(860,2400,3140,2400),tx),Add(model,L(860,2340,3140,2340),tx),
                Add(model,L(1600,960,1600,2340),tx),Add(model,L(2400,960,2400,2340),tx),
                Add(model,L(2400,2840,2400,2400),tx)};
            edge.LayerId=frameLayer.ObjectId;
            var scan=WindowEvidence.Scan(db,tx);
            Check(scan.Count==1&&scan[0].Kind=="LineGroup"&&scan[0].Usable&&scan[0].ViewHint=="front","Loose concentric frames with transom");
            var row=WindowEvidence.Read(db,tx,loose[0]);
            Check(row.Handles.Length==loose.Length&&row.Handle==loose[0].Handle.ToString()&&
                  row.X1==800&&row.Y1==900&&row.X2==3200&&row.Divisions.Length==2&&
                  Close(row.Divisions[0],1.0/3)&&Close(row.Divisions[1],2.0/3),"Outer frame anchors group and lower divisions");
            Check(!WindowEvidence.ReadLines(db,tx,loose.Skip(1)).Usable,"Do not infer physical opening from inner frame");
            Check(!WindowEvidence.ReadLines(db,tx,loose.Where(id=>id!=loose[2])).Usable,"Missing transom");
            var duplicate=Add(model,L(1600,960,1600,2340),tx);
            Check(!WindowEvidence.ReadLines(db,tx,loose.Concat(new[]{duplicate})).Usable,"Duplicated mullion");
            Check(WindowEvidence.Scan(db,tx).All(o=>!o.Usable),"Duplicate prevents loose discovery");
            var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
            var def=new BlockTableRecord{Name="Twin"};
            var did=bt.Add(def);tx.AddNewlyCreatedDBObject(def,true);
            Add(def,P(true,0,0,3000,0,3000,2000,0,2000),tx);
            Add(def,P(true,60,60,2940,60,2940,1940,60,1940),tx);
            Add(def,P(false,0,0,-40,0,-40,-60,3040,-60,3040,0,3000,0),tx);
            Add(def,L(1475,60,1475,1940),tx);Add(def,L(1525,60,1525,1940),tx);
            foreach(int y in new[]{1580,1620}){
                Add(def,L(60,y,1475,y),tx);Add(def,L(1525,y,2940,y),tx);
            }
            var target=Add(model,new BlockReference(new Point3d(10000,2000,0),did),tx);
            row=WindowEvidence.Read(db,tx,target);
            Check(row.Usable&&row.Source=="FrameWithTransom"&&row.ViewHint=="front"&&row.X1==10000&&row.Y1==2000&&row.Width==3000&&
                  row.HasRatio&&row.Ratio==.5,"Overhang excluded and paired mullion edges centred");
            var one=new BlockTableRecord{Name="Normalized"};
            var did1=bt.Add(one);tx.AddNewlyCreatedDBObject(one,true);
            foreach(double y in new[]{-.5,-1.0/6,1.0/6,.5})Add(one,L(-.5,y,.5,y),tx);
            foreach(double x in new[]{-.5,.5})Add(one,L(x,-.5,x,.5),tx);
            var instance=new BlockReference(new Point3d(1800,-200,0),did1);
            instance.ScaleFactors=new Scale3d(2400,250,1);
            row=WindowEvidence.Read(db,tx,Add(model,instance,tx));
            Check(row.Usable&&row.ViewHint=="plan"&&row.X1==600&&row.Y1==-325&&row.X2==3000&&row.Divisions==null,
                  "Normalised four-line block, width and depth scaled independently");
            var end=(Line)tx.GetObject(one.Cast<ObjectId>().First(),OpenMode.ForWrite);
            end.EndPoint=new Point3d(.495,-.5,0);
            Check(!WindowEvidence.Read(db,tx,instance.ObjectId).Usable,"Definition-space .005 gap is 12 mm at this scale");
        }
    }
    static WindowEvidence.Wall Wall(string h,Extents3d box){
        return new WindowEvidence.Wall{Handle=h,Box=box,Left=125,Right=125,Thickness=250,Height=3900,Form="直墙"};
    }
    // Read-back geometry values from a separate test drawing. No live COM object is mocked as a proxy.
    static void NativeGeometry() {
        Check(!WindowEvidence.OrdinaryWindow("门","普通门")&&!WindowEvidence.OrdinaryWindow("窗","凸窗")&&
              !WindowEvidence.OrdinaryWindow("窗",null),"No native classification from bounds alone");
        var w=Wall("363",Bounds(0,-125,12000,125,3900));
        var w2=Wall("364",Bounds(11875,0,12125,7200,3900));
        var windows=new[]{w,w2};
        var box=Bounds(1500,-125,3300,125);
        var r=WindowEvidence.NativeSpan(new WindowObservation(),box,1800,1800,900,false,windows);
        Check(r.Usable&&r.HostHandle=="363"&&r.Divisions==null&&r.X1==1500&&r.X2==3300&&r.Y1==-125,"Horizontal T30 host");
        r=WindowEvidence.NativeSpan(new WindowObservation(),Bounds(11875,2700,12125,4500),1800,1800,900,false,windows);
        Check(r.Usable&&r.HostHandle=="364"&&r.Y1==2700&&r.Y2==4500&&r.X1==11875,"Vertical T30 host");
        Check(!WindowEvidence.NativeSpan(new WindowObservation(),box,1700,1800,900,false,windows).Usable,"Physical width mismatch");
        Check(!WindowEvidence.NativeSpan(new WindowObservation(),box,1800,1800,2200,false,windows).Usable,"Lintel above host");
        Check(!WindowEvidence.NativeSpan(new WindowObservation(),box,1800,1800,900,false,new[]{w,w}).Usable,"Ambiguous host");
        Check(!WindowEvidence.NativeSpan(new WindowObservation(),box,1800,1800,900,false,new WindowEvidence.Wall[0]).Usable,"Missing host");
        Check(!WindowEvidence.NativeSpan(new WindowObservation(),Bounds(5100,-877.5,6900,0),1800,2400,0,false,windows).Usable,"Door-like geometry");
        Check(WindowEvidence.NativeSpan(new WindowObservation(),Bounds(1500,-450,3300,125),1800,1800,900,true,windows).Usable,"Number extends past one wall face");
        Check(!WindowEvidence.NativeSpan(new WindowObservation(),Bounds(1500,-450,3300,125),1800,1800,900,false,windows).Usable,"Unexplained extension");
        w.Form="弧墙";
        Check(!WindowEvidence.NativeSpan(new WindowObservation(),box,1800,1800,900,false,windows).Usable,"Curved wall");
    }
    // Optional lab replay. This tests the geometric checks with captured attributes.
    // It does not load Tianzheng, call a live COM object or upgrade a proxy.
    [DataContract]
    sealed class Captured {
        [DataMember] public string handle {get;set;}
        [DataMember] public string type {get;set;}
        [DataMember] public string kind {get;set;}
        [DataMember] public string subtype {get;set;}
        [DataMember] public string arc {get;set;}
        [DataMember] public string label {get;set;}
        [DataMember] public double left_mm {get;set;}
        [DataMember] public double right_mm {get;set;}
        [DataMember] public double thickness_mm {get;set;}
        [DataMember] public double width_mm {get;set;}
        [DataMember] public double height_mm {get;set;}
        [DataMember] public double sill_mm {get;set;}
        [DataMember] public double[][] bbox {get;set;}
        public Extents3d Box(){
            return new Extents3d(new Point3d(bbox[0][0],bbox[0][1],bbox[0][2]),
                                 new Point3d(bbox[1][0],bbox[1][1],bbox[1][2]));
        }
    }
    static void Replay(string path){
        Captured[] items;
        using(var s=File.OpenRead(path))items=(Captured[])new DataContractJsonSerializer(typeof(Captured[])).ReadObject(s);
        var walls=items.Where(x=>x.type=="TDbWall").Select(w=>new WindowEvidence.Wall{Handle=w.handle,Box=w.Box(),
            Left=w.left_mm,Right=w.right_mm,Thickness=w.thickness_mm,Height=w.height_mm,Form=w.arc}).ToList();
        var hosts=new Dictionary<string,string>{{"597","363"},{"599","363"},{"59A","365"},{"59B","365"},{"59C","364"},{"59D","366"}};
        Check(walls.Count==4&&items.Length==11&&items.Count(x=>x.type=="TDbOpening")==7&&
              items.Select(x=>x.handle).Distinct().Count()==11,"Unexpected T30 lab fixture");
        foreach(var o in items.Where(x=>x.type=="TDbOpening")){
            bool ordinary=WindowEvidence.OrdinaryWindow(o.kind,o.subtype);
            if(o.handle=="598"){Check(!ordinary,"Door accepted as native window");continue;}
            Check(ordinary&&hosts.ContainsKey(o.handle),"Unexpected T30 opening");
            var r=WindowEvidence.NativeSpan(new WindowObservation(),o.Box(),o.width_mm,o.height_mm,o.sill_mm,
                !String.IsNullOrEmpty(o.label),walls);
            Check(r.Usable&&r.ViewHint=="unknown"&&r.HostHandle==hosts[o.handle]&&r.Divisions==null&&r.Width==1800&&r.Height==1800&&r.Sill==900,
                "Unexpected wall, dimensions or partitions for "+o.handle);
            if(o.handle=="59C"||o.handle=="59D")
                Check(r.X1==r.X2&&r.X1==(o.handle=="59C"?11875:-125)&&r.Y1==2700&&r.Y2==4500,"Vertical window label interfered");
            else {
                bool left=o.handle=="597"||o.handle=="59B";
                Check(r.Y1==r.Y2&&r.Y1==(r.HostHandle=="363"?-125:7075)&&r.X1==(left?1500:8700)&&
                      r.X2==(left?3300:10500),"Horizontal window label interfered");
            }
        }
    }
    static List<WindowObservation> Read(Database db){
        using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
            var rows=WindowEvidence.Scan(db,tx);
            foreach(var w in rows) {
                Check(!w.IsProxy||(!w.Usable&&w.ViewHint=="unknown"&&w.Divisions==null&&w.Kind=="Proxy"),"Proxy cannot be a window");
                if(w.Usable)Check(w.Width>0&&w.Handle==w.Handles[0]&&
                    (w.Kind=="LineGroup"?w.Handles.Length>=5:w.Handles.Length==1),"Readable block or line group");
            }
            tx.Commit();
            return rows;
        }
    }
    [CommandMethod("PLOTNIBEVIDENCECHECK")]
    public static void Test() {
        var doc=AcApp.DocumentManager.MdiActiveDocument;
        var file=Path.GetFullPath(doc.Name);
        var work=Path.GetDirectoryName(file);
        if(!Regex.IsMatch(Path.GetFileName(work),@"^ev_[0-9a-f]{12}$")||
            Path.GetFileName(file)!="fixture.dwg"||!File.Exists(Path.Combine(work,"fixture.marker")))
            throw new InvalidOperationException("Run from the isolated fixture runner only.");
        try{
            var before=AcApp.GetSystemVariable("DBMOD");
            Fresh(Path.Combine(work,"active.json"),Read(doc.Database));
            foreach(var path in Directory.GetFiles(work,"e*.dwg").OrderBy(x=>x)){
                if(!Regex.IsMatch(Path.GetFileName(path),@"^e[0-9]{3}\.dwg$")||
                   (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Fixture path");
                using(var db=new Database(false,true)){
                    db.ReadDwgFile(path,FileOpenMode.OpenForReadAndAllShare,true,null);
                    db.CloseInput(true);
                    Fresh(Path.ChangeExtension(path,".json"),Read(db));
                }
            }
            Controls();
            TransformationControls();
            LegacyControls();
            NativeGeometry();
            foreach(var path in Directory.GetFiles(work,"r???.json")){
                if(!Regex.IsMatch(Path.GetFileName(path),@"^r[0-9]{3}\.json$")||
                    (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Read-back fixture path");
                Replay(path);
            }
            Check(Object.Equals(before,AcApp.GetSystemVariable("DBMOD")),"Active DWG modified");
            Fresh(Path.Combine(work,"passed.json"),count);
        }catch(System.Exception ex){
            Fresh(Path.Combine(work,"failure.json"),ex.ToString());
        }
    }
}
