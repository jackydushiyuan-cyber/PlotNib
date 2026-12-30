// Test-only adapter for synthetic CLI baselines. Do not use it to verify real projects.
using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using PlotNib;

public static class Probe {
    [DataContract] sealed class Fixture {
        [DataMember] public string project {get;set;}
        [DataMember] public Entry[] drawings {get;set;}
    }
    [DataContract] sealed class Entry {
        [DataMember] public string sheet {get;set;}
        [DataMember(Name="base")] public string sha {get;set;}
    }
    [DataContract] sealed class Batch {
        [DataMember] public string Project,Title;
        [DataMember] public Drawing[] Items;
    }
    [DataContract] sealed class Drawing {
        [DataMember] public string Sheet;
        [DataMember] public Proposal Plan;
    }
    public static int Main(string[] args){
        if(args.Length!=2)return 1;
        var fixture=Codec.Decode<Fixture>(File.ReadAllBytes(args[0]));
        var head=new ProjectStamp{Number=1,Id=fixture.project,
            Sheets=fixture.drawings.Select(e=>new SheetRef{Name=e.sheet,Sha=e.sha}).ToArray()};
        TrialPlan plan;
        try{
            plan=TrialPlan.Read(args[1]);
            plan.Check(head);
        }catch(InvalidDataException){
            Console.Error.WriteLine("REJECTED");
            return 2;
        }
        var output=Codec.Encode(new Batch{Project=plan.Project,Title=plan.Title,
            Items=plan.Items.Select(i=>new Drawing{Sheet=i.Sheet,Plan=i.Plan}).ToArray()});
        using(var stdout=Console.OpenStandardOutput())stdout.Write(output,0,output.Length);
        return 0;
    }
}
