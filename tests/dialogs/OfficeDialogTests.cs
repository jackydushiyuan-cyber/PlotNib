// Pure STA fixture. No CAD assemblies, application launch, visible dialogs or desktop input.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using PlotNib;
using App=System.Windows.Forms.Application;

namespace Autodesk.AutoCAD.Runtime {
    internal enum CommandFlags { NoUndoMarker }
    internal sealed class CommandMethodAttribute:Attribute {
        internal CommandMethodAttribute(string name,CommandFlags flags){}
    }
}
namespace Autodesk.AutoCAD.ApplicationServices {
    internal static class Application {
        public static DialogResult ShowModalDialog(Form f){return Probe.Modal(f);}
    }
    internal sealed class Document {
        public Document Editor { get {return this;} }
        public bool IsReadOnly {get{return false;}}
        public bool IsQuiescent=true;
        public string Filename;
        public void SendStringToExecute(string s,bool activate,bool wrap,bool echo){
            Probe.Check(activate&&!wrap&&!echo,"command flags");
            Probe.Events.Add(s);
        }
    }
}
namespace Autodesk.AutoCAD.DatabaseServices {
    internal static class HostApplicationServices {
        internal static Document WorkingDatabase {get{return Commands.Current;}}
    }
}
namespace PlotNib {
    internal static class DialogPort {
        internal enum DialogResult{OK,Cancel}
        internal sealed class OpenFileDialog:IDisposable {
            internal string Title,Filter,FileName;
            internal bool Multiselect,CheckFileExists,RestoreDirectory;
            public DialogResult ShowDialog(){
                var kind=Title.Contains("五图")?"brief":Title.Contains("选型")?"seats":"dwg";
                Probe.Check(!Multiselect&&CheckFileExists&&RestoreDirectory&&Filter.EndsWith(kind=="dwg"?"*.dwg":"*.json"),"single existing file "+kind);
                FileName=Probe.Pick(kind);
                return FileName==null?DialogResult.Cancel:DialogResult.OK;
            }
            public void Dispose(){}
        }
        internal sealed class FolderBrowserDialog:IDisposable {
            internal string Description,SelectedPath;
            public DialogResult ShowDialog(){
                SelectedPath=Probe.Pick(Description.Contains("选型")?"catalog-dir":"parent");
                return SelectedPath==null?DialogResult.Cancel:DialogResult.OK;
            }
            public void Dispose(){}
        }
        internal static void Launch(ProcessStartInfo info){Probe.Events.Add("open");Probe.Launched=info.FileName;}
    }
    public sealed class FakeRow { public int[] placement=new[]{1}; }
    public sealed class MockCatalogue { public List<FakeRow> rows=new List<FakeRow>{new FakeRow()}; }
    internal static class TaskPageExport {
        internal static string Page(string prefix,byte[] bytes){ Probe.Prefix=prefix;return prefix+"sample.html"; }
    }
    public sealed partial class Commands {
        internal static Document Current=new Document();
        internal static string LastError;
        internal static bool Desktop=true,Dialogs=true;
        internal class ProjectRequest {public Document Doc; public string File,Command,Head; public ProjectStamp Stamp;}
        internal static ProjectRequest ProjectButton;
        internal static History For(Document doc){throw new InvalidOperationException("No live project");}
        static void Say(Document d,string s){Probe.Output.Add(s);}
        static string Ask(Document d,string prompt){return Probe.Answers.Dequeue();}
        static string OfficePage(){ Probe.Events.Add("page");return Probe.Page; }
        static MockCatalogue LibraryRead(string input){
            Probe.Events.Add("catalog"); Probe.Input=input;
            using(var guard=LibraryGuard(input))return new MockCatalogue();
        }
        static string OfficeBuild(string parent,OfficeBrief brief,LibraryRequest seats){
            Probe.Events.Add("build");
            Probe.Target=parent;Probe.Brief=brief;
            Probe.Input=seats==null?null:seats.File;
            Probe.Seats=seats==null?null:seats.Selected;
            return Path.Combine(parent,"Office-Synthetic");
        }
    }
}

