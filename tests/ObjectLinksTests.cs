using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.Text.RegularExpressions;
using PlotNib;

// All tests run against new header fixtures under the standalone test executable.
// No AutoCAD process, enrolled project, external data, or production DLL is needed.
public static class ObjectLinksTests {
    const string P="01 平面.dwg", F="03 Front.dwg", S="04 Side.dwg";
    static readonly string[] Names={P,F,S};
    static readonly string TestBase=AppDomain.CurrentDomain.BaseDirectory;
    static int passed;
    static void Check(bool ok,string text){
        if(!ok)throw new Exception(text);
        passed++;Console.WriteLine("OK "+text);
    }
    static void Reject(Action f,string text){
        try{f();}catch(InvalidDataException){Check(true,text);return;}
        throw new Exception("Expected rejection: "+text);
    }
    static byte[] Data(int seed){
        var bytes=new byte[5000];
        new Random(seed).NextBytes(bytes);
        Encoding.ASCII.GetBytes("AC1032").CopyTo(bytes,0);
        return bytes;
    }
    static ProjectStore Fresh(string root){
        Codec.Require(!Directory.Exists(root),"Tests require fresh isolated fixture folders.");
        Directory.CreateDirectory(root);
        var p=new ProjectStore(root);
        for(int i=0;i<Names.Length;i++)File.WriteAllBytes(p.Sheet(Names[i]).FilePath,Data(i));
        p.Create(Names,"起点");
        return p;
    }
    static ProjectStore Reopen(ProjectStore p){return new ProjectStore(p.DirectoryPath);}
    static string DataDir(ProjectStore p){return Path.Combine(p.Meta,"links");}
    static string Tip(ProjectStore p){return Path.Combine(p.Meta,"links.head");}
    static string[] Log(ProjectStore p){return Directory.GetFiles(DataDir(p),"*.json").OrderBy(s=>s).ToArray();}
    static ObjectLinkRecord Add(ProjectStore p,ObjectLinkState s,string a="9D",string b="95",string plan=P,string front=F,string context=null){
        return p.ConfirmObjectLink(s.Project.Id,s.HeadId,plan,s.Project.Sheet(plan).Sha,a,
            front,s.Project.Sheet(front).Sha,b,"用户核对",context);
    }
    static void TestRecords(string dir){
        var p=Fresh(dir);
        var zero=p.ObjectLinks();
        var emptyAudit=p.VerifyObjectLinks();
        Check(emptyAudit.Events==0&&emptyAudit.Active==0&&emptyAudit.Stale==0&&emptyAudit.IndexBytes==0,
            "empty project has zero link overhead");
        Check(zero.HeadId==""&&zero.Active.Length==0&&zero.Log.Length==0&&!Directory.Exists(DataDir(p))&&!File.Exists(Tip(p)),
            "existing project readable without sidecar creation");
        var old=zero.Project;
        foreach(string bad in new[]{null,"","0","01","0x11","AA ","11\n","A-B","Q","A1234567890ABCDEF"}){
            var value=bad;
            Reject(()=>Add(p,zero,value),"invalid handle");
        }
        Reject(()=>Add(p,zero,"92","99",P,P.ToUpperInvariant()),"same drawing even with case difference");
        Reject(()=>p.ConfirmObjectLink(old.Id,"","other.dwg",old.Sheet(P).Sha,"1",F,old.Sheet(F).Sha,"2","x"),"non-member");
        Reject(()=>p.ConfirmObjectLink(old.Id,"",P,old.Sheet(F).Sha,"1",F,old.Sheet(F).Sha,"2","x"),"swapped plan digest");
        Reject(()=>p.ConfirmObjectLink(old.Id,"",P,old.Sheet(P).Sha,"1",F,old.Sheet(P).Sha,"2","x"),"swapped front digest");
        Reject(()=>Add(p,zero,context:"a\nb"),"context control character");
        Reject(()=>Add(p,zero,context:new string('字',2049)),"context length");
        Reject(()=>p.ConfirmObjectLink(old.Id,"",P,old.Sheet(P).Sha,"1",F,old.Sheet(F).Sha,"2",new string('a',161)),"note length");
        Check(!File.Exists(Tip(p))&&!Directory.Exists(DataDir(p)),"invalid confirmations write no ledger");
        var context="{\"floor\":\"首层\",\"offset\":10000}";
        var a=Add(p,zero,"9d","95",P.ToUpperInvariant(),F.ToLowerInvariant(),context);
        Check(a.Number==1&&a.Parent==""&&a.PlanName==P&&a.FrontName==F&&a.PlanHandle=="9D"&&a.Action=="确认"&&
            a.ProjectId==old.Id&&a.Series==old.Series&&a.Context==context&&a.Target==null&&Codec.IsSha(a.Id),"canonical evidence");
        var one=Reopen(p).ObjectLinks();
        Check(one.HeadId==a.Id&&one.Active.Single().Current&&one.Active[0].Issue==null&&one.Active[0].Record.Context==context,
            "reopen valid binding");
        Reject(()=>Add(p,zero,"AA","BB"),"stale link head even for an unrelated change");
        Reject(()=>Add(p,one),"duplicate pair");
        Reject(()=>Add(p,one,"9d","CC"),"plan endpoint already claimed");
        Reject(()=>Add(p,one,"CC","95"),"front endpoint already claimed");
        Reject(()=>Add(p,one,"95","9A",F,P),"reversed pair occupied");
        Reject(()=>p.RevokeObjectLink(old.Id,one.HeadId,old.Id,"not a link"),"invalid revocation target");
        var b=Add(p,one,"9D","95",P,S,new string('字',2048));
        var c=Add(p,p.ObjectLinks(),"9D","95",F,S);
        var d=Add(p,p.ObjectLinks(),"F123456789ABCDEF","F123456789ABCDEF",P,F);
        var many=p.ObjectLinks();
        Check(many.Active.Length==4&&many.Active.All(x=>x.Current)&&many.Log[1].ProjectId==old.Id&&b.Parent==a.Id&&
            c.Parent==b.Id&&d.Parent==c.Id&&many.Log.Last().Id==d.Id,"pairs and drawings scope identical handles independently");
        var first=File.ReadAllBytes(Log(p)[0]);
        var revoke=p.RevokeObjectLink(old.Id,many.HeadId,a.Id,"用户取消");
        Check(revoke.Parent==d.Id&&revoke.Target==a.Id&&revoke.Action=="撤销"&&revoke.Context==context&&revoke.FrontSha==a.FrontSha&&
            first.SequenceEqual(File.ReadAllBytes(Log(p)[0])),"revoke appends without changing old evidence");
        Reject(()=>p.RevokeObjectLink(old.Id,revoke.Id,a.Id,"repeat"),"no double revoke");
        Add(p,p.ObjectLinks(),"9D","FE");
        var current=p.ObjectLinks();
        Check(current.Log.Length==6&&current.Active.Length==4&&current.Active.All(v=>v.Current)&&current.Active.All(v=>v.Record.Id!=a.Id),
            "reconfirm after revoke releases only one pair");
        var audit=p.VerifyObjectLinks();
        var mergedAudit=p.VerifyObjectLinks(p.Versions(),true);
        Check(audit.Events==6&&audit.Active==4&&audit.Stale==0&&audit.IndexBytes==Log(p).Sum(path=>new FileInfo(path).Length)+new FileInfo(Tip(p)).Length&&
            audit.IndexBytes==mergedAudit.IndexBytes&&audit.Events==mergedAudit.Events&&audit.Active==mergedAudit.Active&&mergedAudit.Stale==0,
            "standalone and aggregate link audits match with accurate index bytes");
        current.Log[0].Note="mutated";current.Project.Sheet(F).Name="foreign";
        Check(Reopen(p).ObjectLinks().Log[0].Note=="用户核对"&&p.Head().Sheet(F).Name==F,"snapshot mutation is not authority");
        Check(p.Head().Id==old.Id&&old.Sheets.All(t=>t.Matches(p.Sheet(t.Name).EnsureCurrent()))&&
            p.Verify(CancellationToken.None).Issues.Count==0,"legacy project and DWGs unchanged");
    }
    static void TestVersions(string dir){
        var p=Fresh(dir);
        var anchor=p.Head();
        var a=Add(p,p.ObjectLinks());
        var b=Add(p,p.ObjectLinks(),"9D","37",P,S);
        var saved=p.ObjectLinks();
        var h=p.Sheet(F);
        h.Pause();
        Check(!p.ObjectLinks().Active[0].Current&&p.ObjectLinks().Active[1].Current,"paused history suspends only affected link");
        Reject(()=>Add(p,saved,"1","2"),"no writes for paused history");
        h.Enroll();
        File.WriteAllBytes(h.FilePath,Data(45));
        var external=Reopen(p).ObjectLinks();
        Check(!external.Active[0].Current&&external.Active[0].Issue!=null&&external.Active[1].Current,"external disk modification");
        Reject(()=>Add(p,saved,"1","2"),"external edit not adopted");
        File.WriteAllBytes(h.FilePath,Data(1));
        h.Capture("提交","same bytes",true);
        Check(!p.ObjectLinks().Active[0].Current,"uncommitted revision even when bytes match");
        Reject(()=>Add(p,saved,"1","2"),"no stale confirmation for identical-byte record");
        Reject(()=>p.RevokeObjectLink(anchor.Id,b.Id,a.Id,"stale"),"no stale revoke for uncommitted sheet");
        var marked=p.Commit(anchor.Id,"整套节点");
        Reject(()=>p.VerifyObjectLinks(new[]{anchor},true),"do not reuse a superseded project audit");
        Check(p.ObjectLinks().Active.All(v=>v.Current),"same content on a new checkpoint revalidated");
        Reject(()=>Add(p,saved,"A","B"),"stale project head when sheet contents match");
        File.WriteAllBytes(h.FilePath,Data(10));
        h.Capture("提交","front moved",false);
        Check(!p.ObjectLinks().Active[0].Current,"saved change requires a project checkpoint");
        var edited=p.Commit(marked.Id,"确认新图");
        var view=p.ObjectLinks();
        Check(!view.Active[0].Current&&view.Active[1].Current&&view.Active[0].Issue.Length>0,"changed DWG leaves explicit stale binding");
        Check(p.VerifyObjectLinks().Stale==1&&p.VerifyObjectLinks(p.Versions(),true).Stale==1,"stale count is per relationship");
        Reject(()=>Add(p,view,"9D","44"),"no implicit substitution of a stale binding");
        var reverted=p.Restore(edited,anchor);
        Check(Reopen(p).ObjectLinks().Active.All(v=>v.Current)&&p.ObjectLinks().Log.Length==2,"restoring the original bytes restores applicability");
        var newEdit=p.Restore(reverted,edited);
        var removal=p.RevokeObjectLink(newEdit.Id,b.Id,a.Id,"check changed version");
        Check(removal.ProjectId==newEdit.Id&&removal.FrontSha==a.FrontSha&&removal.FrontSha!=newEdit.Sheet(F).Sha,
            "revoke an obsolete link with its original evidence");
        p.Restore(newEdit,anchor);
        var now=p.ObjectLinks();
        Check(now.Active.Single().Record.Id==b.Id&&now.Log.Length==3,"content rollback never silently undoes an explicit revoke");
        Check(p.VerifyObjectLinks().Stale==0&&p.VerifyObjectLinks().Events==3,"revoked records are history only");
        var other=new ProjectStore(p.Checkout(anchor,"副本",true));
        Check(other.ObjectLinks().Active.Length==0&&other.Head().Series!=anchor.Series,"worktree metadata isolated");
        Reject(()=>Add(other,saved),"worktree rejects parent project token");
        Add(other,other.ObjectLinks());
        Check(p.ObjectLinks().HeadId==removal.Id,"worktree confirmations isolated from master");
    }
    static void TestDamage(string dir){
        var p=Fresh(dir);
        var a=Add(p,p.ObjectLinks());
        var b=Add(p,p.ObjectLinks(),"9F","A1");
        var oldPointer=File.ReadAllBytes(Tip(p));
        var c=p.RevokeObjectLink(p.Head().Id,b.Id,a.Id,"cancel");
        var pointer=File.ReadAllBytes(Tip(p));
        string[] paths=Log(p);
        var tail=File.ReadAllBytes(paths[2]);
        File.Delete(paths[2]);
        Reject(()=>p.ObjectLinks(),"missing tail cannot resurrect a revoked binding");
        Reject(()=>p.VerifyObjectLinks(),"verify rejects truncated log");
        Reject(()=>p.RevokeObjectLink(p.Head().Id,c.Id,b.Id,"damage"),"no write through missing tail");
        File.WriteAllBytes(paths[2],tail);
        File.Delete(Tip(p));
        Reject(()=>p.ObjectLinks(),"missing ledger head");
        File.WriteAllBytes(Tip(p),oldPointer);
        Reject(()=>p.ObjectLinks(),"replaced stale ledger head");
        File.WriteAllText(Tip(p),"broken",Encoding.ASCII);
        Reject(()=>p.ObjectLinks(),"corrupt ledger head");
        File.WriteAllBytes(Tip(p),pointer);
        var middle=File.ReadAllBytes(paths[1]);
        File.Delete(paths[1]);
        Reject(()=>p.ObjectLinks(),"missing interior record");
        File.WriteAllBytes(paths[1],middle);
        File.AppendAllText(paths[0]," ");
        Reject(()=>p.ObjectLinks(),"tampered earlier record");
        File.WriteAllBytes(paths[0],Codec.Encode(a));
        var h=p.Sheet(F);
        var digest=h.Head().Parts[0];
        var file=Path.Combine(p.Root,"objects",digest.Substring(0,2),digest.Substring(2)+".bin");
        var chunk=File.ReadAllBytes(file);
        File.WriteAllBytes(file,Data(51));
        var invalid=p.ObjectLinks();
        Check(!invalid.Active.Single().Current&&invalid.Active.Single().Issue!=null,"do not trust the disk alone when history chunks are damaged");
        Reject(()=>p.VerifyObjectLinks(),"standalone audit checks referenced history chunks");
        Reject(()=>Add(p,invalid,"1","5"),"cannot bind damaged historical content");
        File.WriteAllBytes(file,chunk);
        string marker=Path.Combine(p.Meta,"tx-test.json");
        File.WriteAllText(marker,"test");
        Reject(()=>p.ObjectLinks(),"do not expose links during project recovery");
        Reject(()=>Add(p,invalid,"31","A2"),"do not publish during project recovery");
        File.Delete(marker);
        Check(p.ObjectLinks().HeadId==c.Id&&p.ObjectLinks().Active.Single().Current,"verified after repairing isolated fixtures");
        bool stopped=false;
        try{p.VerifyObjectLinks(p.Versions(),true,new CancellationToken(true));}catch(OperationCanceledException){stopped=true;}
        Check(stopped,"aggregate link audit respects cancellation");
        var oldFile=File.ReadAllBytes(h.FilePath);
        p.ObjectLinkBoundary=phase=>{if(phase=="prepared")File.WriteAllBytes(h.FilePath,Data(27));};
        Reject(()=>Add(p,invalid,"31","A2"),"change detected after staging");
        p.ObjectLinkBoundary=null;
        File.WriteAllBytes(h.FilePath,oldFile);
        Check(Reopen(p).ObjectLinks().HeadId==c.Id,"unpublished stage ignored");
        var other=Fresh(dir+"-other");
        Directory.CreateDirectory(DataDir(other));
        foreach(var path in paths)File.Copy(path,Path.Combine(DataDir(other),Path.GetFileName(path)));
        File.Copy(Tip(p),Tip(other));
        Reject(()=>other.ObjectLinks(),"foreign project cannot import ledger even with identical DWGs");
    }
    static void TestRace(string dir){
        var p=Fresh(dir);var state=p.ObjectLinks();
        var gate=new ManualResetEvent(false);
        var accepted=0;var rejected=0;
        Exception unexpected=null;
        var tasks=Enumerable.Range(0,2).Select(i=>new Thread(()=>{
            try{
                var writer=Reopen(p);
                gate.WaitOne();
                Add(writer,state,i==0?"C":"D",i==0?"E":"F");
                Interlocked.Increment(ref accepted);
            }catch(InvalidDataException){Interlocked.Increment(ref rejected);}
            catch(Exception ex){unexpected=ex;}
        })).ToArray();
        foreach(var t in tasks)t.Start();
        gate.Set();
        foreach(var t in tasks)if(!t.Join(10000))throw new Exception("writer stalled");
        gate.Dispose();
        if(unexpected!=null)throw unexpected;
        var final=p.ObjectLinks();
        Check(accepted==1&&rejected==1&&final.Active.Length==1&&final.Log.Length==1,"two competing writers produce only one accepted event");
    }
    static void TestCrash(string token,string phase){
        var p=Fresh(Path.Combine(TestBase,token,phase));
        var a=Add(p,p.ObjectLinks());
        using(var process=Process.Start(new ProcessStartInfo{
            FileName=typeof(ObjectLinksTests).Assembly.Location,
            Arguments=token+" "+phase,UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=TestBase})){
            Check(process.WaitForExit(20000)&&process.ExitCode==37,"abrupt exit "+phase);
        }
        var reopened=Reopen(p);
        var state=reopened.ObjectLinks();
        Check(phase=="prepared"?state.HeadId==a.Id&&state.Active.Length==1:state.HeadId!=a.Id&&state.Active.Length==0,
            "durable status after "+phase);
        var audit=reopened.VerifyObjectLinks();
        Check(audit.Events==(phase=="prepared"?1:2)&&audit.Active==state.Active.Length&&audit.Stale==0,
            "audit sees only published records after "+phase);
        Add(reopened,state,"24","30");
        Check(Log(p).Length==(phase=="prepared"?2:3)&&reopened.ObjectLinks().Log.Length==Log(p).Length,
            "continue after "+phase);
    }
    public static int Main(string[] args){
        try{
            if(args.Length!=0){
                Codec.Require(args.Length==2&&Regex.IsMatch(args[0],@"\Alink-test-[0-9a-f]{10}\z")&&
                    (args[1]=="prepared"||args[1]=="published"),"Fixture children only.");
                var proj=new ProjectStore(Path.Combine(TestBase,args[0],args[1]));
                var l=proj.ObjectLinks();
                proj.ObjectLinkBoundary=phase=>{if(phase==args[1])Environment.Exit(37);};
                proj.RevokeObjectLink(l.Project.Id,l.HeadId,l.Active.Single().Record.Id,"crash fixture");
                throw new Exception("Expected test process exit.");
            }
            string token="link-test-"+Guid.NewGuid().ToString("N").Substring(0,10);
            var root=Path.Combine(TestBase,token);
            Console.WriteLine("Independent link fixtures: "+root);
            TestRecords(Path.Combine(root,"record"));
            TestVersions(Path.Combine(root,"versions"));
            TestDamage(Path.Combine(root,"damage"));
            TestRace(Path.Combine(root,"race"));
            TestCrash(token,"prepared");
            TestCrash(token,"published");
            Console.WriteLine("PASS "+passed+" object-link checks");return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex.ToString());return 1;}
    }
}
