// Test-only command. No save, NETLOAD installation, changes to host settings or remote calls.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using PlotNib;
using App=Autodesk.AutoCAD.ApplicationServices.Core.Application;

// Context.Launch is never entered. Avoid linking the desktop command/UI suite.
namespace PlotNib {
    static class Commands {
        internal static void Say(Autodesk.AutoCAD.ApplicationServices.Document d,string message){
            throw new InvalidOperationException("The host test must not launch the UI");
        }
    }
}

public static class NativeChecks {
    [DataContract] class Sample {
        [DataMember] public string file;
        [DataMember] public int rows,guarded,empty;
        [DataMember] public string[] labels;
    }
    [DataContract] class Result {
        [DataMember] public int assertions,rejections;
        [DataMember] public List<Sample> drawings=new List<Sample>();
    }
    static Result result;
    static void Assert(bool ok,string label){
        if(!ok)throw new InvalidDataException(label);
        result.assertions++;
    }
    static Proposal Plan(string hash,params string[] ops){
        string json="{\"format\":\"plotnib/1\",\"base\":\""+hash+"\",\"title\":\"native\",\"operations\":["+
            String.Join(",",ops)+"]}";
        return Proposal.Parse(Encoding.UTF8.GetBytes(json));
    }
    static string Move(string h,string op="move"){
        return "{\"op\":\""+op+"\",\"handle\":\""+h+"\",\"by\":[20,0]}";
    }
    static string Insert(string name){
        return "{\"op\":\"insert\",\"layer\":\"0\",\"block\":\""+name+"\",\"at\":[5,6],\"scale\":1,\"rotation\":0}";
    }
    static void Reject(Database db,Proposal plan,string detail){
        foreach(bool write in new[]{false,true}){
            try{EditPlan.Run(db,plan,plan.Base,write);}
            catch(InvalidDataException ex){
                Assert(ex.Message.Contains(detail),"Wrong rejection: "+ex.Message);
                result.rejections++;
                continue;
            }
            throw new InvalidDataException("Unsafe plan accepted: "+detail);
        }
    }
    static void Labels(){
        foreach(var t in new[]{"TDbWall","TDbStair","TDbOpening","TDbColumn","TDbStruBeam","AecDbWall"}){
            Assert(ProfessionalGuard.Tag(false,t,"Example")=="native:EXAMPLE","Native "+t);
        }
        Assert(ProfessionalGuard.Tag(true,"TDbGroupOpening","TCH_OPENING")=="proxy:TDBGROUPOPENING"&&
            ProfessionalGuard.Tag(false,"TDbGroupOpening","TCH_OPENING")=="native:TDBGROUPOPENING"&&
            ProfessionalGuard.Tag(false,"TDbOpening","TCH_OPENING")=="native:TCH_OPENING","Grouped door distinction");
        Assert(ProfessionalGuard.Tag(false,"AcDbBlockReference","INSERT")==null,"Stock block");
        foreach(var s in new[]{null,"",new String('A',65),"C:\u202e","A\nB","../TCH_WALL","<script>","Q."}){
            Assert(ProfessionalGuard.Tag(true,"",s)=="proxy:UNKNOWN","Unsafe metadata");
        }
    }
    static Entity Add(Transaction tx,BlockTableRecord owner,Entity item){
        owner.AppendEntity(item);tx.AddNewlyCreatedDBObject(item,true);return item;
    }
    // Assign the REAL objects to the definition in memory. Database.Insert into a
    // new DWG can silently drop all proxy entities and invalidate this test.
    static string Wrapper(Database db,ObjectId[] proxy,string hash,int depth=2){
        string[] names=Enumerable.Range(0,depth).Select(i=>"Test"+Guid.NewGuid().ToString("N")).ToArray();
        string handle,line;
        using(var tx=db.TransactionManager.StartTransaction()){
            var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
            var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
            ObjectId prev=ObjectId.Null;
            foreach(var name in names){
                var block=new BlockTableRecord{Name=name};
                table.Add(block);tx.AddNewlyCreatedDBObject(block,true);
                if(!prev.IsNull)Add(tx,block,new BlockReference(Point3d.Origin,prev));
                else if(proxy.Length>0){
                    block.AssumeOwnershipOf(new ObjectIdCollection(proxy));
                    Assert(block.Cast<ObjectId>().Count(q=>tx.GetObject(q,OpenMode.ForRead).IsAProxy)==proxy.Length,
                        "Missing actual proxy members");
                }
                Add(tx,block,new Line(Point3d.Origin,new Point3d(1000,500,0)));
                prev=block.ObjectId;
            }
            line=Add(tx,model,new Line(Point3d.Origin,new Point3d(25,100,0))).Handle.ToString();
            handle=Add(tx,model,new BlockReference(Point3d.Origin,prev)).Handle.ToString();
            tx.Commit();
        }
        var drawing=TaskPageExport.ReadDatabase(db,"fixture.dwg",hash,null);
        var row=drawing.rows.Single(r=>r.h==handle);
        var before=CadShapes.Scan(db);
        if(depth>12){
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                var shallow=table[names[11]];var deep=table[names.Last()];
                var guard=new ProfessionalGuard(tx);
                Assert(guard.Definition(shallow)==null&&guard.Definition(deep)=="unverified",
                    "A cached child bypassed the traversal limit");
                guard=new ProfessionalGuard(tx);
                Assert(guard.Definition(deep)=="unverified"&&guard.Definition(shallow)==null,
                    "A deep wrapper poisoned the standalone child cache");
                tx.Commit();
            }
        }
        if(proxy.Length==0&&depth==2){
            Assert(!row.locked&&!row.partial&&row.guard==null&&row.parts.Count==2,"Ordinary nested block became unavailable");
            var plan=Plan(hash,Move(handle),Insert(names.Last()));
            EditPlan.Run(db,plan,hash,false);
            EditPlan.Run(db,plan,hash,true);
            var after=CadShapes.Scan(db);
            Assert(after.Count==before.Count+1&&after[handle].Data[0]==20,"Ordinary nested edit");
            return handle;
        }
        var label=proxy.Length>0?"nested-proxy:":"unverified";
        Assert(row.guard!=null&&row.guard.StartsWith(label,StringComparison.Ordinal)&&row.locked&&row.partial&&
            row.placement==null&&row.type=="INSERT","Invalid wrapper state");
        if(proxy.Length>0)Assert(before[handle].Reason!=null,"History must also protect proxy wrappers");
        var operations=new List<string>{Move(handle),Move(handle,"copy"),Insert(names.Last()),
            "{\"op\":\"setLayer\",\"handle\":\""+handle+"\",\"layer\":\"0\"}"};
        if(proxy.Length>0)operations.Add(Insert(names.First()));
        foreach(string op in operations)Reject(db,Plan(hash,Move(line),op),proxy.Length>0?label:"无法完整核对");
        Assert(Step.Diff(before,CadShapes.Scan(db)).Count==0,"Failed plan changed an entity");
        Assert(Codec.Encode(drawing).SequenceEqual(Codec.Encode(TaskPageExport.ReadDatabase(db,"fixture.dwg",hash,null))),
            "Failed plan changed the projection");
        return handle;
    }
    static void Reopen(string path,string h,string[] members){
        var hash=Codec.HashFile(path);
        var previous=HostApplicationServices.WorkingDatabase;
        using(var db=new Database(false,true)){
            try{
                db.ReadDwgFile(path,FileOpenMode.OpenForReadAndReadShare,true,"");db.CloseInput(true);
                HostApplicationServices.WorkingDatabase=db;
                using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                    foreach(var member in members){
                        var id=CadShapes.Find(db,member);
                        Assert(!id.IsNull&&!id.IsErased&&tx.GetObject(id,OpenMode.ForRead).IsAProxy,
                            "Proxy missing after save and reopen "+member);
                    }
                    tx.Commit();
                }
                var row=TaskPageExport.ReadDatabase(db,Path.GetFileName(path),hash,null).rows.Single(r=>r.h==h);
                Assert(row.locked&&row.partial&&row.placement==null&&row.guard!=null&&
                    row.guard.StartsWith("nested-proxy:",StringComparison.Ordinal),"Reopened wrapper protection");
                Reject(db,Plan(hash,Move(h)),"nested-proxy:");
            }finally{HostApplicationServices.WorkingDatabase=previous;}
        }
        Assert(Codec.HashFile(path)==hash,"Reopen changed trial fixture");
    }
    static void Probe(string file,bool keepViews){
        string name=Path.GetFileName(file),hash=Codec.HashFile(file);
        var nested=Path.Combine(Path.GetDirectoryName(file),"nested");
        string wrapper=null;string[] members=null;
        bool proxy=name.StartsWith("proxy-",StringComparison.Ordinal);
        var previous=HostApplicationServices.WorkingDatabase;
        using(var db=new Database(false,true)){
            try{
                db.ReadDwgFile(file,FileOpenMode.OpenForReadAndReadShare,true,"");db.CloseInput(true);
                HostApplicationServices.WorkingDatabase=db;
                Assert(db.Insunits==UnitsValue.Millimeters&&db.TileMode,"Use metric model space");
                var drawing=TaskPageExport.ReadDatabase(db,name,hash,null);
                var published=new HashSet<string>(drawing.layers.Select(l=>l.name),StringComparer.Ordinal);
                Assert(published.Count==drawing.layers.Count&&!published.Any(String.IsNullOrWhiteSpace)&&
                    drawing.rows.All(r=>published.Contains(r.layer)),"Invalid or ambiguous exported layer table");
                if(keepViews)File.WriteAllBytes(file+".json",Codec.Encode(drawing));
                var guarded=drawing.rows.Where(r=>r.guard!=null).ToArray();
                var item=new Sample{file=name,rows=drawing.rows.Count,guarded=guarded.Length,
                    empty=drawing.rows.Count(r=>r.parts.Count==0),
                    labels=guarded.GroupBy(r=>r.guard).Select(g=>g.Key+" x"+g.Count()).OrderBy(x=>x).ToArray()};
                result.drawings.Add(item);
                Assert(item.rows>0,"Empty control");
                if(!proxy){
                    Assert(item.guarded==0&&drawing.incomplete==0&&item.empty==0,"Incomplete plain control");
                    return;
                }
                Assert(db.OriginalFileVersion==DwgVersion.AC1032,"Use AC1032 proxy fixtures");
                ObjectId[] ids;
                using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                    var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForRead);
                    var entities=model.Cast<ObjectId>().Where(i=>!i.IsErased).Select(i=>tx.GetObject(i,OpenMode.ForRead))
                        .OfType<Entity>().Where(e=>e.Visible).ToList();
                    ids=entities.Where(e=>e.IsAProxy).Select(e=>e.ObjectId).ToArray();
                    Assert(ids.Length>0&&entities.Count==drawing.rows.Count,"Missing visible proxy or dropped top-level entity");
                    var rows=drawing.rows.ToDictionary(r=>r.h);
                    var windows=WindowEvidence.Scan(db,tx).Where(w=>w.IsProxy).ToDictionary(w=>w.Handle);
                    foreach(var id in ids){
                        var h=id.Handle.ToString(); var row=rows[h];
                        Assert(row.guard!=null&&Regex.IsMatch(row.guard,@"\Aproxy:[A-Z0-9_-]{1,64}\z")&&
                            row.locked&&row.partial&&row.placement==null&&row.parts.Count==0,"Invalid proxy projection "+h);
                        var original=tx.GetObject(id,OpenMode.ForRead) as ProxyEntity;
                        if(original!=null&&Regex.IsMatch(original.OriginalClassName??"",@"\A[A-Za-z0-9_-]{1,64}\z"))
                            Assert(windows[h].Name==original.OriginalClassName,"Missing original proxy type");
                        if(original!=null&&original.OriginalClassName=="TDbGroupOpening")
                            Assert(row.guard=="proxy:TDBGROUPOPENING","Grouped opening mislabeled");
                        if(original!=null&&original.OriginalClassName=="TDbWall")
                            Assert(row.guard=="proxy:TCH_WALL","Wall mislabeled");
                        Assert(!windows[h].Usable&&windows[h].Divisions==null,"Proxy accepted as a measured window");
                    }
                    tx.Commit();
                }
                Reject(db,Plan(hash,Move(ids[0].Handle.ToString())),"proxy:");
                wrapper=Wrapper(db,ids,hash);
                if(Directory.Exists(nested)){
                    members=ids.Select(i=>i.Handle.ToString()).ToArray();
                    var target=Path.Combine(nested,name);
                    Assert(!File.Exists(target),"Target already exists");
                    db.SaveAs(target,DwgVersion.Current);
                }
            }finally{HostApplicationServices.WorkingDatabase=previous;}
        }
        if(members!=null)Reopen(Path.Combine(nested,name),wrapper,members);
        var dst=Path.Combine(Path.GetDirectoryName(file),"forbidden.dwg");
        const string draw=@"{""op"":""line"",""layer"":""0"",""a"":[0,0],""b"":[55,25]}";
        try{TrialDrawing.Render(file,dst,Plan(hash,draw));}
        catch(InvalidDataException ex){
            Assert(ex.Message.Contains("专业或代理对象")&&!File.Exists(dst)&&Codec.HashFile(file)==hash,
                "Unexpected whole-drawing rejection: "+ex.Message);
            result.rejections++;
            return;
        }
        throw new InvalidDataException("Trial output incorrectly accepted a proxy file");
    }
    [CommandMethod("DWGNATIVECHECK")]
    public static void Run(){
        var doc=App.DocumentManager.MdiActiveDocument;
        var root=Path.GetDirectoryName(doc.Name);
        if(!Regex.IsMatch(Path.GetFileName(root),@"\Anative_[a-f0-9]{12}\z")||Path.GetFileName(doc.Name)!="seed.dwg"||
            File.ReadAllText(Path.Combine(root,"native.marker"))!="plotnib-native/1")
            throw new InvalidOperationException("Isolated runner only");
        try{
            var initial=App.GetSystemVariable("DBMOD");
            var active=HostApplicationServices.WorkingDatabase;
            result=new Result();
            Labels();
            foreach(int depth in new[]{2,15}){
                using(var db=new Database(true,true)){
                    try{
                        HostApplicationServices.WorkingDatabase=db;
                        db.Insunits=UnitsValue.Millimeters;
                        Wrapper(db,new ObjectId[0],new string('a',64),depth);
                    }finally{HostApplicationServices.WorkingDatabase=active;}
                }
            }
            foreach(var file in Directory.GetFiles(root,"*.dwg").OrderBy(x=>x,StringComparer.Ordinal)){
                if(Path.GetFileName(file)=="seed.dwg")continue;
                Probe(file,File.Exists(Path.Combine(root,"export.marker")));
            }
            Assert(HostApplicationServices.WorkingDatabase==active&&doc==App.DocumentManager.MdiActiveDocument&&
                Object.Equals(initial,App.GetSystemVariable("DBMOD")),"Active document changed");
            File.WriteAllBytes(Path.Combine(root,"pass.json"),Codec.Encode(result));
        }catch(System.Exception ex){File.WriteAllText(Path.Combine(root,"failure.txt"),ex.ToString());}
    }
}
