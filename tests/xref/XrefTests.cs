using System;
using System.IO;
using System.Collections.Generic;
using PlotNib;

// Run outside AutoCAD. These are dummy byte strings, not loadable drawings.
static class XrefTests {
    static int checks;
    static void Check(bool condition,string what){
        if(!condition)throw new Exception(what);
        checks++;
    }
    static string host,leaf;
    static long budget;
    static string Read(string path){
        string note;
        var hash=XrefDisk.Fingerprint(host,path,Path.Combine(Path.GetDirectoryName(host),path),ref budget,out note);
        if(hash==null)Check(!String.IsNullOrEmpty(note),"missing reason");
        return hash;
    }
    static XrefAudit Graph(bool overlay){
        var result=new XrefAudit(host);
        result.Items.Add(new XrefAudit.Entry{Key="A",Name="middle",Mode="附着",Status="Resolved",Path="middle.dwg",Source=Path.Combine(Path.GetDirectoryName(host),"middle.dwg"),Parents={0}});
        result.Items.Add(new XrefAudit.Entry{Key="B",Name="leaf",Mode=overlay?"叠加":"附着",Status="Resolved",Path=@"参照 A\leaf.dwg",Source=leaf,Parents={1}});
        return result;
    }
    static string Report(XrefAudit current,XrefAudit first){
        var lines=new List<string>();current.Report(first,lines.Add);
        return String.Join("\n",lines);
    }
    public static void Main(string[] args){
        string root=args[0];
        host=Path.Combine(root,"root.dwg");leaf=Path.Combine(root,@"参照 A\leaf.dwg");
        Check(XrefDisk.Relative("./参照 A/leaf.dwg")==@"参照 A\leaf.dwg","normalize");
        foreach(string path in new[]{null,"","..","../bad.dwg","a/../bad.dwg",".plotnib/log.dwg","NUL.dwg","com¹.dwg","aux .x.dwg",
            "a//b.dwg","a /b.dwg","bad.dwg ","test.txt","a.dwg:hidden.dwg","file:\\bad.dwg",@"C:bad.dwg",@"Z:\bad.dwg",@"\bad.dwg",
            @"\\not-a-server\not-a-share\bad.dwg",@"\\?\C:\bad.dwg",@"\\.\pipe\a.dwg","a\nb.dwg","a~1/b.dwg",new string('a',242)+".dwg"})
            Check(XrefDisk.Relative(path)==null,"accepted "+path);
        Check(XrefDisk.Candidate(host,"leaf.dwg",leaf)==null,"CAD search path mismatch");
        Check(XrefDisk.Candidate(host,"root.dwg",host)==null,"self");
        Check(XrefDisk.Candidate(@"\\server\share\root.dwg","leaf.dwg",@"\\server\share\leaf.dwg")==null,"UNC host");
        Check(XrefDisk.Candidate(@"C:\root.dwg","leaf.dwg",@"C:\leaf.dwg")==null,"drive root is not a project folder");
        Check(XrefDisk.Candidate(@"C:\a\root.dwg","leaf.dwg",@"C:\ab\leaf.dwg")==null,"sibling directory");
        budget=XrefDisk.MaxTotal;
        Check(Read(@"参照 A\leaf.dwg")=="ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad","SHA-256");
        Check(budget==XrefDisk.MaxTotal-3,"charged length");
        if(Boolean.Parse(args[1]))Check(Read(@"linked\other.dwg")==null,"followed junction");
        Check(Read("hard.dwg")==null,"read hard link");
        Check(Read("missing.dwg")==null,"read missing file");
        using(var file=new FileStream(leaf,FileMode.Open,FileAccess.Write,FileShare.ReadWrite))
            Check(Read(@"参照 A\leaf.dwg")==null,"read with concurrent writer");
        using(var large=new FileStream(Path.Combine(root,"large.dwg"),FileMode.CreateNew,FileAccess.Write))large.SetLength(XrefDisk.MaxFile+1);
        Check(Read("large.dwg")==null,"exceeded single file limit");
        budget=2;
        Check(Read(@"参照 A\leaf.dwg")==null&&budget==2,"exceeded total budget");
        var first=Graph(false);
        Check(Report(first,null).Contains("fingerprinted=2 unchecked=0"),"first snapshot");
        Check(Report(Graph(false),first).Contains("changed=0"),"unchanged");
        Check(Report(Graph(true),first).Contains("关系/路径/状态变更"),"overlay changed");
        var more=Graph(false);more.Items[1].Parents.Add(0);
        Check(Report(more,first).Contains("changed=1"),"parent added");
        var sorted=Graph(false);sorted.Items[1].Parents.Insert(0,0);
        Check(Report(sorted,more).Contains("changed=0"),"parent order should not matter");
        var blocked=Graph(false);blocked.Items[1].Source=@"Z:\elsewhere\leaf.dwg";
        Check(Report(blocked,first).Contains("unchecked=1"),"unconfirmed source must not hash matching relative path");
        Check(Report(Graph(false),blocked).Contains("基线无指纹"),"unavailable baseline is not equality");
        File.WriteAllText(leaf,"def");
        for(int i=0;i<2;i++){
            var text=Report(Graph(false),first);
            Check(text.Contains("changed=1")&&text.Contains("磁盘指纹变更")&&text.Contains("#2 parent=#1"),"nested change not sticky");
        }
        var missing=Graph(false);missing.Items[1].Status="FileNotFound";
        Check(Report(missing,first).Contains("missing=1 fingerprinted=1 unchecked=1"),"probed stale path");
        var stale=Graph(false);stale.Items[1].Status="Unreferenced";stale.Items[1].Name="a\nb";
        var message=Report(stale,first);
        Check(message.Contains("unchecked=1")&&!message.Contains("a\nb")&&!message.Contains(root),"stale or unsafe output");
        var removed=Graph(false);removed.Items.RemoveAt(1);
        Check(Report(removed,first).Contains("absent=1"),"removed");
        Check(Report(Graph(false),removed).Contains("added=1"),"added node");
        removed.Partial=true;
        Check(Report(removed,first).Contains("absent=?"),"incomplete graph");
        Console.WriteLine("Xref checks passed: "+checks);
    }
}
