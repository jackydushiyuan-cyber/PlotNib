// Independent regression for changes observed at three read/publish boundaries.
// Compiled with WindowReviewSession and in-memory synthetic window observations;
// no CAD SDK, host, existing project or installed plugin required.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using PlotNib;

public static class SnapshotRaceTests {
    const string Plan="Plan.dwg",Front="Front.dwg";
    static string directory;
    static int checks,failed;
    static void Check(bool ok,string label){
        Console.WriteLine((ok?"OK ":"FAILED ")+label);checks++;
        if(!ok)failed++;
    }
    static byte[] Data(int seed){
        var bytes=new byte[8192];new Random(seed).NextBytes(bytes);
        Encoding.ASCII.GetBytes("AC1032").CopyTo(bytes,0);return bytes;
    }
    static List<WindowInput> Read(string path){
        bool plan=File.ReadAllBytes(path).SequenceEqual(Data(1));
        return new List<WindowInput>{new WindowInput{Handle=plan?"9D":"95",Layer="A-WIN",Kind="INSERT",
            Name="C1",Reason=null,Usable=true,Mirrored=false,Proxy=false,X1=0,Y1=0,X2=1500,Y2=0,Divisions=new[]{.5}}};
    }
    static ProjectStore Setup(string key){
        var root=Path.Combine(directory,key);
        Codec.Require(!Directory.Exists(root),"Fresh fixture directory required.");
        Directory.CreateDirectory(root);
        var p=new ProjectStore(root);
        File.WriteAllBytes(p.Sheet(Plan).FilePath,Data(1));
        File.WriteAllBytes(p.Sheet(Front).FilePath,Data(2));
        var v=p.Create(new[]{Plan,Front},"Pair");
        var reg=new WindowRegistration{Scope="L1",PlanAxis=new ReviewAxis(),FrontAxis=new ReviewAxis()};
        new WindowReviewSession(p,v.Id,Read).Confirm(Plan,Front,"9D","95",reg,"original");
        Codec.Require(new WindowReviewSession(p,v.Id,Read).Audit().Count("current")==1,"Valid baseline pair required.");
        return p;
    }
    static void AuditRace(bool pause){
        var p=Setup(pause?"watch":"save");
        var v=p.Head();var before=p.ObjectLinks();
        var h=p.Sheet(Front);
        bool changed=false;
        var session=new WindowReviewSession(p,v.Id,path=>{
            if(!changed){
                if(pause)h.Pause();
                else{
                    File.WriteAllBytes(h.FilePath,Data(3));
                    h.Capture("保存","saved during review",true);
                }
                changed=true;
            }
            return Read(path);
        });
        bool safe;
        try{
            var report=session.Audit();
            safe=report.Count("current")==0&&report.Rows.All(r=>r.Stale);
        }catch(InvalidDataException){safe=true;}
        var after=p.ObjectLinks();
        Codec.Require(changed&&before.Project.Id==after.Project.Id&&before.HeadId==after.HeadId&&
            before.Active.Single().Current&&!after.Active.Single().Current,"The session race did not occur.");
        Check(safe,"do not report current after "+(pause?"history pause":"single drawing save")+" while loading observations");
    }
    static void CombinedAudit(){
        var p=Setup("aggregate");
        SetReport report=null;Exception error=null;
        var worker=new Thread(()=>{try{report=p.Verify(CancellationToken.None);}catch(Exception ex){error=ex;}});
        bool reached;
        using(History.Acquire(p.Root)){
            worker.Start();
            // Verify runs the sheet audit before taking the relation lease.
            // The competing holder stops it at the acquire retry delay.
            reached=SpinWait.SpinUntil(()=>worker.ThreadState==ThreadState.WaitSleepJoin||!worker.IsAlive,5000)&&worker.IsAlive;
            if(reached)File.WriteAllBytes(p.Sheet(Front).FilePath,Data(7));
        }
        Codec.Require(worker.Join(10000)&&reached,"The combined audit did not reach the lease boundary.");
        if(error!=null&&!(error is InvalidDataException))throw error;
        Codec.Require(!p.ObjectLinks().Active.Single().Current,"The external file edit did not occur.");
        Check(error!=null||report.StaleLinks==1||report.Issues.Count>0,
            "aggregate audit must notice an external edit after the sheet audit");
    }
    static void DuringPublish(bool seed){
        var source=Setup(seed?"seed":"record");
        var p=seed?new ProjectStore(source.Checkout(source.Head(),"Trial",true)):source;
        var prior=p.ObjectLinks();
        var path=seed?Path.Combine(p.Meta,"links.seed"):Directory.GetFiles(Path.Combine(p.Meta,"links"),"*.json").Single();
        var original=File.ReadAllBytes(path);
        bool triggered=false,blocked=false;
        p.ObjectLinkBoundary=phase=>{
            if(phase=="prepared"){
                File.AppendAllText(path,"changed");
                triggered=true;
            }
        };
        try{p.RevokeObjectLink(prior.Project.Id,prior.HeadId,prior.Active.Single().Record.Id,"user revoke");}
        catch(InvalidDataException){blocked=true;}
        finally{p.ObjectLinkBoundary=null;File.WriteAllBytes(path,original);}
        Codec.Require(triggered,"The publish race did not occur.");
        var next=p.ObjectLinks();
        Check(blocked&&next.HeadId==prior.HeadId&&next.Active.Length==1,
            "do not publish a revocation if "+(seed?"inherited seed":"predecessor record")+" changed during staging");
    }
    static void WorktreeAudit(){
        var p=Setup("trusted");
        var branch=new ProjectStore(p.Checkout(p.Head(),"Child",true));
        var old=branch.Head();
        var original=branch.ObjectLinks();
        File.AppendAllText(Path.Combine(branch.Meta,"links.seed"),"damaged");
        var h=branch.Sheet(Plan);
        File.WriteAllBytes(h.FilePath,Data(4));
        var saved=h.Capture("保存","preserve DWG",true);
        var latest=branch.Commit(old.Id,"preserve independent DWG with damaged association metadata");
        Check(latest.Sheet(Plan).Matches(saved)&&Codec.HashFile(h.FilePath)==saved.Sha256,
            "a damaged seed must not prevent independent DWG preservation");
        bool blocked=false;
        try{branch.RevokeObjectLink(latest.Id,original.HeadId,original.Active.Single().Record.Id,"invalid seed");}
        catch(InvalidDataException){blocked=true;}
        Check(blocked,"damage prevents use of inherited evidence");
        blocked=false;
        try{p.Link("Child");}catch(InvalidDataException){blocked=true;}
        Check(blocked,"damaged seed cannot serve as verified worktree evidence");
        Check(branch.Verify(CancellationToken.None).Issues.Count>0,"aggregate audit diagnoses damaged seed");
        var back=branch.Restore(latest,old);
        Check(back.Restored==old.Id&&Codec.HashFile(h.FilePath)==old.Sheet(Plan).Sha&&
            branch.Verify(CancellationToken.None).Issues.Count>0,"DWG restore cannot silently heal a damaged relation seed");
    }
    static void OwnerAudit(){
        var p=Setup("owner");
        var head=p.Head();
        var path=Directory.GetFiles(Path.Combine(p.Meta,"links"),"*.json").Single();
        File.AppendAllText(path,"damaged");
        bool blocked=false;
        try{p.Checkout(head,"Unsafe",true);}
        catch(IOException e){blocked=e.InnerException is InvalidDataException;}
        Check(blocked&&!Directory.Exists(Path.Combine(p.TreeRoot,"Unsafe"))&&p.TreeNames().Length==0,
            "a damaged owner ledger must not publish a worktree under its requested name");
        string rescue=p.Checkout(head,"Rescue",false);
        Check(head.Sheets.All(s=>Codec.HashFile(Path.Combine(rescue,s.Name))==s.Sha)&&
            !Directory.Exists(Path.Combine(rescue,".plotnib"))&&p.Verify(CancellationToken.None).Issues.Count>0,
            "raw DWG export remains usable and cannot mask damaged owner evidence");
    }
    public static int Main(){
        try{
            directory=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"snap-"+Guid.NewGuid().ToString("N").Substring(0,8));
            Console.WriteLine("Independent snapshot race fixtures: "+directory);
            AuditRace(false);AuditRace(true);CombinedAudit();
            DuringPublish(false);DuringPublish(true);WorktreeAudit();OwnerAudit();
            Console.WriteLine("Checks "+checks+" failed "+failed);return failed==0?0:1;
        }catch(Exception e){Console.Error.WriteLine(e);return 2;}
    }
}
