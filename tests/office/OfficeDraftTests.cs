// Test-only command. Do not compile this file into the production bundle.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using PlotNib;
using AcApp=Autodesk.AutoCAD.ApplicationServices.Core.Application;

public static class OfficeDraftTests {
    static void Assert(bool ok,string why){if(!ok)throw new InvalidDataException(why);}
    static void Reject(Action act){
        try{act();}catch(InvalidDataException){return;}
        throw new InvalidDataException("Expected rejection");
    }
    static void Report(string path,object data){
        using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            new DataContractJsonSerializer(data.GetType()).WriteObject(file,data);
        }
    }
    static string N(double value){return value.ToString("R",CultureInfo.InvariantCulture);}
    // Read the saved anonymous block. Recomputing it here could hide a stale display.
    static void DimensionBounds(Transaction tx,RotatedDimension dim,TextWriter bounds,string tag,int index){
        Assert(!dim.DimBlockId.IsNull&&(String.IsNullOrEmpty(dim.DimensionText)||dim.DimensionText=="<>"),"Dimension override");
        var block=(BlockTableRecord)tx.GetObject(dim.DimBlockId,OpenMode.ForRead);
        var parts=block.Cast<ObjectId>().Select(id=>(Entity)tx.GetObject(id,OpenMode.ForRead)).ToArray();
        var text=parts.OfType<MText>().Single();
        var ext=text.GeometricExtents;var a=ext.MinPoint;var b=ext.MaxPoint;var c=text.Location;
        var font=(TextStyleTableRecord)tx.GetObject(text.TextStyleId,OpenMode.ForRead);
        var fields=new List<string>{tag,index.ToString(CultureInfo.InvariantCulture),dim.Handle.ToString(),
            Path.GetFileName(font.FileName),text.Text,N(c.X),N(c.Y),N(text.TextHeight),N(text.Rotation),
            N(a.X),N(a.Y),N(b.X),N(b.Y),N(dim.Measurement)};
        Action<Point3d,Point3d> stroke=(p,q)=>fields.AddRange(new[]{N(p.X),N(p.Y),N(q.X),N(q.Y)});
        foreach(var part in parts){
            var line=part as Line;
            if(line!=null){stroke(line.StartPoint,line.EndPoint);continue;}
            var poly=part as Polyline;
            if(poly!=null){
                for(int i=0;i<poly.NumberOfVertices-(poly.Closed?0:1);i++){
                    Assert(poly.GetBulgeAt(i)==0,"Unexpected curved dimension tick");
                    stroke(poly.GetPoint3dAt(i),poly.GetPoint3dAt((i+1)%poly.NumberOfVertices));
                }
                continue;
            }
            Assert(part is MText||part is DBPoint,"Unexpected dimension component "+part.GetType().Name);
        }
        Assert(text.Visible&&fields.Count>=26,"Missing dimension text or lines");
        bounds.WriteLine(String.Join("\t",fields));
    }
    static string[] Inspect(string file,OfficeDraftSheet meta,TextWriter bounds=null,int number=-1){
        using(var db=new Database(false,true)){
            db.ReadDwgFile(file,FileOpenMode.OpenForReadAndAllShare,true,"");db.CloseInput(true);
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForRead);
                var all=model.Cast<ObjectId>().Select(x=>(Entity)tx.GetObject(x,OpenMode.ForRead)).ToArray();
                Assert(all.Length==meta.EntityCount&&all.All(e=>!e.IsAProxy&&e.Visible),"Entity count");
                Assert(all.Single(e=>e.Handle.ToString()==meta.EditHandle) is Line,"MOVE target");
                Assert(all.OfType<DBText>().Any(),"Missing text");
                var style=(TextStyleTableRecord)tx.GetObject(db.Textstyle,OpenMode.ForRead);
                bool simplex=File.Exists(Path.Combine(Path.GetDirectoryName(typeof(Database).Assembly.Location),"Fonts","simplex.shx"));
                Assert(simplex==String.Equals(style.FileName,"simplex.shx",StringComparison.OrdinalIgnoreCase),
                    "Stock text style was not selected");
                var tag="g"+number.ToString("0000",CultureInfo.InvariantCulture);
                for(int i=0;i<all.Length;i++){
                    var dim=all[i] as RotatedDimension;
                    if(dim!=null&&bounds!=null)DimensionBounds(tx,dim,bounds,tag,i);
                    var label=all[i] as DBText;
                    if(label==null)continue;
                    var ext=label.GeometricExtents;
                    var a=ext.MinPoint;var b=ext.MaxPoint;var c=label.AlignmentPoint;
                    var centerY=c.Y-(simplex&&label.TextString.Contains("/")?label.Height/14:0);
                    Assert(label.TextStyleId==style.ObjectId&&Math.Abs((a.X+b.X)/2-c.X)<=1&&Math.Abs((a.Y+b.Y)/2-centerY)<=1,
                        "Uncentred label "+label.TextString+" "+a+" .. "+b+" vs "+c);
                    if(bounds!=null){
                        bounds.WriteLine(String.Join("\t",tag,
                            i.ToString(CultureInfo.InvariantCulture),label.Handle.ToString(),Path.GetFileName(style.FileName),
                            label.TextString,N(c.X),N(c.Y),N(label.Height),N(label.Rotation),N(a.X),N(a.Y),N(b.X),N(b.Y)));
                    }
                }
                var vt=(ViewportTable)tx.GetObject(db.ViewportTableId,OpenMode.ForRead);
                var active=(ViewportTableRecord)tx.GetObject(vt["*Active"],OpenMode.ForRead);
                Assert(active.Height>=db.Extmax.Y-db.Extmin.Y-1&&active.Width>=db.Extmax.X-db.Extmin.X-1,
                    "Model not framed");
                var result=all.Select(item=>item.Handle.ToString()).ToArray();
                tx.Commit();return result;
            }
        }
    }
    [CommandMethod("DWGOFFICETEST")]
    public static void Run(){
        var doc=AcApp.DocumentManager.MdiActiveDocument;
        var file=Path.GetFullPath(doc.Name);var root=Path.GetDirectoryName(file);
        if(Path.GetFileName(file)!="seed.dwg"||!Regex.IsMatch(Path.GetFileName(root),@"^ofd_[a-f0-9]{12}$")||
           !File.Exists(Path.Combine(root,"seed.marker")))throw new InvalidOperationException("Use only the isolated runner");
        try{
            var before=AcApp.GetSystemVariable("DBMOD");
            var active=HostApplicationServices.WorkingDatabase;
            using(var empty=new Database(true,true))
            using(var tr=empty.TransactionManager.StartTransaction()){
                Assert(!OfficeDraft.SelectFont(empty,tr,Path.Combine(root,"no-fonts")),"Missing font picked");
                var style=(TextStyleTableRecord)tr.GetObject(empty.Textstyle,OpenMode.ForRead);
                Assert(!style.IsWriteEnabled&&!style.IsModified,"Default style changed without stock font");
                tr.Commit();
            }
            int options=0;
            for(int w=1500;w<=2100;w+=100)foreach(int h in new[]{3360,3600,3840})
                for(int d=900;d<=1800;d+=100)if(OfficeDraft.Valid(w,h,d))options++;
            Assert(options==210,"Dimension options");
            Reject(()=>OfficeDraft.Create("relative"));
            Reject(()=>OfficeDraft.Create("D:relative"));
            Reject(()=>OfficeDraft.Create(root));
            using(var sample=new StreamWriter(new FileStream(Path.Combine(root,"sample-bounds.tsv"),FileMode.CreateNew,FileAccess.Write))){
            int slot=0;
            foreach(var test in new[]{"default","variant"}){
                var folder=Path.Combine(root,test);
                Assert(!Directory.Exists(folder),"New folder only");
                Directory.CreateDirectory(folder);
                Reject(()=>OfficeDraft.Create(folder,1610,3600,1500));
                Reject(()=>OfficeDraft.Create(folder,1800,3300,1500));
                Reject(()=>OfficeDraft.Create(folder,1800,3600,100));
                Assert(!Directory.EnumerateFileSystemEntries(folder).Any(),"Invalid input wrote files");
                var r=test=="default"?OfficeDraft.Create(folder):OfficeDraft.Create(folder,2100,3360,900);
                Assert(r.Matches==6&&r.Sheets.Length==5&&r.EntityCount>1000&&
                    r.Sheets.Select(s=>s.WindowCount).SequenceEqual(new[]{12,0,30,0,0}),"Cross-sheet evidence");
                Assert(r.PlanHandle==r.Sheets[0].FirstHandle&&r.FrontHandle==r.Sheets[2].FirstHandle,"Missing first pair");
                Assert(Directory.GetFileSystemEntries(folder).Length==5,"Unexpected artifacts");
                Reject(()=>OfficeDraft.Create(folder));
                foreach(var s in r.Sheets)Report(Path.Combine(root,test+"-"+s.File+".json"),Inspect(Path.Combine(folder,s.File),s,sample,slot++));
                Report(Path.Combine(root,test+".json"),r);
                Assert(Object.Equals(before,AcApp.GetSystemVariable("DBMOD"))&&active==HostApplicationServices.WorkingDatabase&&
                    doc==AcApp.DocumentManager.MdiActiveDocument,"Current drawing changed");
            }
            sample.WriteLine("DONE");
            }
            if(File.Exists(Path.Combine(root,"sweep.marker"))){
                var runs=new List<OfficeDraftResult>();
                using(var bounds=new StreamWriter(new FileStream(Path.Combine(root,"bounds.tsv"),FileMode.CreateNew,FileAccess.Write))){
                    for(int w=1500;w<=2100;w+=100)foreach(int h in new[]{3360,3600,3840})
                        for(int d=900;d<=1800;d+=100){
                            var test="case"+runs.Count.ToString("000",System.Globalization.CultureInfo.InvariantCulture);
                            var folder=Path.Combine(root,test);
                            Assert(!Directory.Exists(folder),"New sweep folder only");
                            Directory.CreateDirectory(folder);
                            var r=OfficeDraft.Create(folder,w,h,d);
                            Assert(r.Matches==6&&r.Sheets.Length==5&&r.WindowWidth==w&&r.FloorHeight==h&&r.Setback==d,
                                "Failed set "+test);
                            for(int i=0;i<r.Sheets.Length;i++)
                                Inspect(Path.Combine(folder,r.Sheets[i].File),r.Sheets[i],bounds,runs.Count*5+i);
                            runs.Add(r);
                            Assert(Object.Equals(before,AcApp.GetSystemVariable("DBMOD"))&&active==HostApplicationServices.WorkingDatabase&&
                                doc==AcApp.DocumentManager.MdiActiveDocument,"Working document changed during sweep");
                        }
                    bounds.WriteLine("DONE");
                }
                Report(Path.Combine(root,"sweep.json"),runs.ToArray());
            }
            Report(Path.Combine(root,"pass.json"),options);
        }catch(System.Exception ex){
            Report(Path.Combine(root,"failure.json"),ex.ToString());
        }
    }
}
