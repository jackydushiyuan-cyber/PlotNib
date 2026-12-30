using System;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using UI=Autodesk.AutoCAD.ApplicationServices.Application;
namespace PlotNib {
    internal static partial class WorkUI {
        internal static void Dispatch(string cmd,string head,string key=null,int step=0){
            var doc=Commands.Current;
            Codec.Require(doc!=null&&doc.Editor.IsQuiescent,"请结束命令并刷新当前图。");
            var history=Commands.For(doc);
            Codec.Require(!String.IsNullOrEmpty(head)&&history.Active,"请先启用本图记录。");
            var current=history.Head();
            Codec.Require(current!=null&&current.Id==head,"版本已变化，请刷新当前图。");
            Commands.Button=new Commands.Request{Doc=doc,Head=head,Key=key,Step=step,Command=cmd};
            try{doc.SendStringToExecute(cmd+" ",true,false,false);}
            catch{Commands.Button=null;throw;}
        }
        public static string TextInput(string title,int max,string suggestion=null){
            using(var f=FormFor(title,520,128)){
                f.FormBorderStyle=FormBorderStyle.FixedDialog;f.MaximizeBox=f.MinimizeBox=false;
                var box=new TextBox{MaxLength=max,Dock=DockStyle.Top};
                var tip=new Label{Dock=DockStyle.Top,Height=27,Text=title};
                Button ok;var footer=Buttons(f,"确定",out ok);ok.Enabled=false;
                box.TextChanged+=(sender,e)=>ok.Enabled=!String.IsNullOrWhiteSpace(box.Text);
                if(!String.IsNullOrWhiteSpace(suggestion))box.Text=suggestion.Substring(0,Math.Min(max,suggestion.Length));
                f.Controls.Add(box);f.Controls.Add(tip);f.Controls.Add(footer);
                f.AcceptButton=ok;f.Shown+=(sender,e)=>{box.Focus();box.SelectAll();};
                return UI.ShowModalDialog(f)==DialogResult.OK?box.Text:null;
            }
        }
        public static int Index(string title,IList<string> values){
            using(var f=FormFor(title,635,390)){
                var list=new ListBox{Dock=DockStyle.Fill,HorizontalScrollbar=true,IntegralHeight=false};
                var filter=new TextBox{Dock=DockStyle.Top,MaxLength=120};
                var label=new Label{Text="搜索记录",Height=23,Dock=DockStyle.Top};
                Button ok;var footer=Buttons(f,"选择",out ok);ok.Enabled=false;
                var indexes=new List<int>();
                Action refresh=()=>{
                    var q=filter.Text.Trim();ok.Enabled=false;indexes.Clear();list.BeginUpdate();
                    try{
                        list.Items.Clear();
                        for(int i=0;i<values.Count;i++)if(values[i].IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0){
                            indexes.Add(i);list.Items.Add(values[i]);
                        }
                        label.Text="搜索记录     "+indexes.Count+" / "+values.Count;
                    }finally{list.EndUpdate();}
                };
                filter.TextChanged+=(sender,e)=>refresh();refresh();
                list.SelectedIndexChanged+=(sender,e)=>ok.Enabled=list.SelectedIndex>=0;
                list.DoubleClick+=(sender,e)=>{if(ok.Enabled)ok.PerformClick();};
                f.Controls.Add(list);f.Controls.Add(filter);f.Controls.Add(label);f.Controls.Add(footer);f.AcceptButton=ok;
                return UI.ShowModalDialog(f)==DialogResult.OK&&list.SelectedIndex>=0?indexes[list.SelectedIndex]:-1;
            }
        }
        static string Describe(Shape s){return s==null?"不存在":s.Describe();}
        // The worker only reads immutable on-disk history. No AutoCAD objects
        // cross the thread boundary, and the modal dialog always waits for exit.
        public static void Verify(History history,ProjectStore project=null){
            using(var f=FormFor("检查历史与空间占用",665,418))
            using(var stop=new System.Threading.CancellationTokenSource())
            using(var worker=new System.ComponentModel.BackgroundWorker{WorkerReportsProgress=true}){
                var bar=new ProgressBar{Dock=DockStyle.Top,Height=14};
                var text=new TextBox{Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,
                    BackColor=Color.White,Text="正在读取本机版本记录…"};
                var done=Button("停止检查");done.Dock=DockStyle.Bottom;
                f.Controls.Add(text);f.Controls.Add(bar);f.Controls.Add(done);
                bool running=true;
                Action cancel=()=>{stop.Cancel();done.Enabled=false;text.Text="正在停止检查…";};
                done.Click+=(o,e)=>{if(running)cancel();else f.Close();};
                f.FormClosing+=(o,e)=>{if(running){e.Cancel=true;cancel();}};
                worker.DoWork+=(o,e)=>{
                    int last=-1;
                    try{
                        Action<int,string> progress=(n,s)=>{if(last!=n){last=n;worker.ReportProgress(n,s);}};
                        e.Result=project!=null?project.Verify(stop.Token,progress).Summary():history.Verify(stop.Token,progress).Summary();
                    }
                    catch(OperationCanceledException){e.Cancel=true;}
                };
                worker.ProgressChanged+=(o,e)=>{if(running&&!stop.IsCancellationRequested){bar.Value=e.ProgressPercentage;text.Text=(string)e.UserState;}};
                worker.RunWorkerCompleted+=(o,e)=>{
                    running=false;done.Text="关闭";done.Enabled=true;
                    bar.Value=e.Cancelled||e.Error!=null?0:100;
                    text.Text=e.Cancelled?"已停止检查，文件保持原样。":e.Error!=null?"检查未通过\r\n"+e.Error.Message:(string)e.Result;
                };
                if(project!=null)text.Text="正在核对项目成员、历史内容与空间占用…";
                f.Shown+=(o,e)=>worker.RunWorkerAsync();
                UI.ShowModalDialog(f);
            }
        }
        public static void Inspect(Step step){
            ViewChanges("第 "+step.Number+" 步    "+Workspace.Title(step.Command),step.Items);
        }
        public static void ViewChanges(string title,IList<Change> items){
            using(var f=FormFor(title,779,468)){
                var text=new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,BackColor=Color.White,Dock=DockStyle.Fill,
                    MaxLength=Int32.MaxValue};
                var filter=new TextBox{Dock=DockStyle.Top,MaxLength=120};
                var legend=new Label{Dock=DockStyle.Top,Height=25};
                Action refresh=()=>{
                    var q=filter.Text.Trim();
                    var selected=items.Where(c=>q==""||(c.Label+" "+(c.Before==null?"":c.Before.Name+" "+c.Before.Layer)+
                        " "+(c.After==null?"":c.After.Name+" "+c.After.Layer)).IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0).Take(501).ToList();
                    legend.Text="搜索图元号、名称或图层    "+(selected.Count>500?"仅列出前 500 项":selected.Count+" / "+items.Count);
                    text.Text=selected.Count==0?(items.Count==0?"本次没有模型图元净变化。":"未找到相符的图元。"):
                        String.Join("\r\n\r\n",selected.Take(500).Select(c=>c.Label+"   "+Shape.Differences(c.Before,c.After)+
                            "\r\n修改前    "+Describe(c.Before)+"\r\n修改后    "+Describe(c.After)));
                };
                filter.TextChanged+=(o,e)=>refresh();refresh();
                var ok=Button("关闭");ok.Dock=DockStyle.Bottom;ok.DialogResult=DialogResult.OK;
                f.Controls.Add(text);f.Controls.Add(filter);f.Controls.Add(legend);f.Controls.Add(ok);f.CancelButton=ok;
                f.Shown+=(sender,e)=>{text.Select(0,0);filter.Focus();};
                UI.ShowModalDialog(f);
            }
        }
        public static List<Review> Choose(string title,List<Review> rows,bool stage,bool partial=false){
            using(var f=FormFor(title,904,513)){
                f.MinimumSize=new Size(730,405);
                var head=new Label{Dock=DockStyle.Top,Height=55,Text=title+"    ·    共 "+rows.Count+" 项    冲突 "+
                    rows.Count(r=>r.Status==Decision.Conflict)+" 项    需手动 "+rows.Count(r=>r.Status==Decision.Blocked)+" 项\r\n"+
                    (partial?"只勾选本次提交的模型图元。图层定义、布局等其他改动会一起保存。未选图元自动暂存并放回工作区。":
                     stage?"按图元保留当前修改。暂存并移开会把勾选项恢复至本批修改前。":"默认只勾选可用项。冲突时不勾选保留当前，勾选后需再次确认。同号新增会保留两份。")};
                var list=new ListView{CheckBoxes=true,FullRowSelect=true,MultiSelect=false,View=View.Details,HideSelection=false,Dock=DockStyle.Fill,
                    ShowItemToolTips=true,BorderStyle=BorderStyle.FixedSingle};
                list.Columns.Add("处理",119);list.Columns.Add("操作",56);list.Columns.Add("图元号",84);list.Columns.Add("图元 / 图层",236);list.Columns.Add("说明",310);
                var info=new Label{Dock=DockStyle.Bottom,Height=86,Padding=new Padding(3,6,3,0),AutoEllipsis=true};
                Button ok;var bottom=Buttons(f,stage?"确认暂存":"应用到工作区",out ok);
                var none=Button("全不选");var safe=Button(partial?"反选":"只选可用项");bottom.Controls.Add(none);bottom.Controls.Add(safe);
                var entries=new List<ListViewItem>();
                foreach(var row in rows){
                    var c=row.Delta;
                    var item=new ListViewItem(new[]{row.StatusText,c.Action,"#"+c.Handle,(c.After??c.Before).Description,row.Why}){Tag=row,ToolTipText=row.Details};
                    if(row.Status==Decision.Conflict)item.ForeColor=Color.DarkRed;
                    if(row.Status==Decision.Blocked||row.Status==Decision.Same)item.ForeColor=Color.Gray;
                    item.Checked=!partial&&row.Status==Decision.Ready;entries.Add(item);
                }
                list.Items.AddRange(entries.ToArray());
                bool batch=false;
                Action update=()=>{var n=list.CheckedIndices.Count;ok.Text=(partial?"分批提交":stage?"确认暂存":"应用到工作区")+" ("+n+")";ok.Enabled=n>0&&(!partial||n<rows.Count);};
                ok.Width=177;
                list.ItemCheck+=(sender,e)=>{
                    var r=(Review)list.Items[e.Index].Tag;
                    if(r.Status==Decision.Same||r.Status==Decision.Blocked)e.NewValue=CheckState.Unchecked;
                };
                list.ItemChecked+=(sender,e)=>{if(!batch)update();};
                Action<bool> select=available=>{
                    batch=true;list.BeginUpdate();
                    try{foreach(var item in entries)item.Checked=available&&((Review)item.Tag).Status==Decision.Ready&&(!partial||!item.Checked);}
                    finally{batch=false;list.EndUpdate();update();}
                };
                safe.Click+=(sender,e)=>select(true);none.Click+=(sender,e)=>select(false);
                list.SelectedIndexChanged+=(sender,e)=>{
                    if(list.SelectedItems.Count==0)return;
                    var item=(Review)list.SelectedItems[0].Tag;
                    info.Text=stage?"修改前    "+Describe(item.Delta.Before)+"\r\n修改后    "+Describe(item.Delta.After):
                        "起点    "+Describe(item.Delta.Before)+"\r\n当前    "+Describe(item.Current)+"\r\n目标    "+Describe(item.Delta.After);
                };
                f.Controls.Add(list);f.Controls.Add(info);f.Controls.Add(head);f.Controls.Add(bottom);
                f.Shown+=(sender,e)=>{update();if(entries.Count>0)entries[0].Selected=true;};
                f.FormClosing+=(sender,e)=>{
                    if(f.DialogResult!=DialogResult.OK)return;
                    var chosen=list.CheckedItems.Cast<ListViewItem>().Select(x=>(Review)x.Tag).ToList();
                    var conflicts=chosen.Count(r=>r.Status==Decision.Conflict);
                    var deleted=chosen.Count(r=>stage?r.Delta.Before==null:r.Delta.After==null);
                    if(chosen.Count==0){e.Cancel=true;return;}
                    if(conflicts>0||(!stage&&deleted>0)||title.StartsWith("暂存并")){
                        string msg=(stage?"暂存校验后将从当前图移开所选修改。":"选择了 "+conflicts+" 个冲突项，将以勾选的目标为准。同号新对象另建一份。")+
                            "\n将从当前图删除 "+deleted+" 个对象。确认继续？";
                        if(MessageBox.Show(f,msg,"确认修改范围",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)e.Cancel=true;
                    }
                };
                if(UI.ShowModalDialog(f)!=DialogResult.OK)return null;
                return list.CheckedItems.Cast<ListViewItem>().Select(x=>(Review)x.Tag).ToList();
            }
        }
    }
    internal sealed class WorkPanel:UserControl {
        readonly Label status;
        readonly ListView list;
        readonly Button revert;
        readonly List<Button> controls=new List<Button>();
        bool queued;
        string head;
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=180};
        public WorkPanel(){
            AutoScaleMode=AutoScaleMode.Dpi;Font=WorkUI.Normal;BackColor=Color.FromArgb(245,248,250);ForeColor=WorkUI.Ink;
            var grid=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=7,ColumnCount=2,Padding=new Padding(9,5,9,8),AutoScroll=true};
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            foreach(int n in new[]{57,41,-1,41,41,41,41})grid.RowStyles.Add(n<0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,n));
            status=new Label{TextAlign=ContentAlignment.MiddleLeft,Dock=DockStyle.Fill,ForeColor=WorkUI.Sea,AutoEllipsis=true};
            grid.Controls.Add(status,0,0);grid.SetColumnSpan(status,2);
            list=new ListView{View=View.Details,MultiSelect=false,FullRowSelect=true,Dock=DockStyle.Fill,ShowItemToolTips=true,HideSelection=false,BorderStyle=BorderStyle.FixedSingle};
            list.Columns.Add("步骤",55);list.Columns.Add("操作",108);list.Columns.Add("变动",150);
            list.Resize+=(o,e)=>list.Columns[2].Width=Math.Max(100,list.ClientSize.Width-168);
            grid.Controls.Add(list,0,2);grid.SetColumnSpan(list,2);
            Func<int,int,string,string,Button> add=(col,row,label,cmd)=>{
                var b=WorkUI.Button(label,cmd=="DWGCOMMIT");b.Dock=DockStyle.Fill;
                b.Click+=(o,e)=>{
                    try{
                        if(cmd=="inspect"){if(list.SelectedItems.Count>0)WorkUI.Inspect((Step)list.SelectedItems[0].Tag);return;}
                        int i=cmd=="DWGSTEP"&&list.SelectedItems.Count==1?((Step)list.SelectedItems[0].Tag).Number:0;
                        WorkUI.Dispatch(cmd,head,null,i);
                    }catch(Exception ex){status.Text=ex.Message;}
                };
                grid.Controls.Add(b,col,row);controls.Add(b);return b;
            };
            add(0,1,"提交版本","DWGCOMMIT");add(1,1,"分批提交","DWGPART");
            add(0,3,"查看选中步骤","inspect");revert=add(1,3,"撤回选中步骤","DWGSTEP");
            add(0,4,"查看净变化","DWGCHANGES");add(1,4,"核对工作区","DWGWORK");
            add(0,5,"暂存副本","DWGSTAGE");add(1,5,"暂存并移开","DWGSTASH");
            add(0,6,"取回暂存","DWGUNSTASH");add(1,6,"找回未提交","DWGRESUME");
            list.SelectedIndexChanged+=(o,e)=>revert.Enabled=list.SelectedItems.Count==1;
            list.DoubleClick+=(o,e)=>{if(list.SelectedItems.Count>0)WorkUI.Inspect((Step)list.SelectedItems[0].Tag);};
            Controls.Add(grid);timer.Tick+=(o,e)=>{timer.Stop();queued=false;Sync();};
            VisibleChanged+=(o,e)=>{if(Visible)Sync();};Disposed+=(o,e)=>timer.Dispose();
        }
        public void Queue(){if(queued||!Visible)return;queued=true;timer.Start();}
        public void Sync(){
            if(IsDisposed)return;
            list.BeginUpdate();
            try{
                var s=Commands.CurrentSpace;
                var selected=list.SelectedItems.Count==1?list.SelectedItems[0].Tag:null;
                list.Items.Clear();head=null;
                foreach(var b in controls)b.Enabled=s!=null;
                if(s==null){status.Text="回到版本页，先启用本图记录。";return;}
                head=s.Work.Base.Id;
                status.Text=s.Error!=""?s.Error:s.Work.Base.Lane+"  ·  "+s.Work.Base.Code+"    "+s.History.Name+"\r\n"+
                    (s.Count==0?"暂无未提交步骤。编辑后自动记录。":s.Summary);
                status.ForeColor=s.Error==""?WorkUI.Sea:Color.Maroon;
                foreach(var item in s.Work.Steps.AsEnumerable().Reverse().Take(300)){
                    var row=new ListViewItem(new[]{item.Number.ToString(),Workspace.Title(item.Command),Step.Summary(item.Items)}){Tag=item,
                        ToolTipText=item.When+"   "+item.Command+"\n"+String.Join("\n",item.Items.Take(10).Select(i=>i.Label))};
                    list.Items.Add(row);if(item==selected)row.Selected=true;
                }
            }catch(Exception ex){status.Text=ex.Message;}
            finally{list.EndUpdate();revert.Enabled=list.SelectedItems.Count==1;}
        }
    }
}
