// Disposable command, excluded from the plugin. Exercises only generated anonymous DWGs.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using PlotNib;
using Shape=PlotNib.Shape;
using App=Autodesk.AutoCAD.ApplicationServices.Core.Application;

public static class TrialTests {
    static void Assert(bool ok,string msg){if(!ok)throw new InvalidDataException(msg);}
    static Proposal Plan(string hash,params string[] ops){
        string json="{\"format\":\"plotnib/1\",\"base\":\""+hash+"\",\"title\":\"trial\",\"operations\":["+
            String.Join(",",ops)+"]}";
        return Proposal.Parse(Encoding.UTF8.GetBytes(json));
    }
    static string Target(string kind,string handle,string args){
        return "{\"op\":\""+kind+"\",\"handle\":\""+handle+"\","+args+"}";
    }
    static Dictionary<string,Shape> Read(string path){
        using(var db=new Database(false,true)){
            db.ReadDwgFile(path,FileOpenMode.OpenForReadAndReadShare,true,"");db.CloseInput(true);
            return CadShapes.Scan(db);
        }
    }
    static string Inspect(string path,string expected,bool accepted,string phrase,Action quiet,TextWriter log){
        var folder=Path.GetDirectoryName(path);
        var hash=Codec.HashFile(path);var stamp=File.GetLastWriteTimeUtc(path);
        var files=Directory.GetFileSystemEntries(folder).OrderBy(s=>s).ToArray();
        string message;bool passed;
        try{
            message=TrialDrawing.Inspect(path,expected);
            passed=true;
        }catch(InvalidDataException ex){
            message=ex.Message;passed=false;
        }
        quiet();
        Assert(accepted==passed&&message.Contains(phrase),"Unexpected inspection for "+path+": "+message);
        Assert(hash==Codec.HashFile(path)&&File.GetLastWriteTimeUtc(path)==stamp&&
            files.SequenceEqual(Directory.GetFileSystemEntries(folder).OrderBy(s=>s)),"Inspection wrote to disk");
        log.WriteLine("inspect "+Path.GetFileName(path)+" "+message);
        return message;
    }
    [CommandMethod("DWGTRIALSAVED")]
    public static void Saved(){
        var doc=App.DocumentManager.MdiActiveDocument;
        var root=Path.GetDirectoryName(doc.Name);
        if(!Regex.IsMatch(Path.GetFileName(root),@"^trial_[a-f0-9]{12}$")||Path.GetFileName(doc.Name)!="seed.dwg"||
           !File.Exists(Path.Combine(root,"trial.marker")))throw new InvalidOperationException("Isolated runner only");
        try{
            var initial=App.GetSystemVariable("DBMOD");
            var active=HostApplicationServices.WorkingDatabase;
            foreach(var key in new[]{"saved-stock","saved-office"}){
                var src=Path.Combine(root,key+".dwg");
                var dst=Path.Combine(root,key+"-trial.dwg");
                var sha=Codec.HashFile(src);
                Assert(TrialDrawing.Inspect(src,sha).Contains("毫米"),"QSAVE read-only probe");
                var before=Read(src);
                var line=before.Single(p=>p.Value.Kind=="LINE"&&p.Value.Data[0]==201&&p.Value.Data[1]==231).Key;
                var proposal=Plan(sha,Target("move",line,"\"by\":[0,125]"));
                List<Change> diff;
                var output=TrialDrawing.Render(src,dst,proposal,out diff);
                var saved=Read(dst);
                Assert(diff.Count==1&&diff[0].Handle==line&&saved[line].Data[1]==356&&saved[line].Data[4]==426&&
                    Step.Diff(before,saved).Count==1&&sha==Codec.HashFile(src)&&output==Codec.HashFile(dst),"QSAVE edit");
                if(key=="saved-office"){
                    using(var log=new StreamWriter(Path.Combine(root,"saved-blocks.txt")))
                        TestBlocks(src,"C1",()=>Assert(HostApplicationServices.WorkingDatabase==active,
                            "Block edit changed working database"),log);
                }
                Assert(HostApplicationServices.WorkingDatabase==active&&doc==App.DocumentManager.MdiActiveDocument&&
                    Object.Equals(initial,App.GetSystemVariable("DBMOD")),"Current drawing modified");
            }
            File.WriteAllText(Path.Combine(root,"saved.pass"),"ok");
        }catch(System.Exception ex){File.WriteAllText(Path.Combine(root,"failure.txt"),ex.ToString());}
    }
    static void Refuse(string label,string src,string dst,Proposal plan,Action quiet,TextWriter log){
        string input=Codec.HashFile(src),old=File.Exists(dst)?Codec.HashFile(dst):null;
        List<Change> changes=null;
        bool refused=false;
        try{
            TrialDrawing.Render(src,dst,plan,out changes);
        }catch(InvalidDataException ex){
            refused=true;log.WriteLine("blocked "+label+"  "+ex.Message);
        }
        quiet();
        Assert(refused&&changes==null&&Codec.HashFile(src)==input,"Failed protection: "+label);
        Assert(old==null?!File.Exists(dst):Codec.HashFile(dst)==old,"Destination changed: "+label);
    }

