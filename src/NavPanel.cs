using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;

namespace PlotNib {
    internal sealed class NavPanel:UserControl {
        readonly ComboBox files=new ComboBox(),layouts=new ComboBox();
        readonly TextBox input=new TextBox();
        readonly ListView list=new ListView();
        readonly Label status=new Label(),selection=new Label(),empty=new Label();
        readonly ToolTip tips=new ToolTip();
        readonly Button back,clear;
        readonly Timer timer=new Timer{Interval=650};
        readonly Color sea=Color.FromArgb(0,104,92),ink=Color.FromArgb(35,53,73);
        string current,layout;
        bool busy,syncing;
        string[] documents;
        public NavPanel(){
            SuspendLayout();
            AutoScaleDimensions=new SizeF(96,96);
            AutoScaleMode=AutoScaleMode.Dpi;
            BackColor=Color.White;ForeColor=ink;
            Font=new Font(WorkUI.UiFamily,9.5F);
            Padding=new Padding(9,7,9,7);
            var grid=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=9,ColumnCount=1,Margin=Padding.Empty};
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach(int n in new[]{29,35,34,25,36,44,0,28,36})grid.RowStyles.Add(new RowStyle(n==0?SizeType.Percent:SizeType.Absolute,n==0?100:n));
            Controls.Add(grid);
            var title=new Label{Text="找图定位",TextAlign=ContentAlignment.MiddleLeft,Font=new Font(Font.FontFamily,11,FontStyle.Bold),Dock=DockStyle.Fill};
            grid.Controls.Add(title,0,0);
            var open=Make("打开…",Open,false);
            foreach(var c in new[]{files,layouts}){c.Dock=DockStyle.Fill;c.DropDownStyle=ComboBoxStyle.DropDownList;c.IntegralHeight=true;}
            files.FormattingEnabled=true;
            files.Format+=(s,e)=>e.Value=Path.GetFileName((string)e.ListItem);
            files.DropDownWidth=400;
            files.SelectionChangeCommitted+=(s,e)=>{if(!syncing&&files.SelectedItem!=null)Apply(new NavRequest{action="open",file=(string)files.SelectedItem});};
            layouts.SelectionChangeCommitted+=(s,e)=>{if(!syncing&&layouts.SelectedItem!=null)Apply(new NavRequest{action="layout",file=current,layout=(string)layouts.SelectedItem});};
            grid.Controls.Add(Pair(files,open,82),0,1);
            var label=new Label{Text="布局",TextAlign=ContentAlignment.MiddleLeft,Dock=DockStyle.Fill};
            var layoutRow=Pair(label,layouts,0);grid.Controls.Add(layoutRow,0,2);
            grid.Controls.Add(new Label{Text="文字、图块名或 #句柄",ForeColor=ink,TextAlign=ContentAlignment.BottomLeft,Dock=DockStyle.Fill},0,3);
            input.Dock=DockStyle.Fill;input.MaxLength=256;input.AccessibleName="定位目标";
            input.Margin=new Padding(3,6,3,2);
            input.KeyDown+=(s,e)=>{
                if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;Search();}
                else if(e.KeyCode==Keys.Escape){e.SuppressKeyPress=true;input.Clear();ResetRows();}
            };
            input.TextChanged+=(s,e)=>{if(!syncing){ResetRows();Message("回车定位，重名时点选下方结果。",false);}};
            grid.Controls.Add(Pair(input,Make("定位",Search,true),82),0,4);
            status.Dock=DockStyle.Fill;status.TextAlign=ContentAlignment.MiddleLeft;
            status.AutoEllipsis=true;status.UseMnemonic=false;
            grid.Controls.Add(status,0,5);
            var surface=new System.Windows.Forms.Panel{Dock=DockStyle.Fill,BackColor=Color.FromArgb(244,248,250)};
            empty.ForeColor=Color.FromArgb(78,98,115);empty.TextAlign=ContentAlignment.MiddleCenter;
            empty.Text="试试输入   定位文字 办公室\r\n也可以直接输入图块名或 #2CE";
            empty.Dock=DockStyle.Fill;
            list.Dock=DockStyle.Fill;list.BorderStyle=BorderStyle.None;list.FullRowSelect=true;
            list.View=View.Details;list.MultiSelect=false;list.HideSelection=false;list.ShowItemToolTips=true;
            list.Columns.Add("图层");list.Columns.Add("中心位置");list.Columns.Add("编号");
            list.SizeChanged+=(s,e)=>{int w=Math.Max(180,list.ClientSize.Width-22);list.Columns[0].Width=w*34/100;list.Columns[1].Width=w*43/100;list.Columns[2].Width=w*23/100;};
            list.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left)Choose(list.GetItemAt(e.X,e.Y));};
            list.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;Choose(list.FocusedItem);}};
            surface.Controls.Add(list);surface.Controls.Add(empty);grid.Controls.Add(surface,0,6);
            selection.Dock=DockStyle.Fill;selection.TextAlign=ContentAlignment.MiddleLeft;
            selection.ForeColor=ink;selection.AutoEllipsis=true;selection.UseMnemonic=false;
            grid.Controls.Add(selection,0,7);
            back=Make("返回上个位置",()=>Apply(new NavRequest{action="back"}),false);
            clear=Make("取消选择",()=>Apply(new NavRequest{action="clear",file=current}),false);
            grid.Controls.Add(Pair(back,clear,-1),0,8);
            tips.SetToolTip(input,"例如  切到「PN-A2」布局，定位文字「LOBBY」");
            timer.Tick+=(s,e)=>SyncFromCad();
            VisibleChanged+=(s,e)=>{timer.Enabled=Visible;if(Visible)SyncFromCad();};
            Disposed+=(s,e)=>{timer.Dispose();tips.Dispose();};
            ResetRows();Message("选好图纸和布局，输入要找的内容。",false);
            ResumeLayout(true);
        }
        static TableLayoutPanel Pair(Control a,Control b,int width){
            var row=new TableLayoutPanel{RowCount=1,ColumnCount=2,Margin=Padding.Empty,Dock=DockStyle.Fill};
            row.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            row.ColumnStyles.Add(width==0?new ColumnStyle(SizeType.Absolute,50):new ColumnStyle(SizeType.Percent,width<0?50:100));
            row.ColumnStyles.Add(width>0?new ColumnStyle(SizeType.Absolute,width):new ColumnStyle(SizeType.Percent,width<0?50:100));
            row.Controls.Add(a,0,0);row.Controls.Add(b,1,0);return row;
        }
        Button Make(string name,Action action,bool primary){
            var b=new Button{Dock=DockStyle.Fill,FlatStyle=FlatStyle.Flat,BackColor=primary?sea:Color.White,ForeColor=primary?Color.White:ink,
                Text=name,AccessibleName=name,UseVisualStyleBackColor=false,UseCompatibleTextRendering=true,
                TextAlign=ContentAlignment.MiddleCenter,Margin=new Padding(3,2,3,2)};
            b.FlatAppearance.BorderColor=primary?sea:Color.FromArgb(185,204,210);
            b.Click+=(s,e)=>{try{action();}catch(Exception ex){Message(ex.Message,true);}};
            return b;
        }
        void Open(){
            using(var dlg=new OpenFileDialog{Title="在当前 AutoCAD 打开图纸",Filter="AutoCAD 图纸 (*.dwg)|*.dwg",CheckFileExists=true,RestoreDirectory=true})
                if(dlg.ShowDialog(this)==DialogResult.OK)Apply(new NavRequest{action="open",file=dlg.FileName});
        }
        void Message(string text,bool warn){
            status.Text=text;status.ForeColor=warn?Color.FromArgb(155,76,18):sea;
            tips.SetToolTip(status,text);
        }
        void ResetRows(){list.Items.Clear();list.Visible=false;empty.Visible=true;}
        void Search(){
            try{
                var r=new NavRequest{action="locate",query=input.Text};
                var q=NavQuery.Parse(r);
                r.file=current;
                if(!String.IsNullOrEmpty(q.File)){
                    var matches=Navigation.Files().Where(f=>NavQuery.Same(Path.GetFileName(f),q.File)).ToArray();
                    NavQuery.Need(matches.Length<=1,"ambiguous_file","同名图纸不止一张，请选择完整路径。");
                    r.file=matches.Length==1?matches[0]:q.File;
                    NavQuery.Need(NavQuery.Same(r.file,current)||q.Layout!=null,"layout_required","跨图定位时请写明布局。");
                    r.action="go";
                    r.query=q.Search;
                }
                r.layout=q.Layout??layout;
                Apply(r);
            }catch(Exception ex){ResetRows();Message(ex.Message,true);}
        }
        void Choose(ListViewItem row){
            if(row==null||busy)return;
            var hit=row.Tag as NavHit;
            if(hit==null||!NavQuery.Same(layout,Navigation.CurrentLayout())){SyncFromCad();return;}
            if(!Navigation.Files().Any(f=>NavQuery.Same(f,hit.file))){ResetRows();Message("这张图已关闭，请重新搜索。",true);return;}
            Apply(new NavRequest{action="go",file=hit.file,layout=hit.layout,handle=hit.handle},true);
        }
        void Apply(NavRequest req,bool keep=false){
            if(busy||syncing)return;
            busy=true;
            try{
                req.expectedFile=current;
                var a=Navigation.Run(req);
                Display(a,keep);
                if(a.ok&&a.target!=null)Commands.Current.Window.Focus();
            }catch(Exception ex){Message(ex.Message,true);}
            finally{busy=false;}
        }
        internal void StartSearch(){
            if(!IsDisposed&&Visible){input.Focus();input.SelectAll();}
        }
        internal void Display(NavAnswer a,bool keep=false,bool assist=false){
            if(IsDisposed)return;
            Sync(true);
            if(assist&&a.candidates.Length>0&&!input.Focused){
                var first=a.candidates[0];
                input.Text=first.kind=="object"?"#"+first.handle:first.name;
            }
            if(!keep){
                ResetRows();
                foreach(var h in a.candidates){
                    var xy=String.Format("{0:0.##}, {1:0.##}",h.x,h.y);
                    list.Items.Add(new ListViewItem(new[]{h.layer,xy,"#"+h.handle}){Tag=h,ToolTipText=h.name+"  /  "+h.layout+"  /  "+xy});
                }
            }
            if(list.Items.Count>0){list.Visible=true;empty.Visible=false;}
            if(a.target!=null)foreach(ListViewItem row in list.Items)row.Selected=((NavHit)row.Tag).handle==a.target.handle;
            var message=a.message;
            if(a.code=="ambiguous"&&a.candidates.Length>0){
                var h=a.candidates[0];
                message=Path.GetFileName(h.file)+"  /  "+h.layout+"  /  "+h.name+"\r\n"+a.message;
            }
            Message(message,!a.ok&&a.code!="ambiguous");
        }
        internal void SyncFromCad(){
            if(busy||syncing||IsDisposed||files.DroppedDown||layouts.DroppedDown)return;
            try{Sync(false);}catch(Exception ex){Message(ex.Message,true);}
        }
        void Sync(bool force){
            var d=Commands.Current;
            if(!Navigation.Ready(d))return;
            syncing=true;
            try{
                var docs=Navigation.Files();var now=Navigation.Name(d);var tab=Navigation.CurrentLayout();
                if(force||documents==null||!docs.SequenceEqual(documents)||current!=now||layout!=tab){
                    if(!force&&(current!=now||layout!=tab)){ResetRows();Message("输入目标，回车定位。",false);}
                    current=now;layout=tab;documents=docs;
                    files.Items.Clear();files.Items.AddRange(docs);files.SelectedItem=current;
                    tips.SetToolTip(files,current);
                    layouts.Items.Clear();layouts.Items.AddRange(Navigation.Layouts(d.Database));layouts.SelectedItem=tab;
                }
                var ids=Navigation.Pick(d);
                string line=ids.Length==0?"未选择对象":ids.Length+" 个已选    "+String.Join("  ",ids.Take(3).Select(x=>"#"+x.Handle));
                if(selection.Text!=line)selection.Text=line;
                back.Enabled=Navigation.CanReturn;clear.Enabled=ids.Length>0;
            }finally{syncing=false;}
        }
    }
}
