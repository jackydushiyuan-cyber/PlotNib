using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace PlotNib {
    [DataContract]
    internal sealed class ReviewPair {
        [DataMember] public DrawingContext left;
        [DataMember(EmitDefaultValue=false)] public DrawingContext right;
        [DataMember] public bool related;
    }
    [DataContract]
    internal sealed class ReviewBook {
        [DataMember] public string format="plotnib/project-view/1",leftLabel,rightLabel,leftNote,rightNote;
        [DataMember] public List<ReviewPair> sheets=new List<ReviewPair>();
    }
    internal static class ProjectPage {
        static Guid Fingerprint(Database db){
            Guid id;Guid.TryParse(db.FingerprintGuid,out id);return id;
        }
        static void ReadDisk(History h,SheetStatus row,Action<Database> use){
            Codec.Plain(h.FilePath);
            Codec.Require(Codec.HashFile(h.FilePath)==row.DiskSha,"图纸已变化，请重新核对 "+h.Name);
            using(var db=new Database(false,true)){
                db.ReadDwgFile(h.FilePath,FileOpenMode.OpenForReadAndAllShare,true,"");
                db.CloseInput(true);
                use(db);
            }
            Codec.Require(Codec.HashFile(h.FilePath)==row.DiskSha,"读取期间图纸已变化，请重新核对 "+h.Name);
        }
        // Validate with the native reader before creating any local revisions. A redraw can
        // reuse a handle for an unrelated entity. Give those entities new identities.
        internal static void PreflightDisk(ProjectStore store,SheetStatus row){
            var h=store.Sheet(row.Last.Name);
            var temp=Path.Combine(h.Folder,Guid.NewGuid().ToString("N")+".dwg");
            store.Resolve(row.Last);
            h.Export(row.Last.Version,temp);
            Guid previous;
            try{
                Codec.Require(Codec.HashFile(temp)==row.Last.Sha,"底图已变化，请重新核对 "+h.Name);
                using(var db=new Database(false,true)){
                    db.ReadDwgFile(temp,FileOpenMode.OpenForReadAndAllShare,true,"");
                    db.CloseInput(true);previous=Fingerprint(db);
                }
            }finally{File.Delete(temp);}
            ReadDisk(h,row,db=>{
                using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                    var model=(BlockTableRecord)tx.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db),OpenMode.ForRead);
                    if(previous==Guid.Empty||Fingerprint(db)!=previous){
                        var links=new List<string>();
                        foreach(ObjectId id in model)if(!id.IsErased)
                            links.Add(id.Handle.ToString()+":"+Guid.NewGuid().ToString("N"));
                        row.ExternalLinks=links.ToArray();
                    }
                }
            });
        }
        internal static string PreviewDisk(ProjectStore store,ProjectStamp basis,SheetStatus row){
            Codec.Require(!store.Pending&&store.Head().Id==basis.Id&&row.Changed,"项目已改变，请重新核对。");
            var h=store.Sheet(row.Last.Name);
            var book=new ReviewBook{leftLabel=Label(basis),rightLabel="磁盘上的图纸",
                leftNote=basis.Note,rightNote=row.External?"待接入的外部改动":"待提交的保存版本"};
            Guid first;
            var pair=new ReviewPair{left=Project(store,row.Last,out first)};
            ReadDisk(h,row,db=>{
                var prior=HostApplicationServices.WorkingDatabase;
                try{
                    HostApplicationServices.WorkingDatabase=db;
                    bool same=first!=Guid.Empty&&Fingerprint(db)==first;
                    var origins=same?new RevisionGraph(h.Recent(Int32.MaxValue,true)).Origins(row.Local):null;
                    pair.right=TaskPageExport.ReadDatabase(db,h.Name,row.DiskSha,origins);
                    pair.related=same&&pair.left.unit==pair.right.unit;
                }finally{HostApplicationServices.WorkingDatabase=prior;}
            });
            book.sheets.Add(pair);
            byte[] bytes=Codec.Encode(book);
            Codec.Require(bytes.Length<=48*1024*1024,"图纸超出网页预览大小，请在 CAD 中比较。");
            var folder=Path.Combine(store.Meta,"reviews");Codec.DirectoryAt(folder);
            return TaskPageExport.Page(Path.Combine(folder,basis.Code+"-pending-"),bytes);
        }
        static DrawingContext Project(ProjectStore store,SheetRef sheet,out Guid id){
            var h=store.Sheet(sheet.Name);
            var revision=store.Resolve(sheet);
            var origins=new RevisionGraph(h.Recent(Int32.MaxValue,true)).Origins(revision);
            var temp=Path.Combine(h.Folder,Guid.NewGuid().ToString("N")+".dwg");
            h.Export(sheet.Version,temp);
            try{
                Codec.Require(Codec.HashFile(temp)==sheet.Sha,"读取时源文件发生变化。");
                using(var db=new Database(false,true)){
                    db.ReadDwgFile(temp,FileOpenMode.OpenForReadAndAllShare,true,"");db.CloseInput(true);
                    Guid.TryParse(db.FingerprintGuid,out id);
                    var previous=HostApplicationServices.WorkingDatabase;
                    try{
                        HostApplicationServices.WorkingDatabase=db;
                        return TaskPageExport.ReadDatabase(db,h.Name,sheet.Sha,origins);
                    }finally{HostApplicationServices.WorkingDatabase=previous;}
                }
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        static string Label(ProjectStamp stamp){return (stamp.Label??"主项目")+" "+stamp.Code;}
        internal static string Create(ProjectStore leftStore,ProjectStamp left,ProjectStore rightStore,ProjectStamp right,string only){
            Codec.Require(!leftStore.Pending&&!rightStore.Pending&&leftStore.Get(left.Number).Id==left.Id&&rightStore.Get(right.Number).Id==right.Id,
                "项目状态发生变化，请重试。");
            var page=new ReviewBook{leftLabel=Label(left),rightLabel=Label(right),leftNote=left.Note,rightNote=right.Note};
            // Bound the projected data, rather than the compressed size of the working DWGs.
            const int limit=48*1024*1024;
            long used=0;
            foreach(var member in left.Sheets){
                if(only!=null&&!ProjectStore.Same(member.Name,only))continue;
                var opposite=right.Sheet(member.Name);
                Guid a,b;var pair=new ReviewPair();
                pair.left=Project(leftStore,member,out a);
                if(opposite.Sha==member.Sha){
                    var same=rightStore.Resolve(opposite);
                    rightStore.Sheet(opposite.Name).VerifyBytes(same,new HashSet<string>());
                    pair.related=true;
                }else{
                    pair.right=Project(rightStore,opposite,out b);
                    pair.related=a!=Guid.Empty&&a==b&&pair.left.unit==pair.right.unit;
                }
                used+=Codec.Encode(pair).Length;
                Codec.Require(used<=limit,"投影超出 48 MiB，请改选“仅当前图”或通过 CAD 比较。");
                page.sheets.Add(pair);
            }
            Codec.Require(page.sheets.Count>0,"没有可预览的图纸。");
            var directory=Path.Combine(leftStore.Meta,"reviews");Codec.DirectoryAt(directory);
            return TaskPageExport.Page(Path.Combine(directory,left.Code+"-"+right.Code+"-"),Codec.Encode(page));
        }
    }
    public sealed partial class Commands {
        [CommandMethod("DWGPAGE",CommandFlags.NoUndoMarker)]
        public static void ShowProjectPage(){
            ProjectRun("DWGPAGE",a=>{
                var left=a.Pick("选择对照起点");if(left==null)return;
                var rightStore=a.Store;ProjectStamp right=null;
                if(a.Gui){
                    var available=a.Store.Versions();available.Reverse();
                    var choice=available.Select(s=>s.Description).ToList();
                    if(a.Last.Origin==null&&a.Store.TreeNames().Length>0)choice.Insert(0,"查看主项目与独立工作副本的差异…");
                    int i=PickIndex(a.Doc,true,"对照 "+left.Code+" 与所选版本    选同一版本可浏览整套",choice);
                    if(i<0)return;
                    if(choice.Count>available.Count)i--;
                    if(i>=0)right=available[i];
                }else{
                    var value=Ask(a.Doc,"输入目标项目版本号，或输入 TREE 选择副本");
                    if(String.IsNullOrEmpty(value))return;
                    if(!ProjectStore.Same(value,"TREE")){
                        int n;
                        Codec.Require(Int32.TryParse(value.TrimStart('p','P'),out n)&&n>0,"项目编号无效。");right=a.Store.Get(n);
                    }
                }
                if(right==null){var tree=a.Tree();if(tree==null)return;rightStore=tree.Other;right=tree.Tip;}
                int scope=PickIndex(a.Doc,a.Gui,"生成本机离线网页    含图纸及图签，请勿误传",new[]{"整套 "+left.Sheets.Length+" 张","仅当前图    "+a.History.Name});
                if(scope<0)return;
                var file=ProjectPage.Create(a.Store,left,rightStore,right,scope==0?null:a.History.Name);
                Say(a.Doc,"PLOTNIB_SET_PAGE "+file);
                if(a.Gui)Process.Start(new ProcessStartInfo(file){UseShellExecute=true});
            });
        }
    }
}
