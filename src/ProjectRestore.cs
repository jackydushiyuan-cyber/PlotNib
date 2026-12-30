// Multiple NTFS replacements cannot form one filesystem transaction. Stage intact
// content first, then publish a single decision. Until the seal, recovery always
// goes backwards. After the seal, recovery only finishes the version records.
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;

namespace PlotNib {
    [DataContract]
    sealed class RestoreIntent {
        [DataMember] public int Current,Target;
        [DataMember] public string CurrentId,TargetId,Key,Format;
    }
    public sealed partial class ProjectStore {
        const string DecisionFormat="plotnib/restore/1";
        sealed class PendingSet {
            public ProjectStamp Before,Goal;
            public string Marker,Stage,Hash;
            public string Seal {get{return Path.Combine(Stage,"commit");}}
            public string Note {get{return "整套回退 "+Before.Code+" → "+Goal.Code;}}
            public string Old(int slot){return Path.Combine(Stage,slot+".old");}
            public string Next(int slot){return Path.Combine(Stage,slot+".new");}
            public bool Swap(int slot){return Before.Sheets[slot].Sha!=Goal.Sheets[slot].Sha;}
            public bool Sealed(){
                Codec.Plain(Seal);
                if(!File.Exists(Seal))return false;
                Codec.Require(new FileInfo(Seal).Length==64&&File.ReadAllText(Seal,Encoding.ASCII)==Hash,"项目提交决定校验失败，请保留现场。");
                return true;
            }
        }
        // Used by the isolated test executable to stop exactly at a publication boundary.
        internal Action<string,int> Boundary {get;set;}
        void Reached(string phase,int index){if(Boundary!=null)Boundary(phase,index);}
        PendingSet ReadIntent(){
            var records=Directory.GetFiles(Meta,"tx-*.json");
            Codec.Require(records.Length==1,"没有待恢复的事务，或发现多份记录。");
            string path=records[0];Codec.Plain(path);
            Codec.Require(new FileInfo(path).Length<4096,"项目回退记录异常。");
            var bytes=File.ReadAllBytes(path);var hash=Codec.Hash(bytes);
            Codec.Require(Same(Path.GetFileName(path),"tx-"+hash+".json"),"项目回退记录校验失败。");
            var tx=Codec.Decode<RestoreIntent>(bytes);
            Codec.Require(tx!=null&&tx.Format==DecisionFormat&&tx.Key!=null&&Regex.IsMatch(tx.Key,@"\A[0-9a-f]{32}\z")
                &&tx.Current>tx.Target&&tx.Target>0,"项目回退记录无效。");
            var before=Get(tx.Current);var target=Get(tx.Target);
            Codec.Require(before.Id==tx.CurrentId&&target.Id==tx.TargetId&&before.Series==target.Series&&SameSet(before,target),"项目历史与回退记录不匹配。");
            var folder=Path.Combine(Meta,tx.Key);PlainChain(folder);
            Codec.Require(Directory.Exists(folder),"缺少回退工作目录，请保留全部原件。");
            return new PendingSet{Before=before,Goal=target,Stage=folder,Marker=path,Hash=hash};
        }
        static void Exclusive(History h,string expected){
            Codec.Plain(h.FilePath);
            try{
                using(var f=File.Open(h.FilePath,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                using(var digest=System.Security.Cryptography.SHA256.Create()){
                    Codec.Require(Codec.Hex(digest.ComputeHash(f))==expected,h.Name+" 与预计内容不同，请检查其他写入。");
                }
            }catch(UnauthorizedAccessException){throw new IOException("图纸只读或没有替换权限 "+h.Name);}
            catch(IOException e){throw new IOException("图纸正在使用或无法独占，请先保存并关闭 "+h.Name+"。"+e.Message,e);}
        }
        static bool Completed(Revision current,SheetRef before,SheetRef goal,string note){
            return current!=null&&current.Number==before.Version+1&&current.Parent==before.Id&&current.Action=="回滚"&&current.Source==goal.Id
                &&current.Sha256==goal.Sha&&current.Note==note;
        }
        static void RemoveExact(string path,string hash){
            Codec.Plain(path);
            if(File.Exists(path)&&Codec.HashFile(path)==hash)File.Delete(path);
        }
        // The public marker is removed FIRST, after the final verified state. A crash
        // during optional housekeeping can only leave detached staging files.
        static void Finish(PendingSet tx){
            Codec.Plain(tx.Marker);
            Codec.Require(Codec.HashFile(tx.Marker)==tx.Hash,"项目回退记录已改变。");
            File.Delete(tx.Marker);
            try{
                PlainChain(tx.Stage);
                for(int i=0;i<tx.Before.Sheets.Length;i++)if(tx.Swap(i)){
                    RemoveExact(tx.Old(i),tx.Before.Sheets[i].Sha);
                    RemoveExact(tx.Next(i),tx.Goal.Sheets[i].Sha);
                }
                RemoveExact(tx.Seal,Codec.Hash(Encoding.ASCII.GetBytes(tx.Hash)));
                if(!Directory.EnumerateFileSystemEntries(tx.Stage).Any())Directory.Delete(tx.Stage,false);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        void CancelSet(PendingSet tx){
            Codec.Require(!tx.Sealed()&&Head().Id==tx.Before.Id,"项目已进入登记阶段，请完成回退。");
            var recover=new List<int>();
            for(int i=0;i<tx.Before.Sheets.Length;i++){
                var before=tx.Before.Sheets[i];var target=tx.Goal.Sheets[i];var h=Sheet(before.Name);
                Codec.Require(before.Matches(h.Head()),h.Name+" 的历史已移动，不能覆盖。");
                var sha=Codec.HashFile(h.FilePath);
                if(sha==before.Sha)continue;
                var backup=tx.Old(i);Codec.Plain(backup);
                Codec.Require(sha==target.Sha&&File.Exists(backup)&&Codec.HashFile(backup)==before.Sha,h.Name+" 检测到外部写入或备份异常。保留现场，禁止覆盖。");
                Exclusive(h,sha);recover.Add(i);
            }
            recover.Reverse();
            foreach(var i in recover){
                var r=tx.Before.Sheets[i];var h=Sheet(r.Name);
                var temporary=tx.Next(i);
                Codec.Require(!File.Exists(temporary)&&!Directory.Exists(temporary),"回退暂存文件有冲突。");
                Exclusive(h,tx.Goal.Sheets[i].Sha);
                File.Replace(tx.Old(i),h.FilePath,temporary);
                Codec.Require(Codec.HashFile(temporary)==tx.Goal.Sheets[i].Sha&&Codec.HashFile(h.FilePath)==r.Sha,"恢复期间出现新写入，请保留现场。");
            }
            VerifySnapshot(tx.Before.Sheets);Finish(tx);
        }
        ProjectStamp CompleteSet(PendingSet tx){
            Codec.Require(tx.Sealed(),"没有可发布的整套回退。");
            var project=Head();
            Codec.Require(project.Id==tx.Before.Id||(project.Parent==tx.Before.Id&&project.Restored==tx.Goal.Id&&
                project.Action=="回退"&&project.Note==tx.Note&&SameSet(project,tx.Goal)),"项目版本变化，请先核对。");
            // A crash after one sheet was indexed must not duplicate that sheet.
            for(int i=0;i<tx.Before.Sheets.Length;i++){
                var before=tx.Before.Sheets[i];var target=tx.Goal.Sheets[i];var h=Sheet(before.Name);
                Resolve(before);Resolve(target);var current=h.Head();
                Codec.Require((before.Matches(current)||(tx.Swap(i)&&Completed(current,before,target,tx.Note)))&&
                    Codec.HashFile(h.FilePath)==target.Sha,h.Name+" 在项目登记中途发生变化，请保留全部文件。");
            }
            var updated=new List<SheetRef>();
            for(int i=0;i<tx.Before.Sheets.Length;i++){
                var before=tx.Before.Sheets[i];var target=tx.Goal.Sheets[i];var h=Sheet(before.Name);
                var r=h.Head();
                if(tx.Swap(i)&&before.Matches(r)){
                    r=h.SetRollback(r,Resolve(target),tx.Note);Reached("indexed",i);
                }
                updated.Add(SheetRef.Of(r));
            }
            VerifySnapshot(updated);
            if(project.Id==tx.Before.Id){
                project=Publish(tx.Before,"回退",tx.Note,updated.ToArray(),tx.Goal.Id);Reached("published",0);
            }
            Codec.Require(project.Sheets.Select(s=>s.Id).SequenceEqual(updated.Select(s=>s.Id)),"项目登记不完整。");
            Finish(tx);return project;
        }
        public string[] RecoveryNames(){
            var tx=ReadIntent();return tx.Before.Sheets.Where((s,i)=>tx.Swap(i)&&Codec.HashFile(Sheet(s.Name).FilePath)!=s.Sha&&!tx.Sealed()).Select(s=>s.Name).ToArray();
        }
        public ProjectStamp Recover(){
            using(Lease(true)){
                var tx=ReadIntent();
                if(tx.Sealed())return CompleteSet(tx);
                CancelSet(tx);return tx.Before;
            }
        }
        public string[] RestoreNames(ProjectStamp before,ProjectStamp target){
            Codec.Require(before.Number>target.Number&&before.Series==target.Series&&SameSet(before,target),"请选择本项目中更早的版本。");
            var changed=before.Sheets.Where((s,i)=>s.Sha!=target.Sheets[i].Sha).Select(s=>s.Name).ToArray();
            Codec.Require(changed.Length!=0,"两份项目里的图纸内容相同。");return changed;
        }
        public ProjectStamp Restore(ProjectStamp expected,ProjectStamp selected,Action release=null,Action reopen=null){
            bool released=false;
            try{
                using(Lease()){
                    var versions=Versions();var last=versions.Last();var goal=Get(selected.Number);
                    Codec.Require(expected.Id==last.Id&&goal.Id==selected.Id,"项目已变化，请刷新。");
                    RestoreNames(last,goal);
                    var known=new HashSet<string>();
                    foreach(var r in last.Sheets.Concat(goal.Sheets))Sheet(r.Name).VerifyBytes(Resolve(r),known);
                    VerifySnapshot(last.Sheets);
                    if(release!=null){released=true;release();}
                    for(int i=0;i<last.Sheets.Length;i++)if(last.Sheets[i].Sha!=goal.Sheets[i].Sha)
                        Exclusive(Sheet(last.Sheets[i].Name),last.Sheets[i].Sha);
                    var intent=new RestoreIntent{Key=Guid.NewGuid().ToString("N"),Format=DecisionFormat,Current=last.Number,Target=goal.Number,CurrentId=last.Id,TargetId=goal.Id};
                    var stage=Path.Combine(Meta,intent.Key);
                    Codec.Require(!Directory.Exists(stage)&&!File.Exists(stage),"暂存目录已存在。");
                    Codec.DirectoryAt(stage);
                    for(int i=0;i<last.Sheets.Length;i++)if(last.Sheets[i].Sha!=goal.Sheets[i].Sha)
                        Sheet(goal.Sheets[i].Name).Export(goal.Sheets[i].Version,Path.Combine(stage,i+".new"));
                    var bytes=Codec.Encode(intent);
                    Codec.NewFile(Path.Combine(Meta,"tx-"+Codec.Hash(bytes)+".json"),bytes);
                    var tx=ReadIntent();
                    try{
                        Reached("prepared",0);
                        for(int i=0;i<last.Sheets.Length;i++)if(tx.Swap(i)){
                            var h=Sheet(last.Sheets[i].Name);
                            Codec.Plain(tx.Next(i));Codec.Require(Codec.HashFile(tx.Next(i))==goal.Sheets[i].Sha&&!File.Exists(tx.Old(i)),"回退内容发生变化。");
                            Exclusive(h,last.Sheets[i].Sha);
                            File.Replace(tx.Next(i),h.FilePath,tx.Old(i));
                            Codec.Require(Codec.HashFile(tx.Old(i))==last.Sheets[i].Sha&&Codec.HashFile(h.FilePath)==goal.Sheets[i].Sha,h.Name+" 在替换时被其他程序修改。");
                            Reached("replaced",i);
                        }
                        foreach(var s in goal.Sheets)Codec.Require(Codec.HashFile(Sheet(s.Name).FilePath)==s.Sha,"切换期间发现其他写入。");
                        Codec.NewFile(tx.Seal,Encoding.ASCII.GetBytes(tx.Hash));Reached("decided",0);
                        return CompleteSet(tx);
                    }catch(Exception ex){
                        if(!Pending)throw;
                        if(!tx.Sealed()){
                            try{CancelSet(tx);}
                            catch(Exception rollback){throw new IOException("回退已中断，请用 DWGPRECOVER 核对，切勿覆盖文件。"+rollback.Message,ex);}
                            throw new IOException("已取消整套回退，原图均已核对。"+ex.Message,ex);
                        }
                        throw new IOException("整套内容已切换，登记未完成。请用 DWGPRECOVER 完成登记。"+ex.Message,ex);
                    }
                }
            }finally{if(released&&reopen!=null)reopen();}
        }
    }
}