    static void Seed(string path,string kind){
        using(var db=new Database(true,true)){
            db.Insunits=kind=="units"?UnitsValue.Inches:UnitsValue.Millimeters;
            if(kind=="layout")db.TileMode=false;
            using(var tx=db.TransactionManager.StartTransaction()){
                var owner=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
                if(kind=="unused"||kind=="anonymous"){
                    var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
                    owner=new BlockTableRecord{Name=kind=="unused"?"UnusedFixture":"*U"};bt.Add(owner);
                    tx.AddNewlyCreatedDBObject(owner,true);
                    if(kind=="anonymous"){
                        // AutoCAD purges unreferenced anonymous definitions at save.
                        var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
                        using(var br=new BlockReference(Point3d.Origin,owner.ObjectId)){
                            model.AppendEntity(br);
                            tx.AddNewlyCreatedDBObject(br,true);
                        }
                    }
                }
                if(kind!="empty"){
                    var z=kind=="3d"?100:0;
                    using(Entity item=kind=="unused"||kind=="unknown"?(Entity)new DBPoint(Point3d.Origin):
                        new Line(new Point3d(0,0,z),new Point3d(300,120,z))){
                        item.SetDatabaseDefaults(db);owner.AppendEntity(item);tx.AddNewlyCreatedDBObject(item,true);
                        if(kind=="extended")item.CreateExtensionDictionary();
                        if(kind=="hidden")item.Visible=false;
                        if(kind=="locked"){
                            var layer=(LayerTableRecord)tx.GetObject(item.LayerId,OpenMode.ForWrite);
                            layer.IsLocked=true;
                        }
                    }
                }
                tx.Commit();
            }
            db.SaveAs(path,kind=="legacy"?DwgVersion.AC1027:DwgVersion.Current);
        }
    }

