// Deterministic transaction tests. Only synthetic header fixtures under a fresh TEMP
// directory are touched. No AutoCAD, plugin installation or saved drawing is used.
using PlotNib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

public static class TrialAudit {
    const string First="a.dwg",Last="z.dwg";
    static ProjectStore owner;
    static ProjectStamp selected;
    static string mode,stage;
    static Thread writer;
    static Exception writerError;
    static volatile bool detected,written;
    static int problems;

    static byte[] Data(int seed,int count=4096){
        var data=new byte[count];
        new Random(seed).NextBytes(data);
        Encoding.ASCII.GetBytes("AC1032").CopyTo(data,0);
        return data;
    }
    static Shape At(double x){
        return new Shape{Kind="LINE",Layer="0",LineType="ByLayer",Scale=1,
            Data=new[]{x,0,0,x+5,0,0,0,0,1,0}};
    }
    static TrialPlan Plan(){
        string json=@"{""format"":""plotnib/trial/1"",""project"":"""+selected.Id+
            @""",""title"":""test"",""drawings"":[{""sheet"":""a.dwg"",""plan"":{""format"":""plotnib/1"",""base"":"""+
            selected.Sheet(First).Sha+@""",""title"":""move"",""operations"":[{""op"":""move"",""handle"":""1A"",""by"":[2,0]}]}}]}";
        return TrialPlan.Parse(Encoding.UTF8.GetBytes(json));
    }

    static void ConcurrentSave(){
        try{
            detected=true;
            string file=mode=="master"?owner.Sheet(First).FilePath:Path.Combine(stage,First);
            try{
                if(mode=="metadata")new ProjectStore(stage).Sheet(First).Pause();
                else File.WriteAllBytes(file,Data(17));
                written=true;
            }catch(IOException){} // a pinned working copy may correctly refuse a save
        }catch(Exception ex){writerError=ex;}
    }
    static string Render(string source,string target,Proposal proposal,out List<Change> delta){
        stage=Path.GetDirectoryName(source);
        Codec.Require(Path.GetDirectoryName(stage)==owner.TreeRoot&&Path.GetFileName(stage).StartsWith(".dt-")
            &&stage==Path.GetDirectoryName(target),"unexpected renderer path");
        delta=new List<Change>{new Change{Handle="1A",Before=At(0),After=At(2)}};
        File.WriteAllBytes(target,Data(3));
        if(mode=="directory"){
            string extra=Path.Combine(stage,"unrequested");
            Directory.CreateDirectory(extra);
            File.WriteAllBytes(Path.Combine(extra,"leftover.dwg"),Data(4));
        }
        return Codec.HashFile(target);
    }
    static void Check(bool ok,string detail){
        Console.WriteLine((ok?"PASS ":"DEFECT ")+detail);
        if(!ok)problems++;
    }
    static void Exercise(string name){
        mode=name;writer=null;writerError=null;detected=written=false;
        owner.Boundary=(phase,slot)=>{
            if(phase!="trial-master-verified"||mode=="control"||mode=="directory")return;
            writer=new Thread(ConcurrentSave){IsBackground=true};
            writer.Start();
            if(!writer.Join(8000))throw new TimeoutException("Concurrent fixture did not finish");
        };
        string published=null,reason=null;
        try{published=owner.CreateTrial(selected,name,Plan(),Render);}
        catch(IOException e){reason=e.Message;}
        catch(InvalidDataException e){reason=e.Message;}
        finally{owner.Boundary=null;}
        if(writerError!=null)throw writerError;
        bool visible=owner.TreeNames().Contains(name);
        bool clean=owner.Head().Id==selected.Id&&selected.Sheets.All(r=>r.Matches(owner.Sheet(r.Name).Head())&&
            (name=="master"&&written&&r.Name==First?File.ReadAllBytes(owner.Sheet(r.Name).FilePath).SequenceEqual(Data(17)):
                Codec.HashFile(owner.Sheet(r.Name).FilePath)==r.Sha));
        Check(clean,name+" preserved owner versions and every external save");
        Check(visible==(published!=null),name+" failed publication never leaves a visible tree");
        if(name=="control"){
            Check(visible&&owner.Link(name).Tip.Number==2,"clean trial produced a verified p0002");return;
        }
        if(name=="directory"){
            Check(!visible||!Directory.Exists(Path.Combine(published,"unrequested")),
                "unlisted directory must not appear in the published worktree");
            return;
        }
        Console.WriteLine("TRACE "+name+" raced="+detected+" changed="+written+" published="+visible+
            (reason==null?"":" refusal="+reason));
        Check(detected,name+" writer reached the owner audit window");
        if(name=="master"){
            Check(!visible||!written,"a master save during final verification must not publish a stale trial");
            return;
        }
        if(visible){
            var link=owner.Link(name);
            var current=link.Other.Sheet(First);
            Check(current.Active&&Codec.HashFile(current.FilePath)==link.Tip.Sheet(First).Sha,
                name+" visible file and tracking state must match the committed tip");
        }else Check(!visible,name+" invalidated fork was kept private");
    }
    public static int Main(){
        var root=Path.Combine(Path.GetTempPath(),"dt-audit-"+Guid.NewGuid().ToString("N").Substring(0,8));
        Codec.Require(!Directory.Exists(root),"fixture name collision");
        Directory.CreateDirectory(root);
        Console.WriteLine("Independent trial audit: "+root);
        owner=new ProjectStore(root);
        File.WriteAllBytes(owner.Sheet(First).FilePath,Data(1));
        File.WriteAllBytes(owner.Sheet(Last).FilePath,Data(2));
        selected=owner.Create(new[]{First,Last},"synthetic");
        foreach(var name in new[]{"control","directory","late","metadata","master"})Exercise(name);
        Console.WriteLine("Trial audit defects "+problems);
        return problems==0?0:1;
    }
}
