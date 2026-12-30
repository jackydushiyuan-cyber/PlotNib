using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using UI=Autodesk.AutoCAD.ApplicationServices.Application;

namespace PlotNib {
    internal static class ProjectUI {
        internal enum PickMode { Enroll, Baseline, Inspect }
        internal static string ReviewCommit(ProjectStamp basis,List<SheetStatus> rows,Func<SheetStatus,string> preview){
            int changed=rows.Count(r=>r.Changed),outside=rows.Count(r=>r.External);
            using(var f=WorkUI.FormFor("核对整套提交    "+basis.Code,793,475)){
                var title=new Label{Dock=DockStyle.Top,Height=34,ForeColor=WorkUI.Sea,TextAlign=ContentAlignment.MiddleLeft,
                    Text=rows.Count+" 张图    外部改动 "+outside+"    已保存 "+(changed-outside)+"    未变 "+(rows.Count-changed)};
                var info=new Label{Dock=DockStyle.Top,Height=36,AutoEllipsis=true,UseMnemonic=false,
                    Text=changed==0?"图纸没有变化。本次仅建立一个阶段节点，沿用已有单图版本。":
                    outside>0?"提交时一并接入外部改动，保留旧版本。只记录已保存的内容，原 DWG 保持不变。":
                    "提交各图已保存的版本。选中有改动的图纸，可在浏览器中对照差异。"};
                var table=new ListView{Dock=DockStyle.Fill,View=View.Details,MultiSelect=false,FullRowSelect=true,HideSelection=false,
                    HeaderStyle=ColumnHeaderStyle.Nonclickable,BorderStyle=BorderStyle.FixedSingle,ShowItemToolTips=true};
                table.Columns.Add("图纸",252);table.Columns.Add("状态",110);table.Columns.Add("单图版本",136);table.Columns.Add("内容摘要",228);
                table.Resize+=(o,e)=>table.Columns[0].Width=Math.Max(154,table.ClientSize.Width-
                    table.Columns[1].Width-table.Columns[2].Width-table.Columns[3].Width-SystemInformation.VerticalScrollBarWidth-4);
                int first=-1;
                foreach(var r in rows){
                    string state=r.External?"外部改动":!r.Changed?"未变":r.Local.Action==History.ExternalAction?"已接入":"已保存";
                    string version=r.Last.Code+(r.External?" → 待接入":r.Changed?" → "+r.Local.Code:"");
                    string digest=r.Last.Sha.Substring(0,9)+(r.Last.Sha==r.DiskSha?"":" → "+r.DiskSha.Substring(0,9));
                    var entry=new ListViewItem(new[]{r.Last.Name,state,version,digest}){Tag=r,ToolTipText=r.Caption};
                    if(r.Changed){
                        if(first<0)first=table.Items.Count;
                        entry.ForeColor=r.External?Color.FromArgb(144,75,14):WorkUI.Sea;
                    }
                    table.Items.Add(entry);
                }
                var description=new Label{Dock=DockStyle.Bottom,Height=34,TextAlign=ContentAlignment.MiddleLeft};
                var note=new TextBox{Dock=DockStyle.Bottom,MaxLength=140,AccessibleName="提交说明"};
                Button ok;var bar=WorkUI.Buttons(f,changed==0?"建立节点":outside>0?"接入并提交":"提交整套",out ok);
                var compare=WorkUI.Button("查看差异");compare.Enabled=false;compare.Visible=changed!=0;
                bar.Controls.Add(compare);
                note.TextChanged+=(o,e)=>{
                    description.Text="提交说明    "+note.TextLength+" / 140";
                    ok.Enabled=!String.IsNullOrWhiteSpace(note.Text)&&note.TextLength<=140&&!note.Text.Any(Char.IsControl);
                };
                note.Text=changed==0?"阶段核对":changed==1?Path.GetFileNameWithoutExtension(rows.First(r=>r.Changed).Last.Name)+" 调整":
                    "更新 "+changed+" 张图纸"+(outside>0?"，其中 "+outside+" 张为外部改动":"");
                if(note.TextLength>140)note.Text="更新 1 张图纸";
                table.SelectedIndexChanged+=(o,e)=>compare.Enabled=table.SelectedItems.Count==1&&((SheetStatus)table.SelectedItems[0].Tag).Changed;
                compare.Click+=(o,e)=>{
                    if(table.SelectedItems.Count!=1)return;
                    var selected=(SheetStatus)table.SelectedItems[0].Tag;
                    try{
                        f.UseWaitCursor=true;
                        string page=preview(selected);
                        Codec.Require(Path.IsPathRooted(page)&&File.Exists(page)&&ProjectStore.Same(Path.GetExtension(page),".html"),"找不到本机差异页。");
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page){UseShellExecute=true});
                        info.Text="已在浏览器打开 "+selected.Last.Name+" 的对照页。核对后可回到这里提交整套。";
                    }catch(Exception ex){info.Text="预览未完成。"+ex.Message;}
                    finally{f.UseWaitCursor=false;}
                };
                table.DoubleClick+=(o,e)=>{if(compare.Enabled)compare.PerformClick();};
                f.Controls.Add(table);f.Controls.Add(info);f.Controls.Add(title);
                f.Controls.Add(description);f.Controls.Add(note);f.Controls.Add(bar);
                f.Shown+=(o,e)=>{
                    if(first>=0){table.Items[first].Selected=true;table.EnsureVisible(first);}
                    note.Focus();note.SelectAll();
                };
                return UI.ShowModalDialog(f)==DialogResult.OK&&ok.Enabled?note.Text.Trim():null;
            }
        }
        public static string[] ChooseSheets(string directory,string current,string[] files,PickMode mode=PickMode.Enroll){
            bool enroll=mode==PickMode.Enroll,inspect=mode==PickMode.Inspect;
            string verb=enroll?"纳入":inspect?"检查":"导出";
            string help=enroll?"只为勾选的 DWG 启用本地记录。取已保存的图纸，外参需单独纳入。":
                inspect?"检查已提交的图纸。只读本机比较副本，跳过需要专业宿主处理的图纸。":
                "仅导出图名、图纸摘要和项目版本，不含图元与文件路径。";
            using(var form=WorkUI.FormFor(enroll?"选择项目图纸":inspect?"检查试改兼容性":"选择试改基线图纸",670,489)){
                var caption=new Label{Text=help+"\r\n"+directory,
                    Dock=DockStyle.Top,AutoEllipsis=true,Height=58,UseMnemonic=false};
                var list=new CheckedListBox{Dock=DockStyle.Fill,CheckOnClick=true,HorizontalScrollbar=true,IntegralHeight=false};
                int active=Array.FindIndex(files,s=>ProjectStore.Same(s,current));
                Codec.Require(active>=0,"当前图纸不在此文件夹中。");
                for(int i=0;i<files.Length;i++)list.Items.Add(files[i],i==active);
                Button ok;var footer=WorkUI.Buttons(form,enroll?"建立项目":inspect?"检查兼容性":"导出基线",out ok);
                var all=WorkUI.Button("全选");var one=WorkUI.Button("仅当前图");
                all.Size=one.Size=new Size(92,34);
                footer.Controls.Add(one);footer.Controls.Add(all);
                list.ItemCheck+=(o,e)=>{
                    if(enroll&&e.Index==active)e.NewValue=CheckState.Checked;
                    if(e.NewValue!=e.CurrentValue){
                        int count=list.CheckedItems.Count+(e.NewValue==CheckState.Checked?1:-1);
                        ok.Text=verb+" "+count+" 张";ok.Enabled=count>0&&count<=ProjectStore.MaxSheets;
                    }
                };
                all.Click+=(o,e)=>{for(int i=0;i<files.Length;i++)list.SetItemChecked(i,true);};
                one.Click+=(o,e)=>{for(int i=0;i<files.Length;i++)list.SetItemChecked(i,i==active);};
                form.Controls.Add(list);form.Controls.Add(caption);form.Controls.Add(footer);
                if(UI.ShowModalDialog(form)!=DialogResult.OK)return null;
                return list.CheckedItems.Cast<string>().ToArray();
            }
        }
        public static int OfficeChoice(){
            using(var f=WorkUI.FormFor("PlotNib    五层办公楼草图",580,458)){
                var viewport=new System.Windows.Forms.Panel{Dock=DockStyle.Fill,AutoScroll=true};
                var grid=new TableLayoutPanel{Dock=DockStyle.Top,ColumnCount=1,RowCount=7};
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                f.MinimumSize=new Size(360,245);
                for(int i=0;i<7;i++)grid.RowStyles.Add(new RowStyle(SizeType.Absolute,40));
                grid.Controls.Add(new Label{Text="选择起步方式。新图将保存到独立项目，当前图保持原样。",ForeColor=WorkUI.Sea,
                    TextAlign=ContentAlignment.MiddleLeft,Dock=DockStyle.Fill},0,0);
                string[] options={"打开五图起步页    预览、关联规范并导出参数",
                    "导入参数创建    选择起步页或外部 AI 导出的 JSON",
                    "使用默认尺寸创建    窗宽 1800，层高 3600，门厅退距 1500 mm",
                    "浏览本机图库    只读查看 DWG，选取办公桌椅",
                    "使用图库创建    依次选择五图参数、选型清单、原图库"};
                int choice=-1;
                for(int i=0;i<options.Length;i++){
                    int index=i;var b=WorkUI.Button(options[i],i==0);b.Dock=DockStyle.Fill;
                    b.Click+=(o,e)=>{choice=index;f.DialogResult=DialogResult.OK;};
                    grid.Controls.Add(b,0,i+1);
                }
                var cancel=WorkUI.Button("取消");cancel.DialogResult=DialogResult.Cancel;
                cancel.Anchor=AnchorStyles.Right;grid.Controls.Add(cancel,0,6);f.CancelButton=cancel;
                // Preserve the seven-row layout when space allows. Keep each label
                // readable when the user scales just the text or reduces window height.
                bool resizing=false;
                Action fit=()=>{
                    if(resizing||viewport.ClientSize.Width<=0)return;
                    resizing=true;grid.SuspendLayout();
                    try{
                        int width=Math.Max(80,viewport.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-22);
                        int available=viewport.ClientSize.Height,total=0;
                        for(int i=0;i<7;i++){
                            var c=grid.Controls[i];
                            int text=TextRenderer.MeasureText(c.Text,f.Font,new Size(width,Int32.MaxValue),
                                TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height;
                            int h=Math.Max(34,text+12);
                            if(i==6)cancel.Height=h;
                            int row=Math.Max(h+c.Margin.Vertical,available*(i==0?16:14)/100);
                            grid.RowStyles[i].Height=row;total+=row;
                        }
                        grid.Height=Math.Max(available,total);
                    }finally{grid.ResumeLayout(true);resizing=false;}
                };
                viewport.ClientSizeChanged+=(o,e)=>fit();grid.FontChanged+=(o,e)=>fit();
                viewport.Controls.Add(grid);f.Controls.Add(viewport);fit();
                return UI.ShowModalDialog(f)==DialogResult.OK?choice:-1;
            }
        }
        public static bool Text(string title,string body,string confirm=null,bool wrap=false){
            using(var f=WorkUI.FormFor(title,709,405)){
                var box=new TextBox{Text=body,ReadOnly=true,Multiline=true,MaxLength=Int32.MaxValue,ScrollBars=wrap?ScrollBars.Vertical:ScrollBars.Both,
                    BackColor=Color.White,ForeColor=WorkUI.Ink,Dock=DockStyle.Fill,WordWrap=wrap};
                Button ok;var footer=WorkUI.Buttons(f,confirm??"关闭",out ok);
                if(confirm==null)footer.Controls[1].Visible=false;
                if(wrap){
                    f.MinimumSize=new Size(360,245);
                    Action fit=()=>{
                        int h=Math.Max(34,f.Font.Height+12);
                        foreach(Button b in footer.Controls){
                            b.Height=h;b.Width=Math.Max(128,TextRenderer.MeasureText(b.Text,f.Font).Width+16);
                        }
                        footer.Height=h+Math.Max(12,ok.Margin.Vertical+footer.Padding.Vertical);
                    };
                    f.FontChanged+=(o,e)=>fit();fit();
                }
                f.Controls.Add(box);f.Controls.Add(footer);f.Shown+=(o,e)=>box.Select(0,0);
                return UI.ShowModalDialog(f)==DialogResult.OK;
            }
        }
    }

    internal sealed class ProjectPanel:UserControl {
        // Hints only. Confirmation always reads the whole set again under the
        // normal command path. No editor or WinForms object enters the worker.
        sealed class DiskWatch:IDisposable {
            sealed class Entry {
                public string Digest;
                public long Bytes,Time;
                public bool External,Conflict,Saved;
            }
            readonly ProjectStore store;
            readonly ProjectStamp stamp;
            readonly Action<int,int,int> show;
            readonly Timer timer=new Timer{Interval=550};
            readonly HashSet<string> dirty=new HashSet<string>(ProjectStore.Names);
            readonly Dictionary<string,Entry> known=new Dictionary<string,Entry>(ProjectStore.Names);
            FileSystemWatcher files;
            Task<Dictionary<string,Entry>> running;
            volatile bool stopped;
            bool refresh;
            public DiskWatch(Control owner,ProjectStore p,ProjectStamp s,Action<int,int,int> display){
                store=p;stamp=s;show=display;timer.Tick+=(o,e)=>Tick();
                try{
                    files=new FileSystemWatcher(p.DirectoryPath,"*.dwg"){SynchronizingObject=owner,
                        NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite|NotifyFilters.Size};
                    files.Created+=Changed;files.Deleted+=Changed;files.Changed+=Changed;
                    files.Renamed+=(o,e)=>{Mark(e.OldName);Mark(e.Name);};
                    files.Error+=(o,e)=>{if(!stopped){known.Clear();Refresh();}};
                    files.EnableRaisingEvents=true;
                }catch(Exception){if(files!=null)files.Dispose();files=null;}
            }
            public bool Matches(ProjectStore p,ProjectStamp s){
                return ProjectStore.Same(store.DirectoryPath,p.DirectoryPath)&&stamp.Id==s.Id;
            }
            void Changed(object sender,FileSystemEventArgs e){Mark(e.Name);}
            void Mark(string name){
                if(stopped||!stamp.Sheets.Any(s=>ProjectStore.Same(s.Name,name)))return;
                dirty.Add(name);timer.Stop();timer.Start();
            }
            public void Refresh(){
                refresh=true;timer.Start();
            }
            Entry Inspect(SheetRef sheet,Entry prior){
                var entry=new Entry();
                try{
                    var h=store.Sheet(sheet.Name);var file=new FileInfo(h.FilePath);
                    var local=h.Head();
                    if(!file.Exists||!h.Active||local==null||local.Number<sheet.Version){entry.Conflict=true;return entry;}
                    entry.Time=file.LastWriteTimeUtc.Ticks;entry.Bytes=file.Length;
                    entry.Digest=prior!=null&&prior.Digest!=null&&prior.Bytes==entry.Bytes&&prior.Time==entry.Time?
                        prior.Digest:h.ReviewDisk();
                    bool differs=local.Id!=sheet.Id;
                    entry.Conflict=differs&&entry.Digest!=local.Sha256;
                    entry.External=!differs&&entry.Digest!=local.Sha256;
                    entry.Saved=differs&&!entry.Conflict;
                }catch(Exception){entry.Conflict=true;}
                return entry;
            }
            void Tick(){
                if(stopped)return;
                if(running!=null){
                    if(!running.IsCompleted)return;
                    if(running.IsFaulted){running.Exception.Handle(ex=>true);known.Clear();}
                    else foreach(var pair in running.Result)known[pair.Key]=pair.Value;
                    running=null;
                }
                if(!refresh&&dirty.Count==0){
                    timer.Stop();
                    show(known.Values.Count(x=>x.External),known.Values.Count(x=>x.Saved),
                        known.Values.Count(x=>x.Conflict)+stamp.Sheets.Length-known.Count);
                    return;
                }
                // Unchanged files reuse their last digest on panel refresh only.
                // File events invalidate even a same-size, same-time replacement.
                var targets=stamp.Sheets.Where(s=>refresh||dirty.Contains(s.Name)).ToArray();
                var snapshot=new Dictionary<string,Entry>(known,ProjectStore.Names);
                foreach(var name in dirty)snapshot.Remove(name);
                dirty.Clear();refresh=false;
                running=Task.Run(()=>{
                    var result=new Dictionary<string,Entry>(ProjectStore.Names);
                    foreach(var sheet in targets){
                        if(stopped)break;
                        Entry prior;snapshot.TryGetValue(sheet.Name,out prior);
                        result.Add(sheet.Name,Inspect(sheet,prior));
                    }
                    return result;
                });
            }
            public void Dispose(){
                stopped=true;timer.Dispose();
                if(files!=null)files.Dispose();
            }
        }
        DiskWatch watch;
        readonly Label summary,hint;
        readonly ListView list;
        readonly Button commit,check,branch,receive,review,more;
        readonly ToolTip tips=new ToolTip();
        ProjectStamp head;
        string path;
        bool queued,all,interrupted;
        public ProjectPanel(){
            AutoScaleMode=AutoScaleMode.Dpi;Font=WorkUI.Normal;BackColor=Color.FromArgb(245,248,250);ForeColor=WorkUI.Ink;
            var grid=new TableLayoutPanel{ColumnCount=2,RowCount=6,Dock=DockStyle.Fill,AutoScroll=true,Padding=new Padding(9,5,9,7)};
            for(int i=0;i<2;i++)grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            foreach(var n in new[]{60,42,-1,42,42,48})grid.RowStyles.Add(n<0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,n));
            summary=new Label{TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,AutoEllipsis=true,ForeColor=WorkUI.Sea,Dock=DockStyle.Fill};
            grid.Controls.Add(summary,0,0);
            var start=WorkUI.Button("新建办公楼草图");start.Dock=DockStyle.Fill;
            start.Click+=(o,e)=>{
                try{
                    var active=Commands.Current;
                    Codec.Require(active!=null&&active.Editor.IsQuiescent,"请先结束当前命令。");
                    active.SendStringToExecute("DWGOFFICE ",true,false,false);
                }catch(Exception ex){hint.Text=ex.Message;}
            };
            tips.SetToolTip(start,"从默认或自选参数建立新的五图项目，当前图保持原样");
            grid.Controls.Add(start,1,0);
            list=new ListView{View=View.Details,Dock=DockStyle.Fill,MultiSelect=false,FullRowSelect=true,ShowItemToolTips=true,
                BorderStyle=BorderStyle.FixedSingle,HideSelection=false};
            list.Columns.Add("整套",65);list.Columns.Add("提交时间",99);list.Columns.Add("说明",141);
            list.Resize+=(o,e)=>{list.Columns[2].Width=Math.Max(102,list.ClientSize.Width-list.Columns[0].Width-list.Columns[1].Width-4);};
            grid.Controls.Add(list,0,2);grid.SetColumnSpan(list,2);
            list.DoubleClick+=(o,e)=>{if(more.Enabled)Dispatch("DWGPDIFF",true);};
            Func<int,int,string,string,Action,Button> add=(col,row,label,tip,fn)=>{
                var b=WorkUI.Button(label,col==0&&row==1);b.Dock=DockStyle.Fill;b.Click+=(o,e)=>fn();tips.SetToolTip(b,tip);
                grid.Controls.Add(b,col,row);return b;
            };
            commit=add(0,1,"建立项目","核对整套图纸、预览差异，一次接入外部改动并提交",()=>Dispatch(interrupted?"DWGPRECOVER":head==null?"DWGPINIT":"DWGPCOMMIT"));
            check=add(1,1,"项目状态","核对外部改动、已保存版本与最近一次整套提交",()=>Dispatch("DWGPSTATUS"));
            branch=add(0,3,"新建工作副本","从选定项目版本分出独立文件，供人或 AI 试改",()=>Dispatch("DWGWTNEW",true));
            receive=add(1,3,"接收当前图改动","按图元核对副本提交，应用到当前图后再保存",()=>Dispatch("DWGWTMERGE"));
            review=add(0,4,"网页看图","从选定版本与另一个项目版本或副本生成离线对照页",()=>Dispatch("DWGPAGE",true));
            more=add(1,4,"更多操作  ▾","比较、回退、导出与校验",()=>MenuForSet());
            hint=new Label{TextAlign=ContentAlignment.MiddleLeft,Dock=DockStyle.Fill,ForeColor=Color.FromArgb(77,96,114),UseMnemonic=false,AutoEllipsis=true};
            grid.Controls.Add(hint,0,5);grid.SetColumnSpan(hint,2);
            Controls.Add(grid);
            VisibleChanged+=(o,e)=>{if(Visible)Schedule();else StopWatch();};
            HandleDestroyed+=(o,e)=>StopWatch();
            Disposed+=(o,e)=>{StopWatch();tips.Dispose();};
        }
        void StopWatch(){
            if(watch!=null)watch.Dispose();watch=null;
        }
        void DiskSummary(int external,int saved,int conflict){
            if(IsDisposed||!Visible||!check.Enabled||head==null||interrupted)return;
            commit.Text=external!=0&&conflict==0?"接入并提交":"提交整套";
            if(!String.IsNullOrEmpty(Commands.LastError))return;
            hint.Text=conflict>0?conflict+" 张图需先核对。点击“项目状态”查看。":
                external>0?"发现 "+external+" 张外部改动。点击“接入并提交”核对差异。":
                saved>0?saved+" 张已保存，尚未提交整套。":
                head.Origin==null?"双击版本可对照。保存图纸后，点击“提交整套”留版。":"先在副本提交整套，再回到主项目接收改动。";
            tips.SetToolTip(hint,hint.Text);
        }
        void MenuForSet(){
            var menu=new ContextMenuStrip{Font=Font};
            Action<string,string,bool> item=(title,cmd,stamp)=>{
                var it=menu.Items.Add(title);it.Click+=(o,e)=>Dispatch(cmd,stamp);
                if(cmd=="DWGWTDIFF"&&head.Origin!=null)it.Enabled=false;
            };
            item("对照两个项目版本","DWGPDIFF",true);
            item("打开整套会审…","DWGSETVIEW",false);
            if(head.Origin==null){
                item("检查试改兼容性…","DWGWTSCAN",false);
                item("导出多图试改基线…","DWGWTBASE",false);
                item("在新副本中试改多张图…","DWGWTAPPLY",false);
            }
            var windows=new ToolStripMenuItem("平立面窗核对");
            menu.Items.Add(windows);
            Action<string,string> addWindow=(label,command)=>{
                var entry=windows.DropDownItems.Add(label);
                entry.Click+=(o,e)=>Dispatch(command);
            };
            addWindow("从当前平面查找立面候选…","DWGWINREVIEW");
            addWindow("确认一对窗的关联…","DWGWINLINK");
            addWindow("核查已登记的窗","DWGWINCHECK");
            addWindow("重新确认当前平面的关联…","DWGWINRELINK");
            addWindow("撤销一条关联…","DWGWINUNLINK");
            if(head.Origin==null)item("查看工作副本的提交","DWGWTSTATUS",false);
            item("当前图与工作副本比较","DWGWTDIFF",false);
            item("导出选中版本的 DWG","DWGPEXPORT",true);
            item("校验项目和空间占用","DWGPVERIFY",false);
            menu.Items.Add(all?"仅最近项目版本":"显示全部项目版本").Click+=(o,e)=>{all=!all;Reload();};
            menu.Items.Add(new ToolStripSeparator());
            item("整套回退到选中版本…","DWGPRESTORE",true);
            menu.Closed+=(o,e)=>BeginInvoke(new Action(()=>menu.Dispose()));
            menu.Show(more,0,more.Height);
        }
        void Dispatch(string cmd,bool selected=false){
            try{
                var doc=Commands.Current;
                Codec.Require(doc!=null&&doc.Editor.IsQuiescent&&ProjectStore.Same(Commands.For(doc).FilePath,path),"请结束当前命令或刷新图纸。");
                var stamp=selected&&list.SelectedItems.Count==1?(ProjectStamp)list.SelectedItems[0].Tag:null;
                if(selected)Codec.Require(stamp!=null,"请先选择一条项目版本。");
                Commands.ProjectButton=new Commands.ProjectRequest{Doc=doc,File=path,Command=cmd,Head=head==null?null:head.Id,Stamp=stamp};
                try{doc.SendStringToExecute(cmd+" ",true,false,false);}
                catch{Commands.ProjectButton=null;throw;}
            }catch(Exception e){hint.Text=e.Message;tips.SetToolTip(hint,e.Message);}
        }
        public void Schedule(){
            if(IsDisposed||!Visible||!IsHandleCreated||queued)return;queued=true;
            BeginInvoke(new Action(()=>{queued=false;if(!IsDisposed&&Visible)Reload();}));
        }
        public void Reload(){
            var selected=list.SelectedItems.Count==1?(ProjectStamp)list.SelectedItems[0].Tag:null;
            var prev=head;
            bool observing=false;
            head=null;interrupted=false;
            foreach(var c in new[]{commit,check,branch,receive,review,more})c.Enabled=false;
            list.BeginUpdate();
            try{
                list.Items.Clear();
                var doc=Commands.Current;var h=Commands.For(doc);
                if(path!=h.FilePath){all=false;selected=null;}
                path=h.FilePath;
                var p=new ProjectStore(Path.GetDirectoryName(path));
                interrupted=p.Pending;
                commit.Enabled=!doc.IsReadOnly;commit.Text=interrupted?"恢复中断操作":"建立项目";
                var folder=Path.GetFileName(p.DirectoryPath);
                if(interrupted){summary.Text=folder+"\r\n发现未完成的整套回退";hint.Text="请先恢复中断操作，然后再保存或提交。";return;}
                if(!p.Exists){
                    summary.Text=folder+"\r\n选择要一起留版的图纸";
                    hint.Text="只对勾选的同目录图纸启用记录。保存图纸后再提交整套。";return;
                }
                var entries=p.Versions();head=entries.Last();
                bool included=head.Sheets.Any(s=>ProjectStore.Same(s.Name,h.Name));
                commit.Text="提交整套";commit.Enabled=included&&!doc.IsReadOnly;
                check.Enabled=more.Enabled=included;
                branch.Enabled=receive.Enabled=included&&head.Origin==null&&!doc.IsReadOnly;
                review.Enabled=included;
                var limit=all?entries.Count:Math.Min(entries.Count,100);
                foreach(var s in entries.AsEnumerable().Reverse().Take(limit)){
                    var it=new ListViewItem(new[]{s.Code,s.Date,s.Action+"  "+s.Note}){Tag=s,ToolTipText=s.Description};
                    list.Items.Add(it);
                    if((prev==null||head.Id!=prev.Id||selected==null)?s.Id==head.Id:s.Id==selected.Id)it.Selected=true;
                }
                summary.Text=(head.Origin==null?"主项目    "+folder:"工作副本    "+head.Label)+"\r\n"+head.Code+"    "+head.Sheets.Length+" 张图    "+head.Note;
                hint.Text=!included?"当前图纸未纳入本项目，请打开已选图纸。":"提交前可查看差异，一次接入整套外部改动。";
                if(included&&Visible&&IsHandleCreated){
                    if(watch!=null&&!watch.Matches(p,head))StopWatch();
                    if(watch==null)watch=new DiskWatch(this,p,head,DiskSummary);
                    watch.Refresh();observing=true;
                }
            }catch(Exception e){summary.Text="项目";hint.Text=e.Message;}
            finally{
                if(!observing)StopWatch();
                if(!String.IsNullOrEmpty(Commands.LastError))hint.Text=Commands.LastError;
                tips.SetToolTip(hint,hint.Text);tips.SetToolTip(summary,summary.Text);list.EndUpdate();
            }
        }
    }
}
