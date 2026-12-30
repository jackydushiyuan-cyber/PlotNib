using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Collections.Generic;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace PlotNib {
    // One append per completed action. Compressed frames are independently checkable.
    // The reader never runs files, interprets command names or follows paths from a record.
    public sealed class Journal {
        const int MaxRaw=32*1024*1024, MaxFrame=16*1024*1024;
        readonly History history;
        readonly string kind;
        public readonly Revision Base;
        public readonly string Key;
        public readonly List<Step> Steps=new List<Step>();
        public string Tail="", Problem="";
        long length;
        public string Reference {get{return Steps.Count==0||Problem!=""?null:Key+"@"+Tail;}}
        public string FullPath {get{return Path.Combine(history.Folder,kind,Key);}}
        static bool ValidKey(string name){
            return name!=null&&Regex.IsMatch(name,@"\A[0-9]{8}-[0-9]{19}-[0-9a-f]{12}\.dtj\z");
        }
        public Journal(History h,Revision head,bool shelf=false,string key=null){
            history=h;Base=head;kind=shelf?"shelves":"work";
            Key=key??String.Format(CultureInfo.InvariantCulture,"{0:D8}-{1:D19}-{2}.dtj",head.Number,DateTime.UtcNow.Ticks,Guid.NewGuid().ToString("N").Substring(0,12));
            Codec.Require(ValidKey(Key)&&Key.StartsWith(head.Number.ToString("D8",CultureInfo.InvariantCulture)+"-"),"操作记录与基础版本不匹配。");
        }
        void Guard(){
            foreach(var p in new[]{history.Root,history.Folder,Path.GetDirectoryName(FullPath),FullPath})Codec.Plain(p);
        }
        static byte[] Pack(Step step){
            var b=Codec.Encode(step);
            Codec.Require(b.Length<=MaxRaw,"本次操作过大，请保留整图版本。");
            using(var s=new MemoryStream()){
                using(var z=new GZipStream(s,CompressionLevel.Fastest,true))z.Write(b,0,b.Length);
                Codec.Require(s.Length<=MaxFrame,"单次操作过大。");return s.ToArray();
            }
        }
        static Step Unpack(byte[] data){
            using(var src=new MemoryStream(data,false))
            using(var z=new GZipStream(src,CompressionMode.Decompress))
            using(var dest=new MemoryStream()){
                var b=new byte[8192];int n;
                while((n=z.Read(b,0,b.Length))>0){
                    Codec.Require(dest.Length+n<=MaxRaw,"操作记录超出限制。");dest.Write(b,0,n);
                }
                return Codec.Decode<Step>(dest.ToArray());
            }
        }
        public Step Record(string command,List<Change> items){
            var row=new Step{Base=Base.Id,Parent=Tail,Number=Steps.Count+1,Time=DateTime.UtcNow.ToString("o",CultureInfo.InvariantCulture),
                Command=Codec.Text(command,160),Items=items};
            Steps.Add(row);
            if(Problem!="")return row;
            try{
                Codec.Require(history.Active&&items.Count>0,"未启用或没有可保存的操作。");
                Guard();Codec.DirectoryAt(Path.GetDirectoryName(FullPath));Guard();
                var b=Pack(row);
                string hash=Codec.Hash(b);
                var header=Encoding.ASCII.GetBytes("DTJ1"+b.Length.ToString("X8",CultureInfo.InvariantCulture)+hash);
                using(var file=new FileStream(FullPath,length==0?FileMode.CreateNew:FileMode.Open,FileAccess.Write,FileShare.Read)){
                    Codec.Require(file.Length==length,"操作记录已被其他程序更改。");
                    file.Position=length;file.Write(header,0,header.Length);file.Write(b,0,b.Length);
                    file.Flush(true);length=file.Length;Tail=hash;
                }
            }catch(Exception e){Problem="工作区仅保留在内存，请保存整图。"+e.Message;}
            return row;
        }
        static int Number(string key){
            Codec.Require(ValidKey(key),"不支持的操作记录名。");return Int32.Parse(key.Substring(0,8),CultureInfo.InvariantCulture);
        }
        public static Journal Read(History h,string key,bool shelf=false,string tail=null,Revision anchor=null){
            var j=new Journal(h,anchor??h.Get(Number(key)),shelf,key);j.Guard();
            using(var f=new FileStream(j.FullPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
            using(var reader=new BinaryReader(f)){
                Codec.Require(f.Length<=128L*1024*1024,"工作记录较大，请使用版本比较。");
                int total=0;
                while(f.Position<f.Length){
                    try{
                        var hdr=Encoding.ASCII.GetString(reader.ReadBytes(76));
                        if(hdr.Length<76)throw new EndOfStreamException();
                        int size;
                        Codec.Require(hdr.Substring(0,4)=="DTJ1","操作记录格式异常。");
                        Codec.Require(Int32.TryParse(hdr.Substring(4,8),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out size)&&size>0&&size<=MaxFrame,"操作记录长度异常。");
                        var b=reader.ReadBytes(size);if(b.Length!=size)throw new EndOfStreamException();
                        string sha=Codec.Hash(b);Codec.Require(sha==hdr.Substring(12),"操作记录校验失败。");
                        var row=Unpack(b);DateTime time;
                        Codec.Require(row.Base==j.Base.Id&&row.Parent==j.Tail&&row.Number==j.Steps.Count+1&&
                            DateTime.TryParseExact(row.Time,"o",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out time)&&
                            Codec.Text(row.Command,160).Length>0&&row.Items!=null&&row.Items.Count>0,"操作记录链不连续。");
                        total+=row.Items.Count;
                        Codec.Require(total<=300000&&row.Items.Select(c=>c.Handle).Distinct().Count()==row.Items.Count,"记录过大或图元号重复。");
                        foreach(var item in row.Items)item.Check();
                        j.Steps.Add(row);j.Tail=sha;
                    }catch(EndOfStreamException){
                        Codec.Require(tail==null&&!shelf&&j.Steps.Count>0,"操作记录不完整。");j.Problem="末尾写入中断，仅列出完整步骤。";break;
                    }
                }
            }
            Codec.Require(j.Steps.Count>0&&(tail==null||j.Tail==tail),"记录与版本的校验值不同。");return j;
        }
        public static Journal OfVersion(History h,Revision rev,Revision anchor=null){
            var args=(rev.Journal??"").Split('@');
            Codec.Require(args.Length==2&&Codec.IsSha(args[1]),"此版没有逐步记录，可使用版本比较。");
            var j=Read(h,args[0],false,args[1],anchor);
            Codec.Require(j.Base.Id==rev.Parent,"操作记录起点不匹配。");return j;
        }
        public static List<string> Files(History h,bool shelf,Revision head,string current){
            var folder=Path.Combine(h.Folder,shelf?"shelves":"work");
            Codec.Plain(h.Root);Codec.Plain(h.Folder);Codec.Plain(folder);
            if(!Directory.Exists(folder))return new List<string>();
            return Directory.GetFiles(folder,shelf?"*.dtj":head.Number.ToString("D8",CultureInfo.InvariantCulture)+"-*.dtj")
                .Select(x=>Path.GetFileName(x)).Where(k=>ValidKey(k)&&k!=current).OrderByDescending(k=>k.Substring(9),StringComparer.Ordinal).ToList();
        }
    }
}
