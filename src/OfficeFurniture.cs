// Optional furnishing of an unpublished OfficeDraft. Run on the CAD command thread.
// The two chosen INSERTs supply definition identity and orientation only.
// No XREF, library document, layout, user history or unrelated symbol is imported.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace PlotNib {
    internal sealed class LibrarySeat {
        internal readonly string Name,Handle;
        internal LibrarySeat(string name,string handle){
            Codec.Require(!String.IsNullOrWhiteSpace(name)&&name.Length<=255&&!name.Any(char.IsControl)&&
                !name.StartsWith("*")&&!name.Contains("|")&&handle!=null&&
                Regex.IsMatch(handle,@"\A[1-9A-Fa-f][0-9A-Fa-f]{0,15}\z"),"图块需要普通名称和有效的模型空间实例句柄。");
            Name=name;Handle=handle.ToUpperInvariant();
        }
    }

    internal sealed class OfficeFurnitureResult {
        internal string Sha256;
        internal int EntityCount,PairCount;
        internal string[] DeskHandles,ChairHandles;
        internal double DeskScale,ChairScale,DeskWidth,DeskDepth,ChairWidth,ChairDepth;
        internal double DeskAngle,ChairAngle;  // degrees
    }

    internal static partial class OfficeFurniture {
        const string ItemLayer="A-ITEM";
        static readonly string[] DraftFiles={"plan.dwg","section.dwg","front.dwg","stair.dwg","roof.dwg"};
        static readonly string[] DesignLayers={"0","A-CUT","A-EDGE","A-OPEN","A-GRID","A-NOTE",ItemLayer};
        // The spacing and the two rectangles below must agree with layouts.desk_pair.
        static IEnumerable<Point3d> Slots(int entry){
            // The first five south bays contain three offices and the two-bay
            // lobby. The sixth is a meeting room. North desks stay in place.
            for(int bay=0;bay<5;bay++){
                if(bay==2+entry||bay==3+entry)continue;
                foreach(int offset in new[]{-790,790})yield return new Point3d(2400+4800*bay+offset,2610,0);
            }
            foreach(int x in new[]{7200,21600})
                foreach(int offset in new[]{-790,790})yield return new Point3d(x+offset,15000,0);
        }
        sealed class Symbol {
            internal ObjectId SourceId;
            internal string Name,Digest,Ref;
            internal double Angle,Scale,Width,Depth;
            internal Vector3d Offset;
            internal List<string> Handles=new List<string>();
        }
        sealed class Baseline {
            internal Dictionary<string,Shape> Model;
            internal Point3d[] Positions;
            internal string Layers;
            internal HashSet<string> Removed=new HashSet<string>();
        }
        static void Need(bool ok,string message){Codec.Require(ok,message);}
        static bool Eq(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        static bool Near(double x,double y){return Math.Abs(x-y)<1e-6;}
        static string Local(string path){
            Need(!String.IsNullOrEmpty(path)&&Regex.IsMatch(path,@"\A[A-Za-z]:[\\/]")&&path.IndexOf(':',2)<0&&
                !path.Split('\\','/').Any(x=>x==".."||x=="."||x.EndsWith(".")||x.EndsWith(" "))&&
                Eq(Path.GetExtension(path),".dwg"),"请选择普通本机 DWG 文件。");
            var full=Path.GetFullPath(path);
            Need(!Regex.IsMatch(Path.GetFileName(full),@"\A(?:CON|AUX|NUL|PRN|COM[0-9]|LPT[0-9])(?:[ .]|$)",
                 RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)&&
                 new DriveInfo(Path.GetPathRoot(full)).DriveType!=DriveType.Network,"请使用本地磁盘上的普通图纸。");
            for(var dir=new DirectoryInfo(Path.GetDirectoryName(full));dir!=null;dir=dir.Parent)
                Need(dir.Exists&&!Eq(dir.Name,".plotnib")&&(dir.Attributes&FileAttributes.ReparsePoint)==0,
                    "请使用项目历史以外、不经过链接的普通目录。");
            Codec.Plain(full);
            return full;
        }
        static void Unpublished(string source,string destination,string library,string temporary){
            var dir=Path.GetDirectoryName(source);
            Need(Regex.IsMatch(Path.GetFileName(dir),@"\A\.draft-[0-9a-f]{14}\z")&&
                Path.GetFileName(source)=="plan.dwg"&&Path.GetDirectoryName(destination)==dir&&
                !Eq(dir,Path.GetDirectoryName(library))&&!File.Exists(destination)&&!Directory.Exists(destination),
                "家具只能放入尚未登记的示范首层，同目录输出必须是新文件，图库应独立保存。");
            Need(Directory.EnumerateFileSystemEntries(dir).Count()==(temporary==null?5:6)&&
                DraftFiles.All(name=>File.Exists(Local(Path.Combine(dir,name))))&&
                (temporary==null||File.Exists(Local(temporary))),"仅允许刚创建的五张示范图，目录中有历史或其他文件。");
        }
        static FileStream Pin(string path,string sha){
            var current=HostApplicationServices.WorkingDatabase;
            Need(Codec.IsSha(sha)&&File.Exists(path)&&(current==null||!Eq(current.Filename,path)),
                "请输入已保存的独立图纸及其摘要，不能使用当前活动图。");
            var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            try{
                Need(file.Length>=6&&file.Length<=128L*1024*1024&&Codec.HashFile(path)==sha,
                    "图库或示范首层已变化、为空或超过 128 MiB，请重新核实。");
                var header=new byte[6];
                Need(file.Read(header,0,header.Length)==6,"无法读取 DWG 版本标识。");
                var version=System.Text.Encoding.ASCII.GetString(header);
                Need(version=="AC1027"||version=="AC1032","图库仅支持 AC1027 或 AC1032，项目图须为 AC1032。");
                return file;
            }catch{file.Dispose();throw;}
        }
        static T Read<T>(string path,bool library,Func<Database,T> run){
            var previous=HostApplicationServices.WorkingDatabase;
            using(var db=new Database(false,true)){
                try{
                    db.ReadDwgFile(path,FileOpenMode.OpenForReadAndReadShare,true,"");db.CloseInput(true);
                    HostApplicationServices.WorkingDatabase=db;
                    Need(db.SecurityParameters==null&&(db.OriginalFileVersion==DwgVersion.AC1032||
                        (library&&db.OriginalFileVersion==DwgVersion.AC1027)),
                        "图库仅支持未加密的 AC1027 或 AC1032，项目图应为 AC1032。");
                    Need(db.Insunits==UnitsValue.Millimeters,"图库和首层均须为毫米单位。");
                    return run(db);
                }finally{HostApplicationServices.WorkingDatabase=previous;}
            }
        }
        static void Simple(DBObject obj){
            Need(obj!=null&&!obj.IsAProxy&&!obj.HasFields&&obj.ExtensionDictionary.IsNull&&
                obj.GetPersistentReactorIds().Count==0&&obj.Annotative!=AnnotativeStates.True,
                "图块、实例或成员含专业代理、字段、注释性、扩展字典或关联。");
            using(var x=obj.XData)Need(x==null,"图库对象含扩展数据。");
        }
        static void Visible(LayerTableRecord layer){
            Need(!layer.IsDependent&&!layer.IsAProxy&&!layer.IsLocked&&!layer.IsOff&&!layer.IsFrozen&&layer.IsPlottable,
                "图层 "+layer.Name+" 受保护、不可见或不能出图。");
        }
        static string N(double x){
            Need(!Double.IsNaN(x)&&Math.Abs(x)<=1e9,"家具图块坐标或参数超出范围。");
            return x.ToString("R",CultureInfo.InvariantCulture);
        }
        static string XYZ(Point3d p){return N(p.X)+","+N(p.Y)+","+N(p.Z);}
        // Object ids and material handles differ between databases. Compare the
        // actual primitive geometry, order, metadata and named display settings.
        static string Fingerprint(Transaction tx,BlockTableRecord def){
            Simple(def);
            Need(def.GetRXClass().Name=="AcDbBlockTableRecord"&&!def.IsDependent&&!def.IsLayout&&!def.IsAnonymous&&
                !def.IsDynamicBlock&&!def.HasAttributeDefinitions&&!def.IsFromExternalReference&&!def.IsFromOverlayReference&&
                def.Origin.Z==0&&(def.Units==UnitsValue.Millimeters||def.Units==UnitsValue.Undefined),
                "请选用基点位于 XY 平面的普通静态毫米或无单位图块，不支持动态块、外参或属性块。");
            var parts=new List<string>{def.Name,XYZ(def.Origin),def.Units.ToString(),def.BlockScaling.ToString(),
                def.Explodable.ToString(),def.Annotative.ToString(),def.Comments};
            int count=0,vertices=0;
            foreach(ObjectId id in def){
                Need(++count<=5000&&!id.IsErased,"图块成员已擦除或超过 5000 个。");
                var e=tx.GetObject(id,OpenMode.ForRead) as Entity;
                Simple(e);
                var kind=e.GetRXClass().Name;
                Need(e.OwnerId==def.ObjectId&&e.Visible&&e.Layer=="0"&&
                    (kind=="AcDbLine"||kind=="AcDbArc"||kind=="AcDbCircle"||kind=="AcDbPolyline")&&
                    TrialDrawing.Flat(e),"图块成员须为 0 层可见的平面直线、圆、圆弧或轻量多段线，不支持嵌套。");
                Need((Eq(e.Linetype,"ByLayer")||Eq(e.Linetype,"ByBlock")||Eq(e.Linetype,"Continuous"))&&
                    !e.Color.IsByColor&&!e.Color.HasBookName&&e.Transparency.IsByLayer,
                    "图块含自定义线型、真彩色或透明度，不能保真地移入示范图。");
                Need((Eq(e.Material,"ByLayer")||Eq(e.Material,"ByBlock"))&&e.PlotStyleNameId.Id.IsNull,
                    "图块使用了自定义材质或命名打印样式，请先在图库副本中处理。");
                parts.AddRange(new[]{kind,e.Layer,e.Linetype,N(e.LinetypeScale),e.LineWeight.ToString(),
                    e.Color.ColorMethod.ToString(),e.ColorIndex.ToString(CultureInfo.InvariantCulture),
                    e.Material,e.PlotStyleNameId.Type.ToString()});
                var line=e as Line;var circle=e as Circle;var arc=e as Arc;
                if(line!=null){parts.Add(XYZ(line.StartPoint));parts.Add(XYZ(line.EndPoint));}
                else if(circle!=null){parts.Add(XYZ(circle.Center));parts.Add(N(circle.Radius));}
                else if(arc!=null){
                    parts.AddRange(new[]{XYZ(arc.Center),N(arc.Radius),N(arc.StartAngle),N(arc.EndAngle)});
                }else{
                    var p=(Polyline)e;
                    Need(p.NumberOfVertices>=2&&p.NumberOfVertices<=10000&&(vertices+=p.NumberOfVertices)<=50000,
                        "多段线顶点数量超出范围。");
                    parts.Add(p.Closed.ToString());parts.Add(p.Plinegen.ToString());
                    parts.Add(p.NumberOfVertices.ToString(CultureInfo.InvariantCulture));
                    for(int i=0;i<p.NumberOfVertices;i++){
                        parts.Add(XYZ(p.GetPoint3dAt(i)));parts.Add(N(p.GetBulgeAt(i)));
                        parts.Add(N(p.GetStartWidthAt(i)));parts.Add(N(p.GetEndWidthAt(i)));
                    }
                }
            }
            Need(count>0,"家具定义为空。");
            return Codec.Hash(Codec.Encode(parts));
        }
        // Transform each primitive before taking extents. Rotating an axis-aligned
        // block box overestimates curved and non-rectangular symbols.
        static Extents3d Bounds(Transaction tx,BlockTableRecord def,Matrix3d transform){
            var box=new Extents3d();
            foreach(ObjectId id in def){
                var e=(Entity)tx.GetObject(id,OpenMode.ForRead);
                using(var copy=e.GetTransformedCopy(transform))box.AddExtents(copy.GeometricExtents);
            }
            return box;
        }
        static Point3d Center(Extents3d e){return e.MinPoint+(e.MaxPoint-e.MinPoint)*.5;}
        static Symbol Select(Database db,Transaction tx,LibrarySeat choice,bool desk){
            var id=CadShapes.Find(db,choice.Handle);
            Need(!id.IsNull&&!id.IsErased&&!id.IsEffectivelyErased&&id.ObjectClass.Name=="AcDbBlockReference",
                "图库中找不到普通块参照 #"+choice.Handle+"。");
            var br=(BlockReference)tx.GetObject(id,OpenMode.ForRead);
            Simple(br);
            var k=br.ScaleFactors;
            Need(br.Handle.ToString()==choice.Handle&&br.OwnerId==SymbolUtilityServices.GetBlockModelSpaceId(db)&&
                br.Name==choice.Name&&br.Visible&&TrialDrawing.Flat(br)&&TrialDrawing.Uniform(k.X,k.Y,k.Z),
                "实例名称、句柄、所在空间或变换不符。请使用可见、正向等比的普通平面块。");
            TrialDrawing.CheckTransform(tx,br);
            Visible((LayerTableRecord)tx.GetObject(br.LayerId,OpenMode.ForRead));
            Visible((LayerTableRecord)tx.GetObject(db.LayerZero,OpenMode.ForRead));
            var def=(BlockTableRecord)tx.GetObject(br.BlockTableRecord,OpenMode.ForRead);
            var symbol=new Symbol{SourceId=def.ObjectId,Name=def.Name,Angle=br.Rotation,Digest=Fingerprint(tx,def)};
            var rotate=Matrix3d.Rotation(br.Rotation,Vector3d.ZAxis,Point3d.Origin)*
                Matrix3d.Displacement(Point3d.Origin-def.Origin);
            var box=Bounds(tx,def,rotate);
            var size=box.MaxPoint-box.MinPoint;
            symbol.Scale=Math.Min((desk?1440:450)/size.X,(desk?660:450)/size.Y);
            symbol.Width=symbol.Scale*size.X;symbol.Depth=symbol.Scale*size.Y;
            Need(TrialDrawing.Uniform(symbol.Scale,symbol.Scale,symbol.Scale)&&
                symbol.Width>=(desk?1000:300)&&symbol.Depth>=(desk?500:300),
                choice.Name+" 按所选方向等比放置后宽深不适合工位，请核对桌椅和方向。");
            symbol.Offset=(Center(box)-Point3d.Origin)*symbol.Scale;
            return symbol;
        }
        // Use the same library identity, visibility and geometry checks for the course
        // plan. Copy only centred primitive geometry to layer 0 in the destination.
        internal static void CoursePair(string path,FurnitureSelection choice,Database dest,Transaction writer,
                                        Dictionary<string,ObjectId> definitions){
            path=Local(path);
            using(var locked=Pin(path,choice.library)){
                Read(path,true,lib=>{
                    using(var tx=lib.TransactionManager.StartOpenCloseTransaction()){
                        foreach(bool desk in new[]{true,false}){
                            var slot=desk?choice.desk:choice.chair;
                            var sym=Select(lib,tx,new LibrarySeat(slot.name,slot.handle),desk);
                            var from=(BlockTableRecord)tx.GetObject(sym.SourceId,OpenMode.ForRead);
                            string name=desk?"办公桌":"办公椅";
                            var to=(BlockTableRecord)writer.GetObject(definitions["示意-"+name],OpenMode.ForWrite);
                            var box=Bounds(tx,from,Matrix3d.Rotation(sym.Angle,Vector3d.ZAxis,Point3d.Origin));
                            double scale=Math.Min((desk?1400:500)/(box.MaxPoint.X-box.MinPoint.X),
                                                  (desk?700:500)/(box.MaxPoint.Y-box.MinPoint.Y));
                            var matrix=Matrix3d.Scaling(scale,Point3d.Origin)*
                                Matrix3d.Displacement(Point3d.Origin-Center(box))*
                                Matrix3d.Rotation(sym.Angle,Vector3d.ZAxis,Point3d.Origin);
                            foreach(ObjectId id in from){
                                var member=(Entity)tx.GetObject(id,OpenMode.ForRead);
                                using(var copy=member.GetTransformedCopy(matrix)){
                                    copy.SetDatabaseDefaults(dest);copy.LayerId=dest.LayerZero;
                                    copy.ColorIndex=256;copy.LinetypeId=dest.ByLayerLinetype;
                                    to.AppendEntity(copy);writer.AddNewlyCreatedDBObject(copy,true);
                                }
                            }
                        }
                        tx.Commit();
                    }
                    return true;
                });
            }
        }
        static void Windows(Database db,Transaction tx){
            var windows=WindowEvidence.Scan(db,tx).Where(x=>x.Usable).ToList();
            Need(windows.Count==12&&windows.All(x=>x.Layer=="A-OPEN"&&x.Name=="C1"&&x.ViewHint=="plan"),
                "首层不再是原有的 12 扇平面窗，或家具外形会被误判为窗。");
        }
        static string Layers(Database db,Transaction tx){
            var lt=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
            var rows=new List<string>();
            foreach(ObjectId id in lt){
                var l=(LayerTableRecord)tx.GetObject(id,OpenMode.ForRead);
                Need(DesignLayers.Contains(l.Name)||l.Name=="Defpoints","意外图层 "+l.Name+"。");
                if(l.Name!="Defpoints")Visible(l);
                rows.Add(String.Join("|",l.Name,id.Handle.ToString(),l.Color.ColorNameForDisplay,l.LineWeight.ToString(),
                    CadShapes.Key(l.LinetypeObjectId),l.IsFrozen.ToString(),l.IsLocked.ToString(),
                    l.IsOff.ToString(),l.IsPlottable.ToString(),l.Transparency.ToString()));
            }
            Need(DesignLayers.All(l=>lt.Has(l)),"首层缺少示范图层。");
            return Codec.Hash(Codec.Encode(rows));
        }
        static bool Placeholder(Shape s,Point3d pt,bool table){
            if(s.Layer!=ItemLayer||s.Reason!=null)return false;
            var d=s.Data;
            if(!table)return s.Kind=="CIRCLE"&&d[0]==pt.X&&d[1]==pt.Y+670&&d[6]==225;
            if(s.Kind!="LWPOLYLINE"||d.Length!=27||d[25]!=1)return false;
            for(int i=0;i<4;i++){
                int j=i*5;
                if(d[j]!=pt.X+(i==0||i==3?-720:720)||d[j+1]!=pt.Y+(i<2?-330:330)||
                    d[j+2]!=0||d[j+3]!=0||d[j+4]!=0)return false;
            }
            return true;
        }
        static HashSet<ObjectId> PlanDefinitions(Database db,Transaction tx,Dictionary<string,Shape> model){
            var allowed=CadShapes.DimensionBlocks(db,tx,model,null);
            var doors=new HashSet<string>{"M1_0900_N","M1_0900_S","M1_0700","M2_1500","M2_2100"};
            foreach(var s in model.Values)
                if(s.Kind=="INSERT"&&s.Layer=="A-OPEN"&&s.Reason==null&&doors.Contains(s.Name))
                    allowed.Add(CadShapes.Find(db,s.Ref));
            return allowed;
        }
        static Baseline Before(Database db,Symbol desk,Symbol chair,int entry){
            var b=new Baseline{Model=CadShapes.Scan(db),Positions=Slots(entry).ToArray()};
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                Need(!bt.Has(desk.Name)&&!bt.Has(chair.Name),"首层中已经有同名定义，不能覆盖。");
                var allowed=PlanDefinitions(db,tx,b.Model);
                Need(bt.Cast<ObjectId>().Select(x=>(BlockTableRecord)tx.GetObject(x,OpenMode.ForRead))
                    .All(d=>d.IsLayout||d.Name=="C1"||allowed.Contains(d.ObjectId)),
                    "首层含示范门窗和原生标注以外的预存块定义。");
                Windows(db,tx);b.Layers=Layers(db,tx);
                foreach(var pt in b.Positions)foreach(bool table in new[]{true,false}){
                    var ids=b.Model.Where(p=>Placeholder(p.Value,pt,table)).Select(p=>p.Key).ToArray();
                    Need(ids.Length==1&&b.Removed.Add(ids[0]),"首层占位桌椅已改动、缺失或重复，未更改图纸。");
                }
                Need(b.Removed.Count==20,"未找到十组完整的占位工位。");
                tx.Commit();
            }
            return b;
        }
        static void Insert(Database db,Transaction tx,BlockTableRecord owner,ObjectId id,Symbol item,Point3d center){
            var position=center-item.Offset;
            using(var br=new BlockReference(position,id)){
                br.SetDatabaseDefaults(db);br.Layer=ItemLayer;
                br.ScaleFactors=new Scale3d(item.Scale);br.Rotation=item.Angle;br.Position=position;
                owner.AppendEntity(br);tx.AddNewlyCreatedDBObject(br,true);
                item.Handles.Add(CadShapes.Key(br.ObjectId));
            }
        }
        static void Build(Database db,Database lib,Baseline b,Symbol desk,Symbol chair){
            bool hadDefpoints;
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                var layers=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
                hadDefpoints=layers.Has("Defpoints");tx.Commit();
            }
            var ids=new ObjectIdCollection(new[]{desk.SourceId,chair.SourceId});
            using(var map=new IdMapping()){
                lib.WblockCloneObjects(ids,db.BlockTableId,map,DuplicateRecordCloning.Ignore,false);
                foreach(var symbol in new[]{desk,chair}){
                    var pair=map[symbol.SourceId];
                    Need(pair.IsCloned&&!pair.Value.IsNull,"未能独立复制所选定义 "+symbol.Name+"。");
                    symbol.Ref=CadShapes.Key(pair.Value);
                }
            }
            using(var tx=db.TransactionManager.StartTransaction()){
                // AC1027 Wblock can materialize an unreferenced Defpoints layer in
                // the new, in-memory draft. Do not erase any existing layer.
                var lt=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
                if(!hadDefpoints&&lt.Has("Defpoints")){
                    var orphan=lt["Defpoints"];
                    var check=new ObjectIdCollection(new[]{orphan});
                    db.Purge(check);
                    Need(check.Count==1&&check[0]==orphan,"克隆带入有引用的 Defpoints 图层，未采用结果。");
                    tx.GetObject(orphan,OpenMode.ForWrite).Erase();
                }
                var owner=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
                foreach(var handle in b.Removed)tx.GetObject(CadShapes.Find(db,handle),OpenMode.ForWrite).Erase();
                var deskId=CadShapes.Find(db,desk.Ref);var chairId=CadShapes.Find(db,chair.Ref);
                foreach(var pt in b.Positions){
                    Insert(db,tx,owner,deskId,desk,pt);
                    Insert(db,tx,owner,chairId,chair,pt+new Vector3d(0,670,0));
                }
                tx.Commit();
            }
        }
        static void CheckSymbol(Database db,Transaction tx,Symbol symbol,bool table,Point3d[] positions){
            var id=CadShapes.Find(db,symbol.Ref);
            var def=(BlockTableRecord)tx.GetObject(id,OpenMode.ForRead);
            Need(def.Name==symbol.Name&&Fingerprint(tx,def)==symbol.Digest,"复制后 "+symbol.Name+" 定义与图库不一致。");
            int i=0;
            foreach(var slot in positions){
                var expected=table?slot:slot+new Vector3d(0,670,0);
                var br=(BlockReference)tx.GetObject(CadShapes.Find(db,symbol.Handles[i++]),OpenMode.ForRead);
                TrialDrawing.CheckTransform(tx,br);
                var k=br.ScaleFactors;
                Need(br.OwnerId==SymbolUtilityServices.GetBlockModelSpaceId(db)&&br.BlockTableRecord==id&&
                    br.Layer==ItemLayer&&br.Visible&&br.Name==def.Name&&TrialDrawing.Flat(br)&&
                    TrialDrawing.Uniform(k.X,k.Y,k.Z)&&Shape.Near(k.X,symbol.Scale)&&
                    Shape.Near(Math.IEEERemainder(br.Rotation-symbol.Angle,2*Math.PI),0)&&
                    br.Position.DistanceTo(expected-symbol.Offset)<1e-6,"桌椅实例的图层、朝向、基点或比例不符。");
                var box=Bounds(tx,def,br.BlockTransform);
                var size=box.MaxPoint-box.MinPoint;
                Need(Center(box).DistanceTo(expected)<1e-6&&Near(size.X,symbol.Width)&&Near(size.Y,symbol.Depth),
                    "桌椅的实测外框中心或宽深不符。");
            }
        }
        static void Verify(Database db,Baseline b,Symbol desk,Symbol chair){
            var current=CadShapes.Scan(db);
            Need(current.Count==b.Model.Count&&desk.Handles.Concat(chair.Handles).Distinct().Count()==20&&
                desk.Handles.Concat(chair.Handles).All(h=>!b.Model.ContainsKey(h)&&current.ContainsKey(h)),
                "首层图元数变化或新桌椅身份异常。");
            foreach(var entry in b.Model){
                Shape now;
                bool found=current.TryGetValue(entry.Key,out now);
                Need(b.Removed.Contains(entry.Key)?!found:found&&Shape.Same(entry.Value,now),
                    "首层图元核对失败 #"+entry.Key+"。");
            }
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                Need(Layers(db,tx)==b.Layers,"图层表发生变化，未接受复制结果。");
                var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                var allowed=PlanDefinitions(db,tx,current);
                Need(bt.Cast<ObjectId>().Select(x=>(BlockTableRecord)tx.GetObject(x,OpenMode.ForRead))
                    .All(d=>d.IsLayout||d.Name=="C1"||allowed.Contains(d.ObjectId)||d.Name==desk.Name||d.Name==chair.Name),
                    "检测到未指定的块定义。");
                CheckSymbol(db,tx,desk,true,b.Positions);CheckSymbol(db,tx,chair,false,b.Positions);
                Windows(db,tx);tx.Commit();
            }
        }
        internal static OfficeFurnitureResult Render(string source,string destination,string sourceSha,
            string library,string librarySha,LibrarySeat desk,LibrarySeat chair,int entry=0){
            Need(entry>=-1&&entry<=1,"门厅位置超出工位布置范围。");
            Need(desk!=null&&chair!=null&&desk.Handle!=chair.Handle&&!Eq(desk.Name,chair.Name),
                "请选择不同的办公桌和办公椅图块实例。");
            source=Local(source);destination=Local(destination);library=Local(library);
            Unpublished(source,destination,library,null);
            var temp=Path.Combine(Path.GetDirectoryName(source),".seats-"+Guid.NewGuid().ToString("N")+".dwg");
            try{
                using(var a=Pin(source,sourceSha))using(var b=Pin(library,librarySha)){
                    TrialDrawing.Inspect(source,sourceSha);
                    Symbol deskInfo=null,chairInfo=null;
                    var baseline=Read(library,true,lib=>{
                        using(var tx=lib.TransactionManager.StartOpenCloseTransaction()){
                            deskInfo=Select(lib,tx,desk,true);chairInfo=Select(lib,tx,chair,false);tx.Commit();
                        }
                        return Read(source,false,db=>{
                            var before=Before(db,deskInfo,chairInfo,entry);
                            Build(db,lib,before,deskInfo,chairInfo);
                            Verify(db,before,deskInfo,chairInfo);
                            Unpublished(source,destination,library,null);
                            db.SaveAs(temp,DwgVersion.AC1032);
                            return before;
                        });
                    });
                    var sha=Codec.HashFile(temp);
                    using(var guard=Pin(temp,sha)){
                        TrialDrawing.Inspect(temp,sha);
                        Read(temp,false,db=>{Verify(db,baseline,deskInfo,chairInfo);return true;});
                        Need(Codec.HashFile(source)==sourceSha&&Codec.HashFile(library)==librarySha&&
                            Codec.HashFile(temp)==sha,"校验期间图纸或图库发生变化。");
                        Unpublished(source,destination,library,temp);
                    }
                    // The caller publishes only after checking the returned hash.
                    // Never replace any existing file, even on a failed build.
                    File.Move(temp,destination);
                    Need(Codec.HashFile(destination)==sha,"新图内容发生变化，请重新建立项目。");
                    return new OfficeFurnitureResult{Sha256=sha,EntityCount=baseline.Model.Count,PairCount=10,
                        DeskHandles=deskInfo.Handles.ToArray(),ChairHandles=chairInfo.Handles.ToArray(),
                        DeskScale=deskInfo.Scale,ChairScale=chairInfo.Scale,
                        DeskAngle=deskInfo.Angle*180/Math.PI,ChairAngle=chairInfo.Angle*180/Math.PI,
                        DeskWidth=deskInfo.Width,DeskDepth=deskInfo.Depth,
                        ChairWidth=chairInfo.Width,ChairDepth=chairInfo.Depth};
                }
            }catch(Autodesk.AutoCAD.Runtime.Exception ex){
                throw new InvalidDataException("AutoCAD 无法完整校验所选家具（"+ex.ErrorStatus+"），请使用普通平面毫米图块。",ex);
            }
        }
    }
}
