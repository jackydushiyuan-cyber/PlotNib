// Exercise the production final acceptance gate after the user has reviewed
// a set of changes. The CAD transaction itself is represented by a counter.
using PlotNib;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

public static class ReceiveAudit {
    const string Sheet="a.dwg", Other="b.dwg";
    static int checks;
    static string parent;
    static void Yes(bool value,string why){
        if(!value)throw new Exception(why);
        checks++;
    }
    static byte[] Data(int seed){
        var bytes=new byte[4096];
        new Random(seed).NextBytes(bytes);
        Encoding.ASCII.GetBytes("AC1032").CopyTo(bytes,0);
        return bytes;
    }
    static void Edit(ProjectStore owner,string name,int seed,bool capture){
        var h=owner.Sheet(name);
        File.WriteAllBytes(h.FilePath,Data(seed));
        if(capture)h.Capture("保存","synthetic",true);
    }
    static bool Busy(ProjectStore p){
        try{
            using(var f=File.Open(Path.Combine(p.Root,"writer.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                return false;
        }catch(IOException){return true;}
    }
    sealed class Preview {
        public readonly ProjectStore Master,Fork;
        public readonly TreeLink Link;
        public readonly ProjectStamp Project;
        public readonly Revision Local;
        public int Calls;
        public Preview(){
            string path=Path.Combine(parent,Guid.NewGuid().ToString("N").Substring(0,8));
            Yes(!Directory.Exists(path),"fixture collision");
            Directory.CreateDirectory(path);
            Master=new ProjectStore(path);
            Edit(Master,Sheet,1,false);Edit(Master,Other,2,false);
            var first=Master.Create(new[]{Sheet,Other},"start");
            Fork=new ProjectStore(Master.Checkout(first,"fork",true));
            Edit(Fork,Sheet,3,true);
            Fork.Commit(Fork.Head().Id,"incoming");
            // A real interrupted restore can now modify only b.dwg on either
            // side. The reviewed a.dwg stays byte-for-byte identical.
            Edit(Master,Other,4,true);Master.Commit(first.Id,"another saved file");
            Edit(Fork,Other,5,true);Fork.Commit(Fork.Head().Id,"another saved file");
            Project=Master.Head();
            Local=Master.Sheet(Sheet).EnsureCurrent();
            Link=Master.Link("fork");
        }
        public void Reject(string why){
            int prior=Calls;
            bool refused=false;
            try{Link.Receive(Project,Local,()=>++Calls);}
            catch(InvalidDataException){refused=true;}
            catch(IOException){refused=true;}
            Yes(refused&&Calls==prior,"CAD transaction called after "+why);
        }
        public void Accept(){
            int prior=Calls;
            int n=Link.Receive(Project,Local,()=>{
                Yes(Busy(Master)&&Busy(Fork),"both leases must cover the callback");
                return ++Calls;
            });
            Yes(n==prior+1&&Calls==n,"callback count or result");
            Yes(!Busy(Master)&&!Busy(Fork),"lease leak after success");
        }
    }
    static void InterruptedRestore(bool remote){
        var p=new Preview();
        var target=remote?p.Fork:p.Master;
        var before=target.Head();
        string oldId=before.Sheet(Sheet).Id;
        target.Boundary=(phase,i)=>{if(phase=="decided")throw new IOException("simulated stop after seal");};
        bool stopped=false;
        try{target.Restore(before,target.Get(before.Number-1));}
        catch(IOException){stopped=true;}
        finally{target.Boundary=null;}
        Yes(stopped&&target.Pending&&target.Head().Id==before.Id,"restore must be interrupted before indexing");
        Yes(target.Sheet(Sheet).EnsureCurrent().Id==oldId,"target sheet must remain unchanged");
        p.Reject("pending restore");
        var completed=target.Recover();
        Yes(!target.Pending&&completed.Number==before.Number+1,"restore did not finish");
        p.Reject("recovered set is a newer project");
        var fresh=p.Master.Link("fork");
        int value=fresh.Receive(p.Master.Head(),p.Master.Sheet(Sheet).EnsureCurrent(),()=>23);
        Yes(value==23,"fresh review after recovery");
    }
    static void ConcurrentCommit(bool remote){
        var p=new Preview();
        var target=remote?p.Fork:p.Master;
        string current=target.Head().Id;
        using(var start=new ManualResetEvent(false))
        using(var entered=new ManualResetEvent(false))
        using(var finished=new ManualResetEvent(false)){
            Exception failure=null;
            var competitor=new Thread(()=>{
                try{
                    start.WaitOne();entered.Set();
                    target.Commit(current,"other editor");
                }catch(Exception e){failure=e;}
                finally{finished.Set();}
            }){IsBackground=true};
            competitor.Start();
            int result=p.Link.Receive(p.Project,p.Local,()=>{
                Yes(Busy(p.Master)&&Busy(p.Fork),"transaction leases");
                start.Set();Yes(entered.WaitOne(2000),"writer started");
                Yes(!finished.WaitOne(120)&&target.Head().Id==current,"concurrent commit crossed the transaction");
                return 7;
            });
            Yes(result==7&&competitor.Join(6000),"writer did not resume");
            if(failure!=null)throw failure;
            Yes(target.Head().Id!=current,"competing commit missing");
        }
        p.Reject("concurrent project commit");
    }
    static void Changed(bool remote){
        foreach(string issue in new[]{"metadata","capture","external","pause"}){
            var p=new Preview();var side=remote?p.Fork:p.Master;
            if(issue=="metadata")side.Commit(side.Head().Id,"same geometry");
            if(issue=="capture")Edit(side,Sheet,91,true);
            if(issue=="external")Edit(side,Sheet,92,false);
            if(issue=="pause")side.Sheet(Sheet).Pause();
            p.Reject(issue+" on "+(remote?"fork":"master"));
            Yes(!Busy(p.Master)&&!Busy(p.Fork),"rejected transaction leaked a lease");
        }
    }
    public static void Main(){
        parent=Path.Combine(Path.GetTempPath(),"dt-receive-"+Guid.NewGuid().ToString("N").Substring(0,8));
        Yes(!Directory.Exists(parent),"fixture name collision");
        Directory.CreateDirectory(parent);
        var p=new Preview();p.Accept();
        bool failed=false;
        try{p.Link.Receive<int>(p.Project,p.Local,()=>{throw new InvalidOperationException("CAD rollback");});}
        catch(InvalidOperationException){failed=true;}
        Yes(failed&&!Busy(p.Master)&&!Busy(p.Fork),"rollback must propagate and release both leases");
        p.Accept();
        foreach(bool remote in new[]{false,true}){
            Changed(remote);
            InterruptedRestore(remote);
            ConcurrentCommit(remote);
        }
        Console.WriteLine("PASS "+checks+" acceptance checks, including pending restores and concurrent commits");
    }
}
