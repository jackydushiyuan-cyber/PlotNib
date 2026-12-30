// Ordinary AutoCAD fallback for a confirmed course scheme. No commands, output
// paths or external resources are accepted from the drawing data itself.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadColor=Autodesk.AutoCAD.Colors.Color;
using CadColorMethod=Autodesk.AutoCAD.Colors.ColorMethod;
using Forms=System.Windows.Forms;

namespace PlotNib {
    // These members are populated by DataContractJsonSerializer.
#pragma warning disable 0649
    [DataContract] internal sealed class CourseElement {
        [DataMember(IsRequired=true)] public string k,layer,text;
        [DataMember(IsRequired=true)] public double[] p;
    }
    [DataContract] internal sealed class CourseBlock {
        [DataMember(IsRequired=true)] public string name;
        [DataMember(IsRequired=true)] public CourseElement[] parts;
    }
    [DataContract] internal sealed class CourseSheet {
        [DataMember(IsRequired=true)] public string no;
        [DataMember(IsRequired=true)] public int scale;
        [DataMember(IsRequired=true)] public CourseElement[] entities;
        [DataMember(IsRequired=true)] public CourseBlock[] blocks;
    }
    [DataContract] internal sealed class CourseDraft {
        [DataMember(IsRequired=true)] public string format,selection;
        [DataMember(IsRequired=true)] public int revision;
        [DataMember(IsRequired=true)] public CourseSheet[] sheets;
#pragma warning restore 0649
        static readonly string[] Names={"首层平面图","1-1剖面图","主入口立面图","楼梯间平面详图","屋顶排水图"};
        static readonly string[] Layers={"图框","墙体","柱","门窗","轴线","尺寸","文字","细部","家具","洁具","屋面","粗轮廓","轮廓","实填","投影"};
        static readonly short[] Colors={7,7,7,3,1,6,7,4,8,8,3,7,7,7,4};
        static readonly int[] Weights={25,50,50,18,13,13,18,18,13,13,18,50,30,25,13};
        static readonly string[] Tags={"COURSE","COLLEGE","MAJOR","PROJECT","STRUCTURE","FIRE_RATING","STUDENT",
            "STUDENT_ID","SHEET_NAME","TEACHER","YEAR","SHEET_NO","TERM","SIZE","SCALE"};
        internal static string Filename(int i){return "建施-0"+(i+1)+"_"+Names[i]+".dwg";}
        static void Need(bool ok,string what){Codec.Require(ok,"课设草图 "+what);}
        static void Check(CourseElement e,bool member,HashSet<string> names){
            Need(e!=null&&e.p!=null&&e.p.Length<=160&&e.p.All(x=>Math.Abs(x)<=80000)&&
                e.text!=null&&e.text.Length<=90&&!e.text.Any(Char.IsControl)&&
                (member?e.layer=="0":Layers.Contains(e.layer)),"图元或图层不符。");
            var p=e.p;
            int n=p.Length;
            bool valid=false;
            switch(e.k){
                case "L":case "P":
                    valid=n%2==0&&n>=(e.k=="L"?4:6);
                    for(int j=2;valid&&j<n;j+=2)valid=p[j-2]!=p[j]||p[j-1]!=p[j+1];
                    break;
                case "F":valid=n==4&&p[0]!=p[2]&&p[1]!=p[3];break;
                case "C":valid=n==3&&p[2]>0&&p[2]<5000;break;
                case "A":valid=n==5&&p[2]>0&&p[2]<5000&&p[3]>=0&&p[4]>p[3]&&p[4]<=360;break;
                case "T":case "V":
                    valid=n==4&&p[2]>=50&&p[2]<=1000&&p[3]>=0&&p[3]<=360&&
                        e.text.Length>0&&!e.text.Contains("%<")&&!e.text.Contains("%%")&&
                        (e.k!="V"||member&&e.text.Count(x=>x=='|')==1);
                    break;
                case "D":
                    valid=!member&&e.layer=="尺寸"&&n==7&&(p[5]==0||p[5]==1)&&Math.Abs(p[6])<5000&&
                        p[(int)p[5]]!=p[(int)p[5]+2]&&(e.text==""||e.text=="11×300=<>"||
                        e.text=="12×150=<>"||e.text=="2×350=<>"||e.text=="2×300=<>");
                    break;
                case "B":valid=!member&&n==3&&names.Contains(e.text)&&p[2]>=0&&p[2]<=360;break;
            }
            Need(valid,"含不支持的图元或尺寸。");
        }

        internal static CourseDraft Parse(byte[] bytes){
            Need(bytes!=null&&bytes.Length<2000000,"参数为空或过大。");
            var input=Codec.Decode<CourseDraft>(bytes);
            Need(input!=null&&input.format=="plotnib/course-draft/1"&&input.revision>0&&
                Regex.IsMatch(input.selection??"",@"\A[a-f0-9]{16}\z")&&input.sheets!=null&&input.sheets.Length==5,
                "请从已确认的七跨项目重新导出兼容草图。");
            string[] identity=null;
            for(int i=0;i<5;i++){
                var sheet=input.sheets[i];
                Need(sheet!=null&&sheet.no=="0"+(i+1)&&sheet.scale==(i==3?50:100)&&sheet.blocks!=null&&
                    sheet.blocks.Length<=120&&sheet.entities!=null&&sheet.entities.Length<=3500,"图号、比例或图元数不符。");
                var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var b in sheet.blocks){
                    Need(b!=null&&Regex.IsMatch(b.name??"",@"\A[-a-zA-Z0-9_\u4e00-\u9fff]{1,58}\z")&&names.Add(b.name)&&
                        b.parts!=null&&b.parts.Length>0&&b.parts.Length<=500,"块名或块定义不符。");
                    foreach(var e in b.parts)Check(e,true,names);
                }
                foreach(var e in sheet.entities)Check(e,false,names);
                string title="图签-A2-"+sheet.scale;
                Need(names.Contains(title)&&sheet.entities.Count(e=>e.k=="B"&&e.layer=="图框"&&e.text==title)==1&&
                    sheet.entities.Count(e=>e.k=="D")>=10&&sheet.entities.Any(e=>e.k=="T"&&e.text==Names[i]),
                    "请核对图名、图签和尺寸。");
                var attrs=sheet.blocks.Single(b=>b.name==title).parts.Where(e=>e.k=="V")
                    .Select(e=>e.text.Split('|')).ToDictionary(t=>t[0],t=>t[1]);
                Need(attrs.Count==Tags.Length&&Tags.All(attrs.ContainsKey)&&attrs["SHEET_NO"]=="建施-"+sheet.no&&
                    attrs["SHEET_NAME"]==Names[i]&&attrs["SIZE"]=="A2"&&attrs["SCALE"]=="1:"+sheet.scale,
                    "图签属性、图幅或比例不符。");
                var shared=Tags.Where(t=>t!="SHEET_NO"&&t!="SHEET_NAME"&&t!="SCALE").Select(t=>attrs[t]).ToArray();
                Need(identity==null||identity.SequenceEqual(shared),"五图图签不一致。");
                identity=shared;
            }
            return input;
        }
        static double Rad(double angle){return angle*Math.PI/180;}
        static Point3d Pt(double[] p,int i=0){return new Point3d(p[i],p[i+1],0);}
        static void Styles(Database db,Transaction tx,CourseSheet sheet){
            var styles=(TextStyleTableRecord)tx.GetObject(db.Textstyle,OpenMode.ForWrite);
            var dir=Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            var font=new[]{"simfang.ttf","simsun.ttc","msyh.ttc"}.FirstOrDefault(name=>File.Exists(Path.Combine(dir,name)));
            Need(font!=null,"本机缺少仿宋、宋体或微软雅黑，请在有中文字体的主机创建。");
            styles.FileName=font;
            var dims=(DimStyleTable)tx.GetObject(db.DimStyleTableId,OpenMode.ForWrite);
            var dim=new DimStyleTableRecord{Name="建筑-"+sheet.scale,Dimtxsty=db.Textstyle};
            dim.Dimscale=sheet.scale;dim.Dimtxt=2.45;dim.Dimgap=.7;dim.Dimdec=0;
            dim.Dimtad=1;dim.Dimtih=false;dim.Dimtoh=false;dim.Dimexe=1;dim.Dimexo=.35;
            dim.Dimdle=.65;dim.Dimtsz=1.1;dim.Dimasz=1.1;dim.Dimtmove=1;
            var id=dims.Add(dim);tx.AddNewlyCreatedDBObject(dim,true);db.Dimstyle=id;
            db.SetDimstyleData(dim);
            var lt=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForWrite);
            var types=(LinetypeTable)tx.GetObject(db.LinetypeTableId,OpenMode.ForWrite);
            foreach(string name in sheet.entities.Select(e=>e.layer).Distinct()){
                int slot=Array.IndexOf(Layers,name);
                var layer=new LayerTableRecord{Name=name,Color=CadColor.FromColorIndex(CadColorMethod.ByAci,Colors[slot]),
                    LineWeight=(LineWeight)Weights[slot]};
                lt.Add(layer);tx.AddNewlyCreatedDBObject(layer,true);
                if(name=="轴线"||name=="投影"){
                    var pat=name=="轴线"?new[]{12.0,-2,1,-2}:new[]{5.0,-2};
                    var line=new LinetypeTableRecord{Name=Pattern(name),AsciiDescription=Pattern(name),NumDashes=pat.Length,
                        PatternLength=pat.Sum(x=>Math.Abs(x))*sheet.scale};
                    for(int j=0;j<pat.Length;j++)line.SetDashLengthAt(j,pat[j]*sheet.scale);
                    types.Add(line);tx.AddNewlyCreatedDBObject(line,true);
                }
            }
        }
        static string Pattern(string name){return name=="轴线"?"PN-AXIS":"PN-HIDDEN";}
        static Entity Make(CourseElement e,Dictionary<string,ObjectId> ids){
            var p=e.p;
            switch(e.k){
                case "L":case "P":
                    var l=new Polyline(p.Length/2);
                    for(int i=0;i<p.Length;i+=2)l.AddVertexAt(i/2,new Point2d(p[i],p[i+1]),0,0,0);
                    l.Closed=e.k=="P";return l;
                case "C":return new Circle(Pt(p),Vector3d.ZAxis,p[2]);
                case "A":return new Arc(Pt(p),p[2],Rad(p[3]),Rad(p[4]));
                case "F":return new Solid(Pt(p),new Point3d(p[2],p[1],0),new Point3d(p[0],p[3],0),Pt(p,2));
                case "T":return new DBText();
                case "V":return new AttributeDefinition();
                case "D":return new RotatedDimension();
                case "B":return new BlockReference(Pt(p),ids[e.text]);
                default:throw new InvalidDataException("未知草图对象");
            }
        }
        static void Add(Database db,Transaction tx,BlockTableRecord owner,CourseElement value,
                        Dictionary<string,ObjectId> ids){
            var p=value.p;
            using(var e=Make(value,ids)){
                e.SetDatabaseDefaults(db);e.Layer=value.layer;e.ColorIndex=256;
                var txt=e as DBText;
                if(txt!=null){
                    var attr=e as AttributeDefinition;
                    var parts=value.text.Split('|');
                    if(attr!=null){attr.Tag=parts[0];attr.Prompt=parts[0];attr.LockPositionInBlock=true;}
                    txt.TextStyleId=db.Textstyle;txt.TextString=attr==null?value.text:parts[1];
                    txt.Height=p[2];txt.Rotation=Rad(p[3]);txt.WidthFactor=.83;
                    txt.HorizontalMode=TextHorizontalMode.TextCenter;txt.VerticalMode=TextVerticalMode.TextVerticalMid;
                    txt.Position=Pt(p);txt.AlignmentPoint=Pt(p);
                }
                var dim=e as RotatedDimension;
                if(dim!=null){
                    dim.DimensionStyle=db.Dimstyle;
                    bool vertical=p[5]==1;
                    dim.Rotation=vertical?Math.PI/2:0;dim.XLine1Point=Pt(p);dim.XLine2Point=Pt(p,2);
                    double midpoint=(p[(int)p[5]]+p[(int)p[5]+2])/2;
                    dim.DimLinePoint=vertical?new Point3d(p[4],midpoint,0):new Point3d(midpoint,p[4],0);
                    dim.DimensionText=value.text;
                    if(p[6]!=0){
                        double d=db.Dimscale*1.95;
                        dim.TextPosition=vertical?new Point3d(p[4]-d,midpoint+p[6],0):new Point3d(midpoint+p[6],p[4]+d,0);
                    }
                }
                var br=e as BlockReference;
                if(br!=null)br.Rotation=Rad(p[2]);
                owner.AppendEntity(e);tx.AddNewlyCreatedDBObject(e,true);
                if(txt!=null)txt.AdjustAlignment(db);
                if(dim!=null)dim.RecomputeDimensionBlock(true);
                if(br!=null&&e.Layer=="图框"){
                    var def=(BlockTableRecord)tx.GetObject(br.BlockTableRecord,OpenMode.ForRead);
                    foreach(ObjectId id in def){
                        var att=tx.GetObject(id,OpenMode.ForRead) as AttributeDefinition;
                        if(att==null)continue;
                        using(var a=new AttributeReference()){
                            a.SetAttributeFromBlock(att,br.BlockTransform);
                            a.TextString=att.TextString;a.Layer="图框";a.ColorIndex=256;
                            br.AttributeCollection.AppendAttribute(a);tx.AddNewlyCreatedDBObject(a,true);a.AdjustAlignment(db);
                        }
                    }
                }
            }
        }
        static void Write(CourseSheet sheet,string path,string library,FurnitureSelection seats,CourseLibrary kit){
            var before=HostApplicationServices.WorkingDatabase;
            using(var db=new Database(true,true)){
                try{
                    HostApplicationServices.WorkingDatabase=db;
                    db.Insunits=UnitsValue.Millimeters;db.Measurement=MeasurementValue.Metric;db.TileMode=true;
                    using(var tx=db.TransactionManager.StartTransaction()){
                        Styles(db,tx,sheet);
                        var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
                        var ids=new Dictionary<string,ObjectId>(StringComparer.OrdinalIgnoreCase);
                        foreach(var b in sheet.blocks){
                            bool real=seats!=null&&(b.name=="示意-办公桌"||b.name=="示意-办公椅");
                            bool legacy=kit!=null&&kit.Imported.ContainsKey(b.name);
                            var def=new BlockTableRecord{Name=legacy?kit.Name(b.name):real?b.name.Replace("示意-","图库-"):b.name,
                                Origin=Point3d.Origin,Units=UnitsValue.Millimeters};
                            ids.Add(b.name,bt.Add(def));tx.AddNewlyCreatedDBObject(def,true);
                            if(!real&&!legacy)foreach(var part in b.parts)Add(db,tx,def,part,ids);
                        }
                        if(seats!=null)OfficeFurniture.CoursePair(library,seats,db,tx,ids);
                        if(kit!=null)OfficeFurniture.CopyCourse(kit,db,tx,ids);
                        var owner=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForWrite);
                        foreach(var e in sheet.entities)Add(db,tx,owner,e,ids);
                        tx.Commit();
                    }
                    // Leave the side database before saving. Otherwise AutoCAD can
                    // write the active editor's zoom back into the new drawing.
                    HostApplicationServices.WorkingDatabase=before;
                    using(var tx=db.TransactionManager.StartTransaction()){
                        var layers=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
                        var types=(LinetypeTable)tx.GetObject(db.LinetypeTableId,OpenMode.ForRead);
                        foreach(string name in new[]{"轴线","投影"}){
                            if(!layers.Has(name))continue;
                            var rec=(LayerTableRecord)tx.GetObject(layers[name],OpenMode.ForWrite);
                            rec.LinetypeObjectId=types[Pattern(name)];
                            Need(rec.LinetypeObjectId==types[Pattern(name)],"未应用线型 "+name);
                        }
                        OfficeDraft.View(db,tx);
                        var vt=(ViewportTable)tx.GetObject(db.ViewportTableId,OpenMode.ForRead);
                        var view=(ViewportTableRecord)tx.GetObject(vt["*Active"],OpenMode.ForWrite);
                        view.GridEnabled=false;
                        tx.Commit();
                    }
                    db.SaveAs(path,DwgVersion.AC1027);
                }finally{HostApplicationServices.WorkingDatabase=before;}
            }
        }
        static void Reopen(CourseSheet sheet,string path,bool furnished,CourseLibrary kit){
            using(var db=new Database(false,true)){
                db.ReadDwgFile(path,FileOpenMode.OpenForReadAndReadShare,true,"");db.CloseInput(true);
                Need(db.OriginalFileVersion==DwgVersion.AC1027&&db.DwgFileWasSavedByAutodeskSoftware&&
                    db.Insunits==UnitsValue.Millimeters,"重开版本、来源或单位不符。");
                using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                    if(kit!=null)OfficeFurniture.VerifyCourse(kit,tx,db);
                    var layers=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
                    foreach(string name in new[]{"轴线","投影"}){
                        if(!sheet.entities.Any(part=>part.layer==name))continue;
                        var record=(LayerTableRecord)tx.GetObject(layers[name],OpenMode.ForRead);
                        var type=(LinetypeTableRecord)tx.GetObject(record.LinetypeObjectId,OpenMode.ForRead);
                        Need(type.Name==Pattern(name)&&type.NumDashes>=2,"重开后线型变化 "+name+" "+type.Name+" "+type.NumDashes);
                    }
                    var views=(ViewportTable)tx.GetObject(db.ViewportTableId,OpenMode.ForRead);
                    var view=(ViewportTableRecord)tx.GetObject(views["*Active"],OpenMode.ForRead);
                    var min=db.Extmin;var max=db.Extmax;
                    Need(view.Height>=max.Y-min.Y&&view.Width>=max.X-min.X&&!view.GridEnabled&&
                        Math.Abs(view.CenterPoint.X-(max.X+min.X)*.5)<1&&
                        Math.Abs(view.CenterPoint.Y-(max.Y+min.Y)*.5)<1,"初始视图没有覆盖图框。");
                    var owner=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForRead);
                    int count=0,titles=0;
                    foreach(ObjectId id in owner){
                        var obj=(Entity)tx.GetObject(id,OpenMode.ForRead);
                        var part=sheet.entities[count++];
                        Need(obj.Visible&&obj.ColorIndex==256&&obj.Layer==part.layer,"重开后图层或按层颜色不符。");
                        var p=part.p;
                        if(part.k=="D"){
                            var dim=obj as RotatedDimension;
                            int k=(int)p[5];
                            Need(dim!=null&&Math.Abs(dim.Measurement-Math.Abs(p[k]-p[k+2]))<.01&&
                                dim.XLine1Point.DistanceTo(Pt(p))<.01&&dim.XLine2Point.DistanceTo(Pt(p,2))<.01,
                                "重开后标注界点或读数不符。");
                        }
                        if(part.k=="B"){
                            var inst=obj as BlockReference;
                            string name=part.text;
                            if(kit!=null)name=kit.Name(name);
                            if(furnished&&(name=="示意-办公桌"||name=="示意-办公椅"))name=name.Replace("示意-","图库-");
                            Need(inst!=null&&inst.Name==name&&inst.Position.DistanceTo(Pt(p))<.01,"重开后块或插入点不符。");
                            if(inst.Layer=="图框"){
                                titles++;
                                Need(inst.AttributeCollection.Count==Tags.Length,"重开后图签属性缺失。");
                            }
                        }
                    }
                    Need(count==sheet.entities.Length&&titles==1,"重开后图元数量不符。");
                    tx.Commit();
                }
            }
        }
        internal string Create(string parent,byte[] input,string library,FurnitureSelection seats,CourseLibrary kit){
            string id=Guid.NewGuid().ToString("N").Substring(0,12);
            var staging=Path.Combine(parent,".course-"+id);
            var target=Path.Combine(parent,"Course-"+id);
            Need(Directory.Exists(parent)&&!Directory.Exists(target)&&!Directory.Exists(staging)&&
                 !File.Exists(staging)&&!File.Exists(target),"请选择未占用的本机目录。");
            var store=new ProjectStore(staging);
            var files=Enumerable.Range(0,5).Select(Filename).ToArray();
            foreach(var file in files)store.Sheet(file);
            ProjectStore.PlainChain(parent);
            Codec.DirectoryAt(staging);
            try{
                var hashes=new List<string>();
                for(int i=0;i<5;i++){
                    var path=Path.Combine(staging,files[i]);
                    ProjectStore.PlainChain(staging);
                    Write(sheets[i],path,library,i==0?seats:null,i==0?kit:null);
                    var hash=Codec.HashFile(path);
                    Reopen(sheets[i],path,i==0&&seats!=null,i==0?kit:null);
                    hashes.Add(hash);
                }
                Codec.NewFile(Path.Combine(staging,"course-draft.json"),input);
                if(kit!=null){
                    Need(Codec.HashFile(kit.File)==kit.Sha,"图块来源文件在创建期间发生变化。");
                    Codec.NewFile(Path.Combine(staging,"course-library.txt"),kit.Manifest());
                }
                if(seats!=null)Codec.NewFile(Path.Combine(staging,"course-seats.json"),Codec.Encode(seats));
                var stamp=store.Create(files,"房建课设 · 兼容草图 "+selection+" v"+revision);
                for(int i=0;i<5;i++)Need(hashes[i]==stamp.Sheet(files[i]).Sha&&
                    hashes[i]==Codec.HashFile(Path.Combine(staging,files[i])),"文件在创建期间发生变化。");
                ProjectStore.PlainChain(staging);
                Directory.Move(staging,target);
                return target;
            }catch(System.Exception ex){
                throw new InvalidDataException(ex.Message+" 未发布，已保留试绘目录 "+staging,ex);
            }
        }
    }

    public sealed partial class Commands {
        [CommandMethod("DWGCOURSE",CommandFlags.NoUndoMarker)]
        public static void CourseCommand(){
            var doc=Current;
            if(doc==null)return;
            try{
                bool gui=Desktop&&Dialogs;
                string file=null;
                bool useLibrary=false,useBlocks=false;
                if(gui){
                    using(var dlg=new Forms.OpenFileDialog{Title="选择设计流程导出的 CAD 兼容草图",Filter="房建草图 (*.json)|*.json",
                           Multiselect=false,CheckFileExists=true,RestoreDirectory=true}){
                        if(dlg.ShowDialog()!=Forms.DialogResult.OK)return;
                        file=dlg.FileName;
                    }
                    var result=Forms.MessageBox.Show("从指定的本机 DWG 复用家具、洁具和指北针？\r\n选否可改用 DWGLIBRARY 桌椅或分件示意块。","图库优先",
                        Forms.MessageBoxButtons.YesNoCancel,Forms.MessageBoxIcon.Question);
                    if(result==Forms.DialogResult.Cancel)return;
                    useBlocks=result==Forms.DialogResult.Yes;
                    if(!useBlocks){
                        result=Forms.MessageBox.Show("使用 DWGLIBRARY 选定的办公桌椅？选否将使用分件示意块。","首层家具",
                            Forms.MessageBoxButtons.YesNoCancel,Forms.MessageBoxIcon.Question);
                        if(result==Forms.DialogResult.Cancel)return;
                        useLibrary=result==Forms.DialogResult.Yes;
                    }
                }else{
                    file=Ask(doc,"输入课设草图 JSON 完整路径，复用旧图先输入 BLOCKS，使用工位选型先输入 SEATS");
                    useBlocks=ProjectStore.Same(file,"BLOCKS");
                    useLibrary=ProjectStore.Same(file,"SEATS");
                    if(useLibrary||useBlocks)file=Ask(doc,"输入课设草图 JSON 完整路径");
                }
                if(String.IsNullOrWhiteSpace(file))return;
                var path=OfficeLocal(file);
                Codec.Require(ProjectStore.Same(Path.GetExtension(path),".json"),"请选择兼容草图 JSON。");
                byte[] raw;
                using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    Codec.Require(input.Length>0&&input.Length<2000000,"草图输入超过限制。");
                    using(var buf=new MemoryStream()){input.CopyTo(buf);raw=buf.ToArray();}
                }
                var job=CourseDraft.Parse(raw);
                var seats=useLibrary?ChooseSeats(doc,gui):null;
                if(useLibrary&&seats==null)return;
                CourseLibrary kit=null;
                if(useBlocks){
                    var original=PickLibraryFile(doc,gui,false);
                    if(original==null)return;
                    kit=OfficeFurniture.ResolveCourse(original);
                }
                var root=gui?OfficePickParent():Ask(doc,"输入新工程的本机父目录");
                if(String.IsNullOrWhiteSpace(root))return;
                root=OfficeLocal(root);
                var message="方案 "+job.selection+"    v"+job.revision+"\r\n在 "+root+
                    " 新建五张普通 CAD 兼容草图，启用本地历史。保留当前图与原生源图。"+
                    (kit!=null?"\r\n复用 "+kit.Imported.Count+" 类图块。详细用块记录单独保存。":
                    seats==null?"\r\n使用示意家具。":"\r\n图库桌椅 "+seats.Selected.desk.name+" 和 "+seats.Selected.chair.name)+
                    " 仍需核对图签、洁具和实际打印。";
                if(gui){
                    if(!ProjectUI.Text("创建房建五图",message,"创建副本",true))return;
                }else{
                    Say(doc,message);
                    if(!ProjectStore.Same(Ask(doc,"输入 CREATE 创建独立副本"),"CREATE"))return;
                }
                var folder=job.Create(root,raw,seats==null?null:seats.File,seats==null?null:seats.Selected,kit);
                Say(doc,"DWGCOURSE_OK "+folder);
            }catch(System.Exception e){LastError=e.Message;Say(doc,"DWGCOURSE_REJECTED "+e.Message);}
        }
    }
}
