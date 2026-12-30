// Read the saved files, never the live editor's transient geometry. A changed
// drawing is compared with its exact registered bytes, including non-members.
using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using File=System.IO.File;

namespace PlotNib {
    public sealed class AxisDelta {
        public string handle,layer,name,kind,reason;
        public double[] before,after;
    }
    public sealed class AxisReportSheet {
        public string file,sha,@base,status,issue;
        public int count;
        public AxisMember[] members;
        public List<AxisDelta> changes=new List<AxisDelta>();
    }
    public sealed class AxisReport {
        public string format="plotnib/axis-review/1",axis,direction,status;
        public int at,minimum,maximum;
        public List<AxisReportSheet> sheets=new List<AxisReportSheet>();
    }
    internal static partial class AxisEdit {
        sealed class Item {
            internal string Signature,BlockKey,Name,Layer;
            internal double[] Box,Point;
            internal bool Obstacle;
            internal double[][] Segments;
        }
        sealed class Page {
            internal string Layers;
            internal Dictionary<string,Item> Items=new Dictionary<string,Item>();
        }
        static double[] Box(Entity e){
            var b=e.GeometricExtents;
            return new[]{b.MinPoint.X,b.MinPoint.Y,b.MaxPoint.X,b.MaxPoint.Y};
        }
        static string BlockGeometry(BlockReference b,Transaction tr,Dictionary<ObjectId,string> defs,CadShapes reader){
            var id=b.BlockTableRecord;string digest;
            if(defs.TryGetValue(id,out digest))return digest;
            var def=(BlockTableRecord)tr.GetObject(id,OpenMode.ForRead);
            Check(!b.IsDynamicBlock&&!def.IsAnonymous&&!def.IsDependent&&!def.IsFromExternalReference&&
                !def.IsFromOverlayReference&&!def.HasAttributeDefinitions&&!def.IsLayout&&b.AttributeCollection.Count==0,
                "块需在原宿主核实 #"+Key(b));
            // Unsupported nested geometry must not turn into two equal null hashes.
            var parts=new List<string>{def.Name,Mark(def.Origin)};
            foreach(ObjectId child in def){
                var e=(Entity)tr.GetObject(child,OpenMode.ForRead);
                Check(e.Visible&&!e.IsAProxy&&!e.HasFields&&parts.Count<=5000,"块内含特殊对象 #"+Key(b));
                var s=e as Solid;var pt=e as DBPoint;
                if(s!=null)parts.Add(Tag(e)+String.Join(";",Enumerable.Range(0,4).Select(i=>Mark(s.GetPointAt((short)i)))));
                else if(pt!=null)parts.Add(Tag(e)+Mark(pt.Position));
                else{
                    Check(e is Line||e is Arc||e is Circle||e is Polyline||e is DBText,"块定义超出可核对范围 #"+Key(b));
                    parts.Add(Tag(e)+"|"+String.Join(";",Points(e).Select(Mark)));
                }
            }
            parts.Add(reader.Definition(id)??"");
            digest=Codec.Hash(Codec.Encode(parts));defs.Add(id,digest);
            return digest;
        }
        static Page Projection(string file,AxisSheet s){
            return Open(file,db=>{
                var ctx=TaskPageExport.ReadDatabase(db,s.file,s.sha,null);
                Check(ctx.incomplete==0,"存在不完整的模型投影，请在专业宿主中复核。");
                var rows=ctx.rows.ToDictionary(r=>r.h);
                var page=new Page{Layers=Codec.Hash(Codec.Encode(ctx.layers.OrderBy(l=>l.name,StringComparer.Ordinal).ToArray()))};
                var defs=new Dictionary<ObjectId,string>();
                using(var tr=db.TransactionManager.StartOpenCloseTransaction()){
                    var layerProps=new List<string>{page.Layers};
                    foreach(ObjectId lid in (LayerTable)tr.GetObject(db.LayerTableId,OpenMode.ForRead)){
                        var layer=(LayerTableRecord)tr.GetObject(lid,OpenMode.ForRead);
                        layerProps.Add(layer.Name+"|"+layer.IsOff+"|"+layer.IsFrozen+"|"+layer.IsPlottable+"|"+layer.LineWeight+"|"+layer.Color.ColorNameForDisplay);
                    }
                    page.Layers=Codec.Hash(Codec.Encode(layerProps));
                    var reader=new CadShapes(db,tr);
                    var ms=(BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForRead);
                    foreach(ObjectId id in ms){
                        if(id.IsErased)continue;
                        var e=(Entity)tr.GetObject(id,OpenMode.ForRead);
                        var h=Key(e);
                        Check(rows.ContainsKey(h)&&!e.IsAProxy&&e.Visible&&!e.HasFields&&!rows[h].partial,
                            "模型中含无法核对的对象 #"+h);
                        var shape=reader.Get(id);
                        Check(shape!=null,"无法读取 #"+h);
                        var b=e as BlockReference;var d=e as RotatedDimension;
                        string detail=Tag(e)+"|"+String.Join(";",Points(e).Select(Mark));
                        if(d!=null)detail+="|"+Mark(d.DimLinePoint)+"|"+Mark(d.TextPosition)+"|"+d.UsingDefaultTextPosition+
                            "|"+Code(rows[h].measure.Value)+"|"+Code(d.Oblique);
                        string def=b==null?null:BlockGeometry(b,tr,defs,reader);
                        var item=new Item{Layer=e.Layer,Name=b==null?e.GetRXClass().DxfName:b.Name,Box=Box(e)};
                        item.Obstacle=b!=null||e is DBText||e is Line||e is Arc||e is Circle||e is Polyline;
                        var pl=e as Polyline;
                        if(pl!=null&&pl.NumberOfVertices>1&&Enumerable.Range(0,pl.NumberOfVertices).All(k=>pl.GetBulgeAt(k)==0)){
                            var ends=Points(pl);
                            item.Segments=Enumerable.Range(0,ends.Length-(pl.Closed?0:1)).Select(k=>{
                                var u=ends[k];var v=ends[(k+1)%ends.Length];
                                return new[]{Math.Min(u.X,v.X),Math.Min(u.Y,v.Y),Math.Max(u.X,v.X),Math.Max(u.Y,v.Y)};
                            }).ToArray();
                        }
                        item.Signature=Codec.Hash(Codec.Encode(new[]{detail,def,Codec.Hash(Codec.Encode(shape)),Codec.Hash(Codec.Encode(rows[h]))}));
                        if(b!=null&&b.GetType()==typeof(BlockReference)&&shape.Reason==null&&Codec.IsSha(shape.Definition)&&
                            shape.Data.Length==10&&b.Normal.IsEqualTo(Vector3d.ZAxis)&&Near(b.Position.Z,0)&&
                            !rows[h].locked&&ctx.layers.Any(l=>l.name==b.Layer&&!l.locked&&!l.off)){
                            item.Point=new[]{b.Position.X,b.Position.Y};
                            shape.Data[0]=shape.Data[1]=0;
                            item.BlockKey=Codec.Hash(Codec.Encode(new[]{def,Codec.Hash(Codec.Encode(shape))}));
                        }
                        page.Items.Add(h,item);
                    }
                    tr.Commit();
                }
                Check(page.Items.Count==rows.Count,"模型空间投影数量不一致。");
                return page;
            });
        }
        static void VerifyPositions(string file,AxisSheet s,AxisLink link){
            if(s.members.Length==0)return;
            Open(file,db=>{
                using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                    var model=SymbolUtilityServices.GetBlockModelSpaceId(db);
                    foreach(var m in s.members){
                        var id=CadShapes.Find(db,m.handle);
                        Check(!id.IsNull&&!id.IsErased,"缺少登记对象 #"+m.handle);
                        var e=tx.GetObject(id,OpenMode.ForRead) as Entity;
                        Check(e!=null&&e.OwnerId==model,"已离开模型空间 #"+m.handle);
                        Bound(e,m,Points(e),link.at,link.direction=="X",tx);
                    }
                    tx.Commit();
                }
                return true;
            });
        }
        static bool ClearOfAxis(Item item,AxisSheet s,Page old,AxisLink link){
            int x=link.direction=="X"?0:1;
            var a=item.Box;
            // Cover the complete allowed sweep, including off-centre doors and
            // neighbouring wall returns. This is a conservative 2-D envelope.
            foreach(var member in s.members){
                if(member.role!="opening"&&member.role!="column"&&member.role!="wall")continue;
                var b=old.Items[member.handle].Box;
                if(a[x]<=b[x+2]+(link.maximum-link.at)&&a[x+2]>=b[x]+(link.minimum-link.at)&&
                   a[1-x]<=b[3-x]&&a[3-x]>=b[1-x])return false;
            }
            return a[x+2]<link.minimum||a[x]>link.maximum;
        }
        static bool ClearOfObjects(string handle,Item item,Page now){
            // Only a collision warning, not an architectural clearance calculation.
            // Avoid enclosing the whole building in the AABB of a bent wall or border.
            var a=item.Box;
            foreach(var p in now.Items){
                if(handle==p.Key)continue;
                var other=p.Value;var b=other.Box;
                if(!other.Obstacle||a[0]>b[2]||b[0]>a[2]||a[1]>b[3]||b[1]>a[3])continue;
                if(other.Segments==null||other.Segments.Any(z=>a[0]<=z[2]&&z[0]<=a[2]&&a[1]<=z[3]&&z[1]<=a[3]))return false;
            }
            return true;
        }
        static bool Translation(Item a,Item b){
            if(a.BlockKey==null||b.BlockKey!=a.BlockKey)return false;
            double dx=b.Point[0]-a.Point[0],dy=b.Point[1]-a.Point[1];
            if(Near(dx,0)&&Near(dy,0))return false;
            return Enumerable.Range(0,4).All(i=>Near(a.Box[i]+(i%2==0?dx:dy),b.Box[i]));
        }
        static void Compare(AxisReportSheet row,AxisSheet sheet,AxisLink link,Page old,Page now){
            var free=new HashSet<string>(sheet.movable??new string[0]);
            var bound=new HashSet<string>(sheet.members.Select(m=>m.handle));
            bool ok=old.Layers==now.Layers;
            if(!ok)row.issue="图层状态或属性发生变化。";
            foreach(var h in old.Items.Keys.Union(now.Items.Keys).OrderBy(k=>k,StringComparer.Ordinal)){
                Item a,b;old.Items.TryGetValue(h,out a);now.Items.TryGetValue(h,out b);
                if(a!=null&&b!=null&&a.Signature==b.Signature)continue;
                bool move=a!=null&&b!=null&&free.Contains(h)&&!bound.Contains(h)&&Translation(a,b);
                bool allowed=move&&ClearOfAxis(b,sheet,old,link)&&ClearOfObjects(h,b,now);
                var item=b??a;
                string reason=a==null?"新增图元，核对是否需要跟随":b==null?"对象缺失，核对删除或重建":
                    bound.Contains(h)?"绑定对象或其定义已变":allowed?"已登记的独立块仅平移，需核对新位置":
                    move?"新位置与模型图元或联动范围重叠，需复核":"图元或块定义变化，需重新核实";
                ok&=allowed;
                Check(row.changes.Count<4096,"变化超过 4096 项，必须分图复核。");
                row.changes.Add(new AxisDelta{handle=h,layer=item.Layer,name=item.Name,reason=reason,
                    kind=a==null?"added":b==null?"removed":allowed?"move":"changed",
                    before=a==null?null:a.Box,after=b==null?null:b.Box});
            }
            if(ok&&row.changes.Count==0)row.issue="文件已重存，受检模型几何一致。请核对布局和非几何属性。";
            row.status=ok?"review":"blocked";
        }
        static Page Baseline(string root,AxisSheet s,AxisLink link){
            string dir=Path.Combine(root,"axis-base"),path=Path.Combine(dir,s.file);
            Codec.Plain(dir);Codec.Plain(path);
            bool temp=false;
            if(!File.Exists(path)){
                var history=new History(Path.Combine(root,s.file));
                Codec.Require(history.Exists,"缺少基准。请在 axis-base 放入登记时的原 DWG 或保留原版本库。");
                var rev=history.Recent(512).FirstOrDefault(v=>v.Sha256==s.sha);
                Check(rev!=null,"最近 512 个版本内没有基准，请在 axis-base 放入原 DWG。");
                path=Path.Combine(root,".axis-base-"+Guid.NewGuid().ToString("N")+".dwg");
                history.Export(rev.Number,path);temp=true;
            }
            try{
                Check(new FileInfo(path).Length<=67108864&&Codec.HashFile(path)==s.sha,"基准图与登记版本不一致。");
                VerifyPositions(path,s,link);
                var page=Projection(path,s);
                Check(Codec.HashFile(path)==s.sha,"基准图已变。");
                return page;
            }finally{if(temp&&File.Exists(path)&&Codec.HashFile(path)==s.sha)File.Delete(path);}
        }
        internal static AxisReport Review(string root,AxisLink link){
            var report=new AxisReport{axis=link.axis,direction=link.direction,at=link.at,
                minimum=link.minimum,maximum=link.maximum};
            foreach(var s in link.sheets){
                var row=new AxisReportSheet{file=s.file,@base=s.sha,members=s.members,status="ready"};
                report.sheets.Add(row);
                try{
                    var path=Path.Combine(root,s.file);Codec.Plain(path);
                    Check(File.Exists(path)&&new FileInfo(path).Length<=67108864,"缺少本地文件或文件超限。");
                    row.sha=Codec.HashFile(path);
                    if(row.sha==s.sha)continue;
                    var old=Baseline(root,s,link);
                    // AutoCAD can hold the source DWG open for writing. Read a pinned, byte-identical copy.
                    var scratch=Path.Combine(root,".axis-input-"+Guid.NewGuid().ToString("N")+".dwg");
                    File.Copy(path,scratch,false);
                    try{
                        Check(Codec.HashFile(scratch)==row.sha,"复制期间文件已变。");
                        var now=Projection(scratch,s);row.count=now.Items.Count;
                        Compare(row,s,link,old,now);
                        if(row.status=="review")VerifyPositions(scratch,s,link);
                    }finally{if(File.Exists(scratch)&&Codec.HashFile(scratch)==row.sha)File.Delete(scratch);}
                    Check(Codec.HashFile(path)==row.sha,"验算期间源图变化，请重试。");
                }catch(System.Exception ex){row.status="blocked";row.issue=ex.Message;}
            }
            report.status=report.sheets.Any(s=>s.status=="blocked")?"blocked":
                report.sheets.Any(s=>s.status=="review")?"review":"ready";
            return report;
        }
        internal static string SaveReport(string root,AxisReport report){
            var folder=Path.Combine(root,"AxisReview-"+Guid.NewGuid().ToString("N").Substring(0,12));
            Codec.DirectoryAt(folder);
            var bytes=Codec.Encode(report);
            Check(bytes.Length<=8388608,"检查报告过大，请分图核对。");
            Codec.NewFile(Path.Combine(folder,"axis-review.json"),bytes);
            var file=Path.Combine(folder,"index.html");
            using(var stream=typeof(AxisEdit).Assembly.GetManifestResourceStream("PlotNib.AxisReview"))
            using(var reader=new StreamReader(stream,Encoding.UTF8)){
                var template=reader.ReadToEnd();
                Check(template.Contains("__AXIS_JSON__"),"缺少检查页模板。");
                var page=template.Replace("__AXIS_JSON__",Encoding.UTF8.GetString(bytes).Replace("<","\\u003c"));
                Codec.NewFile(file,Encoding.UTF8.GetBytes(page));
            }
            return file;
        }
        internal static string Rebase(string root,AxisLink link,AxisReport report){
            Check(report.status=="review","仅允许复核通过的候选。");
            var updated=Codec.Decode<AxisLink>(Codec.Encode(link));
            foreach(var s in updated.sheets)s.sha=report.sheets.Single(r=>r.file==s.file).sha;
            Check(Matches(updated,root),"检查后又有图纸改动，请重新检查。");
            string id=Guid.NewGuid().ToString("N").Substring(0,12);
            var stage=Path.Combine(root,".relink-"+id);var dest=Path.Combine(root,"Relink-"+id);
            Check(!Directory.Exists(stage)&&!File.Exists(stage),"副本路径冲突。");
            Codec.DirectoryAt(stage);
            foreach(var s in updated.sheets)File.Copy(Path.Combine(root,s.file),Path.Combine(stage,s.file),false);
            Check(Matches(updated,stage),"复制时图纸发生改变。");
            var store=new ProjectStore(stage);
            var start=store.Create(updated.sheets.Select(s=>s.file),"复核后续用 "+link.axis+" 轴，保留手改");
            Check(start.Code=="p0001"&&store.Verify(System.Threading.CancellationToken.None).Issues.Count==0,
                "新项目校验未通过。");
            Codec.NewFile(Path.Combine(stage,Link),Codec.Encode(updated));
            Codec.NewFile(Path.Combine(stage,"axis-review.json"),Codec.Encode(report));
            Check(Matches(updated,stage)&&Matches(updated,root),"发布前文件已变，请重试。");
            Directory.Move(stage,dest);return dest;
        }
    }
    public sealed partial class Commands {
        static string reviewedRoot;
        static AxisReport reviewedAxis;
        static readonly Dictionary<string,int> findStep=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        [CommandMethod("DWGAXCHECK",CommandFlags.NoUndoMarker)]
        public static void AxisCheck(){
            var doc=Current;if(doc==null)return;
            try{
                reviewedAxis=null;
                AxisSaved(doc,null,null);
                var root=OfficeLocal(Path.GetDirectoryName(doc.Name));
                var link=AxisEdit.Read(root,Path.GetFileName(doc.Name),true);
                AxisSaved(doc,link,root);
                var report=AxisEdit.Review(root,link);
                var page=AxisEdit.SaveReport(root,report);
                reviewedRoot=root;reviewedAxis=report;findStep.Clear();
                foreach(var r in report.sheets){
                    Say(doc,r.file+"   "+(r.status=="ready"?"原版一致":r.status=="review"?"待核对":"需重新绑定")+
                        "  绑定 "+r.members.Length+"  变化 "+r.changes.Count+" "+(r.issue??""));
                    foreach(var c in r.changes.Take(12))Say(doc,"#"+c.handle+"  "+c.name+"  "+c.reason);
                }
                Say(doc,"DWGAXCHECK_RESULT "+report.status+" "+page);
                if(Desktop&&Dialogs){
                    try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page){UseShellExecute=true});}
                    catch(System.Exception){Say(doc,"请用浏览器打开上述本地报告。");}
                }
                if(report.status!="review")return;
                Say(doc,"仅检查支持的模型空间几何。请核对文件、布局和家具位置，不会覆盖当前图或历史。");
                if(!String.Equals(Ask(doc,"核对无误后输入 COPY 生成独立续用副本，其他输入只保留报告"),"COPY",StringComparison.OrdinalIgnoreCase))return;
                AxisSaved(doc,link,root);
                var fresh=AxisEdit.Read(root,Path.GetFileName(doc.Name),true);
                Codec.Require(Codec.Hash(Codec.Encode(fresh))==Codec.Hash(Codec.Encode(link)),"绑定已改变，请重新检查。");
                Say(doc,"DWGAXCHECK_CREATED "+AxisEdit.Rebase(root,link,report));
            }catch(System.Exception e){Say(doc,"DWGAXCHECK_REJECTED "+e.Message);}
        }
        [CommandMethod("DWGAXFIND",CommandFlags.NoUndoMarker|CommandFlags.Redraw)]
        public static void AxisFind(){
            var doc=Current;if(doc==null)return;
            try{
                AxisSaved(doc,null,null);
                Codec.Require(reviewedAxis!=null&&ProjectStore.Same(reviewedRoot,Path.GetDirectoryName(doc.Name)),
                    "请在本次 CAD 会话中先执行 DWGAXCHECK。");
                var row=reviewedAxis.sheets.SingleOrDefault(r=>ProjectStore.Same(r.file,Path.GetFileName(doc.Name)));
                Codec.Require(row!=null&&row.sha!=null&&Codec.HashFile(doc.Name)==row.sha,"切到对应图纸或重新核对版本。");
                var changed=row.changes.Where(c=>c.after!=null).ToArray();
                var handles=changed.Length==0?row.members.Select(m=>m.handle).ToArray():changed.Select(c=>c.handle).ToArray();
                Codec.Require(handles.Length!=0,"本图没有可定位的报告对象。");
                int index;findStep.TryGetValue(row.file,out index);
                var prompt=new PromptStringOptions("\n输入本图句柄，或回车定位第 "+(index+1)+"/"+handles.Length+" 项 <"+handles[index]+"> ");
                var answer=doc.Editor.GetString(prompt);
                if(answer.Status!=PromptStatus.OK&&answer.Status!=PromptStatus.None)return;
                var h=String.IsNullOrWhiteSpace(answer.StringResult)?handles[index]:answer.StringResult.Trim().TrimStart('#').ToUpperInvariant();
                Codec.Require(row.members.Any(m=>m.handle==h)||row.changes.Any(c=>c.handle==h&&c.after!=null),
                    "句柄未列入本图清单，或对象已删除。");
                var id=CadShapes.Find(doc.Database,h);
                Codec.Require(!id.IsNull&&!id.IsErased&&doc.Database.TileMode,"请在模型选项卡核实对象。");
                using(var tr=doc.Database.TransactionManager.StartOpenCloseTransaction()){
                    var e=tr.GetObject(id,OpenMode.ForRead) as Entity;
                    Codec.Require(e!=null&&e.OwnerId==SymbolUtilityServices.GetBlockModelSpaceId(doc.Database),
                        "仅支持模型空间图元。");
                    if(Desktop){
                        var box=e.GeometricExtents;
                        using(var v=doc.Editor.GetCurrentView()){
                            Codec.Require(v.ViewDirection.IsEqualTo(Vector3d.ZAxis)&&Math.Abs(v.ViewTwist)<1e-8,
                                "请在未扭转的世界俯视图定位。");
                            var m=box.MinPoint;var n=box.MaxPoint;var scale=v.Width/v.Height;
                            v.CenterPoint=new Point2d((m.X+n.X)*0.5-v.Target.X,(m.Y+n.Y)*0.5-v.Target.Y);
                            v.Height=Math.Max(1800,Math.Max((n.X-m.X)/scale,n.Y-m.Y)*2.5);v.Width=v.Height*scale;
                            doc.Editor.SetCurrentView(v);
                        }
                        doc.Editor.SetImpliedSelection(new[]{id});
                    }
                    var current=Array.IndexOf(handles,h);
                    if(current>=0)findStep[row.file]=(current+1)%handles.Length;
                    var rec=changed.FirstOrDefault(c=>c.handle==h);
                    Say(doc,"DWGAXFIND_FOUND #"+h+"  "+e.Layer+(rec==null?"":"  "+rec.name+"  "+rec.reason));
                    tr.Commit();
                }
            }catch(System.Exception ex){Say(doc,"DWGAXFIND_REJECTED "+ex.Message);}
        }
    }
}
