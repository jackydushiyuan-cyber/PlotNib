// Transaction tests use header fixtures only. The CAD renderer is exercised separately.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using PlotNib;

public static class TrialStoreTests {
    static readonly string[] Names={"plan.dwg","02 剖面.dwg","front.dwg","stair.dwg","roof.dwg"};
    static int count,calls;
    static ProjectStore master;
    static string mode;
    static void Yes(bool ok,string why){
        if(!ok)throw new Exception(why);
        count++;
    }
    static void Reject(Action f,string why){
        try{f();}
        catch(IOException){count++;return;}
        catch(InvalidDataException){count++;return;}
        throw new Exception(why+" accepted");
    }
    static byte[] Data(int seed){
        var b=new byte[4096];new Random(seed).NextBytes(b);
        Encoding.ASCII.GetBytes("AC1032").CopyTo(b,0);return b;
    }
    static Shape ShapeFor(double x){
        return new Shape{Kind="LINE",Layer="0",LineType="ByLayer",Scale=1,Data=new[]{x,0,0,x+10,0,0,0,0,1,0}};
    }
    static string Render(string source,string dest,Proposal plan,out List<Change> delta){
        calls++;
        var stage=Path.GetDirectoryName(source);
        Yes(Path.GetDirectoryName(stage)==master.TreeRoot&&Path.GetFileName(stage).StartsWith(".dt-")&&
            stage==Path.GetDirectoryName(dest)&&!File.Exists(dest)&&!ProjectStore.Same(source,dest),
            "renderer saw anything except its isolated staging area");
        Yes(plan.Base==Codec.HashFile(source),"detached renderer input");
        delta=new List<Change>{
            new Change{Handle="1A",Before=ShapeFor(1),After=ShapeFor(4)},
            new Change{Handle="24",Before=null,After=ShapeFor(3)}
        };
        File.WriteAllBytes(dest,Data(100+calls));
        if(calls==2)switch(mode){
            case "exception":throw new IOException("simulated renderer failure");
            case "hash":return plan.Base;
            case "wrongHash":return new string('b',64);
            case "missing":delta=null;break;
            case "empty":delta.Clear();break;
            case "extra":delta.Add(new Change{Handle="25",After=ShapeFor(4)});break;
            case "noOp":delta[0].After=delta[0].Before;break;
            case "duplicate":delta[1].Handle=delta[0].Handle;break;
            case "wrongHandle":delta[0].Handle="A9";break;
            case "delete":delta[0].After=null;break;
            case "inventOrigin":delta[1].Origin="#13";break;
            case "missingEdit":delta[0].Before=null;break;
            case "touch":File.WriteAllBytes(source,Data(600));break;
            case "otherSheet":File.WriteAllBytes(Path.Combine(stage,Names[3]),Data(601));break;
            case "extraSheet":File.WriteAllBytes(Path.Combine(stage,"unexpected.dwg"),Data(602));break;
            case "masterSaved":File.WriteAllBytes(master.Sheet(Names[4]).FilePath,Data(603));break;
        }
        return Codec.HashFile(dest);
    }
    static string Item(ProjectStamp head,string name){
        return @"{""sheet"":"""+name+@""",""plan"":{""format"":""plotnib/1"",""base"":"""+head.Sheet(name).Sha+
            @""",""title"":""试改局部"",""operations"":[{""op"":""copy"",""handle"":""1A"",""by"":[2,0]},"+
            @"{""op"":""move"",""handle"":""1A"",""by"":[3,0]}]}}";
    }
    static TrialPlan Plan(ProjectStamp head){
        string s=@"{""format"":""plotnib/trial/1"",""project"":"""+head.Id+
            @""",""title"":""调整平剖"",""drawings"":["+Item(head,Names[1])+","+Item(head,"PLAN.DWG")+"]}";
        return TrialPlan.Parse(Encoding.UTF8.GetBytes(s));
    }
    static void Clean(ProjectStamp head){
        Yes(master.Head().Id==head.Id&&head.Sheets.All(s=>s.Matches(master.Sheet(s.Name).EnsureCurrent())),
            "master versions changed");
        Yes(master.Verify(CancellationToken.None).Issues.Count==0,"master history");
    }
    public static void Main(){
        var path=Path.Combine(Path.GetTempPath(),"dt-t-"+Guid.NewGuid().ToString("N").Substring(0,9));
        Yes(!Directory.Exists(path),"fixture already exists");Directory.CreateDirectory(path);
        master=new ProjectStore(path);
        for(int i=0;i<Names.Length;i++)File.WriteAllBytes(master.Sheet(Names[i]).FilePath,Data(i));
        var head=master.Create(Names,"主稿");var plan=Plan(head);
        var raw=master.TrialBaseBytes(head,new[]{"PLAN.DWG",Names[1]});
        var b=Codec.Decode<TrialBaseline>(raw);
        Yes(b.format=="plotnib/trial-base/1"&&b.project==head.Id&&b.code=="p0001"&&
            b.drawings.Select(t=>t.sheet).SequenceEqual(Names.Take(2))&&
            b.drawings.All(t=>t.Hash==head.Sheet(t.sheet).Sha),"base format and canonical names");
        var text=Encoding.UTF8.GetString(raw);
        Yes(!text.Contains(path)&&!text.Contains("主稿")&&!text.Contains("front.dwg")&&
            !text.Contains(head.Sheet(Names[4]).Sha)&&text.Contains("\"base\""),"limited base");
        Reject(()=>master.TrialBaseBytes(head,new string[0]),"no selection");
        Reject(()=>master.TrialBaseBytes(head,new[]{"PLAN.DWG",Names[0]}),"duplicate");
        Reject(()=>master.TrialBaseBytes(head,new[]{"extra.dwg"}),"not in set");
        Reject(()=>master.TrialBaseBytes(head,new[]{"../private.dwg"}),"unsafe member");
        Reject(()=>master.CreateTrial(head,".dt-temp",plan,Render),"reserved stage");
        Reject(()=>master.CreateTrial(head,"..",plan,Render),"bad label");
        Yes(calls==0,"early validation was late");
        string tree=master.CreateTrial(head,"调整一",plan,Render);
        Yes(calls==2&&Directory.Exists(tree)&&master.TreeNames().SequenceEqual(new[]{"调整一"}),"publish once");
        var link=master.Link("调整一");var fork=link.Other;
        Yes(link.Edited==2&&link.Start.Number==1&&link.Tip.Number==2&&link.Tip.Note==plan.Title&&
            link.Tip.Origin==head.Id&&link.Tip.Parent==link.Start.Id,"project versions");
        Yes(fork.Verify(CancellationToken.None).Issues.Count==0,"fork audit");
        var births=new HashSet<string>();
        for(int i=0;i<Names.Length;i++){
            var h=fork.Sheet(Names[i]);var r=h.EnsureCurrent();
            Yes(h.Get(1).Sha256==head.Sheet(h.Name).Sha,"baseline bytes");
            if(i>=2){Yes(r.Number==1&&link.Tip.Sheet(h.Name).Matches(r),"untouched member");continue;}
            var step=Journal.OfVersion(h,r).Steps.Single();
            Yes(r.Number==2&&r.Action=="AI 协作"&&r.Note=="试改局部"&&step.Command=="AI 协作"&&step.Items.Count==2,
                "truthful measured journal");
            var item=step.Items.Single(c=>c.Handle=="24");
            Yes(Change.ValidOrigin(item.Origin)&&births.Add(item.Origin)&&r.Links.Single()=="24:"+item.Origin,
                "new drawing-local identities");
            Yes(step.Items.Single(c=>c.Handle=="1A").Origin==null,"retained existing identity");
        }
        Reject(()=>fork.TrialBaseBytes(fork.Head(),Names),"nested base");
        Reject(()=>fork.CreateTrial(fork.Head(),"nested",Plan(fork.Head()),Render),"nested trial");
        Reject(()=>master.CreateTrial(head,"调整一",plan,Render),"destination occupied");
        Yes(calls==2,"should not run renderer before permission");
        Clean(head);
        foreach(string key in new[]{"exception","hash","wrongHash","missing","empty","extra","noOp","duplicate",
            "wrongHandle","delete","inventOrigin","missingEdit","touch","otherSheet","extraSheet","masterSaved"}){
            calls=0;mode=key;
            Reject(()=>master.CreateTrial(head,key,plan,Render),key);
            Yes(calls==2&&!Directory.Exists(Path.Combine(master.TreeRoot,key))&&
                master.TreeNames().SequenceEqual(new[]{"调整一"}),"incomplete tree from "+key);
            if(key=="masterSaved"){
                var file=master.Sheet(Names[4]).FilePath;
                Yes(File.ReadAllBytes(file).SequenceEqual(Data(603)),"concurrent save overwritten");
                File.WriteAllBytes(file,Data(4));
            }
            Clean(head);
        }
        mode=null;calls=0;
        var dirty=master.Sheet(Names[3]);File.WriteAllBytes(dirty.FilePath,Data(81));
        Reject(()=>master.TrialBaseBytes(head,Names.Take(1)),"untracked save");
        Reject(()=>master.CreateTrial(head,"dirty",plan,Render),"untracked save");
        dirty.Capture("保存","改动",true);
        Reject(()=>master.TrialBaseBytes(head,Names.Take(1)),"uncommitted save");
        Reject(()=>master.CreateTrial(head,"unsubmitted",plan,Render),"newer sheet history");
        var now=master.Commit(head.Id,"用户另有保存");
        Reject(()=>master.TrialBaseBytes(head,Names),"old selected project");
        Reject(()=>master.CreateTrial(head,"old",plan,Render),"old selected project");
        Reject(()=>master.CreateTrial(now,"stale",plan,Render),"stale submitted plan");
        Yes(calls==0,"no rendering before rebase");
        var current=Plan(now);
        master.CreateTrial(now,"调整二",current,Render);
        Yes(calls==2&&master.TreeNames().Length==2&&master.Link("调整二").Anchor.Id==now.Id,"retry from latest");
        Clean(now);
        Console.WriteLine("Trial store: "+count+" checks passed, including 16 fault injections.");
    }
}
