using System;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using UI=Autodesk.AutoCAD.ApplicationServices.Application;

namespace PlotNib {
    // Catalog choices are a convenience. An origin is never inferred from the first window.
    internal static class WindowUI {
        static Label Text(string text,int h=28){
            return new Label{Dock=DockStyle.Top,Text=text,Height=h,UseMnemonic=false,AutoEllipsis=true,
                TextAlign=ContentAlignment.MiddleLeft};
        }
        static ComboBox Axis(IEnumerable<WindowInput> items) {
            var box=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDown,MaxLength=96};
            var candidates=items.Where(r=>r.Usable&&Math.Abs(r.Y1-r.Y2)<.01)
                .GroupBy(r=>ReviewAxis.Num(r.Y1)).OrderByDescending(g=>g.Count()).Take(100);
            foreach(var g in candidates)box.Items.Add("0,"+g.Key+",0");
            return box;
        }
        static Control Catalog(string file, List<WindowInput> data,ComboBox xy){
            var pane=new System.Windows.Forms.Panel{Dock=DockStyle.Fill,Padding=new Padding(6,0,6,0)};
            var list=new ListBox{Dock=DockStyle.Fill,IntegralHeight=false,HorizontalScrollbar=true};
            foreach(var entry in data.OrderByDescending(r=>r.Usable).ThenBy(r=>r.Y1).ThenBy(r=>r.X1).Take(2000))
                list.Items.Add(entry.Description);
            pane.Controls.Add(list);
            pane.Controls.Add(Text("可量取 "+data.Count(r=>r.Usable)+" 项    共 "+data.Count+" 项"+(data.Count>2000?"    仅列前 2000 项":"")));
            pane.Controls.Add(xy);
            pane.Controls.Add(Text(file,36));
            return pane;
        }
        static string Precise(ReviewAxis a){
            return String.Join(",",new[]{a.X,a.Y,a.Degrees}.Select(x=>x.ToString("R",System.Globalization.CultureInfo.InvariantCulture)));
        }
        public static WindowRegistration Setup(string plan,string front,List<WindowInput> p,List<WindowInput> f,WindowRegistration prior){
            using(var form=WorkUI.FormFor("跨图窗核对    统一基准",882,508)){
                form.MinimumSize=new Size(800,490);
                var scope=new TextBox{MaxLength=64,Dock=DockStyle.Top};
                var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
                grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));
                var x=Axis(p);var y=Axis(f);x.MaxLength=1536;
                if(prior!=null){scope.Text=prior.Scope;x.Text=Precise(prior.PlanAxis);y.Text=Precise(prior.FrontAxis);}
                grid.Controls.Add(Catalog("平面    "+plan,p,x),0,0);
                grid.Controls.Add(Catalog("立面    "+front,f,y),1,0);
                Button ok;var bottom=WorkUI.Buttons(form,"核对候选",out ok);
                var count=Text("分别输入基准坐标和角度。",38);
                Action refresh=()=>{
                    ok.Enabled=false;count.ForeColor=WorkUI.Ink;
                    try{
                        if(String.IsNullOrWhiteSpace(scope.Text)){count.Text="先填写楼层和墙面，避免跨层配错。";return;}
                        var reg=WindowRegistration.Setup(scope.Text,x.Text,y.Text);
                        int np=p.Count(v=>reg.MeasurePlan(v)!=null),nf=f.Count(v=>reg.MeasureFront(v)!=null);
                        ok.Enabled=true;
                        count.Text="在所选基准线上可比较    平面 "+np+" 项    立面 "+nf+" 项"+
                            (np==0||nf==0?"    请核对基准、分格和对象类型。":"    请确认两侧零点为同一轴线。");
                        count.ForeColor=np==0||nf==0?Color.Maroon:WorkUI.Sea;
                    }catch(System.IO.InvalidDataException ex){count.Text=ex.Message;}
                };
                using(var debounce=new Timer{Interval=220}){
                    debounce.Tick+=(s,e)=>{debounce.Stop();refresh();};
                    foreach(Control control in new Control[]{scope,x,y})control.TextChanged+=(s,e)=>{
                        ok.Enabled=false;debounce.Stop();debounce.Start();
                    };
                    form.Controls.Add(grid);
                    form.Controls.Add(Text("按 X,Y,角度 填写同一轴线零点与正向。单位 mm，角度从世界 X 轴逆时针计。下拉项需核实 X 偏移。"+
                        "\r\n平面可输入 0,-325,0|0,1475,0 共同比较平行墙。沿墙零点以第一条为准。立面只取一行，如 0,900,0。",66));
                    form.Controls.Add(scope);form.Controls.Add(Text("楼层与立面范围，例如 一层南立面 A 轴"));
                    form.Controls.Add(count);form.Controls.Add(bottom);
                    refresh();
                    if(UI.ShowModalDialog(form)!=DialogResult.OK)return null;
                }
                return WindowRegistration.Setup(Codec.Text(scope.Text,64),x.Text,y.Text);
            }
        }
        static ComboBox Pick(IEnumerable<WindowInput> data,Func<WindowInput,WindowMeasure> measure){
            var b=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList,DropDownWidth=660};
            foreach(var item in data.Select(v=>new Entry{Input=v,Measure=measure(v)}).Where(v=>v.Measure!=null).OrderBy(v=>v.Measure.Left))
                b.Items.Add(item);
            return b;
        }
        sealed class Entry {
            public WindowInput Input;public WindowMeasure Measure;
            public override string ToString(){return "#"+Input.Handle+"    "+Input.Name+"    "+Input.Layer+"    "+Measure;}
        }
        static void SelectByHandle(ComboBox list,string h){
            list.SelectedIndex=-1;
            for(int i=0;i<list.Items.Count;i++)
                if(((Entry)list.Items[i]).Input.Handle==h){list.SelectedIndex=i;break;}
        }
        public static string[] Choose(WindowReviewReport report,IEnumerable<WindowInput> p,IEnumerable<WindowInput> f,WindowRegistration context){
            using(var form=WorkUI.FormFor("选择同一扇窗的平面与立面表达",816,540)){
                form.MinimumSize=new Size(760,454);
                var left=Pick(p,context.MeasurePlan);var right=Pick(f,context.MeasureFront);
                Codec.Require(left.Items.Count>0&&right.Items.Count>0,"指定基准线上没有成对的可读图元，请重新核对。");
                var list=new ListBox{Dock=DockStyle.Fill,IntegralHeight=false,HorizontalScrollbar=true};
                foreach(var row in report.Rows)list.Items.Add(row.Description);
                Button ok;var buttons=WorkUI.Buttons(form,"核对这一对",out ok);
                ok.Enabled=false;
                var details=Text("尚未选定两侧图元。",44);
                bool applyingSuggestion=false;
                EventHandler change=(s,e)=>{
                    var a=left.SelectedItem as Entry;var b=right.SelectedItem as Entry;
                    if(!applyingSuggestion&&list.SelectedIndex>=0){
                        var selected=report.Rows[list.SelectedIndex];
                        if(a==null||b==null||selected.PlanHandle!=a.Input.Handle||selected.FrontHandle!=b.Input.Handle)
                            list.ClearSelected();
                    }
                    ok.Enabled=a!=null&&b!=null;
                    if(!ok.Enabled){details.Text="请核对位置和图元号，在两侧各选一项。";return;}
                    bool auto=report.Rows.Any(r=>r.PlanHandle==a.Input.Handle&&r.FrontHandle==b.Input.Handle&&r.Status=="exact");
                    details.ForeColor=auto?WorkUI.Sea:Color.Maroon;
                    details.Text=(auto?"两侧几何吻合。":"手工选择或有差异，请再次核对身份。")+
                        "  立面相对平面    左边 "+ReviewAxis.Num(b.Measure.Left-a.Measure.Left)+
                        " mm    宽度 "+ReviewAxis.Num(b.Measure.Width-a.Measure.Width)+" mm";
                };
                left.SelectedIndexChanged+=change;right.SelectedIndexChanged+=change;
                list.SelectedIndexChanged+=(s,e)=>{
                    if(list.SelectedIndex<0)return;var r=report.Rows[list.SelectedIndex];
                    applyingSuggestion=true;
                    try{SelectByHandle(left,r.PlanHandle);SelectByHandle(right,r.FrontHandle);}
                    finally{applyingSuggestion=false;}
                };
                var fields=new System.Windows.Forms.Panel{Dock=DockStyle.Bottom,Height=124};
                fields.Controls.Add(right);fields.Controls.Add(Text("立面图元"));
                fields.Controls.Add(left);fields.Controls.Add(Text("平面图元"));
                form.Controls.Add(list);
                form.Controls.Add(Text(context.Scope+"    "+report.Code+
                    "\r\n选一条建议，或手动指定两侧。几何一致也可能是不同对象。",54));
                form.Controls.Add(fields);form.Controls.Add(details);form.Controls.Add(buttons);
                if(UI.ShowModalDialog(form)!=DialogResult.OK||!ok.Enabled)return null;
                return new[]{((Entry)left.SelectedItem).Input.Handle,((Entry)right.SelectedItem).Input.Handle};
            }
        }
    }
}
