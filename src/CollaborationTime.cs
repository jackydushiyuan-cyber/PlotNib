using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace PlotNib {
    [DataContract]
    internal sealed class CollaborationPeriod {
        [DataMember] public string Start,End,Task,Source;
        public DateTimeOffset Begin {get{return CollaborationClock.Parse(Start);}}
        public DateTimeOffset Finish {get{return CollaborationClock.Parse(End);}}
    }
    [DataContract]
    internal sealed class TimeReport {
        [DataMember(Name="项目最早工作记录")] public string First {get;set;}
        [DataMember(Name="分段")] public Period[] Rows {get;set;}
        [DataContract] internal sealed class Period {
            [DataMember] public string start {get;set;} [DataMember] public string end {get;set;} [DataMember] public string task {get;set;}
            [DataMember] public long seconds {get;set;}
        }
    }
    [DataContract]
    internal sealed class CollaborationLog {
        [DataMember] public string Format="plotnib/time/1",First;
        [DataMember] public List<CollaborationPeriod> Rows=new List<CollaborationPeriod>();
        [DataMember] public CollaborationPeriod Running;
        public long Seconds {
            get {
                long total=0; DateTimeOffset last=DateTimeOffset.MinValue;
                foreach(var item in Rows.OrderBy(q=>q.Begin)){
                    var start=item.Begin>last?item.Begin:last;
                    if(item.Finish<=start)continue;
                    total+=(item.Finish-start).Ticks/TimeSpan.TicksPerSecond;
                    last=item.Finish;
                }
                return total;
            }
        }
        public string Earliest {
            get {
                var dates=Rows.Select(x=>x.Begin).ToList();
                if(First!=null)dates.Add(CollaborationClock.Parse(First));
                if(Running!=null)dates.Add(Running.Begin);
                return dates.Count==0?"":dates.Min().ToString("yyyy-MM-dd HH:mm:ss zzz",CultureInfo.InvariantCulture);
            }
        }
        public string Total { get {
            long n=Seconds;
            return String.Format(CultureInfo.InvariantCulture,"{0}:{1:00}:{2:00}",n/3600,n/60%60,n%60);
        }}
    }
    internal sealed class CollaborationClock {
        const string Timestamp="yyyy-MM-dd HH:mm:ss zzz";
        const int Limit=4*1024*1024;
        readonly string root,path;
        public CollaborationClock(string directory){
            root=directory; path=Path.Combine(root,"collaboration-time.json");
        }
        internal static DateTimeOffset Parse(string value){
            return DateTimeOffset.ParseExact(value,Timestamp,CultureInfo.InvariantCulture,DateTimeStyles.None);
        }
        static string Stamp(DateTimeOffset value){return value.ToString(Timestamp,CultureInfo.InvariantCulture);}
        static bool Label(string s){return !String.IsNullOrWhiteSpace(s)&&s.Length<=180&&!s.Any(Char.IsControl);}
        static byte[] Load(string file){
            Codec.Plain(file);
            using(var s=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)){
                Codec.Require(s.Length>0&&s.Length<=Limit,"计时文件为空或超过 4 MB。");
                using(var b=new BinaryReader(s)){
                    var data=b.ReadBytes((int)s.Length);
                    if(data.Length>=3&&data[0]==239&&data[1]==187&&data[2]==191)return data.Skip(3).ToArray();
                    return data;
                }
            }
        }
        static void Validate(CollaborationLog log,DateTimeOffset now){
            Codec.Require(log!=null&&log.Format=="plotnib/time/1"&&log.Rows!=null&&log.Rows.Count<=10000,"计时记录格式或数量异常。");
            if(log.First!=null)Codec.Require(Parse(log.First)<=now,"项目起点不能晚于当前时间。");
            if(log.Running!=null){
                Codec.Require(Label(log.Running.Task)&&log.Running.End==null&&log.Running.Source=="CAD","进行中的计时无效。");
                Parse(log.Running.Start);
            }
            foreach(var x in log.Rows)
                Codec.Require(x!=null&&Label(x.Task)&&(x.Source=="CAD"||x.Source=="导入")&&x.Finish>x.Begin&&x.Finish<=now,"计时时段或来源无效，请核实时间。");
        }
        public CollaborationLog Read(DateTimeOffset now){
            Codec.Plain(root);Codec.Plain(path);
            if(!File.Exists(path))return new CollaborationLog();
            var log=Codec.Decode<CollaborationLog>(Load(path));Validate(log,now);return log;
        }
        CollaborationLog Change(DateTimeOffset now,Action<CollaborationLog> change){
            using(History.Acquire(root)){
                var log=Read(now);change(log);Validate(log,now);
                var bytes=Codec.Encode(log);Codec.Require(bytes.Length<=Limit,"记录文件过大，未保存。");
                string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try {
                    using(var s=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        s.Write(bytes,0,bytes.Length);s.Flush(true);
                    }
                    Codec.Plain(path);
                    if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
                } finally {if(File.Exists(tmp))File.Delete(tmp);}
                return log;
            }
        }
        public CollaborationLog Start(string label,DateTimeOffset now){
            return Change(now,log=>{
                Codec.Require(log.Running==null,"本目录已有计时，请先结束或取消。");
                Codec.Require(Label(label),"请填写 1 至 180 字的任务名称。");
                log.Running=new CollaborationPeriod{Start=Stamp(now),Task=label,Source="CAD"};
            });
        }
        public CollaborationLog Finish(CollaborationPeriod expected,bool cancel,DateTimeOffset now){
            return Change(now,log=>{
                var r=log.Running;
                Codec.Require(r!=null&&expected!=null&&r.Start==expected.Start&&r.Task==expected.Task,"计时已变化，请重新查看。");
                if(!cancel){
                    r.End=Stamp(now);
                    Codec.Require(r.Finish>r.Begin&&(r.Finish-r.Begin).TotalHours<=24,"单次需满 1 秒且不超过 24 小时。异常计时请取消后重新开始。");
                    log.Rows.Add(r);
                }
                log.Running=null;
            });
        }
        public static TimeReport ImportFile(string file,DateTimeOffset now){
            var report=Codec.Decode<TimeReport>(Load(file));
            Codec.Require(report!=null&&report.Rows!=null&&report.Rows.Length>0&&report.Rows.Length<=10000,"请选择有分段的项目协作时间.json。");
            var test=new CollaborationLog();Append(test,report);Validate(test,now);
            return report;
        }
        static void Append(CollaborationLog log,TimeReport report){
            var first=Parse(report.First+" +08:00");
            if(log.First==null||first<Parse(log.First))log.First=Stamp(first);
            var seen=new HashSet<string>(log.Rows.Select(q=>q.Start+"|"+q.End+"|"+q.Task));
            foreach(var row in report.Rows){
                Codec.Require(row!=null,"缺少协作时段。");
                var x=new CollaborationPeriod{Start=row.start+" +08:00",End=row.end+" +08:00",Task=row.task,Source="导入"};
                Codec.Require(x.Begin>=first&&row.seconds>0&&row.seconds==(x.Finish-x.Begin).TotalSeconds,"时段与秒数不一致，未导入。");
                if(seen.Add(x.Start+"|"+x.End+"|"+x.Task))log.Rows.Add(x);
            }
        }
        public CollaborationLog Import(TimeReport report,DateTimeOffset now){
            return Change(now,log=>Append(log,report));
        }
    }
}
