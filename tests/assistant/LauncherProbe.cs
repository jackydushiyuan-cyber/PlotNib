// Smoke test for a trusted, unpacked portable build. Use anonymous input and a dedicated local output folder.
// Loads the shipped WinForms assembly directly. Never calls an assistant or executes commands read from config.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class LauncherProbe {
    [DataContract] sealed class Item { }
    [DataContract] sealed class Sheet { [DataMember] public Item[] objects { get; set; } }
    [DataContract] sealed class Selection {
        [DataMember] public Item[] comments { get; set; }
        [DataMember] public Sheet[] sheets { get; set; }
    }
    [DataContract] sealed class Template {
        [DataMember] public string format { get; set; }
        [DataMember] public string client { get; set; }
        [DataMember] public string snapshot { get; set; }
        [DataMember] public string commentsSha256 { get; set; }
        [DataMember] public Item[] replies { get; set; }
        [DataMember] public Item[] changes { get; set; }
    }
    [DataContract] sealed class Templates {
        [DataMember] public Template reply { get; set; }
        [DataMember] public Template edits { get; set; }
    }
    [DataContract] sealed class Rules {
        [DataMember] public string reply { get; set; }
        [DataMember] public string edits { get; set; }
    }
    [DataContract] sealed class Handoff {
        [DataMember] public string format { get; set; }
        [DataMember] public string client { get; set; }
        [DataMember] public Templates templates { get; set; }
        [DataMember] public Rules rules { get; set; }
        [DataMember] public string instructions { get; set; }
    }
    [DataContract] sealed class Stdio {
        [DataMember] public string command { get; set; }
        [DataMember] public string[] args { get; set; }
    }

    static void Check(bool pass, string message) { if (!pass) throw new InvalidDataException(message); }
    static Control Field(Form form, string name) { return form.Controls.Find(name, true).Single(); }
    static string Digest(string path) {
        using (var hash = SHA256.Create()) using (var file = File.OpenRead(path))
            return BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
    }

    static T Read<T>(string path) {
        using (var file = File.OpenRead(path))
            return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(file);
    }

    static void Bound(Template t, string name, bool edit, string view, string notesHash) {
        Check(t.format == (edit ? "plotnib/set-edits/1" : "plotnib/set-reply/1") && t.client == name &&
              t.snapshot == view && t.commentsSha256 == notesHash &&
              (edit ? t.changes.Length == 0 && t.replies == null : t.replies.Length == 0 && t.changes == null),
              "Template differs from the selected inputs or assistant");
    }

    static bool FileMode(string client) { return client != "both" && client != "agy" && client != "codex"; }

    static void CheckFileMode(string root, string directory, string client, string view, string notesHash,
                              string packet, string sha) {
        var expected = new[] { "selection.json", "handoff.json", "README.md", "mcp-stdio.json",
                                "reply-" + client + ".template.json", "edits-" + client + ".template.json" };
        Check(Directory.GetFileSystemEntries(directory).Select(Path.GetFileName).OrderBy(x => x)
                      .SequenceEqual(expected.OrderBy(x => x)), "File delivery included unexpected configuration");
        string path = Path.Combine(directory, "handoff.json"), text = File.ReadAllText(path, Encoding.UTF8);
        var p = Read<Handoff>(path);
        Check(p.format == "plotnib/handoff/1" && p.client == client && !String.IsNullOrWhiteSpace(p.instructions) &&
              !String.IsNullOrWhiteSpace(p.rules.reply) && !String.IsNullOrWhiteSpace(p.rules.edits) &&
              text.Contains("\"selection\":" + File.ReadAllText(packet, Encoding.UTF8)),
              "Missing selection, instructions or rules");
        foreach (string local in new[] { root, directory, packet })
            Check(!text.Contains(local.Replace("\\", "\\\\")) && !text.Contains(local.Replace("\\", "/")),
                  "Local path included in handoff");
        Bound(p.templates.reply, client, false, view, notesHash);
        Bound(p.templates.edits, client, true, view, notesHash);
        Bound(Read<Template>(Path.Combine(directory, expected[4])), client, false, view, notesHash);
        Bound(Read<Template>(Path.Combine(directory, expected[5])), client, true, view, notesHash);
        var rpc = Read<Stdio>(Path.Combine(directory, "mcp-stdio.json"));
        string[] args = { "-I", "-B", "-X", "utf8", Path.Combine(root, @"tools\set-comments\selected.py"),
                          "--client", client, "--packet", packet, "--expect", sha, "serve" };
        Check(rpc.command == Path.Combine(root, @"runtime\python.exe") && rpc.args.SequenceEqual(args),
              "Unbound optional stdio configuration");
    }

    static string Verify(string root, string directory, string client, string status, string view, string notesHash) {
        string packet = Path.Combine(directory, "selection.json"), sha = Digest(packet);
        Selection s = Read<Selection>(packet);
        int notes = s.comments.Length, objects = s.sheets.Sum(row => row.objects.Length);
        Check(notes > 0 && objects > 0 && status.Contains(notes + " 条意见") &&
              status.Contains(objects + " 个选中图元"), "Counts disagree with the selection");
        bool portable = FileMode(client);
        Check(status.Contains("handoff.json") == portable, "Misleading delivery instructions");
        if (portable) CheckFileMode(root, directory, client, view, notesHash, packet, sha);
        else {
            string skill = @"skills\plotnib\SKILL.md";
            Check(Digest(Path.Combine(directory, ".agents", skill)) == Digest(Path.Combine(root, skill)), "Skill changed");
            Check(!File.Exists(Path.Combine(directory, "handoff.json")) &&
                  !File.Exists(Path.Combine(directory, "mcp-stdio.json")), "Unexpected file delivery");
        }
        foreach (string setting in new[] { @".agents\mcp_config.json", @".codex\config.toml" }) {
            string path = Path.Combine(directory, setting);
            string name = setting.EndsWith(".json") ? "agy" : "codex";
            bool wanted = client == "both" || client == name;
            Check(File.Exists(path) == wanted, "Unexpected client configuration");
            string template = Path.Combine(directory, "reply-" + name + ".template.json");
            Check(File.Exists(template) == wanted, "Unexpected reply template");
            string edits = Path.Combine(directory, "edits-" + name + ".template.json");
            Check(File.Exists(edits) == wanted, "Unexpected edits template");
            if (!wanted) continue;
            Bound(Read<Template>(edits), name, true, view, notesHash);
            Bound(Read<Template>(template), name, false, view, notesHash);
            string text = File.ReadAllText(path, Encoding.UTF8);
            foreach (string part in new[] { Path.Combine(root, @"runtime\python.exe"),
                        Path.Combine(root, @"tools\set-comments\selected.py"), packet, sha,
                        "--client", "\"" + name + "\"", "dwg_set_summary", "dwg_set_detail" })
                Check(text.Contains(part.Replace("\\", "\\\\")), "Unexpected tool path, name or digest");
        }
        Console.WriteLine("PASS {0} notes={1} objects={2} bytes={3} {4}", client, notes, objects,
            new FileInfo(packet).Length, Path.GetFileName(directory));
        return sha;
    }

    static void Test(string[] args) {
        string exe = Path.GetFullPath(args[0]), root = Path.GetDirectoryName(exe);
        string run = Path.Combine(Path.GetFullPath(args[3]), "dt-probe-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        string profile = Path.Combine(run, "profile"), dest = Path.Combine(run, "输出 & 会审");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(dest);
        foreach (string key in new[] { "HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "CODEX_HOME", "AGY_HOME",
                    "TEMP", "TMP", "XDG_CONFIG_HOME", "XDG_CACHE_HOME" }) Environment.SetEnvironmentVariable(key, profile);
        Environment.SetEnvironmentVariable("PATH", Environment.SystemDirectory);
        string view = Path.Combine(run, "快照.json"), notes = Path.Combine(run, "意见.json");
        File.Copy(args[1], view);
        File.Copy(args[2], notes);
        File.WriteAllText(Path.ChangeExtension(view, ".html"), "<!doctype html>");
        string original = Digest(view), source = Digest(notes);
        var type = Assembly.LoadFrom(exe).GetType("PlotNib.Assistant.Launcher", true);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var ctor = type.GetConstructor(flags, null, new[] { typeof(string) }, null);
        string previous = null;
        foreach (string client in new[] { "generic", "review_7-a", "agy", "codex", "both", "mismatch" }) {
            bool wrong = client == "mismatch";
            if (wrong) File.AppendAllText(view, "\n");
            using (var f = (Form)ctor.Invoke(new object[] { root })) {
                IntPtr handle = f.Handle;
                Check(((RadioButton)Field(f, "generic")).Checked && Field(f, "clientId").Text == "",
                      "Unconfigured launcher must use file delivery");
                Field(f, "snapshot").Text = client == "generic" ? Path.ChangeExtension(view, ".html") : view;
                Field(f, "comments").Text = notes;
                Field(f, "parent").Text = dest;
                if (!FileMode(client)) ((RadioButton)Field(f, client)).Checked = true;
                else if (!wrong && client != "generic") Field(f, "clientId").Text = client;
                Check(Field(f, "clientId").Enabled == FileMode(client), "ID input mode");
                foreach (bool edit in new[] { false, true }) {
                    string request = (string)type.GetMethod("Request", flags).Invoke(f, new object[] { edit });
                    Check(request.Contains("handoff.json") == FileMode(client) &&
                          request.Contains("dwg_set_summary") != FileMode(client) &&
                          request.Contains(edit ? "plotnib/set-edits/1" : "plotnib/set-reply/1"),
                          "Prompt does not match delivery mode or operation");
                }
                type.GetMethod("Start", flags).Invoke(f, null);
                var timer = Stopwatch.StartNew();
                while (!Field(f, "create").Enabled && !Field(f, "open").Enabled) {
                    Check(timer.Elapsed.TotalSeconds < 135, "Preparation timeout");
                    Application.DoEvents();
                    Thread.Sleep(10);
                }
                Check(!f.Visible, "Unexpected visible window");
                string result = Field(f, "workspace").Text, status = Field(f, "status").Text;
                if (wrong) {
                    Check(!Field(f, "open").Enabled && !Field(f, "copy").Enabled && !Field(f, "trial").Enabled && result == "" &&
                          status.Contains("不匹配"), "Wrong mismatch diagnostic");
                    Console.WriteLine("PASS " + status);
                    continue;
                }
                Check(Field(f, "open").Enabled && Field(f, "copy").Enabled && Field(f, "trial").Enabled && Directory.Exists(result)
                      && Directory.GetParent(result).FullName == dest, "Workspace not created. " + status);
                string sha = Verify(root, result, client, status, original, source);
                Check(previous == null || previous == sha, "Selections differ by client");
                previous = sha;
                Check(original == Digest(view) && source == Digest(notes), "Input changed");
            }
        }
        Check(Directory.GetFileSystemEntries(dest).Length == 5, "Unexpected output or incomplete stage");
        Console.WriteLine("PASS five workspaces, identical selection, no failed output. " + run);
    }

    [STAThread]
    static int Main(string[] args) {
        if (args.Length != 4 || !Directory.Exists(args[3])) {
            Console.Error.WriteLine("Usage: LauncherProbe.exe <trusted launcher.exe> <view.json> <comments.json> <test parent>");
            return 2;
        }
        try {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            EventHandler idle = null;
            idle = delegate {
                Application.Idle -= idle;
                try { Test(args); } finally { Application.ExitThread(); }
            };
            Application.Idle += idle;
            Application.Run();
            return 0;
        } catch (Exception e) { Console.Error.WriteLine("FAIL " + e.GetBaseException().Message); return 1; }
    }
}
