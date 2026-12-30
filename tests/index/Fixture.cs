// Only creates a fresh fixture tree beside the newly compiled test executable.
using System;
using System.IO;
using System.Text;
using PlotNib;

static class IndexFixture {
    const string Plan="01 首层平面.dwg",Front="03 主入口立面.dwg",Private="private-note-never-index";
    static void Draw(ProjectStore p,string name,int seed){
        var raw=new byte[4096];
        new Random(seed).NextBytes(raw);
        Encoding.ASCII.GetBytes("AC1032").CopyTo(raw,0);
        File.WriteAllBytes(p.Sheet(name).FilePath,raw);
    }
    static ObjectLinkRecord Add(ProjectStore p,string a,string b,string old=null){
        var s=p.ObjectLinks();
        return p.ConfirmObjectLink(s.Project.Id,s.HeadId,Plan,s.Project.Sheet(Plan).Sha,a,
            Front,s.Project.Sheet(Front).Sha,b,Private,"private-context-never-index",old);
    }
    static void Revoke(ProjectStore p,string id){
        var s=p.ObjectLinks();
        p.RevokeObjectLink(s.Project.Id,s.HeadId,id,Private);
    }
    public static void Main(){
        var dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Owner");
        Codec.Require(!Directory.Exists(dir),"Fresh fixture required.");
        Directory.CreateDirectory(dir);
        var p=new ProjectStore(dir);
        Draw(p,Plan,1);Draw(p,Front,2);
        var start=p.Create(new[]{Plan,Front},Private);
        var first=Add(p,"A1","B1");
        var second=Add(p,"B1","A1");
        var child=new ProjectStore(p.Checkout(start,"Child",true));
        Revoke(child,first.Id);Add(child,"B2","A2",second.Id);
        var dirty=new ProjectStore(p.Checkout(start,"Dirty",true));
        Draw(dirty,Plan,3);dirty.Sheet(Plan).Capture("保存",Private,true);
        dirty.Sheet(Front).Pause();
        Add(p,"A3","B3",first.Id);Revoke(p,second.Id);
        p.Checkout(start,"Reconfirmed",true);
        Draw(p,Plan,4);p.Sheet(Plan).Capture("保存",Private,true);
        p.Sheet(Front).Capture("保存",Private,true);
        var changed=p.Commit(start.Id,Private);
        p.Checkout(changed,"Skipped",true);
        p.Checkout(start,"Historical",true);
        p.Restore(changed,start);
    }
}
