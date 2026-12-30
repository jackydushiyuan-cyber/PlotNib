// Closed, disposable five-sheet integration test. No user path is accepted.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using PlotNib;

static class ClosedOffice {
    public static void Main(string[] args){
        var root=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        Codec.Require(root.Parent!=null&&root.Name.StartsWith("dt-office-",StringComparison.Ordinal)&&
            ProjectStore.Same(root.Parent.FullName.TrimEnd('\\'),Path.GetTempPath().TrimEnd('\\')),"Temporary trial expected.");
        Codec.Require(args.Length==1&&(args[0]=="back"||args[0]=="redo"),"Choose back or redo.");
        var store=new ProjectStore(Path.Combine(root.FullName,"team"));
        var first=store.Get(1);var edited=store.Get(2);var head=store.Head();
        var names=new[]{"front.dwg","plan.dwg","roof.dwg","section.dwg","stair.dwg"};
        var back=args[0]=="back";
        Codec.Require(first.Origin==null&&first.Sheets.Select(s=>s.Name).SequenceEqual(names)&&
            first.Sheets.All(s=>Codec.HashFile(Path.Combine(root.FullName,"seed",s.Name))==s.Sha)&&
            edited.Note=="office-integration"&&head.Number==(back?2:3)&&(back||head.Restored==first.Id)&&
            !store.Pending&&Directory.GetFiles(store.DirectoryPath,"*.dwl*").Length==0,"Expected five independent, closed test drawings.");
        var target=back?first:edited;
        Codec.Require(store.RestoreNames(head,target).Length==5,"Each test sheet must have a change.");
        var done=store.Restore(head,target);
        Codec.Require(done.Number==head.Number+1&&done.Parent==head.Id&&done.Restored==target.Id&&!store.Pending&&
            target.Sheets.All(s=>Codec.HashFile(store.Sheet(s.Name).FilePath)==s.Sha)&&
            store.Verify(CancellationToken.None).Issues.Count==0,"Wrong contents after restore.");
        Console.WriteLine("PASS "+args[0]+" "+done.Code);
    }
}
