// GUI is kept away from the history, parser and Core Console paths.
using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Windows;
using Host=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using UI=Autodesk.AutoCAD.ApplicationServices.Application;
using DockStyle=System.Windows.Forms.DockStyle;
using Button=System.Windows.Forms.Button;
using Label=System.Windows.Forms.Label;
using Color=System.Drawing.Color;

namespace PlotNib {
    public static class Panel {
        static PaletteSet palette;
        static NavPanel navigation;
        static Timeline control;
        static WorkPanel working;
        static ProjectPanel project;
        // AutoCAD restores its saved palette bounds on first show, after Add().
        // Only enlarge a floating palette that cannot show the history rows.
        static void FitHistory(){
            if(palette==null||!palette.Visible||control==null||control.IsDisposed)return;
            var now=palette.DeviceIndependentSize;
            palette.DeviceIndependentMinimumSize=new Size(345,416);
            if(palette.Dock!=DockSides.None)return;
            if(now.Width>=345&&now.Height>=416)return;
            palette.DeviceIndependentSize=new System.Windows.Size(Math.Max(now.Width,426),Math.Max(now.Height,520));
        }
        public static void Show(){
            bool first=palette==null;
            if(palette==null){
                palette=new PaletteSet("PlotNib 图纸协作","PLOTNIB",new Guid("36d128a7-81bc-42f3-a482-37b64a86a9ac"));
                palette.Style=PaletteSetStyles.ShowAutoHideButton|PaletteSetStyles.ShowCloseButton|PaletteSetStyles.ShowPropertiesMenu;
                control=new Timeline();palette.Add("版本",control);
                working=new WorkPanel();palette.Add("工作区",working);
                project=new ProjectPanel();palette.Add("项目",project);
                navigation=new NavPanel();palette.Add("定位",navigation);
                Commands.Changed+=Refresh;
                Commands.StepsChanged+=UpdateWork;
            }
            palette.Visible=true;palette.Activate(0);
            if(first){
                FitHistory();
                if(control.IsHandleCreated)control.BeginInvoke(new Action(()=>{try{FitHistory();}catch(Exception ex){Commands.Say(Commands.Current,ex.Message);}}));
            }
            control.Reload();working.Sync();
        }
        internal static void RevealNavigation(){
            if(palette==null||!palette.Visible)Show();
            // Keep the result list on screen when focus goes back to the drawing.
            // A floating palette can obscure the object at the centre of the view.
            if(palette.AutoRollUp)palette.AutoRollUp=false;
            if(palette.RolledUp)palette.RolledUp=false;
            if(palette.Dock==DockSides.None&&(palette.DockEnabled&DockSides.Right)!=0)
                palette.Dock=DockSides.Right;
            palette.Activate(3);
        }
        internal static void ShowNavigation(NavAnswer answer=null){
            RevealNavigation();
            if(answer==null){
                navigation.SyncFromCad();
                if(navigation.IsHandleCreated)navigation.BeginInvoke(new Action(navigation.StartSearch));
            }else{
                navigation.Display(answer,false,true);
                answer.panelVisible=palette.Visible&&navigation.Visible&&!palette.RolledUp;
            }
        }
        public static void ShowWorkspace(){
            Show();palette.Activate(1);working.Sync();
        }
        public static void ShowProject(){
            Show();palette.Activate(2);project.Reload();
        }
        public static void Locate(Revision v){Show();control.Locate(v);}
        static void UpdateWork(){
            if(palette==null||!palette.Visible)return;
            if(working!=null&&!working.IsDisposed&&working.IsHandleCreated)working.Queue();
            if(control!=null&&!control.IsDisposed&&control.IsHandleCreated)control.Pending();
        }
        static void Refresh(){
            if(palette!=null&&palette.Visible&&control!=null&&!control.IsDisposed&&control.IsHandleCreated)control.Schedule();
            if(palette!=null&&palette.Visible&&project!=null)project.Schedule();
            UpdateWork();
        }
        public static string PickPlan(){
            using(var file=new System.Windows.Forms.OpenFileDialog{Title="选择 PlotNib 方案清单",Filter="PlotNib (*.json)|*.json",CheckFileExists=true,Multiselect=false,RestoreDirectory=true})
                return file.ShowDialog(control)==DialogResult.OK?file.FileName:null;
        }
        public static bool Confirm(Document doc,Proposal plan) {
            using(var form=new Form{Text="核对将写入的修改",ClientSize=new Size(690,460),MinimumSize=new Size(465,350),Font=new Font(WorkUI.UiFamily,10),StartPosition=FormStartPosition.CenterParent,ShowInTaskbar=false}) {
                var head=new Label{Dock=DockStyle.Top,Height=75,Padding=new Padding(12,8,12,0),Text=plan.Title+"    "+plan.Ops.Count+" 项操作\n"+System.IO.Path.GetFileName(doc.Name)+"    确认后保存新版本",AutoEllipsis=true};
                var body=new TextBox{Multiline=true,ReadOnly=true,BackColor=Color.White,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,Text=String.Join("\r\n\r\n",plan.Ops.Select((o,i)=>(i+1)+".  "+o.ToString()))};
                var footer=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=60,Padding=new Padding(10,9,10,7),FlowDirection=FlowDirection.RightToLeft};
                var apply=new Button{DialogResult=DialogResult.OK,Text="执行并保存",Size=new Size(138,35)};
                var cancel=new Button{DialogResult=DialogResult.Cancel,Text="取消",Size=new Size(92,35)};
                footer.Controls.Add(apply);footer.Controls.Add(cancel);
                form.Controls.Add(body);form.Controls.Add(head);form.Controls.Add(footer);
                form.CancelButton=cancel;form.AcceptButton=cancel;
                return UI.ShowModalDialog(form)==DialogResult.OK;
            }
        }
        public static void Restore(Document doc,History h,Revision head,Revision target,bool switchBranch=false){
            var dm=Host.DocumentManager;
            Codec.Require(dm.IsApplicationContext,"请退出其他命令后在 CAD 面板执行回滚。");
            var res=h.Restore(target.Number,head.Id,target.Id,
                ()=>{
                    Commands.Clean(doc);
                    Codec.Require(Commands.For(doc).FilePath==h.FilePath,"选择的图纸已经改变。");
                    doc.CloseAndDiscard();
                    Codec.Require(!dm.Cast<Document>().Any(x=>String.Equals(x.Name,h.FilePath,StringComparison.OrdinalIgnoreCase)),"CAD 取消了关闭，磁盘图纸未替换。");
                },()=>{
                    try{
                        var opened=dm.Open(h.FilePath,false);
                        if(opened!=null)dm.MdiActiveDocument=opened;
                    }catch(Exception e){throw new System.IO.IOException("请在原路径重开图纸并核对版本。"+e.Message);}
                },switchBranch);
            Commands.Print(Commands.Current,res);Refresh();
        }
    }
    public sealed class Timeline:UserControl {
        readonly Label name,status;
        readonly ListView list;
        readonly Button enroll,tag,compare,restore,send,apply,reveal,clock;
        readonly ToolTip tips=new ToolTip();
        bool queued,all;
        string path,head;
        static Color Ink=Color.FromArgb(28,43,60),Sea=Color.FromArgb(0,104,92);
        static Label Caption(string value,int size,int height,Color c,FontStyle style){
            return new Label{Dock=DockStyle.Fill,Text=value,Height=height,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,ForeColor=c,Font=new Font(WorkUI.UiFamily,size,style),Margin=new Padding(1,0,0,0)};
        }
        Button ActionButton(TableLayoutPanel box,int n,string text,string hint,Action run,bool main=false){
            var b=new Button{Dock=DockStyle.Fill,Text=text,UseVisualStyleBackColor=false,FlatStyle=FlatStyle.Flat,Margin=new Padding(2,3,2,3),BackColor=main?Sea:Color.White,ForeColor=main?Color.White:Ink};
            b.FlatAppearance.BorderColor=main?Sea:Color.FromArgb(186,203,210);
            b.Click+=(s,e)=>{try{run();}catch(Exception ex){status.Text=ex.Message;}};
            tips.SetToolTip(b,hint);box.Controls.Add(b,n%2,n/2);return b;
        }
        TableLayoutPanel Actions(int rows) {
            var a=new TableLayoutPanel{RowCount=rows,ColumnCount=2,Margin=Padding.Empty,Dock=DockStyle.Fill};
            for(int i=0;i<rows;i++)a.RowStyles.Add(new RowStyle(SizeType.Percent,100f/rows));
            for(int i=0;i<2;i++)a.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));return a;
        }
        public Timeline(){
            Font=new Font(WorkUI.UiFamily,9.3f);BackColor=Color.FromArgb(245,248,250);ForeColor=Ink;
            AutoScaleMode=AutoScaleMode.Dpi;
            var grid=new TableLayoutPanel{ColumnCount=1,RowCount=8,Dock=DockStyle.Fill,Padding=new Padding(10,5,10,8),AutoScroll=true};
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach(int m in new[]{30,40,38,33,-1,39,39,70})grid.RowStyles.Add(m==-1?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,m));
            name=Caption("图纸协作",11,35,Ink,FontStyle.Bold);grid.Controls.Add(name,0,0);
            status=Caption("",9,48,Sea,FontStyle.Regular);grid.Controls.Add(status,0,1);
            var top=Actions(1);
            enroll=ActionButton(top,0,"启用本图记录","操作后自动留下本地步骤，保存时留整图版本",()=>Dispatch(Commands.For(Commands.Current).Active?"DWGPAUSE":"DWGTRACK"));
            tag=ActionButton(top,1,"添加标签","给已保存的最新图纸留下说明",()=>Dispatch("DWGTAG"));
            grid.Controls.Add(top,0,2);
            var row=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=4,RowCount=1,Margin=Padding.Empty};
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,92));row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,50));row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,50));
            row.Controls.Add(Caption("版本历史",10,34,Ink,FontStyle.Bold),0,0);
            reveal=new Button{FlatStyle=FlatStyle.Flat,Dock=DockStyle.Fill,Margin=Padding.Empty,Text="定位记录",ForeColor=Sea};
            reveal.FlatAppearance.BorderSize=0;reveal.Click+=(s,e)=>RevealRecord();row.Controls.Add(reveal,1,0);
            tips.SetToolTip(reveal,"在本机 .plotnib 中定位选中版本的 JSON 日志。未选择时定位最新记录。");
            var more=new Button{FlatStyle=FlatStyle.Flat,Dock=DockStyle.Fill,Margin=new Padding(0),Text="全部",ForeColor=Sea};
            more.FlatAppearance.BorderSize=0;more.Click+=(s,e)=>{all=!all;more.Text=all?"最近":"全部";Reload();};row.Controls.Add(more,2,0);
            var reload=new Button{FlatStyle=FlatStyle.Flat,Dock=DockStyle.Fill,Margin=Padding.Empty,Text="刷新",ForeColor=Sea};
            reload.FlatAppearance.BorderSize=0;reload.Click+=(s,e)=>Reload();row.Controls.Add(reload,3,0);
            grid.Controls.Add(row,0,3);
            list=new ListView{View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,Dock=DockStyle.Fill,BorderStyle=BorderStyle.FixedSingle,ShowItemToolTips=true,ForeColor=Ink};
            list.Columns.Add("版本",60);list.Columns.Add("保存时间",119);list.Columns.Add("来源及说明",150);
            list.Resize+=(s,e)=>FitColumns();
            list.HandleCreated+=(s,e)=>FitColumns();
            list.SelectedIndexChanged+=(s,e)=>EnableActions();grid.Controls.Add(list,0,4);
            var mid=Actions(1);
            compare=ActionButton(mid,0,"与当前图比较","使用 CAD 图形比较，输入 COMPARECLOSE 退出",()=>Chosen("DWGDIFF"));
            restore=ActionButton(mid,1,"回滚到此版","仅在无未保存编辑时切换。当前版会保留在历史中",()=>Chosen("DWGRESTORE"));
            grid.Controls.Add(mid,0,5);
            var git=Actions(1);
            ActionButton(git,0,"工作区","查看未提交步骤、局部撤回与暂存",()=>WorkUI.Dispatch("DWGWORK",head));
            Button menu=null;
            menu=ActionButton(git,1,"方案与合并  ▾","选中历史版本后可回迁、撤销或合并",()=>{
                var pop=new ContextMenuStrip{Font=Font};
                var v=list.SelectedItems.Count==1?(Revision)list.SelectedItems[0].Tag:null;
                Action<string,string,bool> add=(label,cmd,needs)=>{
                    var entry=pop.Items.Add(label);entry.Enabled=tag.Enabled&&(!needs||v!=null);
                    entry.Click+=(a,b)=>{try{WorkUI.Dispatch(cmd,head,needs?v.Id:null);}catch(Exception ex){status.Text=ex.Message;}};
                };
                add("提交当前版本","DWGCOMMIT",false);add("从当前版本新建方案","DWGBRANCH",false);add("切换方案","DWGSWITCH",false);
                add("追溯图元记录","DWGTRACE",false);add("把 AI 清单合入工作区","DWGAIMERGE",false);
                add("查找版本和方案","DWGLOG",false);add("检查历史与空间占用","DWGVERIFY",false);
                pop.Items.Add(new ToolStripSeparator());
                add("补充或修正选中版本","DWGFIX",true);
                add("查看选中版本的步骤","DWGDETAIL",true);add("回迁选中版本的修改","DWGPICK",true);
                add("反向撤销选中版本","DWGREVERT",true);add("合并到当前方案","DWGMERGE",true);
                pop.Closed+=(a,b)=>BeginInvoke(new Action(()=>pop.Dispose()));
                pop.Show(menu,0,menu.Height);
            });
            grid.Controls.Add(git,0,6);
            var footer=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=2,ColumnCount=1,Margin=Padding.Empty};
            footer.RowStyles.Add(new RowStyle(SizeType.Absolute,34));footer.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            var timeRow=Actions(1);
            timeRow.Controls.Add(Caption("AI 协作",10,34,Ink,FontStyle.Bold),0,0);
            clock=ActionButton(timeRow,1,"协作计时","查看时段、导入记录或将合计写入当前图的自定义属性",()=>Dispatch("DWGTIME"));
            footer.Controls.Add(timeRow,0,0);
            var bottom=Actions(1);
            send=ActionButton(bottom,0,"发起协作","打开本机协作页，选择区域并描述修改",()=>Dispatch("DWGTASK"),true);
            apply=ActionButton(bottom,1,"核对修改清单","选择 AI 回复的 JSON。确认前不会写图",()=>{
                Commands.DialogDocument=Commands.Current;
                try{Dispatch("DWGAPPLY");}catch{Commands.DialogDocument=null;throw;}
            });
            footer.Controls.Add(bottom,0,1);grid.Controls.Add(footer,0,7);
            Controls.Add(grid);
        }
        void FitColumns(){
            if(list.Columns.Count!=3||list.ClientSize.Width<=0)return;
            var a=TextRenderer.MeasureText("v00000",list.Font).Width+8;
            var b=TextRenderer.MeasureText("12-30 00:00:00",list.Font).Width+8;
            var c=Math.Max(78,list.ClientSize.Width-a-b-4);
            if(list.Columns[0].Width!=a)list.Columns[0].Width=a;
            if(list.Columns[1].Width!=b)list.Columns[1].Width=b;
            if(list.Columns[2].Width!=c)list.Columns[2].Width=c;
        }
        public void Schedule(){if(queued)return;queued=true;BeginInvoke(new Action(()=>{queued=false;Reload();}));}
        public void Locate(Revision v){
            if(!list.Items.Cast<ListViewItem>().Any(x=>((Revision)x.Tag).Id==v.Id)){all=true;Reload();}
            var target=list.Items.Cast<ListViewItem>().FirstOrDefault(x=>((Revision)x.Tag).Id==v.Id);
            if(target!=null){target.Selected=true;target.Focused=true;target.EnsureVisible();}
        }
        public void Pending(){
            var s=Commands.CurrentSpace;
            if(s==null||s.Count==0||s.History.FilePath!=path)return;
            status.ForeColor=s.Error==""?Sea:Color.Maroon;
            status.Text=s.Error==""?s.Work.Base.Lane+"  ·  "+s.Work.Base.Code+"   "+s.Count+" 步未提交    "+Workspace.Title(s.Work.Steps.Last().Command):s.Error;
            tips.SetToolTip(status,status.Text);
        }
        void EnableActions(){
            reveal.Enabled=list.Items.Count>0;
            var v=list.SelectedItems.Count==1?list.SelectedItems[0].Tag as Revision:null;
            bool different=v!=null&&list.Items.Count>0&&v.Sha256!=((Revision)list.Items[0].Tag).Sha256;
            compare.Enabled=different;restore.Enabled=different&&tag.Enabled;
        }
        void RevealRecord(){
            try{
                var h=Commands.For(Commands.Current);
                Codec.Require(h.FilePath==path&&list.Items.Count>0,"请刷新当前图纸。");
                var item=list.SelectedItems.Count==1?list.SelectedItems[0]:list.Items[0];
                var file=h.RecordFile((Revision)item.Tag);
                var exe=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe,"/select,\""+file+"\""){UseShellExecute=false});
            }catch(Exception ex){status.Text=ex.Message;}
        }
        void Dispatch(string cmd){
            var d=Commands.Current;
            Codec.Require(d!=null&&Commands.For(d).FilePath==path&&d.Editor.IsQuiescent,"请结束当前命令，刷新后再操作。");
            d.SendStringToExecute(cmd+" ",true,false,false);
        }
        void Chosen(string cmd){
            if(list.SelectedItems.Count!=1)return;
            var v=(Revision)list.SelectedItems[0].Tag;
            Commands.Choice=new Commands.Pick{Path=path,Head=head,Id=v.Id,Number=v.Number};
            try{Dispatch(cmd);}catch{Commands.Choice=null;throw;}
        }
        public void Reload(){
            var selected=list.SelectedItems.Count==0?null:((Revision)list.SelectedItems[0].Tag).Id;
            list.BeginUpdate();
            try{
                list.Items.Clear();enroll.Enabled=tag.Enabled=send.Enabled=apply.Enabled=false;
                clock.Enabled=false;clock.Text="协作计时";name.Text="图纸协作";path=head=null;status.ForeColor=Sea;
                var doc=Commands.Current;var h=Commands.For(doc);path=h.FilePath;name.Text=h.Name;tips.SetToolTip(name,path);
                clock.Enabled=true;
                try{
                    var record=new CollaborationClock(h.Root).Read(DateTimeOffset.Now);
                    if(record.Running!=null)clock.Text="正在计时";
                    tips.SetToolTip(clock,"本目录已记录 "+record.Total+(record.Running==null?"   点击管理计时":"   正在计时  "+record.Running.Task));
                }catch(Exception err){tips.SetToolTip(clock,err.Message);}
                var history=h.Recent(all?Int32.MaxValue:100);
                head=history.Count==0?null:history[0].Id;
                enroll.Enabled=!doc.IsReadOnly;tag.Enabled=send.Enabled=apply.Enabled=h.Active&&!doc.IsReadOnly;
                enroll.Text=h.Active?"暂停记录":"启用本图记录";
                status.Text=doc.IsReadOnly?"只读图纸":!h.Active?"启用后自动记步骤，保存时留整图版本。":history.Count==0?"暂无版本":history[0].Lane+"  ·  "+history[0].Code+"   "+history[0].Action+(history[0].Note!=""?"    "+history[0].Note:"");
                Pending();
                if(!String.IsNullOrEmpty(Commands.LastError)){status.Text=Commands.LastError;status.ForeColor=Color.Maroon;}
                foreach(var r in history){
                    var text=(r.Lane==history[0].Lane?"":"["+r.Lane+"] ")+r.Action+(r.Note!=""?"  "+r.Note:"");
                    var item=new ListViewItem(new[]{r.Code,r.LocalTime,text}){Tag=r,ToolTipText=text+(r.Action=="AI 协作"?"\n通过 DWGAPPLY 导入，仅为本地版本来源标记。":"")+"\n"+r.Sha256};
                    if(r.Id==head)item.ForeColor=Sea;
                    list.Items.Add(item);
                    if(r.Id==selected)item.Selected=true;
                }
            }catch(Exception ex){status.Text=ex.Message;status.ForeColor=Color.Maroon;}
            finally{tips.SetToolTip(status,status.Text);list.EndUpdate();FitColumns();EnableActions();}
        }
    }
}
