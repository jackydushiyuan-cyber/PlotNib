// Optional host fixture, loaded only by host_check.py in a generated folder.
using System;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using PlotNib;
using Ac=Autodesk.AutoCAD.ApplicationServices.Core.Application;

public sealed class CadHistory {
    static Document Fixture(){
        var doc=Ac.DocumentManager.MdiActiveDocument;
        var file=new FileInfo(doc.Name);
        ProjectStore.PlainChain(file.FullName);
        var folder=file.Directory;
        Codec.Require(file.Name=="bench.dwg"&&folder.Name=="cad"&&
            folder.Parent.Name.StartsWith("perf-check-",StringComparison.Ordinal)&&
            File.ReadAllText(Path.Combine(folder.FullName,"perf-only"))=="isolated fixture"&&
            ProjectStore.Same(Path.GetDirectoryName(typeof(CadHistory).Assembly.Location),folder.FullName),
            "Only generated fixtures can be measured.");
        return doc;
    }
    static Point3d Point(Random random){
        return new Point3d(random.NextDouble()*100000,random.NextDouble()*100000,0);
    }
    [CommandMethod("DWGTESTPERFFILL")]
    public static void Fill(){
        var doc=Fixture();var db=doc.Database;
        using(var tx=db.TransactionManager.StartTransaction()){
            var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
            Codec.Require(!model.Cast<ObjectId>().Any(),"Empty template required");
            var r=new Random(53009);
            for(int i=0;i<40000;i++){
                var line=new Line(Point(r),Point(r));
                model.AppendEntity(line);tx.AddNewlyCreatedDBObject(line,true);
            }
            tx.Commit();
        }
        doc.Editor.WriteMessage("\nPERF_READY\n");
    }
    [CommandMethod("DWGTESTPERFSNAP",CommandFlags.NoUndoMarker)]
    public static void Snap(){
        var doc=Fixture();var h=new History(doc.Name);var set=new ProjectStore(Path.GetDirectoryName(doc.Name));
        Codec.Require(Convert.ToInt32(Ac.GetSystemVariable("DBMOD"))==0,"File must be saved");
        if(!set.Exists)set.Create(new[]{h.Name},"Before measurement");
        else h.Capture("save","local bench",true);
        var rev=h.EnsureCurrent();
        if(rev.Number==33)set.Commit(set.Head().Id,"Last measurement");
        doc.Editor.WriteMessage("\nPERF_REV {0} {1} {2}\n",rev.Number,rev.Bytes,rev.Sha256);
    }
}
