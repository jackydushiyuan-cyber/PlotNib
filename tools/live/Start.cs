using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;
class LiveStart {
    static string clients;
    static DialogResult ChooseMode() {
        var ink=Color.FromArgb(21,35,59);
        var blue=Color.FromArgb(36,93,235);
        var tint=Color.FromArgb(237,244,255);
        using(var regular=new Font(Array.Exists(FontFamily.Families,f=>f.Name=="Noto Sans SC")?"Noto Sans SC":SystemFonts.MessageBoxFont.Name,9.5f))
        using(var bold=new Font(regular.FontFamily,11,FontStyle.Bold))
        using(var heading=new Font(regular.FontFamily,16,FontStyle.Bold))
        using(var form=new Form {
            Text="PlotNib 图纸协作",Font=regular,ForeColor=ink,BackColor=Color.White,
            AutoScaleDimensions=new SizeF(96,96),AutoScaleMode=AutoScaleMode.Dpi,
            ClientSize=new Size(460,256),StartPosition=FormStartPosition.CenterScreen,
            FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,
            ShowIcon=false
        }) {
            form.Controls.Add(new Label {Text="PlotNib",Font=heading,AutoSize=true,Location=new Point(23,17)});
            var models=new Button {Text="选择 AI 配置…",FlatStyle=FlatStyle.Flat,
                ForeColor=blue,BackColor=tint,Location=new Point(287,15),Size=new Size(146,34)};
            models.FlatAppearance.BorderSize=0;
            models.Click+=(sender,args)=>{
                using(var file=new OpenFileDialog{Title="仅选择自己编写或已审核的客户端清单（可包含程序路径）",
                         Filter="可信 AI 客户端配置|*.json",RestoreDirectory=true}){
                    if(file.ShowDialog()==DialogResult.OK){
                        clients=file.FileName;
                        models.Text="已选 AI 配置…";
                    }
                }
            };
            form.Controls.Add(models);
            var review=new Button {Text="会审已有图纸",DialogResult=DialogResult.Yes,TabIndex=0,
                Font=bold,FlatStyle=FlatStyle.Flat,ForeColor=Color.White,BackColor=blue,
                Location=new Point(26,61),Size=new Size(408,42)};
            var design=new Button {Text="开始新设计",DialogResult=DialogResult.No,TabIndex=1,
                Font=bold,FlatStyle=FlatStyle.Flat,ForeColor=blue,BackColor=tint,
                Location=new Point(26,153),Size=new Size(408,42)};
            review.FlatAppearance.BorderSize=design.FlatAppearance.BorderSize=0;
            form.Controls.Add(review);
            form.Controls.Add(new Label {Text="选择已用 DWGSETVIEW 导出会审图的工程文件夹。",
                AutoSize=true,Location=new Point(24,111)});
            form.Controls.Add(design);
            form.Controls.Add(new Label {Text="按项目提问，比较不同设计思路，核实参数与依据。",
                AutoSize=true,Location=new Point(24,203)});
            form.KeyPreview=true;
            form.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Escape)form.DialogResult=DialogResult.Cancel;};
            return form.ShowDialog();
        }
    }
    static string Quote(string path) {
        var full=Path.GetFullPath(path);
        if(full.StartsWith(@"\\")||full.Contains("\"")||full.EndsWith("\\"))
            throw new ArgumentException("请选择本机项目目录。");
        return "\""+full+"\"";
    }
    [STAThread]
    static int Main(string[] args) {
        Console.OutputEncoding=new UTF8Encoding(false);
        Console.Title="PlotNib 直连 · 保持此窗口打开";
        try {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string root=AppDomain.CurrentDomain.BaseDirectory;
            string project=null, view=null, lib=null;
            bool design=false;
            if(args.Length==2){
                project=args[0];view=args[1];
            }else{
                var choose=ChooseMode();
                if(choose!=DialogResult.Yes&&choose!=DialogResult.No)return 0;
                design=choose==DialogResult.No;
                using(var pick=new FolderBrowserDialog{Description=design?"选择设计项目目录":"选择已导出 DWGSETVIEW 的工程目录"}){
                    if(pick.ShowDialog()!=DialogResult.OK)return 0;
                    project=pick.SelectedPath;
                }
            }
            if(!design&&MessageBox.Show("本次需要从本机图库替换图块吗？\r\n选择“是”可指定可信的图库清单。","图库",MessageBoxButtons.YesNo)==DialogResult.Yes){
                using(var pick=new OpenFileDialog{Filter="PlotNib 图库清单|*.json",RestoreDirectory=true}){
                    if(pick.ShowDialog()!=DialogResult.OK)return 0;
                    lib=pick.FileName;
                }
            }
            var run=new ProcessStartInfo(Path.Combine(root,@"runtime\python.exe"),
                "-I -B -X utf8 "+Quote(Path.Combine(root,@"tools\live\live.py"))+" "+Quote(project)+
                (view==null?"":" --view "+Quote(view))+(lib==null?"":" --library "+Quote(lib))+
                (clients==null?"":" --clients "+Quote(clients))+
                (design?" --design":"")+" --open"){WorkingDirectory=root,UseShellExecute=false};
            Console.WriteLine("仅本机可访问。任务完成前请保持窗口打开。不要分享下方地址。");
            using(var p=Process.Start(run)){
                p.WaitForExit();
                if(p.ExitCode!=0)throw new Exception("服务启动或运行失败，请查看窗口中的提示。");
            }
            return 0;
        }catch(Exception e){
            Console.WriteLine(e.Message);
            Console.WriteLine("按回车退出");Console.ReadLine();
            return 1;
        }
    }
}