    static void Protection(string root,string folder,OfficeDraftSheet planSheet,Action quiet,TextWriter log){
        const string draw=@"{""op"":""line"",""layer"":""0"",""a"":[10,20],""b"":[50,100]}";
        var tests=Directory.CreateDirectory(Path.Combine(root,"rejections")).FullName;
        foreach(var proxy in Directory.GetFiles(root,"proxy-*.dwg")){
            var sha=Codec.HashFile(proxy);
            var unknown=Read(proxy).Count(t=>t.Value.Reason!=null&&t.Value.Reason.Contains("代理"));
            Assert(unknown>0,"Expected real proxy entities under a plain host");
            var reason=Inspect(proxy,sha,false,"专业宿主",quiet,log);
            Assert(reason.Contains("兼容副本")&&reason.Contains("专业或代理对象"),"Missing proxy fallback guidance");
            Refuse("proxy x"+unknown,proxy,Path.Combine(root,"refused.dwg"),Plan(sha,draw),quiet,log);
        }
        string src=Path.Combine(folder,"plan.dwg");
        var hash=Codec.HashFile(src);
        var h=planSheet.EditHandle;
        // A receiver can resolve a layer name while normalizing its case.
        // Reject that mismatch during review, before the user authorizes a write.
        using(var db=new Database(false,true)){
            db.ReadDwgFile(src,FileOpenMode.OpenForReadAndReadShare,true,"");db.CloseInput(true);
            var shape=CadShapes.Scan(db)[h];var name=shape.Layer;
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                var reader=new CadShapes(db,tx);reader.Check(shape);
                foreach(string other in new[]{"T-MISSING",name.ToLowerInvariant()}){
                    shape.Layer=other;
                    try{reader.Check(shape);throw new InvalidOperationException("Unverified layer "+other);}
                    catch(InvalidDataException ex){
                        Assert(ex.Message.Contains(other)&&ex.Message.Contains("手工")&&
                            (other=="T-MISSING"||ex.Message.Contains(name)),"Incomplete layer preflight guidance");
                    }
                }
                tx.Commit();
            }
        }
        var valid=Plan(hash,Target("move",h,"\"by\":[0,100]"));
        string dst=Path.Combine(folder,"refused.dwg");
        Inspect(src,new string('a',64),false,"摘要",quiet,log);
        Inspect(Path.Combine(root,"seed.dwg"),new string('a',64),false,"活动图纸",quiet,log);
        // Classification only; these synthetic names do not require a professional host.
        foreach(string name in new[]{"TDbWall","TCH_WINDOW","AcDbProxyEntity","AcDbZombieObject"}){
            try{
                TrialDrawing.CheckClass(name,"TEST","1F");
                throw new InvalidOperationException("Unexpectedly allowed "+name);
            }catch(InvalidDataException ex){
                Assert(ex.Message.Contains(name)&&ex.Message.Contains("专业宿主")&&ex.Message.Contains("兼容副本"),
                    "Missing host recovery advice");
            }
        }
        Refuse("same path",src,src,valid,quiet,log);
        Refuse("existing",src,Path.Combine(folder,"plan-trial.dwg"),valid,quiet,log);
        Refuse("other directory",src,Path.Combine(tests,"other.dwg"),valid,quiet,log);
        Refuse("wrong extension",src,Path.Combine(folder,"bad.dxf"),valid,quiet,log);
        Refuse("bad digest",src,dst,Plan(new string('a',64),draw),quiet,log);
        Refuse("unbound",src,dst,Plan("NEW",draw),quiet,log);
        Refuse("missing handle",src,dst,Plan(hash,Target("move","FFFF","\"by\":[1,2]")),quiet,log);
        var model=Read(src);
        foreach(var type in new[]{"LINE","DIMENSION"}){
            var id=model.First(p=>p.Value.Kind==type&&CadShapes.Background(p.Value)).Key;
            foreach(var op in new[]{"move","copy","setLayer"})
                Refuse("protected "+type+" "+op,src,dst,Plan(hash,Target(op,id,
                       op=="setLayer"?"\"layer\":\"A-ITEM\"":"\"by\":[1,2]")),quiet,log);
        }
        Refuse("static block as text",src,dst,Plan(hash,Target("setText",planSheet.FirstHandle,"\"text\":\"NO\"")),quiet,log);
        Refuse("not a label",src,dst,Plan(hash,Target("setText",h,"\"text\":\"TEST\"")),quiet,log);
        Refuse("no change",src,dst,Plan(hash,Target("setLayer",h,"\"layer\":\"A-ITEM\"")),quiet,log);
        Refuse("missing definition",src,dst,Plan(hash,@"{""op"":""insert"",""layer"":""0"",""at"":[1,2],""rotation"":0,""scale"":1,""block"":""MISSING""}"),quiet,log);
        Refuse("partial",src,dst,Plan(hash,draw,Target("move","FFFF","\"by\":[1,2]")),quiet,log);
        var blocked=Path.Combine(tests,"blocked.dwg");
        foreach(string kind in new[]{"units","layout","3d","extended","hidden","unknown","unused","anonymous","legacy","locked","empty"}){
            string item=Path.Combine(tests,kind+".dwg");
            Seed(item,kind);
            var baseline=Codec.HashFile(item);
            var messages=new Dictionary<string,string>{
                {"units","毫米"},{"layout","模型空间"},{"3d","非平面"},{"extended","扩展字典"},
                {"hidden","隐藏图元"},{"unknown","AcDbPoint"},{"unused","AcDbPoint"},{"legacy","AC1032"},
                {"anonymous","匿名"},{"locked","锁定"},{"empty","共有 0 个"}
            };
            Inspect(item,baseline,kind=="locked"||kind=="empty",messages[kind],quiet,log);
            if(kind=="empty"){
                var output=Path.Combine(tests,"first.dwg");
                Assert(TrialDrawing.Render(item,output,Plan(baseline,draw))==Codec.HashFile(output)&&
                    Read(output).Count==1&&baseline==Codec.HashFile(item),"Fresh bound drawing");
                quiet();log.WriteLine("empty mm drawing with an explicit source hash accepted");
            }else Refuse(kind,item,blocked,Plan(baseline,draw),quiet,log);
        }
        Assert(!Directory.GetFiles(root,"trial-*.dwg",SearchOption.AllDirectories).Any(),"Staging artifact");
    }

    static string Insert(string name,string scale="1.75",int rotation=-35,int x=21800,int y=23000){
        return "{\"op\":\"insert\",\"block\":\""+name+"\",\"layer\":\"0\",\"at\":["+x+","+y+
            "],\"rotation\":"+rotation+",\"scale\":"+scale+"}";
    }
    static ObjectId Add(Database db,Transaction tx,BlockTableRecord def,Entity e){
        e.SetDatabaseDefaults(db);
        var id=def.AppendEntity(e);
        tx.AddNewlyCreatedDBObject(e,true);
        return id;
    }
    static BlockTableRecord NewBlock(Transaction tx,BlockTable blocks,string name,double x,double y){
        var def=new BlockTableRecord{Name=name,Origin=new Point3d(x,y,0)};
        blocks.Add(def);tx.AddNewlyCreatedDBObject(def,true);
        return def;
    }
    static void Furniture(string path,string mode){
        var previous=HostApplicationServices.WorkingDatabase;
        using(var db=new Database(true,true)){
            try{
                HostApplicationServices.WorkingDatabase=db;
                db.Insunits=UnitsValue.Millimeters;
                ObjectId external=ObjectId.Null;
                if(mode=="xref")external=db.AttachXref(Path.Combine(Path.GetDirectoryName(path),"external.dwg"),"External");
                using(var tx=db.TransactionManager.StartTransaction()){
                    var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
                    var blocks=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
                    var desk=NewBlock(tx,blocks,"Desk",180,75);
                    desk.Units=mode=="inches"?UnitsValue.Inches:UnitsValue.Millimeters;
                    var edge=new Polyline();
                    foreach(var p in new[]{new Point2d(180,75),new Point2d(1580,75),new Point2d(1580,775),new Point2d(180,775)})
                        edge.AddVertexAt(edge.NumberOfVertices,p,0,0,0);
                    edge.Closed=true;
                    Add(db,tx,desk,edge);
                    Add(db,tx,desk,new Line(new Point3d(180,315,0),new Point3d(1580,315,0)));
                    var chair=NewBlock(tx,blocks,"Chair",-75,-40);
                    if(mode!="empty"){
                        Add(db,tx,chair,new Circle(new Point3d(45,80,0),Vector3d.ZAxis,200));
                        Add(db,tx,chair,new Arc(new Point3d(45,80,0),265,Math.PI/6,Math.PI*5/6));
                    }
                    if(mode=="locked"){
                        var lt=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForWrite);
                        var row=new LayerTableRecord{Name="F-LOCK"};
                        var layer=lt.Add(row);tx.AddNewlyCreatedDBObject(row,true);
                        edge.LayerId=layer;row.IsLocked=true;
                    }
                    if(mode=="nested")Add(db,tx,desk,new BlockReference(Point3d.Origin,chair.ObjectId));
                    if(mode=="attributes")Add(db,tx,desk,new AttributeDefinition{Tag="TAG",TextString="x",Height=1});
                    if(mode=="dictionary")desk.CreateExtensionDictionary();
                    if(mode=="3dbase")desk.Origin=new Point3d(180,75,90);
                    if(mode=="anonymous"){
                        var anon=NewBlock(tx,blocks,"*U",0,0);
                        Add(db,tx,anon,new Circle(Point3d.Origin,Vector3d.ZAxis,50));
                        Add(db,tx,model,new BlockReference(Point3d.Origin,anon.ObjectId));
                    }
                    if(mode=="xref")Add(db,tx,model,new BlockReference(Point3d.Origin,external));
                    if(mode=="hidden")edge.Visible=false;
                    var br=new BlockReference(new Point3d(1000,2500,0),desk.ObjectId);
                    if(mode=="mirror")br.ScaleFactors=new Scale3d(-1,1,1);
                    else if(mode=="stretch")br.ScaleFactors=new Scale3d(1.5,2,1);
                    else br.ScaleFactors=new Scale3d(1.25,1.25,1);
                    br.Rotation=Math.PI/6;
                    Add(db,tx,model,br);
                    Add(db,tx,model,new BlockReference(new Point3d(4000,2500,0),desk.ObjectId));
                    Add(db,tx,model,new Line(new Point3d(800,2300,0),new Point3d(6000,2300,0)));
                    tx.Commit();
                }
                db.SaveAs(path,DwgVersion.Current);
            }finally{HostApplicationServices.WorkingDatabase=previous;}
        }
    }
    // Exercise history's receiver independently on the original side database.
    // A newly created layer is intentionally absent there and still needs review.
    static void ReplayBlocks(string src,List<Change> edits){
        var previous=HostApplicationServices.WorkingDatabase;
        using(var db=new Database(false,true)){
            try{
                db.ReadDwgFile(src,FileOpenMode.OpenForReadAndReadShare,true,"");db.CloseInput(true);
                HostApplicationServices.WorkingDatabase=db;
                using(var tx=db.TransactionManager.StartTransaction()){
                    var shapes=new CadShapes(db,tx);
                    int n=0;
                    foreach(var delta in edits.Where(c=>c.After.Layer!="B-TRIAL")){
                        shapes.Check(delta.After);
                        var current=shapes.Get(CadShapes.Find(db,delta.Handle));
                        Assert(Shape.Same(current,delta.Before),"Unexpected receiver base");
                        var id=shapes.Write(new Review{Delta=delta,Current=current},false);
                        Assert(Shape.Same(shapes.Get(id),delta.After),"Unexpected receiver geometry");n++;
                    }
                    Assert(n==3,"Missing block replay operation");
                    tx.Abort();
                }
            }finally{HostApplicationServices.WorkingDatabase=previous;}
        }
    }
    static void TestBlocks(string src,string name,Action quiet,TextWriter log){
        var dst=Path.Combine(Path.GetDirectoryName(src),name+"-blocks.dwg");
        var sha=Codec.HashFile(src);
        var before=Read(src);
        var refs=before.Where(x=>x.Value.Kind=="INSERT"&&x.Value.Name==name)
            .OrderBy(x=>x.Value.Data[0]).ToArray();
        Assert(refs.Length>=2,"Expected two independent references to "+name);
        string one=refs[0].Key,two=refs[1].Key;
        var origin=before[one];
        var inserted=name=="Desk"?"Chair":name;
        var plan=Plan(sha,Target("copy",one,"\"by\":[-750,2600]"),
            Target("move",one,"\"by\":[110,25]"),Target("setLayer",two,"\"layer\":\"B-TRIAL\""),
            Insert(inserted.ToLowerInvariant()));
        List<Change> edits;
        var written=TrialDrawing.Render(src,dst,plan,out edits);
        quiet();
        var after=Read(dst);
        Assert(written==Codec.HashFile(dst)&&sha==Codec.HashFile(src)&&edits.Count==4&&
            Step.Diff(before,after).Count==4&&edits.All(e=>e.After.Kind=="INSERT"),"Block delta");
        ReplayBlocks(src,edits);quiet();
        foreach(var row in before.Where(t=>t.Key!=one&&t.Key!=two))
            Assert(Shape.Same(row.Value,after[row.Key]),"Changed extra object "+row.Key);
        var add=edits.Single(e=>e.Before==null&&e.After.Data[0]==21800);
        var copy=edits.Single(e=>e.Before==null&&e.Handle!=add.Handle);
        foreach(var t in new[]{after[one],after[copy.Handle],after[two]})
            Assert(t.Ref==origin.Ref&&t.Definition==origin.Definition&&t.Name==origin.Name,"Changed block signature");
        var a=origin.Data;
        Assert(after[two].Layer=="B-TRIAL"&&before[two].Data.Zip(after[two].Data,Shape.Near).All(v=>v),
            "Unexpected relayer transform");
        foreach(var pair in new[]{Tuple.Create(one,110,25),Tuple.Create(copy.Handle,-750,2600)}){
            var g=after[pair.Item1].Data;
            Assert(Shape.Near(g[0],a[0]+pair.Item2)&&Shape.Near(g[1],a[1]+pair.Item3)&&
                g.Skip(2).Zip(a.Skip(2),Shape.Near).All(v=>v),"Incorrect transformed reference");
        }
        var shape=after[add.Handle];
        Assert(shape.Name==inserted&&shape.Layer=="0"&&shape.Data[1]==23000&&
            shape.Data.Skip(6).Take(3).All(k=>Shape.Near(k,1.75))&&
            Shape.Near(Math.IEEERemainder(shape.Data[9]+35*Math.PI/180,2*Math.PI),0),"Unexpected insert");
        if(name=="Desk"){
            // Independent witness using a physical point of an initially unused chair block.
            using(var db=new Database(false,true)){
                db.ReadDwgFile(dst,FileOpenMode.OpenForReadAndReadShare,true,"");db.CloseInput(true);
                using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                    var br=(BlockReference)tx.GetObject(CadShapes.Find(db,add.Handle),OpenMode.ForRead);
                    var def=(BlockTableRecord)tx.GetObject(br.BlockTableRecord,OpenMode.ForRead);
                    var circle=(Circle)tx.GetObject(def.Cast<ObjectId>().First(),OpenMode.ForRead);
                    var theta=-35*Math.PI/180;
                    var expected=new Point3d(21800+210*(Math.Cos(theta)-Math.Sin(theta)),
                        23000+210*(Math.Cos(theta)+Math.Sin(theta)),0);
                    Assert(def.Origin==new Point3d(-75,-40,0)&&circle.Radius==200&&
                        circle.Center.TransformBy(br.BlockTransform).DistanceTo(expected)<1e-7,
                        "World-space chair geometry mismatch");
                    tx.Commit();
                }
            }
        }
        var next=Path.Combine(Path.GetDirectoryName(src),name+"-next.dwg");
        var follow=Plan(written,Target("copy",add.Handle,"\"by\":[10,20]"),
            Target("move",add.Handle,"\"by\":[-50,15]"),Insert(inserted,"0.0001",135,11550,24000),
            Insert(inserted,"10000",-27,12550,24000));
        var again=TrialDrawing.Render(dst,next,follow,out edits);
        var final=Read(next);
        Assert(again==Codec.HashFile(next)&&written==Codec.HashFile(dst)&&edits.Count==4&&
            Shape.Near(final[add.Handle].Data[0],21750)&&Shape.Near(final[add.Handle].Data[1],23015)&&
            final.Values.Any(t=>t.Kind=="INSERT"&&Shape.Near(t.Data[6],0.0001))&&
            final.Values.Any(t=>t.Kind=="INSERT"&&Shape.Near(t.Data[8],10000)),"Scaled second generation");
        quiet();
        log.WriteLine("block "+name+" 4+4 moves/copies/layer/inserts, 3 history replays, definitions and original untouched");
    }
    // Inject one unauthorized change into an in-memory clone immediately before
    // the private verifier. No test-only switches are present in the product.
    static void Corrupt(string src,string defect,TextWriter log){
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic;
        var capture=typeof(TrialDrawing).GetMethod("Capture",flags);
        var verify=typeof(TrialDrawing).GetMethod("Verify",flags);
        var previous=HostApplicationServices.WorkingDatabase;
        var sha=Codec.HashFile(src);
        using(var db=new Database(false,true)){
            try{
                db.ReadDwgFile(src,FileOpenMode.OpenForReadAndReadShare,true,"");db.CloseInput(true);
                HostApplicationServices.WorkingDatabase=db;
                var before=capture.Invoke(null,new object[]{db});
                var plan=Plan(sha,Insert("Desk"));
                EditPlan.Run(db,plan,sha,true);
                var table=CadShapes.Scan(db);
                var added=table.Single(p=>p.Value.Kind=="INSERT"&&p.Value.Data[0]==21800).Key;
                var old=table.Single(p=>p.Value.Kind=="INSERT"&&p.Value.Data[0]==1000).Key;
                using(var tx=db.TransactionManager.StartTransaction()){
                    var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                    var def=(BlockTableRecord)tx.GetObject(bt[defect=="unused"?"Chair":"Desk"],OpenMode.ForWrite);
                    var item=(BlockReference)tx.GetObject(CadShapes.Find(db,defect=="other"?old:added),OpenMode.ForWrite);
                    switch(defect){
                        case "base":def.Origin=new Point3d(200,150,0);break;
                        case "unused":case "member":
                            ((Entity)tx.GetObject(def.Cast<ObjectId>().First(),OpenMode.ForWrite))
                                .TransformBy(Matrix3d.Displacement(new Vector3d(65,35,0)));break;
                        case "units":def.Units=UnitsValue.Inches;break;
                        case "definition":item.BlockTableRecord=bt["Chair"];break;
                        case "scale":item.ScaleFactors=new Scale3d(2);break;
                        case "rotation":item.Rotation=0;break;
                        case "other":item.Position=Point3d.Origin;break;
                        default:throw new InvalidDataException("Unknown corruption");
                    }
                    tx.Commit();
                }
                try{
                    var after=capture.Invoke(null,new object[]{db});
                    verify.Invoke(null,new object[]{db,plan,before,after});
                    throw new InvalidOperationException("Verifier missed "+defect);
                }catch(System.Reflection.TargetInvocationException ex){
                    string expected=defect=="other"?"额外修改":
                        (defect=="definition"||defect=="scale"||defect=="rotation")?"清单不一致":"改变了块定义";
                    Assert(ex.InnerException is InvalidDataException&&ex.InnerException.Message.Contains(expected),
                        "Unexpected verifier failure: "+ex.InnerException);
                    log.WriteLine("caught "+defect+" "+ex.InnerException.Message);
                }
            }finally{HostApplicationServices.WorkingDatabase=previous;}
        }
        Assert(Codec.HashFile(src)==sha,"Corruption test wrote source");
    }
    static void BlockCases(string folder,Action quiet,TextWriter log){
        TestBlocks(Path.Combine(folder,"plan.dwg"),"C1",quiet,log);
        TestBlocks(Path.Combine(folder,"plan.dwg"),"M1_0700",quiet,log);
        TestBlocks(Path.Combine(folder,"plan.dwg"),"M2_1500",quiet,log);
        TestBlocks(Path.Combine(folder,"stair.dwg"),"C1_ST",quiet,log);
        TestBlocks(Path.Combine(folder,"roof.dwg"),"YS_250",quiet,log);
        TestBlocks(Path.Combine(folder,"front.dwg"),"C1_E",quiet,log);
        var dir=Directory.CreateDirectory(Path.Combine(folder,"furniture")).FullName;
        var src=Path.Combine(dir,"desk.dwg");Furniture(src,"ok");
        TestBlocks(src,"Desk",quiet,log);
        foreach(var mode in new[]{"base","unused","member","units","definition","scale","rotation","other"}){
            Corrupt(src,mode,log);quiet();
        }
        var external=Path.Combine(dir,"external.dwg");Seed(external,"fixture");
        var externalHash=Codec.HashFile(external);
        foreach(var mode in new[]{"nested","attributes","dictionary","3dbase","anonymous","hidden","xref",
                                  "locked","inches","empty","mirror","stretch"}){
            var path=Path.Combine(dir,mode+".dwg");Furniture(path,mode);
            var sha=Codec.HashFile(path);
            if(mode=="anonymous"||mode=="xref")
                Inspect(path,sha,false,mode=="xref"?"块定义含外参":"匿名",quiet,log);
            string op=Insert(mode=="empty"?"Chair":"Desk");
            if(mode=="mirror"||mode=="stretch"||mode=="locked"||mode=="inches"){
                var h=Read(path).Single(r=>r.Value.Kind=="INSERT"&&r.Value.Data[0]==1000).Key;
                op=Target("move",h,"\"by\":[20,0]");
                Inspect(path,sha,true,mode=="mirror"||mode=="stretch"?"1 个可申请":"0 个可申请",quiet,log);
            }
            var blocked=Path.Combine(dir,"blocked.dwg");
            Refuse("static "+mode,path,blocked,Plan(sha,op),quiet,log);
            if(mode=="locked"||mode=="inches")
                Refuse("insert "+mode,path,blocked,Plan(sha,Insert("Desk")),quiet,log);
        }
        Assert(Codec.HashFile(external)==externalHash,"Xref target modified");
    }
    static void Repeat(string folder,Action quiet,TextWriter log){
        // The plan's formerly vertical text is now native DIMENSION and
        // deliberately immutable. Rotate an ordinary centered label in an
        // isolated fixture to retain our independent DBText regression.
        var input=Path.Combine(folder,"plan-trial.dwg");
        var src=Path.Combine(folder,"vertical-text.dwg");
        using(var db=new Database(false,true)){
            db.ReadDwgFile(input,FileOpenMode.OpenForReadAndReadShare,true,"");db.CloseInput(true);
            var label=CadShapes.Scan(db).First(p=>p.Value.Kind=="TEXT"&&
                p.Value.Data[14]==1&&p.Value.Data[15]==2).Key;
            using(var tx=db.TransactionManager.StartTransaction()){
                var t=(DBText)tx.GetObject(CadShapes.Find(db,label),OpenMode.ForWrite);
                t.Rotation=Math.PI/2;t.AdjustAlignment(db);
                tx.Commit();
            }
            db.SaveAs(src,DwgVersion.Current);
        }
        var hash=Codec.HashFile(src);var before=Read(src);
        var circle=before.First(t=>t.Value.Kind=="CIRCLE").Key;
        var arc=before.First(t=>t.Value.Kind=="ARC").Key;
        var pl=before.First(t=>t.Value.Kind=="LWPOLYLINE").Key;
        var text=before.First(t=>t.Value.Name=="Sample").Key;
        var note=before.First(t=>t.Value.Kind=="TEXT"&&t.Value.Name!="Sample"&&Shape.Near(t.Value.Data[11],Math.PI/2)).Key;
        var line=before.First(t=>t.Value.Kind=="LINE"&&t.Value.Layer=="A-NEW").Key;
        var work=Plan(hash,Target("move",circle,"\"by\":[0,80]"),Target("copy",arc,"\"by\":[42,0]"),
            Target("copy",pl,"\"by\":[-18,20]"),Target("move",pl,"\"by\":[20,30]"),
            Target("setText",text,"\"text\":\"Renamed\""),Target("setText",note,"\"text\":\"9000\""),
            Target("setLayer",line,"\"layer\":\"A-EDGE\""));
        var dst=Path.Combine(folder,"second.dwg");
        List<Change> changes;
        Assert(TrialDrawing.Render(src,dst,work,out changes)==Codec.HashFile(dst)&&changes.Count==7,"Second pass");
        var after=Read(dst);
        Assert(after[text].Name=="Renamed"&&after[note].Name=="9000"&&after[line].Layer=="A-EDGE"&&
            Shape.Near(after[circle].Data[1],before[circle].Data[1]+80)&&Codec.HashFile(src)==hash,"Second read");
        quiet();log.WriteLine("7 second-generation edits, including vertical centred and left-aligned TEXT");
    }
    [CommandMethod("DWGTRIALTEST")]
    public static void Run(){
        var doc=App.DocumentManager.MdiActiveDocument;
        var root=Path.GetDirectoryName(doc.Name);
        if(!Regex.IsMatch(Path.GetFileName(root),@"^trial_[a-f0-9]{12}$")||Path.GetFileName(doc.Name)!="seed.dwg"||
           !File.Exists(Path.Combine(root,"trial.marker")))throw new InvalidOperationException("Isolated runner only");
        try{
            var initial=App.GetSystemVariable("DBMOD");
            var active=HostApplicationServices.WorkingDatabase;
            Action quiet=()=>Assert(HostApplicationServices.WorkingDatabase==active&&doc==App.DocumentManager.MdiActiveDocument&&
                Object.Equals(initial,App.GetSystemVariable("DBMOD")),"Current drawing modified");
            var folder=Directory.CreateDirectory(Path.Combine(root,"office")).FullName;
            var office=OfficeDraft.Create(folder);
            var result=new List<string>();
            using(var log=new StreamWriter(Path.Combine(root,"events.txt")){AutoFlush=true}){
                foreach(var sheet in office.Sheets){
                    var key=Path.GetFileNameWithoutExtension(sheet.File);
                    var src=Path.Combine(folder,sheet.File);
                    var dst=Path.Combine(folder,key+"-trial.dwg");
                    var hash=Codec.HashFile(src);
                    var before=Read(src);
                    var readOnly=Inspect(src,hash,true,"共有 "+before.Count+" 个",quiet,log);
                    Assert(readOnly.Contains(before.Values.Count(s=>s.Kind=="INSERT")+" 个静态块参照")&&readOnly.Contains("操作清单"),
                        "Misleading read-only result");
                    var text=before.First(p=>p.Value.Kind=="TEXT"&&p.Value.Data[11]==0).Key;
                    var plan=Plan(hash,
                        Target("copy",sheet.EditHandle,"\"by\":[0,35]"),
                        Target("move",sheet.EditHandle,"\"by\":[0,-25]"),
                        Target("setText",text,"\"text\":\"TESTED\""),
                        @"{""op"":""line"",""layer"":""A-NEW"",""a"":[1,5],""b"":[280,6]}",
                        @"{""op"":""circle"",""layer"":""A-EDGE"",""center"":[100,100],""radius"":40}",
                        @"{""op"":""arc"",""layer"":""A-EDGE"",""center"":[200,80],""radius"":32,""start"":270,""end"":30}",
                        @"{""op"":""polyline"",""layer"":""A-NEW"",""points"":[[1,2],[3,4],[5,2]],""closed"":true}",
                        @"{""op"":""text"",""layer"":""A-NOTE"",""at"":[20,400],""text"":""Sample"",""height"":150,""rotation"":90}");
                    List<Change> changes;
                    string output=TrialDrawing.Render(src,dst,plan,out changes);
                    quiet();
                    Assert(output==Codec.HashFile(dst)&&Codec.HashFile(src)==hash&&hash==sheet.Sha256,"File hash mismatch");
                    var after=Read(dst);
                    var actual=Step.Diff(before,after);
                    Assert(changes.Count==8&&changes.Count(c=>c.Before==null)==6&&actual.Count==changes.Count,"Diff size");
                    foreach(var row in changes){
                        var other=actual.Single(c=>c.Handle==row.Handle);
                        Assert(Shape.Same(row.Before,other.Before)&&Shape.Same(row.After,other.After)&&row.Origin==null,
                            "Incorrect observed diff");
                    }
                    var prior=before[sheet.EditHandle].Data;
                    var moved=after[sheet.EditHandle].Data;
                    Assert(after[text].Name=="TESTED"&&Shape.Near(moved[1],prior[1]-25)&&Shape.Near(moved[4],prior[4]-25),
                        "Unexpected move or label");
                    Assert(changes.Count(c=>c.Before==null&&c.After.Kind=="LINE"&&Shape.Near(c.After.Data[1],prior[1]+35))==1,
                        "Copy did not use original location");
                    log.WriteLine(key+" 8 operations, 6 additions, preserved "+(before.Count-2)+" other objects");
                    result.Add("\""+key+"\":{\"before\":\""+hash+"\",\"after\":\""+output+"\"}");
                }
                Repeat(folder,quiet,log);
                BlockCases(folder,quiet,log);
                Protection(root,folder,office.Sheets[0],quiet,log);
                quiet();
            }
            using(var file=new StreamWriter(Path.Combine(root,"pass.json"))){
                file.Write("{"+String.Join(",",result)+"}");
            }
        }catch(System.Exception ex){File.WriteAllText(Path.Combine(root,"failure.txt"),ex.ToString());}
    }
}
