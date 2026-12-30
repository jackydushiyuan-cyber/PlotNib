// Synthetic, isolated AutoCAD Core Console checks. No project or active document is modified.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using App=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using CommandMethod=Autodesk.AutoCAD.Runtime.CommandMethodAttribute;

namespace PlotNib {
    public static class SeatTests {
        static void Assert(bool ok,string why){if(!ok)throw new InvalidDataException("Assertion: "+why);}
        static bool Near(double x,double y){return Math.Abs(x-y)<.00001;}
        static void Add(BlockTableRecord owner,Transaction tx,Entity e){
            owner.AppendEntity(e);tx.AddNewlyCreatedDBObject(e,true);
        }
        static Dictionary<string,LibrarySeat> Synthetic(string path){
            var seats=new Dictionary<string,LibrarySeat>();
            var previous=HostApplicationServices.WorkingDatabase;
            using(var db=new Database(true,true)){
                try{
                    HostApplicationServices.WorkingDatabase=db;
                    db.Insunits=UnitsValue.Millimeters;
                    using(var tx=db.TransactionManager.StartTransaction()){
                        var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
                        var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
                        var layer=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForWrite);
                        var foreign=new LayerTableRecord{Name="LIBRARY_ONLY"};layer.Add(foreign);tx.AddNewlyCreatedDBObject(foreign,true);
                        var hidden=new LayerTableRecord{Name="INVISIBLE",IsOff=true};layer.Add(hidden);tx.AddNewlyCreatedDBObject(hidden,true);
                        ObjectId desk=ObjectId.Null;
                        foreach(var name in new[]{"Desk","Chair","NeverImport","C1","Nested","Foreign","Protected","Unit","Custom"}){
                            var chair=name=="Chair";
                            var def=new BlockTableRecord{Name=name,Origin=chair?new Point3d(-75,-40,0):new Point3d(180,75,0),
                                Units=name=="Unit"?UnitsValue.Inches:UnitsValue.Millimeters};
                            bt.Add(def);tx.AddNewlyCreatedDBObject(def,true);
                            if(name=="Desk")desk=def.ObjectId;
                            if(chair){
                                Add(def,tx,new Circle(new Point3d(45,80,0),Vector3d.ZAxis,200));
                                Add(def,tx,new Arc(new Point3d(45,80,0),265,Math.PI/6,5*Math.PI/6));
                            }else if(name=="Nested"){
                                Add(def,tx,new BlockReference(Point3d.Origin,desk));
                            }else{
                                var p=new Polyline(4);p.Closed=true;
                                p.AddVertexAt(0,new Point2d(180,75),0,0,0);p.AddVertexAt(1,new Point2d(1580,75),0,0,0);
                                p.AddVertexAt(2,new Point2d(1580,775),0,0,0);p.AddVertexAt(3,new Point2d(180,775),0,0,0);
                                if(name=="Foreign")p.LayerId=foreign.ObjectId;
                                Add(def,tx,p);
                                if(name=="Protected")p.CreateExtensionDictionary();
                                if(name=="Custom"){
                                    var materials=(DBDictionary)tx.GetObject(db.MaterialDictionaryId,OpenMode.ForWrite);
                                    var custom=new Material{Name="SeatCustom"};
                                    materials.SetAt(custom.Name,custom);tx.AddNewlyCreatedDBObject(custom,true);
                                    p.MaterialId=custom.ObjectId;
                                }
                                Add(def,tx,new Line(new Point3d(380,140,0),new Point3d(380,720,0)));
                            }
                            if(name=="NeverImport")continue;
                            var br=new BlockReference(new Point3d(1280+1100*seats.Count,2100,0),def.ObjectId);
                            br.ScaleFactors=new Scale3d(chair?1.75:1.25);br.Rotation=chair?-35*Math.PI/180:Math.PI;
                            Add(model,tx,br);seats[name]=new LibrarySeat(name,br.Handle.ToString());
                        }
                        foreach(var option in new[]{"Tilt","Mirror","Stretch","Hidden"}){
                            var br=new BlockReference(new Point3d(300,2000+seats.Count*450,0),desk);
                            if(option=="Tilt")br.Rotation=Math.PI/6;
                            if(option=="Mirror")br.ScaleFactors=new Scale3d(-1,1,1);
                            if(option=="Stretch")br.ScaleFactors=new Scale3d(1,2,1);
                            if(option=="Hidden")br.LayerId=hidden.ObjectId;
                            Add(model,tx,br);seats[option]=new LibrarySeat("Desk",br.Handle.ToString());
                        }
                        tx.Commit();
                    }
                    db.SaveAs(path,DwgVersion.AC1032);
                }finally{HostApplicationServices.WorkingDatabase=previous;}
            }
            return seats;
        }
        static string NewSet(string root,bool other,out OfficeDraftResult draft){
            var folder=Path.Combine(root,".draft-"+Guid.NewGuid().ToString("N").Substring(0,14));
            var store=new ProjectStore(folder);
            store.Sheet("section.dwg");Codec.DirectoryAt(folder);
            draft=other?OfficeDraft.Create(folder,2100,3840,900):OfficeDraft.Create(folder);
            Assert(!Directory.Exists(Path.Combine(folder,".plotnib"))&&Directory.GetFileSystemEntries(folder).Length==5,
                "tracking prematurely initialized");
            return folder;
        }
        static void Reject(StreamWriter log,string name,string destination,Action action){
            try{action();}
            catch(InvalidDataException ex){
                Assert(!File.Exists(destination),"unexpected output "+name);log.WriteLine("REJECT "+name+" "+ex.Message);return;
            }
            throw new InvalidOperationException("Unexpectedly accepted "+name);
        }
        static void CheckDrawing(string file,string source,OfficeDraftResult draft,OfficeFurnitureResult result,LibrarySeat desk,
            LibrarySeat chair,bool real,StreamWriter log){
            Func<string,Database> open=f=>{
                var db=new Database(false,true);db.ReadDwgFile(f,FileOpenMode.OpenForReadAndReadShare,true,"");
                db.CloseInput(true);return db;
            };
            using(var db=open(file))using(var original=open(source)){
                var old=CadShapes.Scan(original);var now=CadShapes.Scan(db);var delta=Step.Diff(old,now);
                Assert(db.Insunits==UnitsValue.Millimeters&&db.OriginalFileVersion==DwgVersion.AC1032,"format");
                Assert(now.Count==old.Count&&now.Count==result.EntityCount&&result.PairCount==10&&
                    result.DeskHandles.Length==10&&result.ChairHandles.Length==10,"count");
                Assert(delta.Count==40&&delta.Count(x=>x.Before==null&&x.After.Kind=="INSERT")==20&&
                    delta.Count(x=>x.After==null&&x.Before.Kind=="CIRCLE"&&x.Before.Layer=="A-ITEM")==10&&
                    delta.Count(x=>x.After==null&&x.Before.Kind=="LWPOLYLINE"&&x.Before.Layer=="A-ITEM")==10,"40 deltas");
                Assert(Shape.Same(old[draft.PlanHandle],now[draft.PlanHandle])&&
                    Shape.Same(old[draft.Sheets[0].EditHandle],now[draft.Sheets[0].EditHandle]),"anchors");
                using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                    var windows=WindowEvidence.Scan(db,tx);
                    Assert(windows.Count(x=>x.Usable&&x.Name=="C1")==12&&windows.Count(x=>x.Usable)==12,"windows");
                    var lt=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
                    var layers=lt.Cast<ObjectId>().Select(x=>((LayerTableRecord)tx.GetObject(x,OpenMode.ForRead)).Name).ToArray();
                    log.WriteLine("Layers "+String.Join(",",layers));
                    Assert(!layers.Contains("LIBRARY_ONLY")&&!layers.Contains("INVISIBLE"),"layer leaked");
                    var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                    Assert(!table.Has("NeverImport")&&table.Has(desk.Name)&&table.Has(chair.Name),"defs");
                    int[] xs={1610,3190,6410,7990,20810,22390,6410,7990,20810,22390};
                    for(int i=0;i<10;i++)foreach(bool officeDesk in new[]{true,false}){
                        var name=(officeDesk?desk:chair).Name;
                        var handle=(officeDesk?result.DeskHandles:result.ChairHandles)[i];
                        Assert(now[handle].Name==name&&now[handle].Layer=="A-ITEM","target layer");
                        var br=(BlockReference)tx.GetObject(CadShapes.Find(db,handle),OpenMode.ForRead);
                        var def=(BlockTableRecord)tx.GetObject(br.BlockTableRecord,OpenMode.ForRead);
                        Assert(def.Cast<ObjectId>().Count()==(real?(officeDesk?14:20):2),"member count");
                        if(i==0){
                            var first=(Entity)tx.GetObject(def.Cast<ObjectId>().First(),OpenMode.ForRead);
                            log.WriteLine("Display "+name+" "+first.Material+" / "+first.PlotStyleNameId.Type+" / "+first.PlotStyleNameId.Id);
                        }
                        Assert(def.Origin.DistanceTo(real?Point3d.Origin:officeDesk?
                            new Point3d(180,75,0):new Point3d(-75,-40,0))<.00001,"base point");
                        // Independent cross-check using AutoCAD's exploded graphics, not the placement routine.
                        var exploded=new DBObjectCollection();br.Explode(exploded);
                        var box=new Extents3d();
                        foreach(Entity e in exploded)using(e){box.AddExtents(e.GeometricExtents);}
                        var p=box.MinPoint;var q=box.MaxPoint;
                        Assert(Near((p.X+q.X)/2,xs[i])&&Near((p.Y+q.Y)/2,(i<6?2610:15000)+(officeDesk?0:670)),
                            "geometry centre "+i);
                        Assert(Near(q.X-p.X,officeDesk?result.DeskWidth:result.ChairWidth)&&
                            Near(q.Y-p.Y,officeDesk?result.DeskDepth:result.ChairDepth),"reported extents");
                        Assert(officeDesk?Near(q.Y-p.Y,660)&&Near(q.X-p.X,real?1277.41914:1320):
                            Near(Math.Max(q.X-p.X,q.Y-p.Y),450),"fitted dimensions");
                        Assert(Near(Math.IEEERemainder(br.Rotation-(real?0:officeDesk?Math.PI:-35*Math.PI/180),2*Math.PI),0),
                            "rotation lost");
                    }
                    log.WriteLine("Objects "+now.Count+" unchanged "+(now.Count-20)+" windows "+windows.Count(x=>x.Usable)+
                        " scanned "+windows.Count+" desk "+result.DeskWidth+" x "+result.DeskDepth+" k="+result.DeskScale+
                        " at "+result.DeskAngle+" chair "+result.ChairWidth+" x "+result.ChairDepth+" k="+result.ChairScale+
                        " at "+result.ChairAngle);
                    tx.Commit();
                }
            }
        }
        static void GuardCases(string root,StreamWriter log,string lib,string libSha,LibrarySeat desk,LibrarySeat chair,
            string source,OfficeDraftResult draft,string firstChair){
            foreach(var scenario in new[]{"moved","history","published","other-unit"}){
                var folder=Path.Combine(root,(scenario=="published"?"Office-":".draft-")+Guid.NewGuid().ToString("N").Substring(0,14));
                Directory.CreateDirectory(folder);
                foreach(var file in draft.Files.Where(n=>n!="plan.dwg"))
                    File.Copy(Path.Combine(Path.GetDirectoryName(source),file),Path.Combine(folder,file));
                var candidate=Path.Combine(folder,"plan.dwg");var target=Path.Combine(folder,"new.dwg");
                if(scenario=="moved"){
                    var moved=Path.Combine(Path.GetDirectoryName(source),"moved.dwg");
                    TrialDrawing.Render(source,moved,new Proposal{Base=Codec.HashFile(source),Title="Moved",
                        Ops=new List<Op>{new Op{Kind="move",Handle=firstChair,A=new[]{10d,0d}}}});
                    File.Copy(moved,candidate);
                }else if(scenario=="other-unit"){
                    using(var db=new Database(false,true)){
                        db.ReadDwgFile(source,FileOpenMode.OpenForReadAndReadShare,true,"");db.CloseInput(true);
                        db.Insunits=UnitsValue.Inches;db.SaveAs(candidate,DwgVersion.AC1032);
                    }
                }else File.Copy(source,candidate);
                if(scenario=="history")Directory.CreateDirectory(Path.Combine(folder,".plotnib"));
                var sha=Codec.HashFile(candidate);
                Reject(log,scenario,target,()=>OfficeFurniture.Render(candidate,target,sha,lib,libSha,desk,chair));
                Assert(Codec.HashFile(candidate)==sha&&Codec.HashFile(lib)==libSha,"invalid input overwritten");
            }
        }
        static void Case(string root,StreamWriter log,string lib,Dictionary<string,LibrarySeat> seats,bool real,Action quiet){
            OfficeDraftResult draft;
            var folder=NewSet(root,real,out draft);
            string source=Path.Combine(folder,"plan.dwg"),output=Path.Combine(folder,"furnished.dwg");
            string a=draft.Sheets[0].Sha256,b=Codec.HashFile(lib);
            var desk=seats["Desk"];var chair=seats["Chair"];
            log.WriteLine("CASE "+(real?"Local AC1027 library":"Synthetic AC1032 library")+" "+folder);
            if(!real){
                foreach(string key in new[]{"Tilt","Mirror","Stretch","Unit","Hidden","Foreign","Nested","Protected","C1","Custom"})
                    Reject(log,key,output,()=>OfficeFurniture.Render(source,output,a,lib,b,seats[key],chair));
                var legacy=Path.Combine(root,"wrong.dwg");File.WriteAllText(legacy,"AC1024");
                Reject(log,"old library",output,()=>OfficeFurniture.Render(source,output,a,legacy,Codec.HashFile(legacy),desk,chair));
                var history=Path.Combine(Directory.CreateDirectory(Path.Combine(root,".plotnib")).FullName,"library.dwg");
                File.Copy(lib,history);
                Reject(log,"history ancestry",output,()=>OfficeFurniture.Render(source,output,a,history,b,desk,chair));
                Reject(log,"source hash",output,()=>OfficeFurniture.Render(source,output,b,lib,b,desk,chair));
                Reject(log,"library hash",output,()=>OfficeFurniture.Render(source,output,a,lib,a,desk,chair));
                Reject(log,"same definition",output,()=>OfficeFurniture.Render(source,output,a,lib,b,desk,seats["Tilt"]));
                Reject(log,"wrong handle",output,()=>OfficeFurniture.Render(source,output,a,lib,b,
                    new LibrarySeat(desk.Name,chair.Handle),new LibrarySeat(chair.Name,desk.Handle)));
                Reject(log,"existing",output,()=>OfficeFurniture.Render(source,source,a,lib,b,desk,chair));
                Reject(log,"outside",output,()=>OfficeFurniture.Render(source,Path.Combine(root,"other.dwg"),a,lib,b,desk,chair));
                quiet();
            }
            var result=OfficeFurniture.Render(source,output,a,lib,b,desk,chair);
            quiet();
            Assert(Codec.HashFile(output)==result.Sha256&&Codec.HashFile(lib)==b&&
                draft.Sheets.All(s=>Codec.HashFile(Path.Combine(folder,s.File))==s.Sha256),"pins");
            CheckDrawing(output,source,draft,result,desk,chair,real,log);quiet();
            log.WriteLine(TrialDrawing.Inspect(output,result.Sha256));
            var p=new Proposal{Base=result.Sha256,Title="Seats",Ops=new List<Op>{
                new Op{Kind="move",Handle=result.DeskHandles[0],A=new[]{10d,0d}},
                new Op{Kind="copy",Handle=result.ChairHandles[0],A=new[]{180d,930d}},
                new Op{Kind="setLayer",Handle=result.ChairHandles[1],Layer="A-EDGE"},
                new Op{Kind="insert",Block=desk.Name,Layer="A-ITEM",Scale=result.DeskScale,Rotation=90,A=new[]{1250d,950d}}
            }};
            List<Change> changes;var trial=Path.Combine(folder,"after.dwg");
            var hash=TrialDrawing.Render(output,trial,p,out changes);
            Assert(changes.Count==4&&changes.Count(x=>x.Before==null)==2&&hash==Codec.HashFile(trial)&&
                Codec.HashFile(output)==result.Sha256&&Codec.HashFile(lib)==b,"trial result");
            if(!real){
                string oldChair;
                using(var db=new Database(false,true)){
                    db.ReadDwgFile(source,FileOpenMode.OpenForReadAndReadShare,true,"");db.CloseInput(true);
                    oldChair=CadShapes.Scan(db).Single(k=>k.Value.Kind=="CIRCLE"&&k.Value.Layer=="A-ITEM"&&
                        k.Value.Data[0]==1610&&k.Value.Data[1]==3280&&k.Value.Data[6]==225).Key;
                }
                GuardCases(root,log,lib,b,desk,chair,source,draft,oldChair);
            }
            quiet();log.WriteLine("PASS four operations, all five originals and library retained");
        }
        [CommandMethod("DWGSEATTEST")]
        public static void Test(){
            var doc=App.DocumentManager.MdiActiveDocument;
            var root=Path.GetDirectoryName(doc.Name);
            if(Path.GetFileName(doc.Name)!="seed.dwg"||File.ReadAllText(Path.Combine(root,"seat.marker"))!="seat-test/1")
                throw new InvalidOperationException("Isolated runner only");
            try{
                var active=HostApplicationServices.WorkingDatabase;var initial=App.GetSystemVariable("DBMOD");
                Action quiet=()=>Assert(active==HostApplicationServices.WorkingDatabase&&doc==App.DocumentManager.MdiActiveDocument&&
                    Object.Equals(initial,App.GetSystemVariable("DBMOD")),"active document modified");
                using(var log=new StreamWriter(Path.Combine(root,"events.txt")){AutoFlush=true}){
                    var synth=Path.Combine(root,"synthetic.dwg");
                    Case(root,log,synth,Synthetic(synth),false,quiet);
                    var local=Path.Combine(root,"library.dwg");
                    if(File.Exists(local)){
                        var lines=File.ReadAllLines(Path.Combine(root,"selected.txt"));
                        Case(root,log,local,new Dictionary<string,LibrarySeat>{
                            {"Desk",new LibrarySeat(lines[0],lines[1])},{"Chair",new LibrarySeat(lines[2],lines[3])}},true,quiet);
                    }
                }
                quiet();File.WriteAllText(Path.Combine(root,"pass.txt"),"PASS");
            }catch(Exception ex){File.WriteAllText(Path.Combine(root,"failure.txt"),ex.ToString());}
        }
    }
}
