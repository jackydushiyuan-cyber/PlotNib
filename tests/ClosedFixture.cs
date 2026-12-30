// Only for tests/workflows.py. Restore a closed synthetic drawing between
// two independent Core Console runs. Never take a user drawing path.
using System;
using System.IO;
using PlotNib;

public static class ClosedFixture {
    public static void Main(string[] args){
        var root=new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        Codec.Require(root.Parent!=null&&String.Equals(root.Parent.FullName.TrimEnd('\\'),Path.GetTempPath().TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)
            &&root.Name.StartsWith("plotnib-work-",StringComparison.OrdinalIgnoreCase),"Test root expected.");
        Codec.Plain(root.FullName);
        Codec.Require(args.Length==2&&(args[0]=="branches"||args[0]=="births"),"Invalid branch fixture.");
        var dir=Path.Combine(root.FullName,args[0]);Codec.Plain(dir);
        var path=Path.Combine(dir,"model.dwg");Codec.Plain(path);
        Codec.Require(Directory.GetFiles(dir,"*.dwl*").Length==0,"Fixture is still open.");
        using(File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None)){}
        var h=new History(path);var head=h.EnsureCurrent();var target=h.Get(Int32.Parse(args[1]));
        Codec.Require(h.Get(2).Lane=="variant"&&target.Number<head.Number,"Expected synthetic history.");
        var switched=h.Restore(target.Number,head.Id,target.Id,()=>{},()=>{},true);
        Codec.Require(switched.Sha256==target.Sha256&&switched.Source==target.Id&&switched.Lane==target.Lane&&h.EnsureCurrent().Id==switched.Id,"Switch failed.");
    }
}
