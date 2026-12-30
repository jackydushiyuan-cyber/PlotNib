// Test session snapshots, measurement provenance, reconfirmation and interruption.
// Only temporary header fixtures are used in this executable. For DWGs see window_host.py.
using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using PlotNib;

static class WindowReviewTests {
    const string P="01.dwg",F="03.dwg",Other="05.dwg";
    static string root;
    static int count;
    static void Check(bool good,string name){
        if(!good)throw new Exception(name);
        count++;
    }
    static void Refuse(Action action,string name){
        try{action();}catch(InvalidDataException){count++;return;}
        throw new Exception("Unexpected acceptance "+name);
    }
    static byte[] Bytes(int key){
        var data=new byte[4096];new Random(key).NextBytes(data);
        Encoding.ASCII.GetBytes("AC1032").CopyTo(data,0);data[6]=(byte)key;return data;
    }
    static ProjectStore Init(string id){
        var path=Path.Combine(root,id);
        Check(!Directory.Exists(path),"fresh path");
        Directory.CreateDirectory(path);
        var p=new ProjectStore(path);
        File.WriteAllBytes(p.Sheet(P).FilePath,Bytes(1));
        File.WriteAllBytes(p.Sheet(F).FilePath,Bytes(2));
        File.WriteAllBytes(p.Sheet(Other).FilePath,Bytes(3));
        p.Create(new[]{P,F,Other},"base");
        return p;
    }
    static WindowInput Item(string h,int x,int width,int y,bool plan){
        return new WindowInput{Handle=h,Kind="INSERT",Name=plan?"C1":"C1_E",ViewHint=plan?"plan":"front",Reason="",
            X1=x,X2=x+width,Y1=y,Y2=y,Divisions=new[]{.5},Usable=true,Mirrored=false,Proxy=false,Layer="A-WIN"};
    }
    static List<WindowInput> Read(string file){
        int code=File.ReadAllBytes(file)[6];
        bool plan=code%2==1;
        int offset=plan?0:10000,y=plan?1600:900;
        var a=Item(code==7?"BC":plan?"A1":"B2",1500+offset,code==5?1800:code==6?1700:1500,y,plan);
        var b=Item(plan?"CA":"CB",4500+offset,1500,plan?0:y,plan);
        if(code==8)a.Divisions=null;
        if(code==9)a.Mirrored=true;
        return new List<WindowInput>{a,b};
    }
    static void Save(ProjectStore p,string sheet,int code){
        var h=p.Sheet(sheet);File.WriteAllBytes(h.FilePath,Bytes(code));h.Capture("保存","changed",false);
    }
    static WindowRegistration Setup(){return WindowRegistration.Setup("南立面","0,0,0|5000,1600,0","10000,900,0");}
    static WindowReviewSession Open(ProjectStore p){return new WindowReviewSession(p,p.Head().Id,Read);}
    static ObjectLinkRecord Add(ProjectStore p){return Open(p).Confirm(P,F,"A1","B2",Setup(),"first");}
    static WindowRow Single(ProjectStore p){return Open(p).Audit().Rows.Single();}
    static void CheckProject(ProjectStore p){
        var report=p.Verify(CancellationToken.None);
        Check(report.Issues.Count==0,"project verification "+report.Summary());
        Check(report.ActiveLinks==p.ObjectLinks().Active.Length,"active link count");
        Check(report.LinkEvents==p.ObjectLinks().Log.Length,"local event count");
    }
    static void Evidence(){
        var p=Init("measures");var basis=p.Head();int reads=0;
        var files=new List<string>();
        var s=new WindowReviewSession(p,basis.Id,path=>{
            Check(File.Exists(path)&&!path.Equals(p.Sheet(P).FilePath),"isolated reader");
            reads++;files.Add(path);return Read(path);
        });
        Refuse(()=>s.Preview(P,P,Setup()),"self-pair");
        var preview=s.Preview(P,F,Setup());
        Check(preview.Count("exact")==2&&preview.Rows.Count==2&&preview.Sheets.Count==2,"suggestions");
        Check(files.All(f=>!File.Exists(f)),"remove only the exported observations");
        Check(s.Preview(P,F,Setup()).Count("exact")==2&&reads==2,"load a sheet once per review");
        Check(s.State.HeadId==""&&p.ObjectLinks().Log.Length==0,"preview is not confirmation");
        var a=Setup();a.Plan=new WindowMeasure{Left=1000,Right=1001,Divisions=new double[0]};
        var entry=s.Confirm(P,F,"A1","B2",a,"initial");
        var reg=WindowRegistration.Read(entry.Context);
        Check(reg.PlanAxis.X==0&&reg.PlanAxis.Y==1600&&reg.Plan.Left==1500&&reg.Plan.Width==1500,"remeasured with normalized baseline");
        Check(!reg.Multiple&&reg.Plan.Divisions.Length==1,"store individual window only");
        Check(Single(p).Status=="current"&&Single(p).Stale==false,"current pair");
        Refuse(()=>s.Confirm(P,F,"CA","CB",a,"stale session"),"stale token");
        Refuse(()=>Open(p).Confirm(P,F,"AA","CB",a,"absent"),"missing endpoint");
        Refuse(()=>Open(p).Confirm(F,P,"B2","A1",WindowRegistration.Setup("L1","10000,900,0","0,1600,0"),"reverse"),"wrong role");
        var before=Open(p);
        Save(p,Other,4);var changed=p.Commit(basis.Id,"unrelated sheet");
        Refuse(()=>before.Audit(),"expired project");
        Check(Single(p).Status=="current","unrelated sheet not stale");
        Save(p,P,5);
        var pending=Single(p);
        Check(pending.Status=="recheck"&&pending.Stale&&pending.Plan.Width==1500,"pending is not the committed shape");
        Refuse(()=>Open(p).Preview(P,F,Setup()),"pending version preview");
        var one=p.Commit(changed.Id,"plan changed");
        var row=Single(p);
        Check(row.Status=="drift"&&row.Plan.Width==1800&&row.OldPlan.Width==1500&&row.Stale,"one-sided change");
        Save(p,F,6);var both=p.Commit(one.Id,"conflict");
        row=Single(p);
        Check(row.Status=="conflict"&&row.Front.Width==1700&&row.Stale,"two-sided change");
        var restored=p.Restore(both,basis);
        Check(restored.Id!=basis.Id&&Single(p).Status=="current","rollback revalidates original evidence");
        Save(p,F,8);var partial=p.Commit(restored.Id,"unknown");
        row=Single(p);
        Check(row.Status=="recheck"&&row.Front.Divisions==null&&row.Reason.Contains("分格待核"),"unknown is not zero");
        Save(p,P,9);p.Commit(partial.Id,"mirror");
        Check(Single(p).Status=="unsupported","mirrored observation never current");
        Refuse(()=>Open(p).Confirm(P,F,"A1","B2",Setup(),"mirror",entry.Id),"new observation not usable");
        CheckProject(p);
    }
    static void Replacement(){
        var p=Init("replacement");
        var baseEntry=Add(p);
        var second=Open(p).Confirm(P,F,"CA","CB",Setup(),"other");
        Save(p,P,7);p.Commit(p.Head().Id,"same geometry new handle");
        var rows=Open(p).Audit().Rows;
        Check(rows.Single(x=>x.Link==baseEntry.Id).Status=="missing","same-location rebuild is not identity");
        Check(Open(p).Preview(P,F,Setup()).Count("exact")==2,"rebuilt instance only a candidate");
        Refuse(()=>Open(p).Confirm(P,F,"BC","B2",Setup(),"silent"),"no silent replacement");
        Refuse(()=>Open(p).Confirm(P,F,"BC","CB",Setup(),"used",baseEntry.Id),"endpoint is occupied");
        Refuse(()=>Open(p).Confirm(P,F,"BC","B2",Setup(),"bad",new string('b',64)),"target missing");
        var head=p.Head();
        Refuse(()=>p.ConfirmObjectLink(head.Id,second.Id,P,head.Sheet(P).Sha,"BC",Other,head.Sheet(Other).Sha,"B2",
            "wrong pair","different",baseEntry.Id),"cannot switch one of the sheets");
        Check(p.ObjectLinks().HeadId==second.Id&&p.ObjectLinks().Active.Length==2,"invalid replacement unchanged");
        var done=Open(p).Confirm(P,F,"BC","B2",Setup(),"relinked",baseEntry.Id);
        Check(done.Number==3&&done.Parent==second.Id&&done.Target==baseEntry.Id&&done.Action=="重新确认","one event replacement");
        Check(p.ObjectLinks().Active.Length==2&&p.ObjectLinks().Active.All(x=>x.Record.Id!=baseEntry.Id),"removed obsolete binding only");
        Refuse(()=>Open(p).Revoke(baseEntry.Id,"already replaced"),"expired relation");
        var session=Open(p);
        var row=session.Audit().Rows.Single(x=>x.Link==done.Id);
        Check(!row.Stale&&row.Status=="current"&&row.PlanHandle=="BC","replacement evidence usable");
        var branch=new ProjectStore(p.Checkout(head,"T",true));
        var inherited=branch.ObjectLinks();
        Check(inherited.Active.Length==1&&inherited.Active[0].Inherited&&inherited.Active[0].Record.Target==baseEntry.Id,"inherited replacement, skipped stale");
        var local=Open(branch).Confirm(P,F,"BC","B2",Setup(),"explicit local confirmation",done.Id);
        Check(local.Number==1&&Single(branch).Link==local.Id&&!Single(branch).Inherited,"branch first event replaces its inherited association");
        Check(p.ObjectLinks().HeadId==done.Id&&p.ObjectLinks().Active.Length==2,"branch never changes parent");
        CheckProject(branch);
        Open(branch).Revoke(local.Id,"undo branch binding");
        Check(branch.ObjectLinks().Active.Length==0,"local removal cannot resurrect inherited confirmation");
        CheckProject(branch);CheckProject(p);
    }
    static void Interrupt(string boundary){
        var p=Init(boundary);var initial=Add(p);
        bool hit=false;
        p.ObjectLinkBoundary=name=>{if(name==boundary){hit=true;throw new InvalidDataException("simulated boundary");}};
        Refuse(()=>Open(p).Confirm(P,F,"CA","CB",Setup(),"replace",initial.Id),"simulated publication interruption");
        var reopened=new ProjectStore(p.DirectoryPath);
        var active=reopened.ObjectLinks().Active.Single();
        bool published=boundary=="published";
        Check(hit&&active.Record.PlanHandle==(published?"CA":"A1"),"exactly one endpoint pair after interruption");
        Check(reopened.ObjectLinks().Log.Length==(published?2:1),"interruption keeps the published log");
        CheckProject(reopened);
        var current=Open(reopened).Confirm(P,F,"A1","B2",Setup(),"retry",active.Record.Id);
        Check(Single(reopened).Link==current.Id,"subsequent confirmation succeeds");
        CheckProject(reopened);
    }
    static void InvalidReaders(){
        var p=Init("invalid");
        string tmp="";
        var d=new WindowReviewSession(p,p.Head().Id,path=>{tmp=path;var items=Read(path);items[1].Handle=items[0].Handle.ToLowerInvariant();return items;});
        Refuse(()=>d.Load(P),"duplicate identifiers");
        Check(!File.Exists(tmp),"failed verification cleaned up own export");
        var e=new WindowReviewSession(p,p.Head().Id,path=>{tmp=path;throw new InvalidDataException("not CAD");});
        Refuse(()=>e.Load(F),"reader failure");
        Check(!File.Exists(tmp)&&p.ObjectLinks().Log.Length==0,"failure leaves no event or export");
    }
    static void Limits(){
        foreach(double right in new[]{1500.018,1499.991,1500.009}){
            var p=Item("A",0,1500,0,true);var f=Item("B",0,1500,0,false);f.X1=.009;f.X2=right;
            var a=WindowRegistration.Setup("L1","0,0,0","0,0,0");
            var v=WindowReviewModel.Suggest(P,F,a,new[]{p},new[]{f},new List<string>()).Single();
            a.Plan=a.MeasurePlan(p);a.Front=a.MeasureFront(f);
            var linked=WindowReviewModel.Compare(a,p,f,false);
            bool same=right==1500.009;
            Check(v.Status==(same?"exact":"review"),"candidate takes width and both edges into account");
            Check(linked.Status==(same?"current":"drift"),"same geometric tolerance for linked pair");
        }
        var one=Item("A",0,1500,0,true);var two=Item("B",0,1500,0,false);
        var old=WindowRegistration.Setup("L1","0,0,0","0,0,0");
        old.Plan=old.MeasurePlan(one);old.Front=old.MeasureFront(two);old.Plan.Divisions=null;
        Check(WindowReviewModel.Compare(old,one,two,false).Status=="boundary","unknown historical divisions prevent silent approval");
        one.Divisions=new[]{.3};two.Divisions=new[]{.7};
        Check(WindowReviewModel.Compare(old,one,two,false).Status=="drift","unknown baseline cannot hide known present mismatch");
    }
    public static int Main(){
        try{
            root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"win-"+Guid.NewGuid().ToString("N").Substring(0,8));
            Console.WriteLine("Independent window sessions "+root);
            Limits();Evidence();Replacement();Interrupt("prepared");Interrupt("published");InvalidReaders();
            Console.WriteLine("PASS "+count+" window session checks");return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