internal static class Probe {
    static string root=AppDomain.CurrentDomain.BaseDirectory;
    static readonly Dictionary<string,string> paths=new Dictionary<string,string>();
    internal static readonly List<string> Events=new List<string>(),Output=new List<string>();
    internal static readonly Queue<string> Answers=new Queue<string>();
    internal static string Launched,Page,Prefix,Input,Target;
    internal static OfficeBrief Brief;
    internal static FurnitureSelection Seats;
    static string cancel,planned,body,desk,chair;
    static int choice,failed,count;
    static bool render;
    static string inspectStage;
    static Action<Form> inspect;
    static string[] labels={"打开五图起步页","导入参数创建","使用默认尺寸创建","浏览本机图库","使用图库创建"};
    static readonly MethodInfo Click=typeof(Button).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic);
    internal static void Check(bool ok,string msg){
        count++; if(!ok){failed++; Console.Error.WriteLine("FAILED "+msg);}
    }
    internal static string Pick(string which){Events.Add(which);return which==cancel?null:paths[which];}
    static IEnumerable<Control> Controls(Control c){
        foreach(Control child in c.Controls){yield return child;foreach(var item in Controls(child))yield return item;}
    }
    static void Realize(Control c){
        if(c.Handle==IntPtr.Zero)throw new Exception("Missing handle");
        foreach(Control child in c.Controls)Realize(child);
        c.PerformLayout();
    }
    static void Press(Button b){
        Check(b!=null&&b.Enabled,"click enabled button");
        Click.Invoke(b,new object[]{EventArgs.Empty});
    }
    static Button[] Choices(Form f){
        var grid=Controls(f).OfType<TableLayoutPanel>().Single();
        return grid.Controls.OfType<Button>().OrderBy(b=>grid.GetRow(b)).ToArray();
    }
    internal static DialogResult Modal(Form f){
        f.Shown+=(s,e)=>{throw new Exception("Unexpected visible form");};
        Realize(f);
        Check(!f.Visible&&!f.ShowInTaskbar&&!Controls(f).Any(x=>x.Visible),"hidden form");
        if(inspect!=null&&(inspectStage=="choice"||f.Text.Contains(inspectStage=="confirm"?"确认创建":"已生成"))){
            if(inspectStage!="choice"){Events.Add(inspectStage);body=Controls(f).OfType<TextBox>().Single().Text;}
            var fn=inspect;inspect=null;fn(f);return DialogResult.Cancel;
        }
        if(Controls(f).OfType<TableLayoutPanel>().Any()){
            Events.Add("choose");
            var buttons=Choices(f);
            Check(buttons.Length==6&&buttons[5]==f.CancelButton,"five actions with dedicated cancellation");
            Check(buttons[0].BackColor==WorkUI.Sea&&buttons.Skip(1).All(b=>b.BackColor!=WorkUI.Sea),"page is the sole primary action");
            Check(f.AcceptButton==null||f.AcceptButton==buttons[0],"no implicit creation on Enter");
            Check(buttons.Take(5).Select((b,i)=>b.Text.StartsWith(labels[i])).All(b=>b),"visual order agrees with action labels");
            if(choice==-2)return DialogResult.Cancel;
            Press(choice>=0?buttons[choice]:buttons[5]);
        }else{
            var box=Controls(f).OfType<TextBox>().Single();
            var stage=f.Text.Contains("确认创建")?"confirm":f.Text.Contains("已生成")?"complete":"error";
            Events.Add(stage);
            Check(box.ReadOnly&&box.Multiline,"read-only confirmation output");
            if(stage=="confirm")body=box.Text;
            if(stage=="complete")planned=box.Text;
            if(stage=="error")return DialogResult.Cancel;
            var accept=Controls(f).OfType<Button>().Single(b=>b.DialogResult==DialogResult.OK);
            Press(cancel==stage?(Button)f.CancelButton:accept);
        }
        return f.DialogResult;
    }
    static void Setup(){
        Page=Path.Combine(root,"start.html");
        paths.Add("parent",Directory.CreateDirectory(Path.Combine(root,"新建 & 测试 MixedWidePath0123456789工程部 Repository")).FullName);
        paths.Add("catalog-dir",Directory.CreateDirectory(Path.Combine(root,"独立选型")).FullName);
        paths.Add("brief",Path.Combine(root,"参数 & 选择.json"));
        paths.Add("seats",Path.Combine(root,"工位 选型.json"));
        paths.Add("dwg",Path.Combine(root,"样本 & 图库.dwg"));
        Commands.Current.Filename=Path.Combine(root,"unrelated.dwg");
        File.WriteAllBytes(paths["brief"],OfficeBrief.Create(2100,3840,900).Bytes());
        File.WriteAllText(paths["dwg"],"AC1027_SYNTHETIC_HEADER_ONLY",Encoding.ASCII);
        desk="合成桌 & A";chair="合成椅 & B";
        var selection=new FurnitureSelection{library=Codec.HashFile(paths["dwg"]),
            desk=new FurnitureSelection.Item{name=desk,handle="2C"},chair=new FurnitureSelection.Item{name=chair,handle="3D"}};
        File.WriteAllBytes(paths["seats"],Codec.Encode(selection));
    }
    static void Start(int index,string stop,string steps,params string[] answers){
        choice=index;cancel=stop;body=planned=Input=Launched=Prefix=Target=null;
        Events.Clear();Output.Clear();Answers.Clear();Brief=null;Seats=null;
        Commands.LastError=null;Commands.Dialogs=answers.Length==0;
        foreach(var s in answers)Answers.Enqueue(s);
        Commands.OfficeStart();
        var trace=String.Join(" ",Events);
        Console.WriteLine("choice={0} stop={1} steps={2}",choice,cancel,trace);
        Check(trace==steps&&Answers.Count==0,"expected "+steps+" got "+trace+" "+Commands.LastError);
        if(!Events.Contains("build"))Check(Target==null&&Seats==null&&Brief==null,"no construction side effects");
    }
    static void Routes(){
        using(var panel=new ProjectPanel()){
            var b=Controls(panel).OfType<Button>().Single(x=>x.Text=="新建办公楼草图");
            Commands.Current.IsQuiescent=false;Press(b);Check(Events.Count==0,"busy editor never receives command");
            Commands.Current.IsQuiescent=true;Press(b);Check(Events.SequenceEqual(new[]{"DWGOFFICE "}),"panel requests office flow only");
        }
        Start(-1,null,"choose");Check(Output.Single()=="DWGOFFICE_CANCELLED","dedicated cancel");
        Start(-2,null,"choose");Check(Output.Single()=="DWGOFFICE_CANCELLED","dismiss modal");
        Start(0,null,"choose page open");Check(Launched==Page,"primary goes only to the starting page");
        Start(1,"brief","choose brief");
        Start(1,null,"choose brief parent confirm build complete open");
        Check(Target==paths["parent"]&&Seats==null&&Brief.WindowWidth==2100&&Brief.FloorHeight==3840&&Brief.LobbySetback==900,"import supplied parameters");
        Start(2,"parent","choose parent");
        Start(2,"confirm","choose parent confirm");
        Start(2,"complete","choose parent confirm build complete");
        Check(Launched==null&&Target==paths["parent"]&&Seats==null&&Brief.WindowWidth==1800&&Brief.FloorHeight==3600&&Brief.LobbySetback==1500,
            "default dimensions and cancelling folder launch");
        Start(3,"dwg","choose dwg");
        Start(3,"catalog-dir","choose dwg catalog-dir");
        Start(3,null,"choose dwg catalog-dir catalog open");
        Check(Prefix==Path.Combine(paths["catalog-dir"],"library-")&&Launched==Prefix+"sample.html"&&Input==paths["dwg"],"catalogue respects requested destination");
        var steps=new[]{"choose","brief","seats","dwg","parent","confirm"};
        for(int j=1;j<steps.Length;j++){
            Start(4,steps[j],String.Join(" ",steps.Take(j+1)));
            Check(Output.Single()=="DWGOFFICE_CANCELLED"&&Launched==null,"no output on cancellation "+steps[j]);
        }
        Start(4,null,"choose brief seats dwg parent confirm build complete open");
        string project=Path.Combine(paths["parent"],"Office-Synthetic");
        Check(Brief!=null&&Brief.WindowWidth==2100&&Brief.FloorHeight==3840&&Brief.LobbySetback==900&&Target==paths["parent"],"SEATS dimensions and target");
        Check(Input==paths["dwg"]&&Seats!=null&&Seats.desk.name==desk&&Seats.chair.name==chair&&Seats.desk.handle=="2C"&&Seats.chair.handle=="3D","SEATS identity");
        Check(Launched==project&&planned.StartsWith(project)&&Output.Any(t=>t=="DWGOFFICE_CREATED "+project),"generated subfolder passed to user");
        Check(new[]{Target,Input,desk,chair,"#2C","#3D","A-ITEM","2100","3840","900"}.All(s=>body.Contains(s)),"confirmation discloses choices");
        string saved=body;Check(body.StartsWith("父目录")&&body.Contains(paths["parent"]),"target comes first");
        string file=paths["dwg"];paths["dwg"]=Path.Combine(root,"different.dwg");
        File.WriteAllText(paths["dwg"],"AC1032_DIFFERENT",Encoding.ASCII);
        Start(4,null,"choose brief seats dwg error");
        Check(Output.Any(s=>s.StartsWith("DWGOFFICE_REJECTED"))&&Launched==null,"wrong library rejected before target");
        paths["dwg"]=file;
        Start(4,null,"build","SEATS","DEFAULT",paths["seats"],paths["dwg"],paths["parent"],"CREATE");
        Check(Seats!=null&&Target==paths["parent"]&&Brief.WindowWidth==1800,"command-line seats default");
        Start(4,null,"","SEATS","DEFAULT",paths["seats"],paths["dwg"],paths["parent"],"CANCEL");
        Check(Output.Last()=="DWGOFFICE_CANCELLED","command-line cancel");
        Commands.Dialogs=true;body=saved;
    }
    static void Measure(Form f,float scale,string mode,string kind){
        bool fixedSize=mode.EndsWith("fixed");
        string key=kind+"-"+(int)(scale*100)+"-"+mode;
        int baseW=kind=="choice"?580:709,baseH=kind=="choice"?458:405;
        if(mode.StartsWith("min"))f.Size=f.MinimumSize;
        if(mode.StartsWith("small")){
            f.Size=new Size(420,270);
            Check(f.Width<=420&&f.Height<=270,key+" fits small work area");
        }
        if(mode.StartsWith("normal")&&scale==1)Check(f.ClientSize==new Size(baseW,baseH),key+" unchanged default size");
        Size start=f.ClientSize;
        float factor=scale*96f/f.CurrentAutoScaleDimensions.Height;
        if(factor<=0||Single.IsInfinity(factor))throw new InvalidDataException("Missing DPI");
        f.AutoScaleMode=AutoScaleMode.None;
        using(var font=new Font(f.Font.FontFamily,f.Font.Size*factor,f.Font.Style)){
            if(!fixedSize){
                f.Scale(new SizeF(factor,factor));
                f.ClientSize=new Size((int)Math.Ceiling(start.Width*factor),(int)Math.Ceiling(start.Height*factor));
            }
            f.Font=font;
            Realize(f);
            var controls=Controls(f).ToArray();
            Check(controls.All(c=>c.Width>0&&c.Height>0),key+" positive bounds");
            Check(controls.All(c=>c.Parent.Controls.Cast<Control>().All(v=>v==c||!v.Bounds.IntersectsWith(c.Bounds))),key+" no overlap");
            var grid=controls.OfType<TableLayoutPanel>().SingleOrDefault();
            var box=controls.OfType<TextBox>().SingleOrDefault();
            var viewport=grid==null?null:(ScrollableControl)grid.Parent;
            foreach(var b in controls.Where(x=>x is Button||x is Label)){
                var size=TextRenderer.MeasureText(b.Text,b.Font,new Size(Math.Max(1,b.ClientSize.Width-8),Int32.MaxValue),
                    TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
                int room=b.ClientSize.Height-(b is Button?6:0);
                string label=key+" "+b.Text.Substring(0,Math.Min(9,b.Text.Length));
                Check(size.Height<=room,label+" needs "+size.Height+" has "+room);
                if(viewport!=null)viewport.ScrollControlIntoView(b);
                var view=viewport==null?b.Parent:viewport;
                var visible=b.Bounds;
                for(Control p=b.Parent;p!=view;p=p.Parent)visible.Offset(p.Left,p.Top);
                Check(view.ClientRectangle.Contains(visible),label+" reachable "+visible+" in "+view.ClientRectangle);
            }
            if(grid!=null){
                Console.WriteLine("{0} viewport={1} area={2} scroll={3}",key,viewport.ClientSize,viewport.DisplayRectangle.Size,viewport.AutoScrollPosition);
                viewport.ScrollControlIntoView(grid.Controls[0]);
                var heading=grid.Controls[0].Bounds;heading.Offset(grid.Left,grid.Top);
                Check(viewport.ClientRectangle.Contains(heading),key+" start reachable after scrolling to cancel");
            }
            if(box!=null){
                Check(box.WordWrap&&box.ScrollBars==ScrollBars.Vertical&&box.Multiline&&box.Text==body,key+" complete wrapped confirmation");
                // The completion dialog includes the generated subfolder. A short
                // checkout can fit the parent on line 0 but wrap the child name.
                string shown=kind=="complete"?Path.Combine(paths["parent"],"Office-Synthetic"):paths["parent"];
                int target=box.Text.IndexOf(shown,StringComparison.Ordinal);
                if(target<0)throw new InvalidDataException(key+" missing destination");
                int end=target+shown.Length-1;
                int first=box.GetLineFromCharIndex(target),last=box.GetLineFromCharIndex(end);
                var where=box.GetPositionFromCharIndex(target);
                var line=TextRenderer.MeasureText("国",box.Font).Height;
                Check(first==0&&where.Y+line<=box.ClientSize.Height,key+" target begins in viewport");
                // Measure the actual edit-control layout. TextRenderer adds padding
                // and handles ampersands as mnemonics by default.
                var tail=box.GetPositionFromCharIndex(end);
                var caret=box.GetPositionFromCharIndex(end+1);
                Check(tail.X>=0&&tail.X<box.ClientSize.Width&&caret.X>=0&&caret.X<=box.ClientSize.Width,
                    key+" destination ends within text area");
                Check(last>=first&&(last>first||tail.X>where.X),key+" destination laid out in full");
                if(mode.StartsWith("min")||mode.StartsWith("small"))
                    Check(last>first,key+" long path wraps in narrow dialog");
                Check(box.Parent.ClientRectangle.Contains(box.Bounds)&&box.ClientSize.Height>=line,key+" confirmation is readable");
                Console.WriteLine("{0} target lines={1}-{2}, viewport={3}",key,first,last,box.ClientSize);
            }
            if(render){
                using(var bmp=new Bitmap(f.Width,f.Height)){
                    f.DrawToBitmap(bmp,new Rectangle(Point.Empty,f.Size));
                    bmp.Save(Path.Combine(root,key+".png"),ImageFormat.Png);
                }
            }
        }
    }
    static void Layout(){
        foreach(float k in new[]{1f,1.25f,1.5f,2f})foreach(string mode in new[]{"normal-scaled","min-scaled","normal-fixed","min-fixed","small-fixed"}){
            if(k==1&&mode.EndsWith("fixed")&&mode!="small-fixed")continue;
            inspectStage="choice";inspect=f=>Measure(f,k,mode,inspectStage);
            Check(ProjectUI.OfficeChoice()==-1&&inspect==null,"layout never commits a choice");
            inspectStage="confirm";inspect=f=>Measure(f,k,mode,inspectStage);
            Start(4,"confirm","choose brief seats dwg parent confirm");
            Check(Target==null&&inspect==null,"inspection never creates");
            inspectStage="complete";inspect=f=>Measure(f,k,mode,inspectStage);
            Start(4,"complete","choose brief seats dwg parent confirm build complete");
            Check(Target==paths["parent"]&&Launched==null&&inspect==null,"completion shows requested destination and does not launch it");
        }
    }
    [STAThread]public static int Main(string[] args){
        try{
            App.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            App.EnableVisualStyles();
            render=args.Contains("--render");
            Console.WriteLine("Synthetic test folder "+root);
            Setup();Routes();Layout();
            Check(App.OpenForms.Count==0,"no windows shown");
            Check(!Directory.EnumerateFileSystemEntries(paths["parent"]).Any()&&!Directory.EnumerateFileSystemEntries(paths["catalog-dir"]).Any(),"no output in either selected target");
            Console.WriteLine("Dialog checks {0}, failed {1}",count,failed);
            return failed==0?0:1;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 2;}
    }
}
