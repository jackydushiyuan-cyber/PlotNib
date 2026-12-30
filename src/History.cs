// PlotNib. No AutoCAD dependency. All writes stay beside the enrolled drawing.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace PlotNib {
    [DataContract]
    public sealed class Revision {
        [DataMember] public int Number;
        [DataMember] public string File, Time, Action, Note, Sha256, Parent, Source;
        [DataMember] public long Bytes;
        [DataMember] public List<string> Parts;
        // Parent is the preceding physical record. Branch changes and restores
        // use Source as their logical parent, keeping the original timeline intact.
        [DataMember(EmitDefaultValue=false)] public string Branch, Merged, Journal;
        // A receipt belongs to a different file history and is never a local graph parent.
        [DataMember(EmitDefaultValue=false)] public string Worktree;
        [DataMember(EmitDefaultValue=false)] public string[] Links;
        [DataMember(EmitDefaultValue=false)] public string LinkFile;
        public string Lane { get { return String.IsNullOrEmpty(Branch)?"主线":Branch; } }
        public string First { get { return (Action=="回滚"||Action=="切换方案")&&!String.IsNullOrEmpty(Source)?Source:Parent; } }
        public string Id;
        public string Code { get { return "v"+Number.ToString("0000",CultureInfo.InvariantCulture); } }
        public string LocalTime { get { return DateTime.ParseExact(Time,"o",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind).ToLocalTime().ToString("MM-dd HH:mm:ss"); } }
    }
    public static class Codec {
        public static byte[] Encode<T>(T value) {
            using(var s=new MemoryStream()){new DataContractJsonSerializer(typeof(T)).WriteObject(s,value);return s.ToArray();}
        }
        public static T Decode<T>(byte[] bytes) {
            using(var s=new MemoryStream(bytes,false))return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(s);
        }
        public static string Hex(byte[] b) {return BitConverter.ToString(b).Replace("-","").ToLowerInvariant();}
        public static string Hash(byte[] b) {using(var h=SHA256.Create())return Hex(h.ComputeHash(b));}
        public static string HashFile(string path) {
            using(var s=Reader(path))using(var h=SHA256.Create())return Hex(h.ComputeHash(s));
        }
        public static FileStream Reader(string p) {return new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536,FileOptions.SequentialScan);}
        public static void Require(bool ok,string msg){if(!ok)throw new InvalidDataException(msg);}
        public static void Plain(string path) {
            if(Directory.Exists(path)||File.Exists(path))
                Require((File.GetAttributes(path)&FileAttributes.ReparsePoint)==0,"不沿链接写入历史，请选择本机普通目录。");
        }
        public static void DirectoryAt(string d) {Plain(d);Directory.CreateDirectory(d);Plain(d);}
        public static void NewFile(string path,byte[] data) {
            var tmp=Path.Combine(Path.GetDirectoryName(path),"new-"+Guid.NewGuid().ToString("N")+".tmp");
            try{
                using(var s=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){s.Write(data,0,data.Length);s.Flush(true);}
                File.Move(tmp,path);
            }finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
        public static string Text(string value,int limit) {
            var s=(value??"").Trim();
            Require(s.Length<=limit&&!s.Any(Char.IsControl),"文字过长或含有控制字符。");
            return s;
        }
        public static bool IsSha(string s){return !String.IsNullOrEmpty(s)&&Regex.IsMatch(s,@"\A[0-9a-f]{64}\z");}
        public static bool TreeReceipt(string s){return s!=null&&Regex.IsMatch(s,@"\Awt:[0-9a-f]{32}:[0-9a-f]{64}\z");}
    }
    public sealed partial class History {
        public readonly string FilePath, Root, Folder, Name;
        readonly string objects,log,flag,mutex;
        const int Chunk=256*1024;
        const long MaxFile=4096L*1024*1024;
        public History(string path) {
            Codec.Require(Path.IsPathRooted(path)&&String.Equals(Path.GetExtension(path),".dwg",StringComparison.OrdinalIgnoreCase),"请先把图纸保存为本地 DWG。");
            FilePath=Path.GetFullPath(path);
            Name=Path.GetFileName(FilePath);
            Codec.Require(!Name.Contains(":")&&!FilePath.StartsWith(@"\\",StringComparison.Ordinal),"当前只支持本地 DWG。");
            var parent=Path.GetDirectoryName(FilePath);
            Codec.Require(!parent.Split(Path.DirectorySeparatorChar).Any(x=>String.Equals(x,".plotnib",StringComparison.OrdinalIgnoreCase)),"历史内部副本不作为工作图。");
            Root=Path.Combine(parent,".plotnib");
            Folder=Path.Combine(Root,Codec.Hash(Encoding.UTF8.GetBytes(Name.ToUpperInvariant())).Substring(0,20));
            log=Path.Combine(Folder,"log");objects=Path.Combine(Root,"objects");
            flag=Path.Combine(Folder,"record");mutex=Path.Combine(Root,"writer.lock");
        }
        public bool Active {get{return File.Exists(flag);}}
        public bool Exists {get{return Directory.Exists(log);}}
        void CheckPaths() {
            foreach(var p in new[]{FilePath,Path.GetDirectoryName(FilePath),Root,objects,Folder,log,mutex,flag})Codec.Plain(p);
        }
        IDisposable Lock() {
            CheckPaths();
            Codec.Require(Path.Combine(log,new string('x',78)).Length<260,"图纸目录太深，请把工作副本放到较短路径再启用历史。");
            foreach(var p in new[]{Root,objects,Folder,log})Codec.DirectoryAt(p);
            var guard=Acquire(Root);
            try{
                var project=Path.Combine(Root,"project");Codec.Plain(project);
                Codec.Require(!Directory.Exists(project)||Directory.GetFiles(project,"tx-*.json").Length==0,"检测到未完成的项目回退，请先执行 DWGPRECOVER。");
                return guard;
            }catch{guard.Dispose();throw;}
        }
        internal static IDisposable Acquire(string root){
            Codec.DirectoryAt(root);
            var key=Path.Combine(root,"writer.lock");Codec.Plain(key);
            var timer=Stopwatch.StartNew();
            while(true) {
                try{return new FileStream(key,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
                catch(IOException){if(timer.ElapsedMilliseconds>1800)throw new IOException("另一进程正在写历史，稍后请刷新。");Thread.Sleep(40);}
            }
        }
        public void Pause() {if(Active)using(Lock()){if(File.Exists(flag))File.Delete(flag);}}
        static int ParseNumber(string path) {
            var s=Path.GetFileNameWithoutExtension(path);
            Codec.Require(Regex.IsMatch(s,@"\A[0-9]{8}-[a-f0-9]{64}\z"),"版本文件名异常，停止操作。");
            return Int32.Parse(s.Substring(0,8),CultureInfo.InvariantCulture);
        }
        string[] Files() {
            if(!Exists)return new string[0];
            CheckPaths();
            var files=Directory.GetFiles(log,"*.json");
            Array.Sort(files,StringComparer.Ordinal);
            for(int i=0;i<files.Length;i++)Codec.Require(ParseNumber(files[i])==i+1,"历史序列不连续，停止操作。");
            return files;
        }
        static string RevId(string path) {return Path.GetFileNameWithoutExtension(path).Substring(9);}
        Revision Decode(string[] files,int i,bool withLinks=true) {
            Codec.Require(i>=0&&i<files.Length,"没有这个版本。");
            var p=files[i];Codec.Plain(p);
            Codec.Require(new FileInfo(p).Length<2*1024*1024,"历史索引异常。");
            var data=File.ReadAllBytes(p);
            Codec.Require(Codec.Hash(data)==RevId(p),"版本索引校验失败，未还原。");
            var r=Codec.Decode<Revision>(data);
            Codec.Require(r!=null&&r.Number==i+1&&String.Equals(r.File,Name,StringComparison.OrdinalIgnoreCase)
                &&r.Parent==(i==0?"":RevId(files[i-1]))&&Codec.IsSha(r.Sha256)&&r.Bytes>=64&&r.Bytes<=MaxFile
                &&r.Parts!=null&&r.Parts.Count==(r.Bytes+Chunk-1)/Chunk&&r.Parts.All(Codec.IsSha),"历史索引和图纸不一致。");
            r.Id=RevId(p);
            Codec.Require(r.Worktree==null||(Codec.TreeReceipt(r.Worktree)&&r.Merged==null),"工作副本来源记录异常。");
            if(withLinks&&r.LinkFile!=null){
                Codec.Require(Codec.IsSha(r.LinkFile)&&r.Links==null,"对象来源索引异常。");
                var dir=Path.Combine(Folder,"identity");var key=Path.Combine(dir,r.LinkFile+".idx");Codec.Plain(dir);Codec.Plain(key);
                Codec.Require(File.Exists(key)&&new FileInfo(key).Length<=64L*1024*1024,"对象来源记录缺失。");
                var bytes=File.ReadAllBytes(key);Codec.Require(Codec.Hash(bytes)==r.LinkFile,"对象来源记录已变化。");
                r.Links=Encoding.ASCII.GetString(bytes).Split('\n');
            }
            return r;
        }
        public List<Revision> Recent(int limit,bool withLinks=false) {
            var files=Files();var result=new List<Revision>();
            for(int i=files.Length-1;i>=0&&result.Count<limit;i--)result.Add(Decode(files,i,withLinks));
            return result;
        }
        public Revision Head(){return Recent(1).FirstOrDefault();}
        public Revision Get(int number){return Decode(Files(),number-1);}
        public string RecordFile(Revision selected){
            var files=Files();
            var verified=Decode(files,selected.Number-1);
            Codec.Require(verified.Id==selected.Id,"所选记录已变化，请先刷新。");
            return files[selected.Number-1];
        }
        public Revision Previous() {
            var files=Files();if(files.Length<2)return null;
            var h=Decode(files,files.Length-1);
            for(int i=files.Length-2;i>=0;i--){var r=Decode(files,i);if(r.Sha256!=h.Sha256)return r;}
            return null;
        }
        string ObjectPath(string hash,bool create) {
            Codec.Require(Codec.IsSha(hash),"内容校验值异常。");
            var sub=Path.Combine(objects,hash.Substring(0,2));Codec.Plain(sub);
            if(create)Codec.DirectoryAt(sub);
            var path=Path.Combine(sub,hash.Substring(2)+".bin");Codec.Plain(path);return path;
        }
        static void Header(byte[] b) {
            Codec.Require(b.Length>=64&&Regex.IsMatch(Encoding.ASCII.GetString(b,0,6),@"^AC10\d\d$"),"DWG 文件头无效或尚未保存完成。");
        }
        // Reuse caller storage across blocks. Only the requested prefix is valid,
        // especially when a short final block follows a full block.
        void ReadChunk(string key,byte[] buffer,int count,string code){
            var path=ObjectPath(key,false);
            string label=code+"  "+key.Substring(0,12);
            Codec.Require(count>0&&count<=buffer.Length&&File.Exists(path),label+" 图纸切片缺失或长度错误。");
            using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                Codec.Require(f.Length==count,label+" 图纸切片长度错误。");
                for(int i=0;i<count;){
                    int n=f.Read(buffer,i,count-i);
                    Codec.Require(n>0,label+" 图纸切片读取不完整。");i+=n;
                }
                using(var sha=SHA256.Create())
                    Codec.Require(Codec.Hex(sha.ComputeHash(buffer,0,count))==key,label+" 图纸切片校验失败。");
            }
        }
        Revision Store() {
            var item=new Revision{Parts=new List<string>()};
            var at=File.GetLastWriteTimeUtc(FilePath);
            using(var input=Codec.Reader(FilePath))using(var sha=SHA256.Create()) {
                item.Bytes=input.Length;
                Codec.Require(item.Bytes>=64&&item.Bytes<=MaxFile,"DWG 为空或超过 4 GiB。");
                byte[] part=new byte[(int)Math.Min(item.Bytes,Chunk)];
                for(long pos=0;pos<item.Bytes;pos+=Chunk) {
                    if(item.Bytes-pos<part.Length)part=new byte[(int)(item.Bytes-pos)];
                    for(int i=0;i<part.Length;){int n=input.Read(part,i,part.Length-i);Codec.Require(n!=0,"保存还未完成，请稍后重试。");i+=n;}
                    if(pos==0)Header(part);
                    string key=Codec.Hash(part);item.Parts.Add(key);
                    string path=ObjectPath(key,true);
                    if(!File.Exists(path))Codec.NewFile(path,part);
                    else Codec.Require(new FileInfo(path).Length==part.Length&&Codec.HashFile(path)==key,"历史数据损坏，已停止新增版本。");
                    sha.TransformBlock(part,0,part.Length,part,0);
                }
                sha.TransformFinalBlock(new byte[0],0,0);item.Sha256=Codec.Hex(sha.Hash);
                Codec.Require(input.Length==item.Bytes&&File.GetLastWriteTimeUtc(FilePath)==at&&new FileInfo(FilePath).Length==item.Bytes,"读取时图纸发生变化，请重新记录。");
            }
            return item;
        }
        Revision Append(Revision content,Revision head,string action,string note,string source,string journal=null,string merged=null,string branch=null,string[] links=null) {
            var r=new Revision{Number=head==null?1:head.Number+1,File=Name,Time=DateTime.UtcNow.ToString("o",CultureInfo.InvariantCulture),
                Action=Codec.Text(action,40),Note=Codec.Text(note,180),Source=source??"",Parent=head==null?"":head.Id,
                Parts=content.Parts,Sha256=content.Sha256,Bytes=content.Bytes,Branch=branch??(head==null?null:head.Branch),
                Journal=journal,Merged=merged,Links=links};
            if(Codec.TreeReceipt(merged)){r.Worktree=merged;r.Merged=null;}
            Codec.Require(r.Merged==null||Codec.IsSha(r.Merged),"合并来源格式无效。");
            Codec.Require(r.Number<100000000,"历史版本过多。");
            if(links!=null&&links.Length>1024){
                var ids=Encoding.ASCII.GetBytes(String.Join("\n",links));
                var dir=Path.Combine(Folder,"identity");Codec.DirectoryAt(dir);
                r.LinkFile=Codec.Hash(ids);r.Links=null;
                var p=Path.Combine(dir,r.LinkFile+".idx");Codec.Plain(p);
                if(!File.Exists(p))Codec.NewFile(p,ids);
                Codec.Require(Codec.HashFile(p)==r.LinkFile,"本地对象来源索引损坏。");
            }
            byte[] data=Codec.Encode(r);r.Id=Codec.Hash(data);
            Codec.NewFile(Path.Combine(log,r.Number.ToString("D8",CultureInfo.InvariantCulture)+"-"+r.Id+".json"),data);
            return r;
        }
        public Revision Enroll() {
            using(Lock()) {
                var head=Head();var data=Store();
                if(head==null||head.Sha256!=data.Sha256)head=Append(data,head,head==null?"起点":"重新接入","磁盘原件","");
                if(!File.Exists(flag))Codec.NewFile(flag,Encoding.ASCII.GetBytes("plotnib/1\n"));
                return head;
            }
        }
        public Revision Capture(string action,string note,bool evenSame,string journal=null,string merged=null,string[] links=null,Revision corrects=null) {
            using(Lock()) {
                Codec.Require(Active,"当前图纸未启用记录。");
                if(corrects!=null){
                    Codec.Require(Get(corrects.Number).Id==corrects.Id,"待修正的版本已发生变化。");
                    action="修正";note=corrects.Code+"  "+Codec.Text(note,145);
                }
                var head=Head();var data=Store();
                if(!evenSame&&head!=null&&data.Sha256==head.Sha256)return head;
                return Append(data,head,action,note,corrects==null?"":corrects.Id,journal,merged,null,links);
            }
        }
        public Revision BranchFromHead(string label) {
            label=Codec.Text(label,36);
            Codec.Require(label.Length>0&&label.IndexOfAny("\\/:*?\"<>|".ToCharArray())<0,"请输入简短的方案名。");
            using(Lock()){
                var head=EnsureCurrent();
                Codec.Require(!Recent(Int32.MaxValue).Any(x=>String.Equals(x.Lane,label,StringComparison.OrdinalIgnoreCase)),"这个方案名已使用。");
                return Append(head,head,"新方案",label+"  从 "+head.Code,"",null,null,label);
            }
        }
        public Revision EnsureCurrent() {
            var head=Head();
            Codec.Require(Active&&head!=null,"请先为本图启用历史。");
            Codec.Require(File.Exists(FilePath)&&Codec.HashFile(FilePath)==head.Sha256,"磁盘与最新记录不符，请检查其他窗口或另存副本。");
            return head;
        }
        public void Export(int number,string destination) {
            CheckPaths();
            var r=Get(number);
            bool created=false;
            try{
                using(var f=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    created=true;
                    var chunk=new byte[(int)Math.Min(Chunk,r.Bytes)];
                    foreach(string key in r.Parts) {
                        int count=(int)Math.Min(Chunk,r.Bytes-f.Position);
                        ReadChunk(key,chunk,count,r.Code);
                        if(f.Position==0)Header(chunk);
                        f.Write(chunk,0,count);
                    }
                    Codec.Require(f.Length==r.Bytes,"图纸长度不符。");f.Flush(true);
                }
                Codec.Require(Codec.HashFile(destination)==r.Sha256,"图纸校验不通过。");
            }catch{if(created&&File.Exists(destination))File.Delete(destination);throw;}
        }
        public string Copy(int number) {
            var rev=Get(number);
            var dir=Path.Combine(Root,"compare");Codec.DirectoryAt(dir);
            var name=Path.Combine(dir,"v"+number+"-"+rev.Sha256.Substring(0,20)+".dwg");
            Codec.Plain(name);
            if(File.Exists(name)){
                Codec.Require(Codec.HashFile(name)==rev.Sha256,"历史比较副本已被改动。请先移走该副本。");
                return name;
            }
            Export(number,name);return name;
        }
        public Revision Restore(int number,string expectedHead,string targetId,Action closeIfSafe,Action reopen,bool switchBranch=false) {
            // The host must refuse dirty documents. Stage and verify BOTH ends before releasing the DWG.
            bool closed=false;
            string tmp=null,backup=null;
            try{
                using(Lock()) {
                    var head=EnsureCurrent();var goal=Get(number);
                    Codec.Require(head.Id==expectedHead&&goal.Id==targetId,"版本已经变化，请刷新后重选。");
                    if(switchBranch){
                        Codec.Require(goal.Lane!=head.Lane&&Recent(Int32.MaxValue).First(x=>x.Lane==goal.Lane).Id==targetId,"请选另一方案的最新版。");
                        if(head.Sha256==goal.Sha256)return Append(goal,head,"切换方案",goal.Lane,goal.Id,null,null,goal.Lane);
                    }
                    Codec.Require(head.Sha256!=goal.Sha256,"当前图纸和所选版本相同。");
                    var nonce=Guid.NewGuid().ToString("N");
                    tmp=Path.Combine(Folder,nonce+".restore");backup=Path.Combine(Folder,nonce+".previous");
                    Export(number,tmp);
                    Export(head.Number,backup);File.Delete(backup);
                    closeIfSafe();closed=true;
                    CheckPaths();
                    Codec.Require(head.Id==EnsureCurrent().Id&&Codec.HashFile(tmp)==goal.Sha256,"关闭图纸期间文件有变化。");
                    File.Replace(tmp,FilePath,backup);
                    try {
                        Codec.Require(Codec.HashFile(backup)==head.Sha256&&Codec.HashFile(FilePath)==goal.Sha256,"还原期间发现其他写入。");
                        var done=switchBranch?Append(goal,head,"切换方案",goal.Lane,goal.Id,null,null,goal.Lane):
                            Append(goal,head,"回滚","恢复到 "+goal.Code,goal.Id);
                        try{File.Delete(backup);}catch(IOException){}catch(UnauthorizedAccessException){}
                        return done;
                    } catch {
                        // If anything changed after our swap, leave the original recovery file intact.
                        if(File.Exists(backup)&&File.Exists(FilePath)&&Codec.HashFile(FilePath)==goal.Sha256)File.Replace(backup,FilePath,null);
                        throw;
                    }
                }
            } finally {
                try{if(tmp!=null&&File.Exists(tmp))File.Delete(tmp);}
                finally{if(closed)reopen();}
            }
        }
    }
}
