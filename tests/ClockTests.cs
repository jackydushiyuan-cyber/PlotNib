using System;
using System.IO;
using PlotNib;
class ClockTests {
    static void Check(bool passed){if(!passed)throw new Exception("Check failed");}
    static void Reject(Action op){try{op();}catch(InvalidDataException){return;}throw new Exception("Invalid input accepted");}
    static void Main(string[] args){
        var dir=Path.Combine(Path.GetTempPath(),"PlotNibTime-"+Guid.NewGuid().ToString("N"));
        try{
            var store=new CollaborationClock(dir);
            var other=new CollaborationClock(dir);
            var time=new DateTimeOffset(2026,12,26,0,0,0,TimeSpan.FromHours(8));
            Check(!Directory.Exists(dir)&&store.Read(time).Seconds==0&&!Directory.Exists(dir));
            var r=store.Start("方案设计",time).Running;
            Reject(()=>other.Start("重复",time));
            Reject(()=>other.Finish(r,false,time));
            var done=other.Finish(r,false,time.AddSeconds(60));
            Check(done.Seconds==60&&done.Total=="0:01:00"&&done.Running==null);
            Reject(()=>store.Finish(r,false,time.AddMinutes(2)));
            var late=store.Start("取消",time.AddHours(1)).Running;
            Reject(()=>store.Finish(late,false,time.AddHours(26)));
            Check(other.Finish(late,true,time.AddHours(26)).Seconds==60);
            var report=new TimeReport{First="2026-12-12 09:55:50",Rows=new[]{
                new TimeReport.Period{start="2026-12-26 00:00:30",end="2026-12-26 00:01:30",seconds=60,task="另一个客户端"}}};
            string json=Path.Combine(dir,"report.json");
            File.WriteAllBytes(json,Codec.Encode(report));
            var parsed=CollaborationClock.ImportFile(json,time.AddHours(1));
            store.Import(parsed,time.AddHours(1));var union=other.Import(parsed,time.AddHours(1));
            Check(union.Seconds==90&&union.Rows.Count==2&&union.Earliest=="2026-12-12 09:55:50 +08:00");
            report.Rows[0].seconds=5;
            Reject(()=>store.Import(report,time.AddHours(1)));
            Check(store.Read(time.AddHours(1)).Seconds==90);
            if(args.Length==1){
                var real=CollaborationClock.ImportFile(args[0],time);
                var live=new CollaborationClock(Path.Combine(dir,"legacy"));
                live.Import(real,time);var log=live.Import(real,time);
                Console.WriteLine("actual import: "+log.Rows.Count+" "+log.Total+" "+log.Earliest);
                Check(log.Rows.Count==17&&log.Seconds==17031);
            }
            Console.WriteLine("ClockTests PASS");
        }finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
