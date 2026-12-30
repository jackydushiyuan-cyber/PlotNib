using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Threading;

namespace PlotNib {
    public sealed class StorageReport {
        public int Versions,Branches,Blobs,Chunks,Steps,Pending,Shelves;
        public long Raw,Stored,Index,Work,Staged;
        // Integrity audit I/O, after identical whole manifests were deduplicated.
        public long ChunkReads,ChunkReuses,ChunkReadBytes,ChunkReuseBytes;
        public long PeakBlockReferences;
        public long Total {get{return Stored+Index+Work+Staged;}}
        public readonly List<string> Issues=new List<string>();
        internal static string Audit(long reads,long reused){
            return "本次核验读取切片 "+reads+" 次，同批复用 "+reused+" 次。\r\n";
        }
        internal static string Size(long n){
            if(n<1024)return n+" B";
            if(n>=1099511627776L)return (n/1099511627776.0).ToString("0.00")+" TiB";
            if(n>=1073741824L)return (n/1073741824.0).ToString("0.00")+" GiB";
            return n<(1024*1024)?(n/1024.0).ToString("0.0")+" KiB":(n/1048576.0).ToString("0.00")+" MiB";
        }
        internal static string Usage(long raw,long stored,int chunks,long peak){
            return "逐条保留整图需 "+Size(raw)+"，去重后图纸内容 "+Size(stored)+"，共 "+chunks+" 个切片。\r\n"+
                "在已核验的成员中，单个切片损坏最多影响 "+peak+" 条单图记录。\r\n";
        }
        public string Summary(){
            return "本图 "+Versions+" 条记录，"+Branches+" 个方案，"+Blobs+" 份不同的 DWG 内容\r\n"+
                Usage(Raw,Stored,Chunks,PeakBlockReferences)+
                Audit(ChunkReads,ChunkReuses)+
                "本图记录总计 "+Size(Total)+"，其中历史索引 "+Size(Index)+"\r\n"+
                "操作日志 "+Size(Work)+"    "+Steps+" 步，含未挂到版本的 "+Pending+" 组\r\n"+
                "暂存记录 "+Size(Staged)+"    "+Shelves+" 组\r\n"+
                "仅统计本图引用的文件，共享切片不宜跨图相加。不含当前 DWG、任务页与比较副本。\r\n\r\n"+
                (Issues.Count==0?"图纸内容、版本关系与已记录步骤校验通过。":
                 "发现 "+Issues.Count+" 处待核对，保留所有原文件。\r\n"+String.Join("\r\n",Issues.Take(30))+
                    (Issues.Count>30?"\r\n仅列出前 30 项。":""));
        }
    }
    public sealed partial class History {
        // Count each stored block once. A block can occur several times in a
        // revision, and identical DWG contents can have several saved records.
        internal sealed class BlockUsage {
            struct Use {internal long Last,References;}
            readonly Dictionary<string,Use> uses=new Dictionary<string,Use>();
            long serial;
            internal long Raw,Stored,Peak;
            internal int Count {get{return uses.Count;}}
            internal void Add(Revision v){
                serial++;Raw+=v.Bytes;
                for(int i=0;i<v.Parts.Count;i++){
                    string key=v.Parts[i];Use use;
                    if(!uses.TryGetValue(key,out use))
                        Stored+=Math.Min(Chunk,v.Bytes-(long)i*Chunk);
                    if(use.Last==serial)continue;
                    use.Last=serial;use.References++;
                    uses[key]=use;
                    if(use.References>Peak)Peak=use.References;
                }
            }
        }
        public static List<string> LogRows(IList<Revision> records){
            var keys=records.ToDictionary(x=>x.Id,x=>x.Code);
            Func<string,string> code=k=>String.IsNullOrEmpty(k)?"":keys.ContainsKey(k)?keys[k]:"未知";
            return records.Select(r=>r.Code+"   "+r.Lane+"   "+r.LocalTime+"   "+r.Action+"  "+r.Note+
                (String.IsNullOrEmpty(r.First)?"":"    ← "+code(r.First))+
                (String.IsNullOrEmpty(r.Merged)?"":" + "+code(r.Merged))+
                (r.Worktree==null?"":"    工作副本 "+r.Worktree.Substring(3,8)+" / "+r.Worktree.Substring(36,10))+
                (r.First==r.Parent?"":"    切换前 "+code(r.Parent))).ToList();
        }
        // Group versions at the same block position. A shared block is read
        // and validated once per batch, then fed to each independent file hash
        // in order. No file bytes, paths or trusted hashes survive the audit.
        const int AuditBatch=64;
        void VerifyBatch(List<Revision> batch,StorageReport report,
                         CancellationToken stop,ref byte[] buffer){
            if(batch.Count==0)return;
            int capacity=(int)Math.Min(Chunk,batch.Max(v=>v.Bytes));
            if(buffer==null||buffer.Length<capacity)buffer=new byte[capacity];
            var digests=new SHA256[batch.Count];
            try{
                for(int i=0;i<digests.Length;i++)digests[i]=SHA256.Create();
                int blocks=batch.Max(v=>v.Parts.Count);
                for(int pos=0;pos<blocks;pos++){
                    long offset=(long)pos*Chunk;
                    var groups=Enumerable.Range(0,batch.Count).Where(i=>pos<batch[i].Parts.Count)
                        .GroupBy(i=>batch[i].Parts[pos]);
                    foreach(var group in groups){
                        stop.ThrowIfCancellationRequested();
                        var first=batch[group.First()];
                        int size=(int)Math.Min(Chunk,first.Bytes-offset);
                        ReadChunk(group.Key,buffer,size,first.Code);
                        if(pos==0)Header(buffer);
                        report.ChunkReads++;report.ChunkReadBytes+=size;
                        int reused=group.Count()-1;
                        report.ChunkReuses+=reused;report.ChunkReuseBytes+=(long)reused*size;
                        foreach(int i in group){
                            stop.ThrowIfCancellationRequested();
                            var v=batch[i];
                            Codec.Require(size==Math.Min(Chunk,v.Bytes-offset),v.Code+" 图纸切片长度错误。");
                            digests[i].TransformBlock(buffer,0,size,null,0);
                        }
                    }
                }
                for(int i=0;i<batch.Count;i++){
                    digests[i].TransformFinalBlock(buffer,0,0);
                    Codec.Require(Codec.Hex(digests[i].Hash)==batch[i].Sha256,batch[i].Code+" 恢复内容校验未通过。");
                }
            }finally{
                foreach(var sha in digests)if(sha!=null)sha.Dispose();
            }
            batch.Clear();
        }
        // Decode validates part count against the exact byte length. Each
        // entry is checked, even when another manifest has the same DWG hash.
        public StorageReport Verify(CancellationToken stop,Action<int,string> progress=null){
            List<Revision> versions;
            return VerifyHistory(stop,progress,out versions);
        }
        internal StorageReport VerifyHistory(CancellationToken stop,Action<int,string> progress,out List<Revision> versions){
            var result=new StorageReport();
            var files=Files();
            Codec.Require(files.Length>0,"本图还没有可核对的历史。");
            versions=new List<Revision>(files.Length);
            var batch=new List<Revision>(AuditBatch);
            byte[] buffer=null;
            var indexFiles=new HashSet<string>();
            var usage=new BlockUsage();
            var manifests=new Dictionary<string,Revision>();
            var linked=new Dictionary<string,Revision>();
            for(int i=0;i<files.Length;i++){
                stop.ThrowIfCancellationRequested();
                var v=Decode(files,i,true);versions.Add(v);
                if(progress!=null)progress((int)(80L*i/files.Length),"核对 "+v.Code+"  "+(i+1)+" / "+files.Length);
                result.Index+=new FileInfo(files[i]).Length;
                if(v.LinkFile!=null&&indexFiles.Add(v.LinkFile))
                    result.Index+=new FileInfo(Path.Combine(Folder,"identity",v.LinkFile+".idx")).Length;
                if(v.Links!=null){
                    var seen=new HashSet<string>();
                    foreach(var value in v.Links){
                        var pair=(value??"").Split(':');
                        Codec.Require(pair.Length==2&&Change.ValidId(pair[0])&&Change.ValidOrigin(pair[1])&&seen.Add(pair[0]),v.Code+" 图元来源不完整。");
                    }
                }
                if(v.Journal!=null){
                    var pair=v.Journal.Split('@');
                    Codec.Require(pair.Length==2&&Codec.IsSha(pair[1])&&!linked.ContainsKey(pair[0]),v.Code+" 的步骤引用无效。");
                    linked.Add(pair[0],v);
                }
                usage.Add(v);
                Revision prev;
                if(manifests.TryGetValue(v.Sha256,out prev)){
                    Codec.Require(prev.Bytes==v.Bytes&&prev.Parts.SequenceEqual(v.Parts),v.Code+" 相同图纸的切片信息不一致。");continue;
                }
                manifests.Add(v.Sha256,v);
                batch.Add(v);
                if(batch.Count==AuditBatch)VerifyBatch(batch,result,stop,ref buffer);
            }
            VerifyBatch(batch,result,stop,ref buffer);
            stop.ThrowIfCancellationRequested();
            var graph=new RevisionGraph(versions);
            foreach(var rev in versions)if(rev.Action=="修正"){
                Codec.Require(Codec.IsSha(rev.Source)&&graph.ById(rev.Source).Number<rev.Number,rev.Code+" 修正对象异常。");
            }
            result.Versions=files.Length;result.Branches=versions.Select(x=>x.Lane).Distinct().Count();
            result.Blobs=manifests.Count;result.Chunks=usage.Count;
            result.Raw=usage.Raw;result.Stored=usage.Stored;result.PeakBlockReferences=usage.Peak;
            foreach(bool shelf in new[]{false,true}){
                var dir=Path.Combine(Folder,shelf?"shelves":"work");Codec.Plain(dir);
                if(!Directory.Exists(dir))continue;
                var entries=Directory.GetFiles(dir,"*.dtj");
                for(int i=0;i<entries.Length;i++){
                    stop.ThrowIfCancellationRequested();
                    if(progress!=null)progress((shelf?90:80)+(int)(10L*i/entries.Length),shelf?"核对暂存":"核对操作日志");
                    var path=entries[i];var k=Path.GetFileName(path);Codec.Plain(path);
                    if(shelf){result.Staged+=new FileInfo(path).Length;result.Shelves++;}
                    else result.Work+=new FileInfo(path).Length;
                    try{
                        Revision owner=null;
                        if(!shelf&&linked.TryGetValue(k,out owner))linked.Remove(k);
                        int n=0;
                        Codec.Require(k.Length>8&&Int32.TryParse(k.Substring(0,8),NumberStyles.None,CultureInfo.InvariantCulture,out n),"记录名无效。");
                        Codec.Require(n>0&&n<=versions.Count,"底图已不存在。");
                        var j=owner==null?Journal.Read(this,k,shelf,null,versions[n-1]):Journal.OfVersion(this,owner,versions[n-1]);
                        if(j.Problem!="")result.Issues.Add(k+"  "+j.Problem);
                        if(!shelf){result.Steps+=j.Steps.Count;if(owner==null)result.Pending++;}
                        Step.Net(j.Steps);
                    }catch(Exception ex){result.Issues.Add(k+"  "+ex.Message);}
                }
            }
            foreach(var v in linked.Values)result.Issues.Add(v.Code+" 找不到关联的操作日志。");
            var head=versions.Last();
            if(!File.Exists(FilePath)||Codec.HashFile(FilePath)!=head.Sha256)result.Issues.Add("磁盘中的工作图与最新版本不同。");
            Codec.Require(Head().Id==head.Id,"检查过程中有新版本，请重新检查。");
            if(progress!=null)progress(100,"检查结束");
            return result;
        }
    }
}
