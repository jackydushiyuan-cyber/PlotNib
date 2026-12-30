using System;
using System.Drawing;
using System.Windows.Forms;

namespace PlotNib {
    internal static partial class WorkUI {
        // Reuse locally installed OFL families. No download or DWG text-style changes.
        internal static readonly string UiFamily=ChooseUiFamily();
        static string ChooseUiFamily(){
            foreach(var name in new[]{"Noto Sans SC","Noto Sans CJK SC","Source Han Sans SC","思源黑体","更纱黑体 SC"}){
                try{using(var family=new FontFamily(name)){
                    if(family.IsStyleAvailable(FontStyle.Regular))return family.Name;
                }}catch(ArgumentException){}
            }
            return SystemFonts.MessageBoxFont.FontFamily.Name;
        }
        internal static readonly Color Ink=Color.FromArgb(28,43,60),Sea=Color.FromArgb(0,104,92);
        internal static readonly Font Normal=new Font(UiFamily,9.5f);
        internal static Button Button(string name,bool primary=false){
            var b=new Button{Text=name,UseVisualStyleBackColor=false,FlatStyle=FlatStyle.Flat,
                BackColor=primary?Sea:Color.White,ForeColor=primary?Color.White:Ink,Margin=new Padding(2,3,2,3),Size=new Size(128,34)};
            b.FlatAppearance.BorderColor=primary?Sea:Color.FromArgb(181,198,206);return b;
        }
        internal static Form FormFor(string title,int w,int h){
            return new Form{Text=title,Font=Normal,AutoScaleMode=AutoScaleMode.Dpi,ForeColor=Ink,ClientSize=new Size(w,h),
                MinimumSize=new Size(Math.Min(600,w),Math.Min(380,h)),ShowInTaskbar=false,StartPosition=FormStartPosition.CenterParent,
                Padding=new Padding(14,12,14,8),BackColor=Color.FromArgb(246,249,250)};
        }
        internal static FlowLayoutPanel Buttons(Form f,string label,out Button ok){
            var bar=new FlowLayoutPanel{FlowDirection=FlowDirection.RightToLeft,Dock=DockStyle.Bottom,Height=46,Padding=new Padding(0,5,0,0)};
            var cancel=Button("取消");cancel.DialogResult=DialogResult.Cancel;
            ok=Button(label,true);ok.DialogResult=DialogResult.OK;
            bar.Controls.Add(ok);bar.Controls.Add(cancel);f.CancelButton=cancel;
            return bar;
        }
    }
}
