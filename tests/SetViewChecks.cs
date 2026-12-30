// Only compiled by tests/setview_host.py. Never included in the plug-in.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace PlotNib {
    public sealed partial class Commands {
        static int checkedViews;
        static void AssertView(bool flag,string what){
            if(!flag)throw new InvalidOperationException(what);
            checkedViews++;
        }
        static void RejectView(Action a,string msg){
            try{a();}catch(InvalidDataException e){
                AssertView(e.Message.Contains(msg),"Unexpected rejection: "+e.Message);
                return;
            }
            throw new InvalidOperationException("Not rejected: "+msg);
        }
        static DrawingContext DemoView(SheetRef sheet,string text){
            var data=new DrawingContext{name=sheet.Name,sha=sheet.Sha,unit="Millimeters"};
            data.layers.Add(new ContextLayer{name="0",style="Continuous",color=7});
            data.rows.Add(new ContextRow{h="A1",type="TEXT",layer="0",text=text});
            return data;
        }
        [CommandMethod("DWGTESTSETRESTORE",CommandFlags.NoUndoMarker)]
        public static void RestoreOnlyFixture(){
            try{
                string root=Path.GetDirectoryName(Current.Name);
                AssertView(File.Exists(Path.Combine(root,"only-synthetic-setview"))&&Path.GetFileName(Current.Name)=="front.dwg",
                    "Only the disposable worktree fixture can be restored.");
                var store=new ProjectStore(root);var before=store.Head();var goal=store.Get(1);
                AssertView(before.Origin!=null&&before.Number==2&&before.Sheets.Length==5&&
                    before.Sheets.Where(s=>s.Sha!=goal.Sheet(s.Name).Sha).Single().Name=="plan.dwg","staged worktree");
                var after=store.Restore(before,goal);
                AssertView(after.Number==3&&after.Sheet("plan.dwg").Version==3,"fixture version");
                Say(Current,"PLOTNIB_TEST_RESTORED "+after.Code);
            }catch(System.Exception e){Say(Current,"SET_VIEW_CHECK_FAILED "+e);}
        }
        static DrawingContext Ready(SheetRef sheet){
            var ctx=DemoView(sheet,"安全的图纸 <text> & ,\"rows\":[{}],\"selected\":[]");
            ctx.rows[0].type="LINE";ctx.rows[0].parts.Add(new object[]{0,0D,0D,1D,3D});
            return ctx;
        }
        static void TestCache(string dir,ProjectStamp head){
            Directory.CreateDirectory(Path.Combine(dir,"tasks"));
            head.Series=Guid.NewGuid().ToString("N");
            var sheet=head.Sheets[0];var chosen=new[]{sheet};
            var ctx=Ready(sheet);
            AssertView(SetViewCache.Eligible(ctx),"valid context did not qualify");
            ctx.rows[0].partial=true;AssertView(!SetViewCache.Eligible(ctx),"partial accepted");ctx.rows[0].partial=false;
            ctx.rows[0].type="TCH_WALL";AssertView(!SetViewCache.Eligible(ctx),"professional object accepted");
            ctx=Ready(sheet);ctx.rows[0].locked=true;AssertView(!SetViewCache.Eligible(ctx),"locked accepted");
            ctx=Ready(sheet);ctx.incomplete=1;AssertView(!SetViewCache.Eligible(ctx),"incomplete accepted");
            ctx=Ready(sheet);ctx.unit="Undefined";AssertView(!SetViewCache.Eligible(ctx),"unit unknown");
            ctx=Ready(sheet);ctx.rows[0].type="DIMENSION";
            AssertView(!SetViewCache.Eligible(ctx),"unmeasured dimension accepted");
            ctx.rows[0].measure=Double.NaN;AssertView(!SetViewCache.Eligible(ctx),"NaN dimension accepted");
            ctx.rows[0].measure=Double.PositiveInfinity;AssertView(!SetViewCache.Eligible(ctx),"infinite dimension accepted");
            ctx.rows[0].measure=3200;ctx.trialBlock="format";
            AssertView(SetViewCache.Eligible(ctx),"complete legacy dimension rejected");
            ctx.rows[0].type="INSERT";ctx.rows[0].block="mirror";ctx.rows[0].measure=null;ctx.trialBlock="structure";
            AssertView(SetViewCache.Eligible(ctx),"view-only symbol rejected");
            ctx.rows[0].guard="nested-proxy:UNKNOWN";
            AssertView(!SetViewCache.Eligible(ctx),"guarded symbol accepted");
            foreach(string why in new[]{"unknown","space","size","security","new policy"}){
                ctx=Ready(sheet);ctx.trialBlock=why;
                AssertView(!SetViewCache.Eligible(ctx),"unsafe view restriction "+why);
            }
            string index=Path.Combine(dir,"tasks",SetViewCache.Filename);
            var c=new SetViewCache(dir,head);
            c.Load(chosen);
            byte[] raw=SetView.Encode(head,chosen,Ready,c);
            string prefix=SetView.Publish(dir,head,raw,SetView.Page(raw),()=>{},c);
            c.Save(prefix,raw);
            Func<SheetRef,bool> hit=s=>{
                var lookup=new SetViewCache(dir,head);lookup.Load(new[]{s});byte[] data;
                return lookup.Fetch(s,out data);
            };
            AssertView(hit(sheet),"verified entry missing");
            AssertView(!hit(new SheetRef{Name="other.dwg",Version=1,Sha=sheet.Sha}),"wrong name");
            AssertView(!hit(new SheetRef{Name=sheet.Name,Version=1,Sha=new string('c',64)}),"wrong DWG digest");
            var original=SetViewCache.Scope(head);
            var intact=File.ReadAllBytes(index);
            Action<Action<SetCachePart>> test=change=>{
                var pages=Codec.Decode<SetCacheSnapshot[]>(ProtectedData.Unprotect(intact,original,DataProtectionScope.CurrentUser));
                change(pages[0].Parts[0]);
                var bytes=ProtectedData.Protect(Codec.Encode(pages),original,DataProtectionScope.CurrentUser);
                File.WriteAllBytes(index,bytes);AssertView(!hit(sheet),"invalid protected record reused");
            };
            test(p=>p.Unit=null);test(p=>p.Unit="Meters");test(p=>p.Name="");test(p=>p.Name=null);
            test(p=>p.TrialBlock="format");test(p=>p.TrialBlock="unknown");
            test(p=>p.Offset++);test(p=>p.Length=Int32.MaxValue);test(p=>p.Digest=new string('c',64));
            var changed=ProtectedData.Protect(ProtectedData.Unprotect(intact,original,DataProtectionScope.CurrentUser),
                Encoding.UTF8.GetBytes("old-cache-build"),DataProtectionScope.CurrentUser);
            File.WriteAllBytes(index,changed);AssertView(!hit(sheet),"older format reused");
            File.WriteAllBytes(index,intact);head.Series=Guid.NewGuid().ToString("N");
            AssertView(!hit(sheet),"different project reused");
        }
        [CommandMethod("DWGTESTSETDIMS",CommandFlags.NoUndoMarker)]
        public static void CreateDimensionFixtures(){
            string root=Path.GetDirectoryName(Current.Name);
            if(!File.Exists(Path.Combine(root,"only-synthetic-setview"))||Directory.Exists(Path.Combine(root,".plotnib")))return;
            var prior=HostApplicationServices.WorkingDatabase;
            foreach(var version in new[]{DwgVersion.AC1027,DwgVersion.AC1032}){
                string path=Path.Combine(root,version==DwgVersion.AC1027?"AC1027.dwg":"AC1032.dwg");
                AssertView(!File.Exists(path),"test fixture already exists");
                using(var db=new Database(true,true))try{
                    HostApplicationServices.WorkingDatabase=db;
                    db.Insunits=UnitsValue.Millimeters;
                    using(var tx=db.TransactionManager.StartTransaction()){
                        var blocks=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
                        var model=(BlockTableRecord)tx.GetObject(blocks[BlockTableRecord.ModelSpace],OpenMode.ForWrite);
                        var def=new BlockTableRecord{Name="NonUniform"};
                        blocks.Add(def);tx.AddNewlyCreatedDBObject(def,true);
                        var line=new Line(Point3d.Origin,new Point3d(80,40,0));
                        def.AppendEntity(line);tx.AddNewlyCreatedDBObject(line,true);
                        var insert=new BlockReference(Point3d.Origin,def.ObjectId){ScaleFactors=new Scale3d(1,2,1)};
                        model.AppendEntity(insert);tx.AddNewlyCreatedDBObject(insert,true);
                        var dim=new RotatedDimension(0,Point3d.Origin,new Point3d(80,0,0),
                            new Point3d(0,-15,0),"",db.Dimstyle);
                        model.AppendEntity(dim);tx.AddNewlyCreatedDBObject(dim,true);
                        dim.RecomputeDimensionBlock(true);
                        tx.Commit();
                    }
                    db.SaveAs(path,version);
                }finally{HostApplicationServices.WorkingDatabase=prior;}
            }
            Say(Current,"PLOTNIB_TEST_DIMS");
        }
        [CommandMethod("DWGTESTSETXREF")]
        public static void CreateSyntheticXref(){
            string root=Path.GetDirectoryName(Current.Name);
            if(!File.Exists(Path.Combine(root,"only-synthetic-setview"))||Directory.Exists(Path.Combine(root,".plotnib")))return;
            var db=Current.Database;
            using(var tx=db.TransactionManager.StartTransaction()){
                ObjectId id=db.AttachXref(Path.Combine(root,"front.dwg"),"FixtureReference");
                if(id.IsNull)return;
                var space=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
                using(var br=new BlockReference(Point3d.Origin,id)){
                    space.AppendEntity(br);
                    tx.AddNewlyCreatedDBObject(br,true);
                }
                tx.Commit();
            }
            Say(Current,"PLOTNIB_TEST_XREF");
        }
        [CommandMethod("DWGTESTSETVIEW",CommandFlags.NoUndoMarker)]
        public static void TestSetView(){
            checkedViews=0;
            try{
                string guard=Path.Combine(Path.GetDirectoryName(Current.Name),"only-synthetic-setview");
                AssertView(File.Exists(guard),"Test requires a scratch drawing.");
                string dir=Path.Combine(Path.GetTempPath(),"set-check-"+Guid.NewGuid().ToString("N").Substring(0,8));
                var sheets=Enumerable.Range(1,9).Select(i=>new SheetRef{Name="S"+i+".dwg",
                    Sha=new string((char)(48+i),64),Version=i}).ToArray();
                var head=new ProjectStamp{Id=new string('d',64),Number=10,Sheets=sheets};
                string[] names=sheets.Select(s=>s.Name).ToArray();
                var selected=SetView.Choose(head,names.Take(8).ToArray());
                AssertView(selected.Length==8&&selected.Last().Version==8,"eight sheets");
                RejectView(()=>SetView.Choose(head,names),"1 至 8");
                RejectView(()=>SetView.Choose(head,new string[0]),"1 至 8");
                RejectView(()=>SetView.Choose(head,new[]{"S1.dwg","s1.DWG"}),"1 至 8");
                RejectView(()=>SetView.Choose(head,new[]{"non-member.dwg"}),"不在这套项目");
                RejectView(()=>SetView.Choose(head,new[]{"../S1.dwg"}),"同文件夹");
                var payload=SetView.Encode(head,selected,s=>DemoView(s,"第二层 </script><div>&\u2028结束"));
                string safe=Encoding.UTF8.GetString(payload);
                AssertView(!safe.Contains("<")&&!safe.Contains(">")&&!safe.Contains("&")&&
                    safe.Contains("\\u003c")&&safe.Contains("\\u003e")&&safe.Contains("\\u0026"),"raw text escaped");
                string slot="<script type=\"application/json\" id=\"set-snapshot\">null</script>";
                string meta="<meta name=\"set-sha256\" content=\"\">";
                var page=SetView.Render(payload,meta+slot);
                var text=Encoding.UTF8.GetString(page);
                AssertView(text.Contains(">"+safe+"</script>")&&text.Contains(Codec.Hash(payload)),"visible bytes and SHA");
                RejectView(()=>SetView.Render(payload,meta+meta+slot),"占位符");
                RejectView(()=>SetView.Render(payload,slot),"占位符");
                RejectView(()=>SetView.Render(payload,meta+slot+slot),"占位符");
                RejectView(()=>SetView.Render(Encoding.UTF8.GetBytes("<x>"),meta+slot),"格式异常");
                RejectView(()=>SetView.Encode(head,selected,s=>DemoView(sheets[8],"wrong")),"不一致");
                RejectView(()=>SetView.Encode(head,selected,s=>{
                    var ctx=DemoView(s,"");ctx.rows.AddRange(Enumerable.Repeat(ctx.rows[0],100000));return ctx;
                }),"单图预览");
                RejectView(()=>SetView.Encode(head,selected,s=>{
                    var ctx=DemoView(s,"");ctx.layers.AddRange(Enumerable.Repeat(ctx.layers[0],10000));return ctx;
                }),"单图预览");
                RejectView(()=>SetView.Encode(head,selected,s=>{
                    var ctx=DemoView(s,"");ctx.rows[0].parts.AddRange(Enumerable.Repeat(new object[10],400001));return ctx;
                }),"单图预览");
                string large=new string('<',1024*1024);
                int count=0;
                RejectView(()=>SetView.Encode(head,selected,s=>{count++;return DemoView(s,large);}),"45 MiB");
                AssertView(count==8,"limit must count escaped UTF-8 bytes across sheets");
                string taskDir=Path.Combine(dir,"tasks");int tick=0;
                RejectView(()=>SetView.Publish(dir,head,payload,page,()=>{
                    if(++tick==2)throw new InvalidDataException("changed after publication");
                }),"changed after publication");
                AssertView(tick==2&&!Directory.EnumerateFiles(taskDir).Any(),"rollback");
                var prefix=SetView.Publish(dir,head,payload,page,()=>{});
                AssertView(Codec.HashFile(prefix+".json")==Codec.Hash(payload)&&
                    Codec.HashFile(prefix+".html")==Codec.Hash(page),"files");
                File.WriteAllText(prefix+".json","tampered");
                RejectView(()=>SetView.Publish(dir,head,payload,page,()=>{}),"已被改动");
                AssertView(File.ReadAllText(prefix+".json")=="tampered","existing files preserved");
                var store=new ProjectStore(Path.GetDirectoryName(Current.Name));
                var stale=store.Head();
                stale.Id=stale.Id==head.Id?new string('a',64):head.Id;
                RejectView(()=>store.ViewSet(stale,new[]{stale.Sheets[0].Name},()=>{}),"项目版本已变化");
                TestCache(Path.Combine(dir,"probe"),head);
                Say(Current,"PLOTNIB_SET_VIEW_CHECKS "+checkedViews);
            }catch(System.Exception e){Say(Current,"SET_VIEW_CHECK_FAILED "+e.ToString());}
        }
    }
}
