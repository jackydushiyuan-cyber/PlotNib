// Explicit, file-bound axis dependencies. Only side databases in an unpublished
// project can be written. A normal MOVE is deliberately never intercepted.
using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Host=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using File=System.IO.File;
namespace PlotNib {
    public sealed class AxisMember {
        public string handle,role,layer,name;
        public int[] points;
        public double[] offsets;
    }
    [System.Runtime.Serialization.DataContract]
    public sealed class AxisSheet {
        [System.Runtime.Serialization.DataMember] public string file,sha;
        [System.Runtime.Serialization.DataMember] public AxisMember[] members;
        [System.Runtime.Serialization.DataMember(EmitDefaultValue=false)] public string[] movable; // opt-in, unbound ordinary furniture references only
    }
    public sealed class AxisLink {
        public string format,axis,direction;
        public int at,minimum,maximum;
        public AxisSheet[] sheets;
    }

    internal static partial class AxisEdit {
        internal const string Link="axis-link.json", Start="axis-start.json";
        static void Check(bool ok,string msg){Codec.Require(ok,msg);}
        static bool Near(double a,double b){return Math.Abs(a-b)<1e-5;}
        static double Coord(Point3d p,bool x){return x?p.X:p.Y;}
        static string Key(Entity e){return e.Handle.ToString().ToUpperInvariant();}
        static string Code(double x){return Math.Round(x,5).ToString("0.#####",CultureInfo.InvariantCulture);}
        static string Mark(Point3d p){return Code(p.X)+","+Code(p.Y)+","+Code(p.Z);}
        internal static void Validate(AxisLink a){
            Check(a!=null&&a.format=="plotnib/axis/1"&&Regex.IsMatch(a.axis??"",@"\A[A-Z0-9]{1,8}\z")&&
                (a.direction=="X"||a.direction=="Y")&&a.minimum<a.maximum&&a.minimum>=-10000000&&
                a.maximum<=10000000&&a.at>=a.minimum&&a.at<=a.maximum&&a.sheets!=null&&
                a.sheets.Length>=1&&a.sheets.Length<=8,"轴线编号、坐标或文件格式有误。");
            var sheets=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var s in a.sheets){
                Check(s!=null,"缺少轴线图纸。");ProjectStore.SimpleName(s.file,true);
                Check(sheets.Add(s.file)&&Regex.IsMatch(s.sha??"",@"\A[a-f0-9]{64}\z")&&
                    s.members!=null&&s.members.Length<=512,"图名重复、摘要或对象清单无效。");
                var ids=new HashSet<string>();
                foreach(var m in s.members){
                    Check(m!=null&&Regex.IsMatch(m.handle??"",@"\A[1-9A-F][0-9A-F]{0,15}\z")&&ids.Add(m.handle)&&
                        !String.IsNullOrWhiteSpace(m.layer)&&m.points!=null&&m.offsets!=null&&
                        m.points.Length>0&&m.points.Length<=64&&m.points.Length==m.offsets.Length&&
                        m.points.All(i=>i>=0&&i<=4095)&&m.points.Distinct().Count()==m.points.Length&&
                        m.offsets.All(n=>Math.Abs(n)<100000)&&
                        new[]{"axis","head","wall","column","opening","label","dimension"}.Contains(m.role),
                        "图元绑定无效或句柄重复。");
                    if(m.role=="axis")Check(m.points.Length==2&&m.offsets.All(z=>Near(z,0)),"轴线必须绑定两端点。");
                }
                if(s.movable!=null)Check(s.movable.Length<=4096&&s.movable.All(h=>
                    Regex.IsMatch(h??"",@"\A[1-9A-F][0-9A-F]{0,15}\z")&&ids.Add(h)),"可移动块清单重复、格式错误或与绑定重叠。");
                Check(s.members.Length==0||s.members.Any(m=>m.role=="axis"),"联动图纸中缺少定位轴。");
            }
            Check(a.sheets.Any(s=>s.members.Length>0),"没有关联对象。");
        }
        internal static bool Matches(AxisLink a,string root){
            return a.sheets.All(s=>{
                string p=Path.Combine(root,s.file);Codec.Plain(p);
                return File.Exists(p)&&new FileInfo(p).Length<=67108864&&Codec.HashFile(p)==s.sha;
            });
        }
        internal static AxisLink Read(string root,string active,bool allowStale=false){
            AxisLink primary=null;
            ProjectStore.PlainChain(root);
            foreach(string name in new[]{Link,Start}){
                var p=Path.Combine(root,name);Codec.Plain(p);
                if(!File.Exists(p))continue;
                byte[] data;
                using(var f=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    Check(f.Length>0&&f.Length<=512*1024,"轴线清单为空或过大。");
                    using(var reader=new BinaryReader(f))data=reader.ReadBytes((int)f.Length);
                }
                var a=Codec.Decode<AxisLink>(data);Validate(a);
                if(name==Link)primary=a;
                Check(a.sheets.Any(s=>ProjectStore.Same(s.file,active)&&(allowStale||s.members.Length>0)),"请在含该轴的关联图纸上运行。");
                if(Matches(a,root))return a;
            }
            if(allowStale&&primary!=null)return primary;
            throw new InvalidDataException("缺少轴线绑定，或图纸与绑定版本不符。可用 DWGAXCHECK 核对变化，勿沿用旧句柄。");
        }
        static Point3d[] Points(Entity e){
            var l=e as Line;if(l!=null)return new[]{l.StartPoint,l.EndPoint};
            var p=e as Polyline;if(p!=null)return Enumerable.Range(0,p.NumberOfVertices).Select(i=>p.GetPoint3dAt(i)).ToArray();
            var b=e as BlockReference;if(b!=null)return new[]{b.Position};
            var d=e as RotatedDimension;if(d!=null)return new[]{d.XLine1Point,d.XLine2Point};
            var t=e as DBText;if(t!=null)return new[]{t.IsDefaultAlignment?t.Position:t.AlignmentPoint};
            var c=e as Circle;if(c!=null)return new[]{c.Center};
            var arc=e as Arc;if(arc!=null)return new[]{arc.Center,arc.StartPoint,arc.EndPoint};
            throw new InvalidDataException("暂不支持该图元，请在原专业环境复核。#"+Key(e)+" "+e.GetRXClass().Name);
        }
        static string Tag(Entity e){
            string t=e.GetRXClass().Name+"|"+e.Layer+"|"+e.ColorIndex+"|"+e.Linetype+"|"+e.LineWeight;
            var text=e as DBText;if(text!=null)t+="|"+text.TextString+"|"+Code(text.Height)+"|"+Code(text.Rotation);
            var b=e as BlockReference;if(b!=null)t+="|"+b.Name+"|"+Mark(new Point3d(b.ScaleFactors.X,b.ScaleFactors.Y,b.ScaleFactors.Z))+"|"+Code(b.Rotation);
            var p=e as Polyline;if(p!=null)t+="|"+p.Closed+"|"+String.Join(",",Enumerable.Range(0,p.NumberOfVertices).Select(i=>Code(p.GetBulgeAt(i))));
            var d=e as RotatedDimension;if(d!=null)t+="|"+d.DimensionText+"|"+Code(d.Rotation)+"|"+d.DimensionStyleName;
            var c=e as Circle;if(c!=null)t+="|"+Code(c.Radius);
            return t;
        }
        static void Bound(Entity e,AxisMember m,Point3d[] pts,int at,bool x,Transaction tr){
            var id=Key(e);
            var r=m.role;
            var b=e as BlockReference;var p=e as Polyline;var d=e as RotatedDimension;
            var l=(LayerTableRecord)tr.GetObject(e.LayerId,OpenMode.ForRead);
            Check(!l.IsLocked&&!l.IsFrozen&&!l.IsOff&&e.Visible&&e.Layer==m.layer&&pts.All(q=>Near(q.Z,0))&&
                e.ExtensionDictionary.IsNull,"图层锁定、隐藏、扩展数据或平面位置不符 #"+id);
            Check((r=="axis"&&e.GetType()==typeof(Line))||
                (r=="wall"&&(e.GetType()==typeof(Line)||e.GetType()==typeof(Polyline)))||
                ((r=="column"||r=="opening"||r=="head")&&e.GetType()==typeof(BlockReference)&&b.Name==m.name&&
                  !b.IsDynamicBlock&&b.AttributeCollection.Count==0&&
                  !((BlockTableRecord)tr.GetObject(b.BlockTableRecord,OpenMode.ForRead)).IsFromExternalReference)||
                (r=="label"&&e.GetType()==typeof(DBText)&&((DBText)e).TextString==m.name)||
                (r=="dimension"&&e.GetType()==typeof(RotatedDimension)&&d.UsingDefaultTextPosition&&
                (String.IsNullOrEmpty(d.DimensionText)||d.DimensionText=="<>")&&Near(Math.Abs(x?Math.Cos(d.Rotation):Math.Sin(d.Rotation)),1)),
                "绑定的对象类型、块名或尺寸样式不符 #"+id);
            if(p!=null)Check(p.Normal.IsEqualTo(Vector3d.ZAxis)&&Enumerable.Range(0,p.NumberOfVertices).All(i=>Near(p.GetBulgeAt(i),0)),"只处理直墙折线。");
            for(int i=0;i<m.points.Length;i++)Check(m.points[i]<pts.Length&&Near(Coord(pts[m.points[i]],x),at+m.offsets[i]),"轴距不符 #"+id);
        }
        static void Set(Entity e,AxisMember m,Point3d[] q,Vector3d v,bool x){
            var p=e as Polyline;var l=e as Line;var d=e as RotatedDimension;
            if(m.role=="wall"){
                for(int i=1;i<q.Length+((p!=null&&p.Closed)?1:0);i++){
                    var u=q[i-1];var w=q[i%q.Length];
                    var a=p!=null?p.GetPoint3dAt(i-1):l.StartPoint;
                    var b=p!=null?p.GetPoint3dAt(i%q.Length):l.EndPoint;
                    Check((w-u).Length>0.001&&(w-u).DotProduct(b-a)>0&&
                        (w-u).IsParallelTo(b-a),"移动会令墙段消失、倾斜或反向 #"+Key(e));
                }
            }
            if(p!=null)foreach(int i in m.points)p.SetPointAt(i,new Point2d(q[i].X,q[i].Y));
            else if(l!=null){l.StartPoint=q[0];l.EndPoint=q[1];}
            else if(d!=null){
                double old=Coord(d.XLine2Point,x)-Coord(d.XLine1Point,x);
                Check(old*(Coord(q[1],x)-Coord(q[0],x))>0,"不能跨过相邻尺寸界点。");
                var pos=d.DimLinePoint;
                d.XLine1Point=q[0];d.XLine2Point=q[1];
                if(m.points.Contains(0))d.DimLinePoint=pos+v;
                d.UsingDefaultTextPosition=true;
                d.RecomputeDimensionBlock(true);
            }else e.TransformBy(Matrix3d.Displacement(v));
        }
        static Dictionary<string,string> Inspect(Database db,AxisSheet sheet,bool x,int at,int delta){
            var bindings=sheet.members.ToDictionary(m=>m.handle);
            var seen=new Dictionary<string,string>();
            var v=x?new Vector3d(delta,0,0):new Vector3d(0,delta,0);
            using(var tr=db.TransactionManager.StartTransaction()){
                var ms=(BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForRead);
                foreach(ObjectId id in ms){
                    var e=(Entity)tr.GetObject(id,OpenMode.ForRead);var h=Key(e);
                    var q=Points(e);var tag=Tag(e);
                    AxisMember m;
                    if(bindings.TryGetValue(h,out m)){
                        Bound(e,m,q,at,x,tr);
                        if(delta!=0){
                            foreach(int j in m.points)q[j]+=v;
                            tr.GetObject(id,OpenMode.ForWrite);
                            Set(e,m,q,v,x);
                        }else if(e is RotatedDimension){
                            var d=(RotatedDimension)e;
                            Check(Near(d.Measurement,Math.Abs(Coord(q[1],x)-Coord(q[0],x))),"重开尺寸实测不符 #"+h);
                        }
                    }
                    seen.Add(h,tag+"|"+String.Join(";",q.Select(Mark)));
                }
                Check(bindings.Keys.All(seen.ContainsKey),"绑定对象未全部找到。");
                tr.Commit();
            }
            return seen;
        }
        static T Open<T>(string path,Func<Database,T> fn){
            var old=HostApplicationServices.WorkingDatabase;
            using(var db=new Database(false,true)){
                try{
                    db.ReadDwgFile(path,FileOpenMode.OpenForReadAndReadShare,true,"");
                    db.CloseInput(true);
                    HostApplicationServices.WorkingDatabase=db;
                    Check((db.OriginalFileVersion==DwgVersion.AC1027||db.OriginalFileVersion==DwgVersion.AC1032)&&
                        db.Insunits==UnitsValue.Millimeters&&db.SecurityParameters==null,"仅支持普通毫米制 AC1027 或 AC1032。");
                    return fn(db);
                }finally{HostApplicationServices.WorkingDatabase=old;}
            }
        }
        static void Update(string src,string output,AxisSheet sheet,bool x,int at,int delta){
            DwgVersion version=DwgVersion.Current;
            var expected=Open(src,db=>{
                version=db.OriginalFileVersion;
                var map=Inspect(db,sheet,x,at,delta);
                db.SaveAs(output,version);
                return map;
            });
            var actual=Open(output,db=>{
                Check(db.OriginalFileVersion==version,"另存版本不符。");
                return Inspect(db,sheet,x,at+delta,0);
            });
            Check(actual.Count==expected.Count,"重开后模型对象数量改变。");
            foreach(var pair in expected){
                string got;
                Check(actual.TryGetValue(pair.Key,out got)&&got==pair.Value,"重开后图形参数不符 #"+pair.Key);
            }
        }
        internal static string Publish(AxisLink link,string root,string parent,int delta){
            Validate(link);
            Check(delta!=0&&delta>=link.minimum-link.at&&delta<=link.maximum-link.at,"位移超出已核定范围。");
            Check(Matches(link,root),"源图已改变，未生成副本。");
            ProjectStore.PlainChain(parent);
            string id=Guid.NewGuid().ToString("N").Substring(0,12);
            string stage=Path.Combine(parent,".axis-"+id),dest=Path.Combine(parent,"Axis-"+id);
            Check(!Directory.Exists(stage)&&!File.Exists(stage),"暂存路径冲突。");
            Codec.DirectoryAt(stage);
            var store=new ProjectStore(stage);
            var next=Codec.Decode<AxisLink>(Codec.Encode(link));
            try{
                foreach(var s in link.sheets){
                    var f=store.Sheet(s.file).FilePath;
                    File.Copy(Path.Combine(root,s.file),f,false);
                    Check(Codec.HashFile(f)==s.sha,"复制期间源图有变化。");
                }
                var stamp=store.Create(link.sheets.Select(s=>s.file),"联动前 "+link.axis+" 轴 "+link.direction+"="+link.at);
                string note=link.axis+" 轴 "+link.direction+" 由 "+link.at+" 改至 "+(link.at+delta)+" mm";
                foreach(var s in next.sheets.Where(a=>a.members.Length!=0)){
                    var h=store.Sheet(s.file);
                    var tmp=Path.Combine(stage,Guid.NewGuid().ToString("N")+".dwg");
                    Update(h.FilePath,tmp,s,link.direction=="X",link.at,delta);
                    File.Replace(tmp,h.FilePath,null);
                    s.sha=Codec.HashFile(h.FilePath);
                    Check(h.Capture("轴线联动",note,false).Sha256==s.sha,"单图版本校验失败。");
                }
                next.at+=delta;
                var done=store.Commit(stamp.Id,note);
                Check(done.Code=="p0002"&&store.Verify(CancellationToken.None).Issues.Count==0,"新项目版本核查未通过。");
                Codec.NewFile(Path.Combine(stage,Start),Codec.Encode(link));
                Codec.NewFile(Path.Combine(stage,Link),Codec.Encode(next));
                Check(Matches(next,stage)&&Matches(link,root),"发布前图纸已变，未发布。");
                Directory.Move(stage,dest);
                return dest;
            }catch(System.Exception ex){throw new InvalidDataException(ex.Message+" 未发布，请检查临时目录 "+stage,ex);}
        }
    }

    public sealed partial class Commands {
        static void AxisSaved(Document doc,AxisLink link,string root){
            Codec.Require(Current==doc&&doc.IsNamedDrawing&&(Convert.ToInt32(Host.GetSystemVariable("DBMOD"))&~(8|16))==0,
                "当前图有未保存的改动。保存后请重新核实绑定，保存本身不会更新轴线清单。");
            if(link==null||!Desktop)return;
            var paths=new HashSet<string>(link.sheets.Select(s=>Path.Combine(root,s.file)),StringComparer.OrdinalIgnoreCase);
            foreach(Document other in Host.DocumentManager){
                if(other==doc||!other.IsNamedDrawing||!paths.Contains(other.Name)||other.IsReadOnly)continue;
                Watch w;
                Codec.Require(docs.TryGetValue(other.Database,out w)&&!w.Pending&&w.Space!=null&&
                    !w.Space.Pending&&w.Space.Count==0,
                    "无法确认另一张图的编辑已保存。请核对后关闭该图，再用已保存版本联动 "+Path.GetFileName(other.Name));
            }
        }
        static bool PickAxis(Document doc,string[] ids,string axis){
            if(Desktop&&Dialogs){
                var opt=new PromptEntityOptions("\n点选 "+axis+" 轴延伸段，回车输入轴号，Esc 取消 "){AllowNone=true};
                for(;;){
                    var pick=doc.Editor.GetEntity(opt);
                    if(pick.Status==PromptStatus.None)break;
                    if(pick.Status!=PromptStatus.OK)return false;
                    if(ids.Contains(pick.ObjectId.Handle.ToString().ToUpperInvariant()))return true;
                    Say(doc,"所选对象未绑定，请重选或按回车输入轴号。");
                }
            }
            var ask=Ask(doc,"输入关联轴号");
            if(ask==null)return false;
            Codec.Require(ask==axis,"轴号与本次关联不符。");
            return true;
        }
        [CommandMethod("DWGAXIS",CommandFlags.NoUndoMarker)]
        public static void AxisShift(){
            var doc=Current;if(doc==null)return;
            try{
                AxisSaved(doc,null,null);
                var root=OfficeLocal(Path.GetDirectoryName(doc.Name));
                var active=Path.GetFileName(doc.Name);
                var link=AxisEdit.Read(root,active);
                AxisSaved(doc,link,root);
                var members=link.sheets.Single(s=>ProjectStore.Same(s.file,active)).members;
                var ids=members.Where(m=>m.role=="axis").Select(m=>m.handle).ToArray();
                Say(doc,"关联 "+link.axis+" 轴   "+link.direction+"="+link.at+" mm    范围 "+link.minimum+" 至 "+link.maximum);
                if(!PickAxis(doc,ids,link.axis))return;
                var amount=doc.Editor.GetInteger("\n输入沿 "+link.direction+" 的有符号位移量（毫米） ");
                if(amount.Status!=PromptStatus.OK)return;
                int delta=amount.Value;
                Codec.Require(delta!=0&&delta>=link.minimum-link.at&&delta<=link.maximum-link.at,
                    "位移超出已核定范围，未改图。");
                Say(doc,"试移 "+link.axis+" 轴   "+link.at+" → "+(link.at+delta)+" mm。仅从磁盘已保存版本创建独立副本。");
                foreach(var s in link.sheets)
                    Say(doc,s.file+"   "+(s.members.Length==0?"原样保留":String.Join("  ",s.members.GroupBy(m=>m.role)
                        .Select(g=>AxisRole(g.Key)+" "+g.Count()))));
                if(!String.Equals(Ask(doc,"核对范围后输入 COPY 创建独立项目，其他输入取消"),"COPY",StringComparison.OrdinalIgnoreCase)){
                    Say(doc,"DWGAXIS_CANCELLED");return;
                }
                AxisSaved(doc,link,root);
                var output=AxisEdit.Publish(link,root,root,delta);
                Say(doc,"DWGAXIS_CREATED "+output);
                Say(doc,"p0001 为起点，p0002 为联动结果。当前图未改动。");
            }catch(System.Exception e){Say(doc,"DWGAXIS_REJECTED "+e.Message);}
        }
        static string AxisRole(string r){
            switch(r){
                case "axis":return "轴线";case "head":return "轴号";case "column":return "柱";case "wall":return "墙";
                case "opening":return "门窗";case "label":return "编号";default:return "尺寸";
            }
        }
    }
}
