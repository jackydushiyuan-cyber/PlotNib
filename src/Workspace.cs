using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace PlotNib {
    internal sealed class Workspace : IDisposable {
        readonly Database db;
        readonly ObjectId model;
        readonly Dictionary<string,ObjectId> touched=new Dictionary<string,ObjectId>();
        readonly HashSet<string> unsupported=new HashSet<string>();
        readonly Dictionary<string,string> births=new Dictionary<string,string>();
        readonly HashSet<string> removedExisting=new HashSet<string>();
        bool busy;
        public readonly History History;
        public Journal Work;
        public readonly PendingMerge Merge=new PendingMerge();
        public string MergeId {get{return Merge.Source;}}
        public string Operation;
        public string Error="";
        public readonly Dictionary<string,Shape> Seen;
        public Workspace(Document d,History h,Revision head){
            db=d.Database;History=h;Work=new Journal(h,head);
            model=SymbolUtilityServices.GetBlockModelSpaceId(db);
            Seen=CadShapes.Scan(db);
            db.ObjectOpenedForModify+=Notify;
            db.ObjectModified+=Notify;db.ObjectAppended+=Notify;
            db.ObjectUnappended+=Notify;db.ObjectReappended+=Notify;db.ObjectErased+=Erase;
        }
        public void Dispose(){
            busy=true;
            db.ObjectOpenedForModify-=Notify;
            db.ObjectModified-=Notify;db.ObjectAppended-=Notify;
            db.ObjectUnappended-=Notify;db.ObjectReappended-=Notify;db.ObjectErased-=Erase;
        }
        void Notify(object sender,ObjectEventArgs e){Mark(e.DBObject as Entity);}
        void Erase(object sender,ObjectErasedEventArgs e){Mark(e.DBObject as Entity);}
        void Mark(Entity e){
            if(busy||e==null)return;
            try{
                var h=e.Handle.ToString();
                if(e.OwnerId!=model&&!Seen.ContainsKey(h))return;
                if(h!="0")touched[h]=e.ObjectId;
            }catch{Error="图元通知不完整，可用工作区核对实际变化。";}
        }
        public bool Pending {get{return !busy&&touched.Count!=0;}}
        public int Count {get{return Work.Steps.Count;}}
        public void Reset(Revision head){
            Work=new Journal(History,head);Operation=null;Merge.Clear();touched.Clear();unsupported.Clear();births.Clear();removedExisting.Clear();Error="";
        }
        public Dictionary<string,string> Origins(RevisionGraph graph){
            var map=graph.Origins(Work.Base);
            foreach(var pair in births)map[pair.Key]=pair.Value;
            return map;
        }
        public string[] Links(){
            var list=births.Where(p=>Seen.ContainsKey(p.Key)).Select(p=>p.Key+":"+p.Value).ToArray();
            return list.Length>0?list:null;
        }
        public void TrackNew(List<Review> rows,List<string> keys){
            for(int i=0;i<rows.Count;i++){
                var r=rows[i];
                if(r.Delta.After!=null&&(r.Current==null||r.Collision)&&r.Delta.Origin!=null)
                    births[keys[i]]=r.Delta.Origin;
            }
        }
        public static string Title(string code){
            switch(code){
                case "MOVE":return "移动";case "COPY":return "复制";case "ERASE":return "删除";
                case "MIRROR":return "镜像";case "ROTATE":return "旋转";case "SCALE":return "缩放";
                case "U":case "UNDO":return "撤销";case "REDO":case "MREDO":return "重做";
                case "LINE":return "直线";case "CIRCLE":return "圆";case "PLINE":return "多段线";
                case "STRETCH":return "拉伸";case "TRIM":return "修剪";case "OFFSET":return "偏移";
                case "DWGAPPLY":return "AI 协作";case "GRIP_STRETCH":return "夹点编辑";
                default:return code;
            }
        }
        public void Capture(string command){
            if(!Pending)return;
            busy=true;
            try{
                var edits=new List<Change>();
                using(var t=db.TransactionManager.StartOpenCloseTransaction()){
                    var reader=new CadShapes(db,t);
                    foreach(var p in touched){
                        var before=Step.Lookup(Seen,p.Key);var after=reader.Get(p.Value);
                        if(!Shape.Same(before,after))edits.Add(new Change{Handle=p.Key,Before=before,After=after});
                    }
                    t.Commit();
                }
                touched.Clear();Record(command,edits);
            }catch(Exception ex){Error="未完成局部记录，请核对工作区。"+ex.Message;}
            finally{busy=false;}
        }
        // A full reconciliation runs only when explicitly reviewing or preparing a merge.
        public void Reconcile(){
            if(busy)return;
            busy=true;
            try{
                var now=CadShapes.Scan(db);
                var edits=Step.Diff(Seen,now);
                touched.Clear();Error="";Record("其他编辑",edits);
            }finally{busy=false;}
        }
        void Record(string command,List<Change> edits){
            if(edits.Count==0)return;
            foreach(var x in edits){
                if(x.After==null&&!births.ContainsKey(x.Handle))removedExisting.Add(x.Handle);
                if(x.Before==null&&!births.ContainsKey(x.Handle)&&!removedExisting.Contains(x.Handle))births[x.Handle]=Guid.NewGuid().ToString("N");
                string token;if(births.TryGetValue(x.Handle,out token))x.Origin=token;
                if(x.After!=null)Seen[x.Handle]=x.After;
                else Seen.Remove(x.Handle);
                if((x.Before!=null&&x.Before.Reason!=null)||(x.After!=null&&x.After.Reason!=null))unsupported.Add(x.Handle);
            }
            if(String.IsNullOrWhiteSpace(command))command="属性变化";
            if(command.Length>145)command=command.Substring(0,145);
            Work.Record(command,edits);
            if(Work.Problem!="")Error=Work.Problem;
            if(Merge.Invalidate(edits)){
                Operation=null;
                var doc=Commands.Current;
                if(doc!=null&&doc.Database==db)Commands.Say(doc,"合并项已有改动，取消完整合并标记。已保留工作区，可重新核对来源方案。");
            }
            Commands.WorkChanged();
        }
        public string Summary {
            get{
                if(Count==0)return "";
                var net=Step.Net(Work.Steps);
                return Count+" 步   "+Step.Summary(net)+(unsupported.Count>0?"   含需核对对象":"");
            }
        }
        public static Dictionary<string,Shape> Historical(History h,Revision rev,Database current,Proposal preview=null){
            var temp=Path.Combine(h.Folder,Guid.NewGuid().ToString("N")+".dwg");
            h.Export(rev.Number,temp);
            try{
                Codec.Require(Codec.HashFile(temp)==rev.Sha256,"历史图纸校验不通过。");
                using(var other=new Database(false,true)){
                    other.ReadDwgFile(temp,FileOpenMode.OpenForReadAndAllShare,true,"");other.CloseInput(true);
                    Guid older,activeId;
                    Codec.Require(other.Insunits==current.Insunits&&Guid.TryParse(other.FingerprintGuid,out older)&&
                        older!=Guid.Empty&&Guid.TryParse(current.FingerprintGuid,out activeId)&&older==activeId,
                        "图纸标识缺失、标识或单位不同，请整图比较，不能自动合并。");
                    if(preview!=null){
                        var active=HostApplicationServices.WorkingDatabase;
                        try{
                            HostApplicationServices.WorkingDatabase=other;
                            EditPlan.Run(other,preview,rev.Sha256,true);
                        }finally{HostApplicationServices.WorkingDatabase=active;}
                    }
                    return CadShapes.Scan(other);
                }
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        public static List<Review> Check(Database db,List<Change> changes){
            var result=new List<Review>();
            using(var t=db.TransactionManager.StartOpenCloseTransaction()){
                var read=new CadShapes(db,t);
                foreach(var c in changes){
                    c.Check();
                    var now=read.Get(CadShapes.Find(db,c.Handle));
                    var r=Review.Classify(c,now);
                    if(r.Status==Decision.Conflict||r.Status==Decision.Ready){
                        try{read.Check(now);read.Check(r.Delta.After);}
                        catch(Exception ex){r.Status=Decision.Blocked;r.Why=ex.Message;}
                    }
                    result.Add(r);
                }
                t.Commit();
            }
            return result;
        }
        public static List<string> Apply(Database db,List<Review> selected,bool revive,bool sameIds=false){
            Codec.Require(selected.Count>0&&selected.Count<=10000,"请选择 1 至 10000 项。");
            Codec.Require(selected.Select(r=>r.Handle).Distinct().Count()==selected.Count,"不能重复处理同一对象。");
            Codec.Require(db.TileMode&&db.CurrentSpaceId==SymbolUtilityServices.GetBlockModelSpaceId(db),"请先返回模型空间。");
            var ids=new List<ObjectId>();
            using(var t=db.TransactionManager.StartTransaction()){
                var reader=new CadShapes(db,t);
                foreach(var r in selected){
                    Codec.Require(r.Status==Decision.Ready||r.Status==Decision.Conflict,"请勿选择受保护或已经一致的图元。");
                    var current=reader.Get(CadShapes.Find(db,r.Handle));
                    Codec.Require(Shape.Same(r.Current,current),"确认期间 #"+r.Handle+" 已被修改，请重新核对。");
                    reader.Check(current);reader.Check(r.Delta.After);
                }
                foreach(var r in selected)ids.Add(reader.Write(r,revive&&r.Status==Decision.Ready));
                var verify=new CadShapes(db,t);
                for(int i=0;i<selected.Count;i++){
                    var expected=selected[i].Delta.After;var actual=verify.Get(ids[i]);
                    if(sameIds)Codec.Require(CadShapes.Key(ids[i])==selected[i].Handle,"分批提交需要保留原图元号，已取消整批操作。");
                    Codec.Require(Shape.Same(expected,actual),"#"+selected[i].Handle+" 无法无损恢复，已取消整批操作。");
                }
                var keys=ids.Select(CadShapes.Key).ToList();t.Commit();return keys;
            }
        }
    }
}
