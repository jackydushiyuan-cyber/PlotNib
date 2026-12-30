// Hidden WinForms and local protocol tests. No CAD, model, clipboard, Explorer or real Python.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace PlotNib.Assistant {
    internal static class LauncherTests {
        const string Child = "PlotNib-0123456789abcdef";
        static string root, parent, view, notes, script, workspace;
        static int checks;

        static void Check(bool ok, string message) {
            checks++;
            if (!ok) throw new Exception(message);
        }

        static void Refuse(Action a, string name) {
            try { a(); }
            catch (InvalidDataException) { checks++; return; }
            throw new Exception("Accepted " + name);
        }

        static void SetPaths(string where) {
            root = where;
            parent = Path.Combine(root, "输出 & 学生's 项目 (1)");
            view = Path.Combine(root, "会审 快照.json");
            notes = Path.Combine(root, "意见 ①.json");
            script = Path.Combine(root, @"tools\assistant\prepare.py");
            workspace = Path.Combine(parent, Child);
        }

        static int Stub(string[] args) {
            SetPaths(Environment.CurrentDirectory);
            string[] mode = File.ReadAllLines(script);
            string[] expected = { "-I", "-B", "-X", "utf8", script, "--snapshot", view, "--comments",
                                  notes, "--parent", parent, "--client", mode[1] };
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Length == expected.Length) args[10] = args[10].TrimEnd('\\');
            if (!args.SequenceEqual(expected)) return 19;
            if (mode[0] == "slow") Thread.Sleep(400);
            if (mode[0] == "error") {
                Console.Error.WriteLine("{\"error\":\"意见与图纸版本不匹配。\"}");
                return 2;
            }
            if (mode[0] == "flood") {
                Console.Error.WriteLine(new string('x', 250000));
                Console.WriteLine(new string('x', 250000));
                return 1;
            }
            if (mode[0] == "noise") Console.WriteLine("unexpected progress");
            if (mode[0] == "outside") workspace = Path.Combine(root, Child);
            if (mode[0] == "wrong") workspace = Path.Combine(parent, "other");
            if (mode[0] == "no-handoff") workspace = Path.Combine(parent, "PlotNib-bbbbbbbbbbbbbbbb");
            if (mode[0] == "missing") workspace = Path.Combine(parent, "PlotNib-aaaaaaaaaaaaaaaa");
            else Directory.CreateDirectory(workspace);
            if (mode[0] != "missing" && mode[0] != "no-handoff" && Prepare.FileMode(mode[1]))
                File.WriteAllText(Path.Combine(workspace, "handoff.json"), mode[0] == "empty-handoff" ? "" : "{}");
            Console.WriteLine("{\"workspace\":\"" + workspace.Replace("\\", "\\\\") +
                "\",\"client\":\"" + (mode[0] == "wrong-client" ? "agy" : mode[1]) +
                "\",\"notes\":3,\"objects\":130,\"other\":\"新字段\"}");
            return 0;
        }

        static Reply Run(string mode, string client) {
            File.WriteAllLines(script, new[] { mode, String.IsNullOrEmpty(client) ? "generic" : client });
            return Prepare.Run(root, Path.ChangeExtension(view, ".html"), notes, parent + "\\", client);
        }

        static Control Find(Form f, string name) { return f.Controls.Find(name, true).Single(); }

        static void Choose(Launcher f, string name) {
            ((RadioButton)Find(f, name)).Checked = true;
            Check(Find(f, "clientId").Enabled == (name == "generic"), "Wrong ID field state " + name);
            Check(!Find(f, "open").Enabled && !Find(f, "copy").Enabled && !Find(f, "trial").Enabled &&
                  Find(f, "workspace").Text == "" && Find(f, "create").Enabled, "Stale result after changing mode");
            CheckRequests(f, name == "generic");
        }

        static void CheckRequests(Launcher f, bool file) {
            string review = f.Request(false), edit = f.Request(true);
            Check(review.Contains("plotnib/set-reply/1") && review.Contains("replies") &&
                  edit.Contains("plotnib/set-edits/1") && edit.Contains("changes") && edit.Contains("意见编号"),
                  "Incomplete prompt");
            foreach (string text in new[] { review, edit }) {
                Check(text.Contains("handoff.json") == file && text.Contains("dwg_set_summary") != file &&
                      text.Contains("dwg_set_detail") != file && !text.Contains(root), "Wrong prompt for delivery mode");
            }
            if (file) Check(review.Contains("templates.reply") && review.Contains("rules.reply") &&
                            edit.Contains("templates.edits") && edit.Contains("rules.edits"), "File template paths");
            else Check(review.Contains("template=\"reply\"") && edit.Contains("template=\"edits\"") &&
                       review.Contains("itemRules") && edit.Contains("itemRules"), "Tool template paths");
        }

        static void Handles(Control c) {
            IntPtr ignored = c.Handle;
            foreach (Control child in c.Controls) Handles(child);
        }

        static void Wait(Form f) {
            var t = Stopwatch.StartNew();
            while (!Find(f, "create").Enabled && !Find(f, "open").Enabled && t.ElapsedMilliseconds < 15000) {
                Application.DoEvents();
                Thread.Sleep(10);
            }
            Check(t.ElapsedMilliseconds < 15000, "Worker did not finish");
        }

        static void Layout(Launcher f, string label, bool output, bool draw) {
            Application.DoEvents();
            Check(!f.Visible, "Tests must remain invisible");
            var body = Find(f, "create").Parent;
            var controls = body.Controls.Cast<Control>().Where(c => c.Name != (output ? "guide" : "workspace")).ToList();
            foreach (Control c in controls) {
                Check(body.ClientRectangle.Contains(c.Bounds), label + " clipped " + c.Text + " " + c.Bounds);
                foreach (Control b in controls) if (b != c)
                    Check(!b.Bounds.IntersectsWith(c.Bounds), label + " overlap " + c.Text + " / " + b.Text);
                if (c is Button || c is RadioButton || c is Label) {
                    var need = TextRenderer.MeasureText(c.Text, c.Font, new Size(c.Width, Int32.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                    Check(c.Height >= need.Height, label + " short " + c.Text);
                    if (c is Button || c is RadioButton)
                        Check(c.Width >= TextRenderer.MeasureText(c.Text, c.Font).Width + (c is RadioButton ? c.Font.Height : 0),
                              label + " clipped caption " + c.Text);
                }
            }
            var panel = (Panel)body.Parent;
            if (label == "empty" || label == "success" || label == "wide")
                Check(body.Height <= panel.Height && body.Width <= panel.Width, label + " unexpected scroll bars " + body.Size + " " + panel.Size);
            if (label == "minimum" || label == "large-font")
                Check(body.Width <= panel.Width - SystemInformation.VerticalScrollBarWidth, "Avoidable horizontal scroll " + label + " " + body.Width + " " + panel.Width);
            Check(body.Width <= panel.ClientSize.Width || panel.AutoScroll, "Unreachable horizontal controls");
            Check(body.Height <= panel.ClientSize.Height || panel.AutoScroll, "Unreachable vertical controls");
            if (draw) using (var bitmap = new Bitmap(f.ClientSize.Width, f.ClientSize.Height)) {
                panel.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                bitmap.Save(Path.Combine(root, label + ".png"));
            }
        }

        static void TestUi(bool draw) {
            using (var f = new Launcher(root)) {
                Handles(f);
                var initial = f.ClientSize;
                Layout(f, "empty", false, draw);
                Check(Find(f, "lesson").Enabled && Find(f, "lesson").Text.Contains("五图"), "Example should not require a project");
                Refuse(() => Prepare.Lesson(root), "missing local tutorial");
                string tutorial = Path.Combine(root, "first-steps.html");
                File.WriteAllText(tutorial, "<!doctype html>");
                Check(Prepare.Lesson(root) == tutorial, "Demo must be the portable package's sibling HTML");
                Check(((RadioButton)Find(f, "generic")).Checked && Find(f, "clientId").Text == "" &&
                      Find(f, "clientId").Enabled && Find(f, "status").Text.Contains("handoff.json"),
                      "File mode must be the unconfigured default");
                CheckRequests(f, true);
                f.Start();
                Check(Find(f, "status").Text.Contains("DWGSETVIEW") && Find(f, "create").Enabled,
                      "A missing snapshot must be explained immediately.");
                Find(f, "snapshot").Text = Path.ChangeExtension(view, ".html");
                f.Start();
                Check(Find(f, "status").Text.Contains("导出意见") && !Find(f, "open").Enabled, "Where to get comments");
                Find(f, "comments").Text = notes;
                f.Start();
                Check(Find(f, "status").Text.Contains("输出目录") && !Find(f, "copy").Enabled, "Missing destination");
                Find(f, "parent").Text = parent;
                File.WriteAllLines(script, new[] { "slow", "generic" });
                var t = Stopwatch.StartNew();
                f.Start();
                Check(t.ElapsedMilliseconds < 350, "Creation blocked the UI");
                Check(!Find(f, "create").Enabled && !Find(f, "snapshot").Enabled &&
                      !Find(f, "clientId").Enabled && !Find(f, "both").Enabled, "Busy guard");
                f.Start();
                f.Close();
                Check(!f.IsDisposed && Find(f, "status").Text.Contains("等待"), "Create must guard the close button");
                Wait(f);
                Check(Find(f, "workspace").Text == workspace && Find(f, "open").Enabled && Find(f, "copy").Enabled &&
                      Find(f, "trial").Enabled && Find(f, "clientId").Enabled && Find(f, "status").Text.Contains("handoff.json"),
                      "No completed workspace " + Find(f, "status").Text);
                Layout(f, "success", true, draw);
                foreach (string bad in new[] { "both", "prototype", "constructor", "agy", "codex", "NotLower", " other", new string('a', 33) }) {
                    Find(f, "clientId").Text = bad;
                    f.Start();
                    Check(Find(f, "create").Enabled && !Find(f, "copy").Enabled && !Find(f, "trial").Enabled &&
                          !Find(f, "open").Enabled && Find(f, "workspace").Text == "", "Invalid file ID started " + bad);
                }
                Layout(f, "invalid-id", false, draw);
                Find(f, "clientId").Text = "model_7-a";
                foreach (string mode in new[] { "generic", "agy", "codex", "both", "generic" }) {
                    Choose(f, mode);
                    string id = mode == "generic" ? "model_7-a" : mode;
                    File.WriteAllLines(script, new[] { "ok", id });
                    f.Start();
                    Wait(f);
                    Check(Find(f, "open").Enabled && Find(f, "status").Text.Contains("handoff.json") == (mode == "generic") &&
                          Find(f, "clientId").Text == "model_7-a", "Mode switch changed ID or workspace " + mode + " " + Find(f, "status").Text);
                    CheckRequests(f, mode == "generic");
                    if (mode == "both") Layout(f, "optional-cross-review", true, draw);
                }
                f.Size = f.MinimumSize;
                Layout(f, "minimum", true, draw);
                f.Font = new Font("Microsoft YaHei UI", 15);
                Layout(f, "large-font", true, draw);
                f.ClientSize = new Size(initial.Width * 2, initial.Height * 2);
                Layout(f, "wide", true, draw);
                Find(f, "clientId").Text = "";
                File.WriteAllLines(script, new[] { "slow", "generic" });
                f.Start();
                ((RadioButton)Find(f, "agy")).Checked = true; // simulate an automated change during the worker
                Wait(f);
                Check(!Find(f, "open").Enabled && !Find(f, "copy").Enabled && !Find(f, "trial").Enabled &&
                      Find(f, "workspace").Text == "", "Late result for a different mode");
                Choose(f, "generic");
                Find(f, "comments").Text = "C:\\" + new string('文', 5000) + ".json";
                Check(!Find(f, "open").Enabled && !Find(f, "copy").Enabled && !Find(f, "trial").Enabled, "Stale workspace retained");
                f.Start();
                Wait(f);
                Check(Find(f, "create").Enabled && !Find(f, "open").Enabled, "Unexpected success for long input");
                Find(f, "comments").Text = notes;
                File.WriteAllLines(script, new[] { "error", "generic" });
                f.Start();
                Wait(f);
                Check(Find(f, "status").Text == "意见与图纸版本不匹配。", "Lost UTF-8 diagnostic");
                Layout(f, "error", false, false);
            }
        }

        [STAThread]
        public static int Main(string[] args) {
            try { return Test(args); }
            catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + " " + e.Message); Console.Error.WriteLine(e.StackTrace); return 1; }
        }

        static int Test(string[] args) {
            if (args.Length > 0 && args[0] == "-I") return Stub(args);
            if (args.Length < 1 || !Directory.Exists(args[0])) throw new ArgumentException("Use a dedicated test parent");
            Control.CheckForIllegalCrossThreadCalls = true;
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            SetPaths(Path.Combine(Path.GetFullPath(args[0]), "会审 & " + Guid.NewGuid().ToString("N").Substring(0, 8)));
            Directory.CreateDirectory(parent);
            Directory.CreateDirectory(Path.GetDirectoryName(script));
            Directory.CreateDirectory(Path.Combine(root, "runtime"));
            File.Copy(Application.ExecutablePath, Path.Combine(root, @"runtime\python.exe"));
            File.WriteAllText(view, "{}");
            File.WriteAllText(notes, "{}");
            Check(Prepare.Json("\"" + Path.ChangeExtension(view, ".HTML") + "\"", true) == view, "HTML pairing");
            Refuse(() => Prepare.Json(Path.ChangeExtension(view, ".html"), false), "HTML comments");
            Refuse(() => Prepare.Json("missing.json", true), "relative name");
            Refuse(() => Prepare.Parent(Path.Combine(parent, "missing")), "missing output");
            Check(Prepare.Quote(@"C:\") == "\"C:\\\\\"", "drive-root argument");
            foreach (string client in new[] { "", "generic", "a", "model_7-a", new string('z', 32), "both", "agy", "codex" }) {
                Reply r = Run("ok", client);
                Check(r.workspace == workspace && r.notes == 3 && r.objects == 130 && r.client == (client == "" ? "generic" : client),
                      "Unexpected response");
            }
            foreach (string mode in new[] { "outside", "missing", "wrong", "noise", "flood", "error", "wrong-client", "empty-handoff", "no-handoff" })
                Refuse(() => Run(mode, "generic"), mode);
            Refuse(() => Prepare.Run(root, view, view, parent, "generic"), "same input");
            foreach (string id in new[] { "both", "agy", "codex" }) Refuse(() => Prepare.FileClient(id), "hidden preset " + id);
            foreach (string id in new[] { "prototype", "constructor", "new line", "a\r", "a\n", "a\r\n", "hi ", " a",
                "a\0", "A", "1", "_", "-", "助手", "α", "a١", "a\\b", "a.b", "x\" --client both", new string('a', 33) })
                Refuse(() => Prepare.Run(root, view, notes, parent, id), "invalid client");
            Check(Prepare.Prompt.Contains("dwg_set_summary") && Prepare.Prompt.Contains("dwg_set_detail") &&
                  Prepare.Prompt.Contains("number=1") && Prepare.Prompt.Contains("不改主稿"), "Starter prompt");
            EventHandler idle = null;
            idle = delegate {
                Application.Idle -= idle;
                try { TestUi(args.Length > 1 && args[1] == "--draw"); }
                finally { Application.ExitThread(); }
            };
            Application.Idle += idle;
            Application.Run();
            Console.WriteLine("PASS " + checks + " checks in " + root);
            return 0;
        }
    }
}
