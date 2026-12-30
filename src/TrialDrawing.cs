// Trial copy renderer. Run synchronously on the CAD command thread, never a worker.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace PlotNib {
    public static class TrialDrawing {
        // The accepted scope is deliberately narrower than interactive EditPlan.
        // Also examine non-graphical objects, unused blocks and layout contents.
        static readonly HashSet<string> StockClasses=new HashSet<string>((
            "BlockTable LayerTable TextStyleTable LinetypeTable ViewTable UCSTable ViewportTable "+
            "RegAppTable DimStyleTable Dictionary DictionaryWithDefault PlaceHolder Material Xrecord "+
            "VisualStyle Scale LayerTableRecord TextStyleTableRecord RegAppTableRecord ViewportTableRecord "+
            "DimStyleTableRecord LinetypeTableRecord MlineStyle TableStyle MLeaderStyle SectionViewStyle "+
            "DetailViewStyle BlockTableRecord BlockBegin BlockEnd Layout DictionaryVar FontTable FontTableRecord VXTable "+
            "Line BlockReference Polyline Arc Text Circle").Split(' ').Select(x=>"AcDb"+x));

        sealed class State {
            internal Dictionary<string,Shape> Model;
            internal Dictionary<string,string> Types=new Dictionary<string,string>();
            internal Dictionary<string,string> Layers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            internal HashSet<string> Restricted=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal Dictionary<string,Definition> Blocks=new Dictionary<string,Definition>(StringComparer.OrdinalIgnoreCase);
            internal string TextStyle;
        }

        // No live object, reference count or database id survives a capture.
        // Keep handles/order and the policy metadata separately from the same
        // definition digest used by history and by the merge verifier.
        sealed class Definition {
            internal string Name,Ref,Digest,Properties;
            internal HashSet<string> Layers=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal bool Millimetric;
            internal bool Matches(Shape s){
                return s.Kind=="INSERT"&&s.Name==Name&&s.Ref==Ref&&s.Definition==Digest;
            }
            internal bool Same(Definition other){
                return Name==other.Name&&Ref==other.Ref&&Digest==other.Digest&&Properties==other.Properties;
            }
        }

        static void Check(bool ok,string message){Codec.Require(ok,message);}
        static bool Eq(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        static bool Near(double a,double b){return Shape.Near(a,b);}
        internal static bool Uniform(double x,double y,double z){
            return x>=0.0001&&x<=10000&&Math.Abs(x-y)<=x*1e-12&&
                (z==1||Math.Abs(x-z)<=x*1e-12);
        }
        static bool Ready(State state,Definition def){
            return def.Millimetric&&def.Layers.Count>0&&def.Layers.All(l=>state.Layers.ContainsKey(l)&&
                !state.Restricted.Contains(l));
        }
        static bool Editable(State state,Shape s){
            Definition def;
            return state.Blocks.TryGetValue(s.Name,out def)&&def.Matches(s)&&Ready(state,def)&&
                !state.Restricted.Contains(s.Layer)&&Uniform(s.Data[6],s.Data[7],s.Data[8]);
        }
        static bool Rotation(double angle,double degrees){
            return Near(Math.IEEERemainder(angle-degrees*Math.PI/180,2*Math.PI),0);
        }
        static bool At(double[] data,int i,double[] pt){
            return Near(data[i],pt[0])&&Near(data[i+1],pt[1]);
        }
        static string Local(string path){
            Check(!String.IsNullOrWhiteSpace(path)&&Regex.IsMatch(path,@"\A[A-Za-z]:[\\/]")&&
                path.IndexOf(':',2)<0&&Eq(Path.GetExtension(path),".dwg")&&
                !path.Split('\\','/').Any(x=>x==".."||x=="."||x.EndsWith(".")||x.EndsWith(" ")),
                "试画只接受本机隔离目录内完整的 DWG 路径。");
            var full=Path.GetFullPath(path);
            Check(!Regex.IsMatch(Path.GetFileName(full),@"\A(?:CON|AUX|NUL|PRN|COM[0-9]|LPT[0-9])(?:[ .]|$)",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)&&
                new DriveInfo(Path.GetPathRoot(full)).DriveType!=DriveType.Network,"试画不使用设备名或网络盘。");
            for(var d=new DirectoryInfo(Path.GetDirectoryName(full));d!=null;d=d.Parent){
                Check(d.Exists&&(d.Attributes&FileAttributes.ReparsePoint)==0,"试画目录缺失或经过链接。");
            }
            Codec.Plain(full);
            return full;
        }

        const string ProfessionalAdvice="请在匹配图纸版本的专业宿主中处理，或另导普通二维 DWG 兼容副本。";
        const long MaxTrialBytes=128L*1024*1024;
        static string FileBlock(FileStream file){
            if(file.Length<6||file.Length>MaxTrialBytes)return "size";
            var header=new byte[6];
            return file.Read(header,0,6)==6&&System.Text.Encoding.ASCII.GetString(header)=="AC1032"?null:"format";
        }
        static void CheckFile(FileStream file){
            var reason=FileBlock(file);
            Check(reason!="size","试画图纸为空或超过 128 MiB。");
            Check(reason==null,"试画只接受 AutoCAD 2018 DWG 格式（AC1032）。"+ProfessionalAdvice);
        }
        static FileStream Header(string path){
            return new FileStream(Local(path),FileMode.Open,FileAccess.Read,FileShare.ReadWrite,4096);
        }
        // A stale or third-party trial can bypass the web UI. Check the
        // committed targets in side databases before allocating a worktree.
        // Retain all pinning, validation and save/reopen checks in Render.
        internal static void Preflight(string path,Proposal plan){
            using(var file=Header(path))CheckFile(file);
            Check(plan!=null&&Codec.IsSha(plan.Base)&&Codec.HashFile(path)==plan.Base,
                "图纸与试改基线不一致，请重新导出。");
            Read(path,db=>{
                Validate(plan,Capture(db));
                return true;
            },true);
            Check(Codec.HashFile(path)==plan.Base,"试改检查期间图纸已变化，请重新核对。");
        }
        static string SpaceBlock(Database db){
            if(db.OriginalFileVersion!=DwgVersion.AC1032)return "format";
            if(db.SecurityParameters!=null)return "security";
            if(db.Insunits!=UnitsValue.Millimeters||!db.TileMode||
               db.CurrentSpaceId!=SymbolUtilityServices.GetBlockModelSpaceId(db))return "space";
            return null;
        }
        // Return only bounded, non-sensitive refusal codes. Capture uses the
        // same whole-database policy as DWGWTSCAN, including unused definitions.
        internal static string ReviewBlock(Database db,string path){
            try{
                using(var file=Header(path)){
                    var reason=FileBlock(file)??SpaceBlock(db);
                    if(reason!=null)return reason;
                }
                Capture(db);
                return null;
            }catch(InvalidDataException){return "structure";}
            catch(Autodesk.AutoCAD.Runtime.Exception){return "unknown";}
            catch(UnauthorizedAccessException){return "unknown";}
            catch(IOException){return "unknown";}
            catch(ArgumentException){return "unknown";}
            catch(InvalidOperationException){return "unknown";}
            catch(OverflowException){return "unknown";}
        }
        static FileStream PinSource(string path,string expectedSha){
            Check(Codec.IsSha(expectedSha),"请提供已保存副本的有效 SHA-256 摘要。");
            var current=HostApplicationServices.WorkingDatabase;
            Check(current==null||!Eq(current.Filename,path),"不能使用当前活动图纸，请提供已保存的独立副本。");
            Check(File.Exists(path),"找不到已保存的独立 DWG 副本。");
            var guard=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            try{
                CheckFile(guard);
                Check(Codec.HashFile(path)==expectedSha,"试画源 DWG 已变化，摘要不匹配。");
                return guard;
            }catch{guard.Dispose();throw;}
        }

        static bool Professional(string name,string dxf){
            return Regex.IsMatch(name+"/"+dxf,@"(?:^|/)(?:TDb|TCH|TARCH|TANGENT|Aec)|proxy|zombie",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        }
        internal static void CheckClass(string name,string dxf,string handle){
            if(StockClasses.Contains(name))return;
            string detail=name+"/"+dxf+" #"+handle+"。";
            if(Professional(name,dxf))throw new InvalidDataException("图中含专业或代理对象 "+detail+ProfessionalAdvice);
            throw new InvalidDataException("图中含尚未支持的对象类型 "+detail+"请在副本中保留可验证的基础二维图元。");
        }

        static T Read<T>(string path,Func<Database,T> action,bool sharedReview=false){
            var previous=HostApplicationServices.WorkingDatabase;
            using(var db=new Database(false,true)){
                try{
                    db.ReadDwgFile(path,sharedReview?FileOpenMode.OpenForReadAndAllShare:FileOpenMode.OpenForReadAndReadShare,true,"");
                    db.CloseInput(true);
                    HostApplicationServices.WorkingDatabase=db;
                    var reason=SpaceBlock(db);
                    Check(reason==null||reason=="space",
                        "试画仅接受普通未加密的 AutoCAD 2018 DWG 格式，请在原宿主另存兼容副本。");
                    Check(reason==null,
                        "试画需要有毫米单位的模型空间。");
                    return action(db);
                }finally{
                    HostApplicationServices.WorkingDatabase=previous;
                }
            }
        }

        internal static bool Flat(Entity e){
            var line=e as Line;
            if(line!=null)return line.StartPoint.Z==0&&line.EndPoint.Z==0&&line.Normal==Vector3d.ZAxis&&line.Thickness==0;
            var circle=e as Circle;
            if(circle!=null)return circle.Center.Z==0&&circle.Normal==Vector3d.ZAxis&&circle.Thickness==0;
            var arc=e as Arc;
            if(arc!=null)return arc.Center.Z==0&&arc.Normal==Vector3d.ZAxis&&arc.Thickness==0;
            var poly=e as Polyline;
            if(poly!=null)return poly.Elevation==0&&poly.Normal==Vector3d.ZAxis&&poly.Thickness==0;
            var text=e as DBText;
            if(text!=null)return text.Position.Z==0&&(text.IsDefaultAlignment||text.AlignmentPoint.Z==0)&&
                text.Normal==Vector3d.ZAxis&&text.Thickness==0;
            var block=e as BlockReference;
            if(block==null||block.Position.Z!=0||block.Normal!=Vector3d.ZAxis||
                block.IsDynamicBlock||block.AttributeCollection.Count!=0)return false;
            var scale=block.ScaleFactors;
            // EditPlan constructs Scale3d(k), including Z. All definition
            // geometry is independently required to be on the XY plane.
            return scale.Z==1||Uniform(scale.X,scale.Y,scale.Z);
        }

        internal static void CheckTransform(Transaction tx,BlockReference br){
            var def=(BlockTableRecord)tx.GetObject(br.BlockTableRecord,OpenMode.ForRead);
            var m=br.BlockTransform;
            var k=br.ScaleFactors;
            double c=Math.Cos(br.Rotation),s=Math.Sin(br.Rotation);
            // The definition's base point must land on the insertion point,
            // including for a rotated, scaled symbol with a non-zero origin.
            Check(!def.IsLayout&&def.Name==br.Name&&def.Origin.TransformBy(m).DistanceTo(br.Position)<=1e-7&&
                (Vector3d.XAxis.TransformBy(m)-new Vector3d(c*k.X,s*k.X,0)).Length<=1e-8&&
                (Vector3d.YAxis.TransformBy(m)-new Vector3d(-s*k.Y,c*k.Y,0)).Length<=1e-8&&
                (Vector3d.ZAxis.TransformBy(m)-new Vector3d(0,0,k.Z)).Length<=1e-8,
                "块参照 #"+br.Handle+" 的定义基点或坐标变换无法复核。");
        }

        static State Capture(Database db){
            var state=new State{TextStyle=CadShapes.Key(db.Textstyle)};
            long count=db.Handseed.Value;
            Check(count>0&&count<=250000,"图纸对象编号范围超过轻量试画上限。");
            state.Model=CadShapes.Scan(db);
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                var owned=new HashSet<ObjectId>();
                var dimensions=CadShapes.DimensionBlocks(db,tx,state.Model,owned);
                string unsupported=null,tag=null,first=null;
                for(long i=1;i<count;i++){
                    ObjectId id;
                    if(!db.TryGetObjectId(new Handle(i),out id)||id.IsNull||!id.IsValid||id.IsErased)continue;
                    var rx=id.ObjectClass;
                    string type=rx.Name;
                    if(!StockClasses.Contains(type)&&!owned.Contains(id)){
                        // A dimension can precede a proxy in handle order. Surface
                        // the more consequential compatibility issue first.
                        if(Professional(type,rx.DxfName))CheckClass(type,rx.DxfName,CadShapes.Key(id));
                        if(first==null){unsupported=type;tag=rx.DxfName;first=CadShapes.Key(id);}
                        continue;
                    }
                    // SaveAs rebuilds the host's font and viewport caches under new handles,
                    // even for a lone LINE translation. Never exempt layer or entity handles.
                    if(type=="AcDbFontTable"||type=="AcDbVXTable"||type=="AcDbFontTableRecord")continue;
                    // QSAVE can leave deleted annotation-scale records in the
                    // handle table. A detached erased record is not a live Xrecord.
                    if(type=="AcDbXrecord"&&id.IsEffectivelyErased){
                        var record=tx.GetObject(id,OpenMode.ForRead);
                        if(record.OwnerId.IsNull&&record.GetPersistentReactorIds().Count==0)continue;
                    }
                    if(type=="AcDbRegAppTableRecord")
                        type+="/"+((RegAppTableRecord)tx.GetObject(id,OpenMode.ForRead)).Name;
                    state.Types.Add(CadShapes.Key(id),type);
                }
                if(first!=null){
                    Shape s;
                    if(unsupported=="AcDbRotatedDimension"&&state.Model.TryGetValue(first,out s))
                        Check(false,"尺寸 #"+first+" 无法完整核对。"+s.Reason);
                    CheckClass(unsupported,tag,first);
                }
                var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                var reader=new CadShapes(db,tx);
                foreach(ObjectId record in table){
                    // These exact members are signed by DimensionSnapshot.
                    // Never make them insertable or resolve them by name.
                    if(dimensions.Contains(record))continue;
                    var def=(BlockTableRecord)tx.GetObject(record,OpenMode.ForRead);
                    Check(!def.IsAProxy&&!def.IsDependent&&!def.IsFromExternalReference&&!def.IsFromOverlayReference,
                        "块定义含外参、依赖项或代理。"+ProfessionalAdvice);
                    Check(!def.HasAttributeDefinitions&&!def.IsDynamicBlock&&(def.IsLayout||!def.IsAnonymous)&&
                        def.Origin.Z==0,"块定义含属性、动态或匿名表达，或基点不在 XY 平面。");
                    Definition info=null;
                    var members=new List<string>();
                    if(!def.IsLayout){
                        Check(!def.HasFields&&def.ExtensionDictionary.IsNull&&def.GetPersistentReactorIds().Count==0&&
                            def.Annotative!=AnnotativeStates.True,"块定义含字段、注释性、扩展字典或关联。");
                        using(var data=def.XData)Check(data==null,"块定义含扩展数据。"+ProfessionalAdvice);
                        info=new Definition{Name=def.Name,Ref=CadShapes.Key(record),
                            Millimetric=def.Units==UnitsValue.Undefined||def.Units==UnitsValue.Millimeters};
                    }
                    foreach(ObjectId id in def){
                        if(id.IsErased)continue;
                        var e=tx.GetObject(id,OpenMode.ForRead) as Entity;
                        Check(record==db.CurrentSpaceId||(!def.IsLayout&&!(e is BlockReference)),
                            "暂不试画含布局图元或嵌套块的图纸。");
                        Check(e!=null&&!e.IsAProxy,"图中含无法读取的对象或代理 #"+id.Handle+"。"+ProfessionalAdvice);
                        Check(e.Visible,"图中含隐藏图元 #"+id.Handle+"，请先在副本中核对。");
                        Check(Flat(e)||(e is RotatedDimension&&owned.Contains(id)),
                            "图元 #"+id.Handle+" 有非平面几何、厚度或复杂图块特征，仅支持普通二维对象。");
                        Check(!e.HasFields&&e.ExtensionDictionary.IsNull&&e.GetPersistentReactorIds().Count==0,
                            "图元 #"+id.Handle+" 含字段、扩展字典或关联。"+ProfessionalAdvice);
                        using(var x=e.XData)Check(x==null,"图元 #"+id.Handle+" 含扩展数据。"+ProfessionalAdvice);
                        var br=e as BlockReference;
                        if(br!=null)CheckTransform(tx,br);
                        if(info!=null){
                            Check(e.OwnerId==record&&members.Count<5000,"块成员归属或数量不符。");
                            members.Add(CadShapes.Key(id));
                            info.Layers.Add(e.Layer);
                        }
                    }
                    if(info!=null){
                        info.Digest=reader.Definition(record);
                        Check(Codec.IsSha(info.Digest),"块定义 "+def.Name+" 无法完整复核。");
                        info.Properties=Codec.Hash(Codec.Encode(new[]{def.Units.ToString(),def.BlockScaling.ToString(),
                            def.Explodable.ToString(),def.Annotative.ToString(),def.Comments,String.Join(",",members)}));
                        state.Blocks.Add(def.Name,info);
                    }
                }
                var lt=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
                foreach(ObjectId id in lt){
                    var layer=(LayerTableRecord)tx.GetObject(id,OpenMode.ForRead);
                    Check(!layer.IsDependent&&!layer.IsAProxy,"试画图层依赖专业对象或外部参照。");
                    if(layer.IsLocked||layer.IsOff||layer.IsFrozen)state.Restricted.Add(layer.Name);
                    state.Layers.Add(layer.Name,String.Join("|",id.Handle.ToString(),layer.Name,layer.Color.ColorNameForDisplay,
                        layer.LineWeight.ToString(),CadShapes.Key(layer.LinetypeObjectId),layer.IsLocked.ToString(),
                        layer.IsFrozen.ToString(),layer.IsOff.ToString(),layer.IsPlottable.ToString()));
                }
                tx.Commit();
            }
            foreach(var pair in state.Model){
                Check(String.IsNullOrEmpty(pair.Value.Reason)||CadShapes.Background(pair.Value),
                    "试画无法完整验证 #"+pair.Key+" "+pair.Value.Reason);
                var s=pair.Value;
                if(s.Kind=="INSERT"){
                    Definition def;
                    Check(state.Blocks.TryGetValue(s.Name,out def)&&def.Matches(s),
                        "块参照 #"+pair.Key+" 与定义不匹配。");
                }
            }
            return state;
        }

        // A read-only capability check for a caller-owned, already saved copy.
        // It deliberately does not create a destination or attempt any edit.
        internal static string Inspect(string source,string expectedSha){
            try{
                source=Local(source);
                using(var guard=PinSource(source,expectedSha)){
                    var state=Read(source,Capture);
                    Check(Codec.HashFile(source)==expectedSha,"读取期间副本发生变化，请重新核对。");
                    int blocks=state.Model.Values.Count(s=>s.Kind=="INSERT");
                    int protectedCount=state.Model.Values.Count(CadShapes.Background);
                    int allowed=state.Model.Values.Count(s=>s.Kind=="INSERT"&&Editable(state,s));
                    int available=state.Blocks.Values.Count(d=>Ready(state,d));
                    string limited=state.Restricted.Count==0?"":"其中 "+state.Restricted.Count+" 层锁定、隐藏或冻结。";
                    return "只读检查完成。毫米制模型空间共有 "+state.Model.Count+" 个对象，含 "+
                        (state.Model.Count-blocks-protectedCount)+" 个基础二维图元、"+protectedCount+
                        " 个只读标注或轴线、"+blocks+" 个静态块参照，其中 "+allowed+
                        " 个可申请平移、复制或切层。可申请插入的已有定义 "+available+" 个。共 "+
                        state.Layers.Count+" 个图层。"+limited+"实际修改仍需逐项核对操作清单。";
                }
            }catch(InvalidDataException){throw;}
            catch(Autodesk.AutoCAD.Runtime.Exception ex){
                throw new InvalidDataException("AutoCAD 无法完整读取副本（"+ex.ErrorStatus+"）。"+ProfessionalAdvice,ex);
            }catch(UnauthorizedAccessException ex){
                throw new InvalidDataException("无法读取该 DWG 副本，请检查文件及目录的读取权限。",ex);
            }catch(IOException ex){
                throw new InvalidDataException("无法完整读取 DWG 副本，请确认文件已保存且未被其他程序占用。",ex);
            }
        }

        static void Validate(Proposal p,State before){
            var edited=new HashSet<string>();
            foreach(var op in p.Ops){
                Check(op!=null&&(op.Kind=="insert"?!String.IsNullOrWhiteSpace(op.Block):op.Block==null),
                    "块名仅用于插入已有静态定义。");
                bool target=op.Kind=="move"||op.Kind=="copy"||op.Kind=="setText"||op.Kind=="setLayer";
                Check(target||new[]{"line","circle","arc","polyline","text","insert"}.Contains(op.Kind),"此操作尚未通过试画验证。");
                Check(target==(op.Handle!=null)&&(!target||op.Kind=="setLayer")==(op.Layer!=null),"试画对象或图层不符。");
                if(op.Kind=="insert"){
                    Definition def;
                    Check(before.Blocks.TryGetValue(op.Block,out def)&&Ready(before,def),
                        "只能插入图内已有、非空、无单位或毫米制、成员图层可用的普通静态块。");
                    Check(op.Scale>=0.0001&&op.Scale<=10000&&Math.Abs(op.Rotation)<=360,
                        "试画插入仅允许 0.0001 至 10000 的正等比缩放，旋转角须在 ±360° 以内。");
                }
                if(op.Text!=null){
                    Check(!String.IsNullOrWhiteSpace(op.Text)&&op.Text.Length<=240&&!op.Text.Any(Char.IsControl)&&
                        !op.Text.Contains("%<")&&!op.Text.Contains(">%")&&!op.Text.Contains("%%")&&
                        op.Text.IndexOfAny(new[]{'\\','{','}'})<0,"试画仅支持普通单行文字。");
                }
                if(!target)continue;
                Shape source;
                Check(Change.ValidId(op.Handle)&&!edited.Contains(op.Handle),"同一对象请先复制再修改一次。");
                Check(before.Model.TryGetValue(op.Handle,out source),"试画未找到模型图元 #"+op.Handle);
                Check(String.IsNullOrEmpty(source.Reason),"试画不允许修改受保护图元 #"+op.Handle+" "+source.Reason);
                if(source.Kind=="INSERT")Check(op.Kind!="setText"&&Editable(before,source),
                    "仅支持可用图层上的普通正等比静态块平移、复制和切层，图块单位须为毫米或无单位。");
                if(op.Kind=="setText"){
                    var g=source.Data;
                    Check(source.Kind=="TEXT"&&op.Text!=null&&op.Text!=source.Name&&
                        ((g[14]==0&&g[15]==0)||(g[14]==1&&g[15]==2))&&g[16]==0&&g[17]==0,
                        "仅支持确有变化的普通左对齐或正中单行文字。");
                }
                if(op.Kind!="copy")edited.Add(op.Handle);
            }
        }

        static bool NewGeometry(Op op,Shape s,State before){
            var d=s.Data;
            if(!Eq(op.Layer,s.Layer)||!At(d,0,op.Kind=="polyline"?op.Points[0]:op.A))return false;
            switch(op.Kind){
                case "line":return s.Kind=="LINE"&&At(d,3,op.B);
                case "circle":return s.Kind=="CIRCLE"&&Near(d[6],op.Radius);
                case "arc":return s.Kind=="ARC"&&Near(d[6],op.Radius)&&Rotation(d[8],op.Start)&&Rotation(d[9],op.End);
                case "insert":return before.Blocks[op.Block].Matches(s)&&d[2]==0&&d[3]==0&&d[4]==0&&d[5]==1&&
                    Near(d[6],op.Scale)&&Near(d[7],op.Scale)&&Near(d[8],op.Scale)&&Rotation(d[9],op.Rotation);
                case "text":return s.Kind=="TEXT"&&s.Name==op.Text&&s.Ref==before.TextStyle&&Near(d[9],op.Height)&&
                    Rotation(d[11],op.Rotation)&&d[14]==0&&d[15]==0;
                case "polyline":
                    int n=op.Points.Count;
                    if(s.Kind!="LWPOLYLINE"||d.Length!=n*5+7||d[d.Length-2]!=(op.Closed?1:0))return false;
                    for(int i=0;i<n;i++)if(!At(d,5*i,op.Points[i])||d[5*i+2]!=0||d[5*i+3]!=0||d[5*i+4]!=0)return false;
                    return true;
                default:return false;
            }
        }

        static bool Changed(Op op,Shape source,Shape actual){
            var expected=Codec.Decode<Shape>(Codec.Encode(source));
            var d=expected.Data;
            if(op.Kind=="setLayer"){
                if(!Eq(actual.Layer,op.Layer)||Eq(source.Layer,op.Layer))return false;
                expected.Layer=actual.Layer;
            }else if(op.Kind=="setText"){
                if(actual.Kind!="TEXT")return false;
                expected.Name=op.Text;
                if(d[14]==1&&d[15]==2){
                    // A centred DBText has a font-dependent insertion point. The
                    // original alignment point must remain fixed after changing text.
                    d[0]=actual.Data[0];d[1]=actual.Data[1];
                }
            }else{
                int step=source.Kind=="LWPOLYLINE"?5:3;
                int end=source.Kind=="LWPOLYLINE"?d.Length-7:(source.Kind=="LINE"||source.Kind=="TEXT"?6:3);
                for(int i=0;i<end;i+=step){d[i]+=op.A[0];d[i+1]+=op.A[1];}
            }
            return Shape.Same(expected,actual);
        }

        static void CheckText(Database db,string handle){
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                var label=(DBText)tx.GetObject(CadShapes.Find(db,handle),OpenMode.ForRead);
                var ext=label.GeometricExtents;
                var a=ext.MinPoint;var b=ext.MaxPoint;
                Check(a.X<b.X&&a.Y<b.Y,"试画文字没有可验证的显示范围。");
                if(!label.IsDefaultAlignment){
                    var anchor=label.AlignmentPoint;
                    double tol=label.Height*.25;
                    Check(Math.Abs((a.X+b.X)/2-anchor.X)<=tol&&Math.Abs((a.Y+b.Y)/2-anchor.Y)<=tol,
                        "试画改字后显示位置偏移，请在原图核对文字样式。");
                }
                tx.Commit();
            }
        }

        static List<Change> Verify(Database db,Proposal p,State before,State after){
            Check(before.TextStyle==after.TextStyle,"试画改变了默认文字样式。");
            Check(before.Blocks.Count==after.Blocks.Count,"试画新增或删除了块定义。");
            foreach(var row in before.Blocks){
                Definition def;
                Check(after.Blocks.TryGetValue(row.Key,out def)&&row.Value.Same(def),
                    "试画改变了块定义、基点或成员 "+row.Key+"。");
            }
            foreach(var row in before.Layers)
                Check(after.Layers.ContainsKey(row.Key)&&after.Layers[row.Key]==row.Value,"原有图层发生意外变化。");
            var permitted=new HashSet<string>(p.Ops.Where(o=>o.Layer!=null).Select(o=>o.Layer),StringComparer.OrdinalIgnoreCase);
            foreach(string layer in after.Layers.Keys)
                Check(before.Layers.ContainsKey(layer)||permitted.Contains(layer),"试画新增了清单外的图层。");
            foreach(var row in before.Types)
                Check(after.Types.ContainsKey(row.Key)&&after.Types[row.Key]==row.Value,"试画丢失或替换了原对象 #"+row.Key);
            foreach(var row in after.Types)
                Check(before.Types.ContainsKey(row.Key)||after.Model.ContainsKey(row.Key)||row.Value=="AcDbLayerTableRecord"||
                    row.Value=="AcDbRegAppTableRecord/ACAD_NAV_VCDISPLAY",
                    "试画新增了无法核对的附属对象 "+row.Value);
            var delta=Step.Diff(before.Model,after.Model);
            Check(delta.Count==p.Ops.Count&&delta.All(c=>c.After!=null),"操作未落图、产生额外修改或原图元丢失。");
            var additions=new Queue<Change>(delta.Where(c=>c.Before==null)
                .OrderBy(c=>UInt64.Parse(c.Handle,NumberStyles.HexNumber,CultureInfo.InvariantCulture)));
            var edits=delta.Where(c=>c.Before!=null).ToDictionary(c=>c.Handle);
            foreach(var op in p.Ops){
                Change change;
                if(op.Handle==null||op.Kind=="copy"){
                    Check(additions.Count>0,"试画缺少应新增的图元。");
                    change=additions.Dequeue();
                }else{
                    Check(edits.TryGetValue(op.Handle,out change),"试画未修改指定图元 #"+op.Handle);
                    edits.Remove(op.Handle);
                }
                bool verified=op.Handle==null?NewGeometry(op,change.After,before):
                    Changed(op,before.Model[op.Handle],change.After);
                Check(verified,"重开后几何、文字或属性与清单不一致 #"+change.Handle);
                if(op.Kind=="text"||op.Kind=="setText")CheckText(db,change.Handle);
            }
            Check(edits.Count==0&&additions.Count==0,"检测到清单外的修改。");
            return delta;
        }

        public static string Render(string source,string destination,Proposal plan){
            List<Change> ignored;
            return Render(source,destination,plan,out ignored);
        }

        public static string Render(string source,string destination,Proposal plan,out List<Change> changes){
            changes=null;
            source=Local(source);
            destination=Local(destination);
            string folder=Path.GetDirectoryName(source);
            Check(Eq(folder,Path.GetDirectoryName(destination))&&!Eq(source,destination)&&
                !File.Exists(destination)&&!Directory.Exists(destination),"试画输出必须是同一隔离目录中尚不存在的另一个 DWG。");
            Check(plan!=null&&Codec.IsSha(plan.Base)&&plan.Ops!=null&&plan.Ops.Count>0&&plan.Ops.Count<=500,
                "试画需要通过检查并绑定源 DWG 摘要的清单。");
            var p=Codec.Decode<Proposal>(Codec.Encode(plan));
            var current=HostApplicationServices.WorkingDatabase;
            string temp=Path.Combine(folder,"trial-"+Guid.NewGuid().ToString("N")+".dwg");
            Check(!File.Exists(temp)&&!Directory.Exists(temp),"试画临时文件名冲突。");
            bool staged=false;
            // Hold a non-writing share lock through validation and publication.
            using(var guard=PinSource(source,p.Base)){
                try{
                    State before=null;
                    var written=Read(source,db=>{
                        before=Capture(db);
                        Validate(p,before);
                        EditPlan.Run(db,p,p.Base,true);
                        var snapshot=Capture(db);
                        Verify(db,p,before,snapshot);
                        db.SaveAs(temp,DwgVersion.Current);
                        staged=true;
                        return snapshot;
                    });
                    var verified=Read(temp,db=>{
                        var saved=Capture(db);
                        Check(Step.Diff(written.Model,saved.Model).Count==0,"试画保存前后图元不符。");
                        return Verify(db,p,before,saved);
                    });
                    var output=Codec.HashFile(temp);
                    Check(output!=p.Base&&Codec.HashFile(source)==p.Base,"试画未生效或源文件变化。");
                    Check(HostApplicationServices.WorkingDatabase==current,"宿主工作数据库没有还原。");
                    File.Move(temp,destination);
                    staged=false;
                    changes=verified;
                    return output;
                }finally{
                    if(staged&&File.Exists(temp))File.Delete(temp);
                }
            }
        }
    }
}
