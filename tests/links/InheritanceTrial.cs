// Standalone trial of real, immutable worktree origin evidence.
// This file is intentionally not part of the application's assemblies.
using System;
using System.IO;
using System.Linq;
using System.Text;
using PlotNib;

public static class InheritanceTrial {
    const string P="Plan.dwg", F="Front.dwg";
    static int passed;
    static void Check(bool ok,string label){
        if(!ok)throw new Exception(label);
        Console.WriteLine("OK "+label);passed++;
    }
    static void Reject(Action action,string label){
        try{action();}catch(InvalidDataException){Check(true,label);return;}
        throw new Exception("Unexpected success: "+label);
    }
    static byte[] Data(int seed){
        var bytes=new byte[5000];
        new Random(seed).NextBytes(bytes);Encoding.ASCII.GetBytes("AC1032").CopyTo(bytes,0);
        return bytes;
    }
    static ProjectStore Create(string root){
        Codec.Require(!Directory.Exists(root),"Only new fixture directories.");
        Directory.CreateDirectory(root);
        var p=new ProjectStore(root);
        File.WriteAllBytes(p.Sheet(P).FilePath,Data(1));
        File.WriteAllBytes(p.Sheet(F).FilePath,Data(2));
        p.Create(new[]{P,F},"起点");return p;
    }
    static ObjectLinkRecord Add(ProjectStore p,string a,string b){
        var v=p.ObjectLinks();
        return p.ConfirmObjectLink(v.Project.Id,v.HeadId,P,v.Project.Sheet(P).Sha,a,F,v.Project.Sheet(F).Sha,b,"fixture");
    }
    static ProjectStamp ChangeFront(ProjectStore p,int seed){
        var h=p.Sheet(F);
        File.WriteAllBytes(h.FilePath,Data(seed));h.Capture("保存","changed",true);
        return p.Commit(p.Head().Id,"another project checkpoint");
    }
    static string PrimaryFingerprint(ProjectStore owner){
        // No worktree contents in this digest. The original project and its
        // audit trail must remain byte-for-byte untouched by child operations.
        var hashes=Directory.GetFiles(owner.Root,"*",SearchOption.AllDirectories)
            .OrderBy(path=>path,StringComparer.Ordinal).Select(path=>path+":"+Codec.HashFile(path))
            .Concat(new[]{Codec.HashFile(owner.Sheet(P).FilePath),Codec.HashFile(owner.Sheet(F).FilePath)});
        return Codec.Hash(Encoding.UTF8.GetBytes(String.Join("\n",hashes)));
    }
    static string Seed(ProjectStore p){return Path.Combine(p.Meta,"links.seed");}
    static void DetachedAndUntrusted(ProjectStore p,ProjectStore alpha,ProjectStore beta){
        byte[] original=File.ReadAllBytes(Seed(alpha));
        File.Delete(Seed(alpha));
        Reject(()=>alpha.ObjectLinks(),"missing origin evidence");
        Reject(()=>p.Link("Alpha"),"missing seed stops worktree association checks");
        Reject(()=>alpha.VerifyObjectLinks(),"standalone audit requires registered evidence");
        Check(alpha.Verify(System.Threading.CancellationToken.None).Issues.Count>0,"project audit reports missing seed");
        File.Copy(Seed(beta),Seed(alpha));
        Reject(()=>alpha.ObjectLinks(),"sibling seed substitution despite identical DWGs");
        File.WriteAllBytes(Seed(alpha),original);
        File.AppendAllText(Seed(alpha)," ");
        Reject(()=>alpha.ObjectLinks(),"modified branch evidence");
        File.WriteAllBytes(Seed(alpha),original);
        Check(alpha.ObjectLinks().Active.Length==1&&p.Link("Alpha").Other.Head().Series==alpha.Head().Series,
            "independent verification after origin evidence restored");
    }
    static void Legacy(ProjectStore p,ProjectStamp origin){
        // Simulate an existing pre-field child using only synthetic test data.
        var legacy=new ProjectStore(p.Checkout(origin,"Legacy",true));
        var item=legacy.Head();
        var oldPath=Directory.GetFiles(legacy.Log,"*.json").Single();
        item.InheritedLinksId=null;
        var bytes=Codec.Encode(item);
        var filename="00000001-"+Codec.Hash(bytes)+".json";
        File.Delete(Seed(legacy));
        File.Delete(oldPath);
        File.WriteAllBytes(Path.Combine(legacy.Log,filename),bytes);
        var state=p.Link("Legacy").Other.ObjectLinks();
        Check(!state.HasInheritanceSnapshot&&state.InheritanceIssue!=null&&state.Log.Length==0&&state.Active.Length==0,
            "pre-field worktree remains usable and never guesses source confirmations");
        Add(legacy,"9D","95");
        Check(legacy.ObjectLinks().Active.Single().Inherited==false&&legacy.VerifyObjectLinks().Events==1,
            "legacy worktree accepts explicit local confirmation");
        File.WriteAllText(Seed(legacy),"untracked");
        Reject(()=>legacy.ObjectLinks(),"unregistered seed never overrides project metadata");
    }
    public static int Main(){
        try{
            var root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"fork-"+Guid.NewGuid().ToString("N").Substring(0,8));
            Console.WriteLine("Independent worktree fixtures: "+root);
            var p=Create(root);var first=p.Head();
            var r=Add(p,"9D","95");
            var alpha=new ProjectStore(p.Checkout(first,"Alpha",true));
            var left=alpha.ObjectLinks();
            var x=left.Active.Single();
            Check(left.HasInheritanceSnapshot&&left.InheritanceIssue==null&&left.HeadId==""&&left.Log.Length==0&&
                x.Inherited&&x.Record.Series==first.Series&&x.Record.ProjectId==first.Id&&x.Record.Time==r.Time&&
                x.Record.Id==r.Id&&x.SourceHeadId==r.Id&&x.Current,"origin proof distinct from local confirmation");
            var extra=Add(p,"9F","96");
            var beta=new ProjectStore(p.Checkout(first,"Beta",true));
            var right=beta.ObjectLinks();
            Check(alpha.Head().Origin==beta.Head().Origin&&alpha.Head().InheritedLinksId!=beta.Head().InheritedLinksId&&
                alpha.ObjectLinks().Active.Length==1&&right.Active.Length==2&&right.Active.All(v=>v.SourceHeadId==extra.Id),
                "two forks of the same DWG project keep distinct confirmation cuts");
            var audit=beta.VerifyObjectLinks();
            Check(audit.Inherited==2&&audit.Active==2&&audit.Events==0&&audit.Stale==0&&audit.IndexBytes==new FileInfo(Seed(beta)).Length,
                "audit includes frozen source byte count, no confirmation duplication");
            DetachedAndUntrusted(p,alpha,beta);
            var baseline=PrimaryFingerprint(p);
            Reject(()=>Add(alpha,"9D","97"),"inherited endpoint conflict requires explicit local action");
            var h=alpha.Sheet(F);
            File.WriteAllBytes(h.FilePath,Data(11));
            Check(!alpha.ObjectLinks().Active.Single().Current,"uncommitted child edit cannot reuse current status");
            h.Capture("保存","修改",true);
            var edit=alpha.Commit(alpha.Head().Id,"副本修改");
            Check(!alpha.ObjectLinks().Active.Single().Current&&alpha.VerifyObjectLinks().Stale==1,
                "committed child change requires review");
            var original=alpha.Get(1);
            var restored=alpha.Restore(edit,original);
            Check(restored.InheritedLinksId==original.InheritedLinksId&&alpha.ObjectLinks().Active.Single().Current&&
                alpha.ObjectLinks().Log.Length==0,"actual child restore revalidates original evidence");
            var revoke=alpha.RevokeObjectLink(restored.Id,alpha.ObjectLinks().HeadId,r.Id,"本副本取消");
            Check(revoke.Action=="撤销继承"&&revoke.Target==r.Id&&alpha.ObjectLinks().Active.Length==0&&
                alpha.VerifyObjectLinks().Inherited==0,"child suppression targets the original event");
            var local=Add(alpha,"9D","FA");
            var rebound=alpha.ObjectLinks();
            Check(rebound.Active.Single().Record.Id==local.Id&&!rebound.Active.Single().Inherited&&rebound.Log.Length==2&&
                rebound.Log[0].Target==r.Id,"explicit local rebind is a separate decision");
            Check(baseline==PrimaryFingerprint(p),"child edits, suppressions and rollback never write to primary evidence");
            p.RevokeObjectLink(p.Head().Id,p.ObjectLinks().HeadId,r.Id,"主项目取消");
            Check(beta.ObjectLinks().Active.Length==2&&beta.ObjectLinks().Active.All(v=>v.Current)&&
                p.Link("Beta").Other.ObjectLinks().Active[0].Record.Id==r.Id,
                "later owner revocation never mutates the frozen worktree");
            var now=new ProjectStore(p.Checkout(first,"New",true));
            Check(now.ObjectLinks().Active.Single().Record.Id==extra.Id,"new fork excludes revoked source evidence");
            var edited=ChangeFront(p,4);
            var skipped=new ProjectStore(p.Checkout(edited,"Skipped",true)).ObjectLinks();
            Check(skipped.InheritanceIssue!=null&&skipped.Active.Length==0,"changed owner DWG excludes obsolete pairs");
            p.Restore(edited,first);
            var past=new ProjectStore(p.Checkout(first,"Past",true)).ObjectLinks();
            Check(past.HasInheritanceSnapshot&&past.InheritanceIssue!=null&&past.Active.Length==0&&past.Log.Length==0,
                "identical bytes do not authorize inheritance from an older checkpoint");
            var restoredFork=new ProjectStore(p.Checkout(p.Head(),"Latest",true));
            Check(restoredFork.ObjectLinks().Active.Single().Record.Id==extra.Id,"current owner rollback revalidates only surviving records");
            var export=p.Checkout(p.Head(),"Export",false);
            Check(!Directory.Exists(Path.Combine(export,".plotnib"))&&Directory.GetFiles(export).Length==2,
                "read-only export has no private sidecar");
            Legacy(p,p.Head());
            Console.WriteLine("PASS "+passed+" independent worktree inheritance checks");return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
