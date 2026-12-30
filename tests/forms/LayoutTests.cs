// Standalone STA. No CAD assemblies, keyboard/mouse input or visible forms.
using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using PlotNib;
using Stub=Autodesk.AutoCAD.ApplicationServices.Application;

namespace Autodesk.AutoCAD.ApplicationServices {
    // Only the host boundary is substituted. Setup and Choose are real WinForms.
    internal static class Application {
        internal static Func<Form,DialogResult> Next;
        internal static DialogResult ShowModalDialog(Form f){
            var run=Next;Next=null;
            if(run==null||f.Visible)throw new InvalidOperationException("Unexpected form.");
            f.Shown+=(s,e)=>{throw new InvalidOperationException("A form became visible.");};
            LayoutTests.Realize(f);
            var result=run(f);
            var button=LayoutTests.Descendants(f).OfType<Button>().Single(b=>b.DialogResult==result);
            if(f.Visible||!button.Enabled||result==DialogResult.Cancel&&f.CancelButton!=button)
                throw new InvalidOperationException("Invalid simulated dialog response.");
            return result;
        }
    }
}

internal static class LayoutTests {
    static int tests,failures;
    static string output;
    static readonly string Plan="01 "+new string('平',75)+"&首层平面图.dwg";
    static readonly string Front="03 "+new string('立',75)+"&南立面图.dwg";
    const string Scope="一层南立面 A 轴";
    static void Check(bool valid,string name){
        tests++;if(!valid)failures++;
        Console.WriteLine((valid?"OK ":"FAILED ")+name);
    }
    internal static IEnumerable<Control> Descendants(Control c){
        foreach(Control child in c.Controls){
            yield return child;
            foreach(var item in Descendants(child))yield return item;
        }
    }
    internal static void Realize(Control c){
        // Accessing Handle creates this process's hidden controls. No Show,
        // ShowDialog, SendKeys, focus changes or desktop capture.
        if(c.Handle==IntPtr.Zero)throw new Exception("Missing control handle.");
        foreach(Control child in c.Controls)Realize(child);
        c.PerformLayout();
    }
    static Button Accept(Form f){return Descendants(f).OfType<Button>().Single(b=>b.DialogResult==DialogResult.OK);}
    static void Until(Func<bool> condition){
        var t=Stopwatch.StartNew();
        while(!condition()){
            if(t.ElapsedMilliseconds>3000)throw new TimeoutException("Expected the production debounce timer.");
            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(10);
        }
    }
    static void Inspect(Form f,string key){
        Realize(f);
        var controls=Descendants(f).ToArray();
        var lists=controls.OfType<ListBox>().ToArray();
        var buttons=controls.OfType<Button>().ToArray();
        Console.WriteLine("{0} client={1} lists={2}",key,f.ClientSize,
            String.Join(", ",lists.Select(b=>b.ClientSize.Width+"x"+b.ClientSize.Height+" line="+b.ItemHeight)));
        Check(!f.Visible&&!f.ShowInTaskbar&&buttons.Length==2&&controls.All(c=>!c.Visible),key+" stays hidden");
        var outside=controls.Where(c=>!c.Parent.ClientRectangle.Contains(c.Bounds)||c.Width<=0||c.Height<=0);
        Check(!outside.Any(),key+" controls within parent "+String.Join(", ",outside.Select(c=>c.GetType().Name+" "+c.Bounds)));
        Check(controls.All(c=>c.Parent.Controls.Cast<Control>().All(v=>v==c||!v.Bounds.IntersectsWith(c.Bounds))),key+" no overlapping siblings");
        Check(buttons.All(b=>b.GetPreferredSize(Size.Empty).Width<=b.Width&&b.GetPreferredSize(Size.Empty).Height<=b.Height),key+" buttons fit");
        Check(lists.Length>0&&lists.All(b=>b.ClientSize.Height>=b.ItemHeight),key+" at least one full candidate line");
        if(output!=null){
            using(var image=new Bitmap(f.Width,f.Height)){
                f.DrawToBitmap(image,new Rectangle(Point.Empty,f.Size));
                image.Save(Path.Combine(output,key+".png"),ImageFormat.Png);
            }
        }
    }
    static void Sizes(Form f,string key){
        var size=f.Size;
        Inspect(f,key);
        f.Size=f.MinimumSize;
        Inspect(f,key+"-min");
        f.Size=size;
    }
    static WindowInput Window(string handle,double x,double y,double width=1500){
        bool plan=handle[0]=='A';
        return new WindowInput{Handle=handle,Name="C1 "+new string('窗',52),Layer="A-Window-"+new string('窗',24),
            ViewHint=plan?"plan":"front",Kind="INSERT",Reason=null,Usable=true,Proxy=false,Mirrored=false,
            X1=x,X2=x+width,Y1=y,Y2=y,Divisions=new[]{.5}};
    }
    static WindowRegistration Setup(List<WindowInput> p,List<WindowInput> f){
        Stub.Next=form=>{
            var all=Descendants(form).ToArray();
            var scope=all.OfType<TextBox>().Single();
            var plan=all.OfType<ComboBox>().Single(c=>c.MaxLength>100);
            var front=all.OfType<ComboBox>().Single(c=>c!=plan);
            var ok=Accept(form);
            Check(!ok.Enabled&&scope.Text==""&&plan.Text==""&&front.Text=="","no guessed scope or axes");
            Check(all.OfType<Label>().Count(l=>l.Text.Contains(".dwg")&&l.AutoEllipsis&&!l.UseMnemonic)==2,
                "long drawing names and ampersands");
            Check(all.OfType<ListBox>().All(b=>b.HorizontalScrollbar&&b.Items.Count>0),"catalogues scroll for long object names");
            Check(plan.Items.Contains("0,1600,0")&&front.Items.Contains("0,900,0"),"suggested rows belong to their drawing");
            scope.Text=Scope;plan.Text="0,0,0";front.Text="0,900,0";
            Until(()=>ok.Enabled);
            Check(all.OfType<Label>().Any(l=>l.Text.Contains("平面 3 项")),"three windows on initial baseline");
            plan.Text="0,0,0|0,1600,90";
            Check(!ok.Enabled,"editing immediately invalidates the prior preview");
            Until(()=>all.OfType<Label>().Any(l=>l.Text.Contains("平行且同向")));
            Check(!ok.Enabled,"nonparallel baselines rejected");
            plan.Text="0,0,0|0,1600,0";Until(()=>ok.Enabled);
            Check(all.OfType<Label>().Any(l=>l.Text.Contains("平面 4 项")),"multiple parallel rows refresh preview");
            Sizes(form,"setup");
            return DialogResult.OK;
        };
        var selected=WindowUI.Setup(Plan,Front,p,f,null);
        Check(selected!=null&&selected.Multiple&&selected.MeasurePlan(p.Last())!=null,"confirmed multi-row setup");
        var prior=WindowRegistration.Setup(Scope,"0.123456789,1600,0","0,900,0");
        Stub.Next=form=>{
            var axis=Descendants(form).OfType<ComboBox>().Single(c=>c.MaxLength>100);
            Check(axis.Text=="0.123456789,1600,0"&&Accept(form).Enabled,"reopen retains precise origin");
            axis.Text="0,0,0";Until(()=>Accept(form).Enabled);
            return DialogResult.Cancel;
        };
        Check(WindowUI.Setup(Plan,Front,p,f,prior)==null&&prior.PlanAxis.Y==1600,"cancel leaves original registration alone");
        Stub.Next=form=>{
            Descendants(form).OfType<ComboBox>().Single(c=>c.MaxLength>100).Text="0,0,0";
            Until(()=>Accept(form).Enabled);
            return DialogResult.OK;
        };
        var changed=WindowUI.Setup(Plan,Front,p,f,prior);
        Check(changed.PlanAxis.Y==0&&prior.PlanAxis.Y==1600,"accept returns separate replacement baseline");
        return selected;
    }
    static void Choose(List<WindowInput> p,List<WindowInput> f,WindowRegistration reg){
        var r=new WindowReviewReport{Code="p0007"};
        r.Rows=WindowReviewModel.Suggest(Plan,Front,reg,p,f,r.Warnings);
        var exact=r.Rows.FindIndex(x=>x.Status=="exact"&&x.PlanHandle=="A1");
        var single=r.Rows.FindIndex(x=>x.PlanHandle=="A3"&&x.FrontHandle==null);
        Check(exact>=0&&single>=0,"production matcher returned a unique pair and an unmatched row");
        Stub.Next=form=>{
            var list=Descendants(form).OfType<ListBox>().Single();
            var ok=Accept(form);
            var picks=Descendants(form).OfType<ComboBox>().OrderBy(c=>c.Top).ToArray();
            Check(!ok.Enabled&&picks.All(c=>c.SelectedIndex==-1),"no pair selected by default");
            list.SelectedIndex=exact;
            Check(ok.Enabled&&picks[0].Text.StartsWith("#A1")&&picks[1].Text.StartsWith("#B1"),"suggestion selects the two correct handles");
            Check(Descendants(form).OfType<Label>().Any(l=>l.ForeColor==WorkUI.Sea&&l.Text.Contains("吻合")),"unique match identified");
            list.SelectedIndex=single;
            Check(!ok.Enabled&&picks[1].SelectedIndex==-1,"one-sided row clears previous partner");
            list.SelectedIndex=exact;
            picks[1].SelectedIndex=1;
            Check(ok.Enabled&&Descendants(form).OfType<Label>().Any(l=>l.ForeColor==Color.Maroon&&l.Text.Contains("100 mm")),
                "manual override identifies discrepancy");
            Check(list.SelectedIndex==-1,"manual selection does not highlight a different suggested pair");
            list.SelectedIndex=exact;
            Check(ok.Enabled&&picks[1].Text.StartsWith("#B1"),"reselecting the same suggestion restores its partner");
            picks[1].SelectedIndex=1;
            Sizes(form,"choose");
            Check(picks[0].Text.StartsWith("#A1")&&picks[1].Text.StartsWith("#B2"),"selected labels survive resizing");
            return DialogResult.OK;
        };
        var pair=WindowUI.Choose(r,p,f,reg);
        Check(pair.SequenceEqual(new[]{"A1","B2"}),"manual handles returned in plan/front order");
        Stub.Next=form=>{
            Descendants(form).OfType<ListBox>().Single().SelectedIndex=exact;
            return DialogResult.Cancel;
        };
        Check(WindowUI.Choose(r,p,f,reg)==null,"cancel discards selected pair");
        var side=Window("B4",0,900);side.Divisions=null;
        var boundary=new WindowReviewReport{Code="p0008"};
        var only=new List<WindowInput>{p[0]};var edge=new List<WindowInput>{side};
        boundary.Rows=WindowReviewModel.Suggest(Plan,Front,reg,only,edge,boundary.Warnings);
        Stub.Next=form=>{
            Descendants(form).OfType<ListBox>().Single().SelectedIndex=0;
            Check(boundary.Rows.Single().Status=="boundary"&&Accept(form).Enabled&&
                Descendants(form).OfType<Label>().Any(l=>l.ForeColor==Color.Maroon),"unknown divisions do not imply exact geometry");
            return DialogResult.Cancel;
        };
        Check(WindowUI.Choose(boundary,only,edge,reg)==null,"boundary review remains cancellable");
        bool rejected=false;
        try{WindowUI.Choose(r,p,new WindowInput[0],reg);}catch(InvalidDataException){rejected=true;}
        Check(rejected&&Stub.Next==null,"empty partner list stops before dialog");
    }
    [STAThread]
    public static int Main(string[] args){
        try{
            System.Windows.Forms.Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            System.Windows.Forms.Application.EnableVisualStyles();
            if(args.SequenceEqual(new[]{"--render"})){
                output=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"frames-"+Guid.NewGuid().ToString("N").Substring(0,8));
                Directory.CreateDirectory(output);
                Console.WriteLine("Synthetic frames "+output);
            }else if(args.Length!=0)return 2;
            var p=new List<WindowInput>{Window("A1",0,0),Window("A2",3200,0),Window("A3",6200,0),Window("A4",10000,1600)};
            var f=new List<WindowInput>{Window("B1",0,900),Window("B2",3200,900,1600),Window("B3",10000,900)};
            var reg=Setup(p,f);Choose(p,f,reg);
            Check(System.Windows.Forms.Application.OpenForms.Count==0,"no open application windows");
            Console.WriteLine("WinForms checks "+tests+" failed "+failures);
            return failures==0?0:1;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 2;}
    }
}
