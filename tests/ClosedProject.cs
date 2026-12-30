// A helper for tests/projects.py. Only the five closed, generated files in
// the temporary test directory are eligible. This helper accepts no file path.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using PlotNib;
public static class ClosedProject {
    public static void Main(string[] args){
        var root=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        Codec.Require(root.Parent!=null&&String.Equals(root.Parent.FullName.TrimEnd('\\'),Path.GetTempPath().TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)
            &&root.Name.StartsWith("dt-set-",StringComparison.OrdinalIgnoreCase),"Test root expected.");
        Codec.Require(args.Length==1&&(args[0]=="rewind"||args[0]=="redo"),"Expected recovery test phase.");
        var project=new ProjectStore(Path.Combine(root.FullName,"team"));
        var names=Enumerable.Range(1,5).Select(n=>"A0"+n+".dwg").ToArray();
        var first=project.Get(1);var edited=project.Get(6);var head=project.Head();
        bool rewind=args[0]=="rewind";
        Codec.Require(first.Sheets.Select(s=>s.Name).SequenceEqual(names)&&first.Origin==null&&
            first.Sheets.All(s=>s.Sha==Codec.HashFile(Path.Combine(root.FullName,"blank","source.dwg")))&&
            edited.Note=="received move"&&head.Number==(rewind?6:7)&&(rewind||head.Restored==first.Id),
            "Unexpected fixture contents.");
        Codec.Require(Directory.GetFiles(project.DirectoryPath,"*.dwl*").Length==0&&!project.Pending,"Closed fixtures only.");
        var target=rewind?first:edited;
        Codec.Require(project.RestoreNames(head,target).SequenceEqual(names.Take(3)),"Three changed drawings expected.");
        var next=project.Restore(head,target);
        Codec.Require(next.Number==head.Number+1&&next.Restored==target.Id&&next.Parent==head.Id&&
            target.Sheets.All(s=>Codec.HashFile(project.Sheet(s.Name).FilePath)==s.Sha)&&!project.Pending&&
            project.Verify(CancellationToken.None).Issues.Count==0,"Restore did not verify.");
    }
}
