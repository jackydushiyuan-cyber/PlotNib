using PlotNib;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;

// File-store tests use deterministic header fixtures, never an existing DWG.
// Child processes deliberately exit at transaction boundaries without running finally blocks.
public class ProjectTests {
    static int n;
    static readonly string[] names={"01 办公.dwg","02 剖面.dwg","03 主立面.dwg","04 楼梯.dwg","05 屋面.dwg"};
    static void Yes(bool b,string label){if(!b)throw new Exception(label);Console.WriteLine("OK "+label);n++;}
    static void Fails(Action f,string label){try{f();}catch(Exception){Yes(true,label);return;}throw new Exception(label);}
    static byte[] Data(int key){
        var data=new byte[5000];new Random(key).NextBytes(data);Encoding.ASCII.GetBytes("AC1032").CopyTo(data,0);return data;
    }
    static ProjectStore Make(string folder,bool create=true){
        Codec.Require(!Directory.Exists(folder),"Only new generated folders.");
        Directory.CreateDirectory(folder);
        var p=new ProjectStore(folder);
        for(int i=0;i<5;i++)File.WriteAllBytes(p.Sheet(names[i]).FilePath,Data(Math.Min(3,i)));
        if(create)p.Create(names,"起点");
        return p;
    }
    static Revision Edit(ProjectStore set,int index,int value,string receipt=null){
        var h=set.Sheet(names[index]);File.WriteAllBytes(h.FilePath,Data(value));
        return h.Capture("提交","note",true,null,receipt);
    }
    static ProjectStamp Revision2(ProjectStore p){
        var v=p.Head();Edit(p,0,11);Edit(p,2,12);Edit(p,4,13);
        return p.Commit(v.Id,"第二版");
    }
    static bool Right(ProjectStore p,ProjectStamp v){
        return v.Sheets.All(s=>p.Sheet(s.Name).EnsureCurrent().Sha256==s.Sha&&Codec.HashFile(p.Sheet(s.Name).FilePath)==s.Sha);
    }
    static bool Good(ProjectStore p){return !p.Pending&&p.Verify(CancellationToken.None).Issues.Count==0;}
    static string Chunk(History h,Revision r){return Path.Combine(h.Root,"objects",r.Parts[0].Substring(0,2),r.Parts[0].Substring(2)+".bin");}
    static string Sandbox(){
        var temp=Path.GetTempPath();
        var build=AppDomain.CurrentDomain.BaseDirectory;
        return temp.Length>83&&build.Length<temp.Length?build:temp;
    }
    static int Main(string[] args){
        try{Run(args);return 0;}catch(Exception ex){
            Console.Error.WriteLine("Project test error "+ex.GetType().Name+": "+ex.Message);
            if(ex.InnerException!=null)Console.Error.WriteLine(ex.InnerException.Message);
            return 1;
        }
    }
    static void Redraw(ProjectStore p){
        for(int i=0;i<names.Length;i++)File.WriteAllBytes(p.Sheet(names[i]).FilePath,Data(200+i));
    }
    static void ExternalTests(string root,string token){
        var set=Make(Path.Combine(root,"external"));var first=set.Head();
        var sheets=names.Select(set.Sheet).ToArray();
        var plain=set.ReviewExternal(first);
        Yes(plain.All(r=>!r.Changed&&!r.External&&r.Issue==null),"read-only project is clean");
        Fails(()=>set.CommitExternal(first.Id,"duplicate",plain),"bulk import rejects a clean set");
        Redraw(set);
        var rows=set.ReviewExternal(first);
        Yes(rows.All(r=>r.External&&r.Changed&&r.Caption.Contains("待接入"))&&sheets.All(h=>h.Head().Number==1),
            "identify five outside rewrites without touching history");
        Fails(()=>set.CommitExternal(first.Id,"none",null),"bulk requires confirmation");
        Fails(()=>set.CommitExternal(first.Id,"partial",rows.Take(4).ToArray()),"bulk requires all members");
        Fails(()=>set.CommitExternal(first.Id,"scrambled",rows.AsEnumerable().Reverse().ToArray()),"reject reordered confirmation");
        using(File.Open(sheets[4].FilePath,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite))
            Fails(()=>set.CommitExternal(first.Id,"busy",rows),"busy writer holds off import");
        var time=File.GetLastWriteTimeUtc(sheets[4].FilePath);
        File.WriteAllBytes(sheets[4].FilePath,Data(300));File.SetLastWriteTimeUtc(sheets[4].FilePath,time);
        Fails(()=>set.CommitExternal(first.Id,"stale",rows),"detect same length and timestamp replacement");
        File.WriteAllBytes(sheets[4].FilePath,new byte[100]);
        Yes(set.ReviewExternal(first)[4].Issue!=null,"reject invalid DWG before confirmation");
        File.WriteAllBytes(sheets[4].FilePath,Data(204));
        rows[4].ExternalLinks=new[]{"2A:#2A","2A:#2A"};
        Fails(()=>set.CommitExternal(first.Id,"links",rows),"reject malformed external identities before append");
        var origin=Guid.NewGuid().ToString("N");
        rows[4].ExternalLinks=new[]{"2A:"+origin};
        var chunk=Chunk(sheets[4],sheets[4].Head());var keep=File.ReadAllBytes(chunk);
        File.WriteAllBytes(chunk,Data(309));
        Fails(()=>set.CommitExternal(first.Id,"broken",rows),"verify previous revisions before indexing redraw");
        File.WriteAllBytes(chunk,keep);
        Yes(sheets.All(h=>h.Head().Number==1)&&set.Head().Id==first.Id,"no partial revisions on failed preflight");
        set.Boundary=(phase,slot)=>{
            if(phase=="external-indexed"&&slot==0)
                Fails(()=>File.WriteAllBytes(sheets[4].FilePath,Data(299)),"keep all files pinned during publication");
        };
        var second=set.CommitExternal(first.Id,"整套重绘",rows);set.Boundary=null;
        Yes(second.Number==2&&second.Sheets.All(s=>s.Version==2)&&Right(set,second)&&Good(set)&&
            second.Sheets.Select(s=>s.Sha).SequenceEqual(rows.Select(r=>r.DiskSha)),"five drawings in one verified stamp");
        Yes(new RevisionGraph(sheets[4].Recent(2,true)).Origins(sheets[4].Get(2))["2A"]==origin,"rebound identities survive redraw");
        Fails(()=>set.CommitExternal(first.Id,"replay",rows),"no duplicate after publication");
        Yes(set.Head().Number==2&&sheets.All(h=>h.Head().Number==2),"retry creates no stamp or sheet");
        var local=Edit(set,1,77);File.WriteAllBytes(sheets[4].FilePath,Data(88));
        var mixed=set.ReviewExternal(second);
        Yes(mixed.Count(r=>r.External)==1&&mixed.Count(r=>r.Changed)==2,"mix an ordinary commit with a single redraw");
        var third=set.CommitExternal(second.Id,"局部重绘",mixed);
        Yes(third.Sheets[1].Id==local.Id&&third.Sheets[4].Version==3&&third.Sheets.Count(s=>s.Version==2)==3&&Good(set),
            "reuse local tip and unchanged sheets");
        Yes(set.Restore(third,first).Restored==first.Id&&Right(set,first)&&Good(set),"rollback all imported sheets");

        var conflict=Make(Path.Combine(root,"diverged"));var anchor=conflict.Head();
        var file=conflict.Sheet(names[3]);var localTip=Edit(conflict,3,55);Redraw(conflict);
        var both=conflict.ReviewExternal(anchor);
        Yes(both[3].Issue!=null&&!both[3].External&&both[3].Local.Id==localTip.Id,"detect competing local and outside edits");
        Fails(()=>conflict.CommitExternal(anchor.Id,"conflict",both),"refuse whole set on one conflict");
        Yes(file.Head().Id==localTip.Id&&Codec.HashFile(file.FilePath)==Codec.Hash(Data(203)),"preserve both competing versions");
        file.Pause();File.Delete(conflict.Sheet(names[4]).FilePath);
        var unavailable=conflict.ReviewExternal(anchor);
        Yes(unavailable.Count(r=>r.Issue!=null)==2&&!file.Active,"never enroll paused or missing members");

        var retry=Make(Path.Combine(root,"retry"));var old=retry.Head();Redraw(retry);
        var plan=retry.ReviewExternal(old);
        retry.Boundary=(phase,slot)=>{if(phase=="external-indexed"&&slot==1)throw new IOException("interrupted");};
        Fails(()=>retry.CommitExternal(old.Id,"resume",plan),"stop midway before project publication");
        retry.Boundary=null;
        Yes(retry.Head().Id==old.Id&&retry.ReviewExternal(old).Count(r=>r.External)==3,"resume sees remaining sheets only");
        var done=retry.CommitExternal(old.Id,"resume",plan);
        Yes(done.Sheets.All(s=>s.Version==2)&&Right(retry,done)&&Good(retry),"same plan retry reuses published single revisions");

        foreach(var phase in new[]{"external-part","external-all"}){
            var start=new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location,token+" "+phase){UseShellExecute=false,CreateNoWindow=true};
            using(var child=Process.Start(start)){
                Yes(child.WaitForExit(25000)&&child.ExitCode==37,"import process stopped at "+phase);
            }
            var resumed=new ProjectStore(Path.Combine(root,phase));var basis=resumed.Head();
            var pending=resumed.ReviewExternal(basis);
            Yes(basis.Number==1&&pending.All(r=>r.Changed)&&pending.Count(r=>r.External)==(phase=="external-part"?3:0),
                "prior stamp intact and all work discoverable "+phase);
            var saved=pending.Any(r=>r.External)?resumed.CommitExternal(basis.Id,"reviewed",pending):
                resumed.Commit(basis.Id,"reviewed",pending.Select(r=>r.Local.Id).ToArray());
            Yes(saved.Number==2&&saved.Sheets.All(s=>s.Version==2)&&Good(resumed)&&Right(resumed,saved),
                "one stamp and no duplicate revisions after restart "+phase);
        }
    }
    static void PreviewTests(string root){
        var dir=Directory.CreateDirectory(Path.Combine(root,"preview")).FullName;
        var store=new ProjectStore(dir);
        var files=Enumerable.Range(0,17).Select(i=>i.ToString("00")+".dwg").ToArray();
        for(int i=0;i<files.Length;i++)File.WriteAllBytes(store.Sheet(files[i]).FilePath,Data(i));
        var stamp=store.Create(files,"preview");
        var progress=new List<int>();
        var result=store.Verify(CancellationToken.None,(n,text)=>progress.Add(n));
        Yes(result.Issues.Count==0&&progress.Count==18&&progress.SequenceEqual(progress.OrderBy(x=>x))&&
            result.Summary().Contains("DWGPXREF"),"project audit progress and scope");
        using(var stop=new CancellationTokenSource()){
            bool cancelled=false;
            try{store.Verify(stop.Token,(n,text)=>{if(n>=95)stop.Cancel();});}
            catch(OperationCanceledException){cancelled=true;}
            Yes(cancelled&&Right(store,stamp),"cancel before link audit without writes");
        }
        var thread=Thread.CurrentThread;progress.Clear();
        store.VerifyViewSnapshot(stamp.Sheets,n=>{Codec.Require(Thread.CurrentThread==thread,"thread");progress.Add(n);});
        Yes(progress.Last()==100&&progress.Contains(50),"preview checks on both sides of disk sweep");
        var target=store.Sheet(files[0]).FilePath;
        bool detected=false;
        var previous=File.GetLastWriteTimeUtc(target);
        try{store.VerifyViewSnapshot(stamp.Sheets,n=>{if(n==50){
            File.WriteAllBytes(target,Data(99));File.SetLastWriteTimeUtc(target,previous);
        }});}
        catch(InvalidDataException e){detected=e.Message.Contains(files[0]);}
        Yes(detected,"same-length edit between passes blocks preview");
        File.WriteAllBytes(target,Data(0));
        var h=store.Sheet(files.Last());File.WriteAllBytes(Chunk(h,h.Head()),Data(98));
        Fails(()=>store.VerifyViewSnapshot(stamp.Sheets,n=>{}),"preview rechecks chunks even on later passes");
    }
    static void Run(string[] args){
        if(args.Length>0){
            Codec.Require(args.Length==2&&System.Text.RegularExpressions.Regex.IsMatch(args[0],@"\Adt-test-[a-f0-9]{12}\z")&&
                new[]{"prepared","replaced","decided","indexed","published","external-part","external-all"}.Contains(args[1]),"Only generated test records.");
            var crash=Make(Path.Combine(Sandbox(),args[0],args[1]));
            if(args[1].StartsWith("external-")){
                var originalStamp=crash.Head();Redraw(crash);
                crash.Boundary=(what,index)=>{if(what=="external-indexed"&&index==(args[1]=="external-part"?1:4))Environment.Exit(37);};
                crash.CommitExternal(originalStamp.Id,"external",crash.ReviewExternal(originalStamp));
                throw new Exception("Did not simulate import crash.");
            }
            var head=Revision2(crash);
            crash.Boundary=(what,index)=>{if(what==args[1]&&index==0)Environment.Exit(37);};
            crash.Restore(head,crash.Get(1));throw new Exception("Did not simulate crash.");
        }
        var token="dt-test-"+Guid.NewGuid().ToString("N").Substring(0,12);
        string root=Path.Combine(Sandbox(),token);
        Console.WriteLine("Generated project fixtures: "+root);
        ExternalTests(root,token);
        PreviewTests(root);
        var p=Make(Path.Combine(root,"set"),false);
        Fails(()=>p.Create(new string[0],"test"),"empty project");
        Fails(()=>p.Create(new[]{names[0],names[0].ToUpperInvariant()},"test"),"case-insensitive duplicate");
        foreach(var name in new[]{@"..\else.dwg","other/evil.dwg","C:\\else.dwg","x:alt.dwg","nul.dwg","a.dwg.","错误.txt","."})
            Fails(()=>p.Sheet(name),"reject member "+name);
        Fails(()=>p.Create(new[]{names[0],"missing.dwg"},"test"),"missing file before enrollment");
        Yes(!p.Sheet(names[0]).Active&&!p.Exists,"creation preflight");
        var first=p.Create(names.Reverse(),"first stamp");
        Yes(first.Number==1&&first.Sheets.Select(x=>x.Name).SequenceEqual(names)&&Right(p,first),"ordered project set");
        var stats=p.Verify(CancellationToken.None);
        Yes(stats.Revisions==5&&stats.Chunks==4&&stats.Stored==4*5000&&stats.Issues.Count==0,"count shared data only once");
        Fails(()=>p.Create(names,"other"),"never recreate existing project");
        var next=Revision2(p);
        Yes(p.Sheet(names[1]).Head().Number==1&&first.Sheets[1].Id==next.Sheets[1].Id,"unchanged DWGs are references");
        Yes(ProjectStore.Compare(first,next).Count(x=>x.StartsWith("图纸变化"))==3,"three changed sheets");
        Fails(()=>p.Commit(first.Id,"stale"),"reject stale parent");
        var tagged=p.Commit(next.Id,"checked");
        Yes(tagged.Action=="节点"&&p.Sheet(names[4]).Head().Number==2,"tag without additional DWG");
        Fails(()=>p.Restore(tagged,next),"same bytes no-op");
        var exported=p.Checkout(first,"交付",false);
        Yes(Directory.GetFiles(exported).Length==5&&Directory.GetDirectories(exported).Length==0&&first.Sheets.All(x=>Codec.HashFile(Path.Combine(exported,x.Name))==x.Sha),
            "clean export without local history");
        Fails(()=>p.Checkout(first,"交付",false),"no overwriting export");
        Fails(()=>p.Checkout(first,"..",true),"no escaping worktree");
        Fails(()=>p.Checkout(first,".plotnib",true),"no reserved worktree");
        var tree=new ProjectStore(p.Checkout(first,"并行方案",true));
        Yes(Right(tree,first)&&tree.Head().Origin==first.Id&&tree.Sheet(names[0]).Active,"clone selected stamp into separate histories");
        Fails(()=>p.Checkout(first,"并行方案",true),"never overwrite checkout");
        Fails(()=>tree.Checkout(tree.Head(),"nested",true),"no ambiguous nested worktrees");
        var link=p.Link("并行方案");
        Yes(link.Edited==0&&link.Start.Number==1&&link.Anchor.Id==first.Id,"worktree anchor proof");
        var original=tree.Head();
        var mod=Edit(tree,0,100);
        Yes(p.Link("并行方案").Tip.Id==original.Id&&Right(p,tagged),"uncommitted worktree is isolated");
        var rev=tree.Commit(original.Id,"试排");
        link=p.Link("并行方案");
        Yes(link.Tip.Id==rev.Id&&link.Edited==1&&link.Preview(tagged)[0].Contains("逐项核对"),"divergent worktree review");
        var receipt=link.Receipt(rev.Sheets[0]);
        var incoming=Edit(p,0,114,receipt);
        var h=p.Sheet(names[0]);
        var graph=new RevisionGraph(h.Recent(100,true));
        Yes(graph.LastTreeRevision(incoming,rev.Series)==mod.Id&&h.Head().Merged==null,"external receipt distinct from local graph parent");
        Yes(link.Baseline(h,incoming,tree.Sheet(names[0]),new RevisionGraph(tree.Sheet(names[0]).Recent(100,true))).Id==mod.Id,
            "next sync starts after previous merge");
        Fails(()=>p.Restore(tagged,first),"block saved but not committed file");
        Yes(p.Status(tagged).Count(r=>r.Changed)==1,"status shows one local change");
        var last=p.Commit(tagged.Id,"收到");
        var other=p.Sheet(names[4]);
        var old=File.ReadAllBytes(other.FilePath);
        File.WriteAllBytes(other.FilePath,Data(99));
        Fails(()=>p.Commit(last.Id,"bad"),"external change not silently accepted");
        Fails(()=>p.Restore(last,first),"externally changed sheet rejects entire batch");
        File.WriteAllBytes(other.FilePath,old);
        int close=0,open=0;
        var path=Chunk(h,h.Get(1));var data=File.ReadAllBytes(path);File.WriteAllBytes(path,Data(75));
        Fails(()=>p.Restore(last,first,()=>close++,()=>open++),"corruption stopped before close");
        Yes(close==0&&open==0&&Right(p,last),"no partial replace on damaged data");
        File.WriteAllBytes(path,data);
        using(File.Open(other.FilePath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
            Fails(()=>p.Restore(last,first),"locked member prevents changes");
        Yes(Right(p,last)&&Good(p),"preflight protects every member");
        p.Boundary=(phase,slot)=>{if(phase=="replaced"&&slot==2)throw new IOException("test failure");};
        Fails(()=>p.Restore(last,first,()=>close++,()=>open++),"failed midway through second replacement");
        Yes(close==1&&open==1&&p.Head().Id==last.Id&&Right(p,last)&&Good(p),"compensated in reverse order, no unpublished revisions");
        p.Boundary=null;
        var rolled=p.Restore(last,first);
        Yes(Right(p,first)&&rolled.Restored==first.Id&&rolled.Parent==last.Id&&Good(p),"append-only project rewind");
        Yes(p.Sheet(names[1]).Head().Number==1&&p.Sheet(names[0]).Head().Source==first.Sheets[0].Id,"skip unchanged, record source");
        Yes(new RevisionGraph(h.Recent(100,true)).LastTreeRevision(h.Head(),rev.Series)==null,"rewind excludes discarded worktree receipt");
        var back=p.Restore(rolled,last);
        Yes(back.Number==last.Number+2&&Right(p,last)&&Good(p),"redo entire project");
        var concurrent=Make(Path.Combine(root,"race"));
        var orig=concurrent.Head();var expected=orig.Sheets.Select(s=>s.Id).ToArray();
        Edit(concurrent,0,11);
        Fails(()=>concurrent.Commit(orig.Id,"confirmed old",expected),"recheck sheet revisions at commit time");
        Yes(concurrent.Head().Id==orig.Id,"no stale group visible");
        Edit(concurrent,4,13);
        var captured=concurrent.Commit(orig.Id,"current");
        var outsider=concurrent.Sheet(names[4]).FilePath;
        concurrent.Boundary=(phase,slot)=>{
            if(phase=="replaced"&&slot==0)File.WriteAllBytes(outsider,Data(97));
        };
        Fails(()=>concurrent.Restore(captured,orig),"foreign edit during replacement suspends recovery");
        Yes(concurrent.Pending&&File.ReadAllBytes(outsider).SequenceEqual(Data(97)),"foreign bytes preserved");
        Fails(()=>concurrent.Recover(),"no recovery over an unknown file");
        Yes(concurrent.Pending&&File.ReadAllBytes(outsider).SequenceEqual(Data(97)),"retry remains non-destructive");
        // Return the original bytes in this synthetic fixture, then exercise the same recovery path.
        File.WriteAllBytes(outsider,Data(13));
        Yes(concurrent.Recover().Id==captured.Id&&Right(concurrent,captured)&&Good(concurrent),"manual reconciliation releases recovery");
        var bad=Make(Path.Combine(root,"tamper"));
        var log=Directory.GetFiles(bad.Log).Single();File.AppendAllText(log," ");
        Fails(()=>bad.Verify(CancellationToken.None),"detect damaged project index");
        foreach(string phase in new[]{"prepared","replaced","decided","indexed","published"}){
            var start=new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location,token+" "+phase){UseShellExecute=false,CreateNoWindow=true};
            using(var child=Process.Start(start)){
                Yes(child.WaitForExit(25000)&&child.ExitCode==37,"process stopped at "+phase);
            }
            var set=new ProjectStore(Path.Combine(root,phase));
            var decision=phase!="prepared"&&phase!="replaced";
            Yes(set.Pending,"durable transaction pointer "+phase);
            Fails(()=>set.Sheet(names[1]).Capture("保存","forbidden",true),"freeze individual history "+phase);
            Fails(()=>set.Commit(set.Head().Id,"forbidden"),"freeze group "+phase);
            var completed=set.Recover();
            Yes(completed.Number==(decision?3:2)&&Right(set,set.Get(decision?1:2))&&set.Sheet(names[0]).Head().Number==(decision?3:2)
                &&Good(set),"restart recovery "+phase);
            Fails(()=>set.Recover(),"no duplicate recovery "+phase);
        }
        Console.WriteLine("PASS "+n+" project, worktree and process interruption checks");
    }
}
