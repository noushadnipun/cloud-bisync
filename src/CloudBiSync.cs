// Cloud BiSync - two-way sync of any local folder with any cloud (via rclone bisync).
// Build: build.bat (uses the C# compiler that ships with Windows / .NET Framework 4).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Cloud BiSync")]
[assembly: System.Reflection.AssemblyDescription("Two-way sync of any local folder with any cloud storage (powered by rclone bisync)")]
[assembly: System.Reflection.AssemblyProduct("Cloud BiSync")]
[assembly: System.Reflection.AssemblyCompany("Noushad Nipun")]
[assembly: System.Reflection.AssemblyCopyright("Copyright © 2026 Noushad Nipun")]
[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.1.0.0")]

namespace CloudBiSync
{
    // ------------------------------------------------------------------ model
    public class Job
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string LocalPath { get; set; }
        public string Remote { get; set; }       // rclone remote name, e.g. gdrive
        public string RemotePath { get; set; }   // folder inside the cloud, e.g. Programme-data/.gemini
        public string Excludes { get; set; }     // one per line
        public bool AutoSync { get; set; }
        public int IntervalMin { get; set; }
        public string LinkPath { get; set; }     // optional: app folder to junction to LocalPath
        public string CheckProcess { get; set; } // optional: app that must be closed (e.g. Antigravity)
        public bool Initialized { get; set; }    // first sync done?
        public string FilterHash { get; set; }

        public Job()
        {
            Id = ""; Name = ""; LocalPath = ""; Remote = ""; RemotePath = ""; Excludes = "";
            IntervalMin = 5; LinkPath = ""; CheckProcess = ""; FilterHash = "";
        }

        public string GetRemoteFull() { return Remote + ":" + RemotePath.Trim('/'); }

        public Job Clone()
        {
            var s = new JavaScriptSerializer();
            return s.Deserialize<Job>(s.Serialize(this));
        }
    }

    // ------------------------------------------------------------------ helpers
    class RunResult
    {
        public int Code; public string Output;
        public RunResult(int c, string o) { Code = c; Output = o; }
    }

    static class Util
    {
        public static string Q(string s) { return "\"" + s + "\""; }

        public static string CleanPath(string p)
        {
            p = (p ?? "").Trim().Trim('"');
            if (p.Length > 3) p = p.TrimEnd('\\', '/');
            return p;
        }

        public static RunResult Run(string exe, string args, int timeoutMs, bool utf8)
        {
            var psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            if (utf8) { psi.StandardOutputEncoding = Encoding.UTF8; psi.StandardErrorEncoding = Encoding.UTF8; }
            var sb = new StringBuilder();
            try
            {
                using (var p = new Process())
                {
                    p.StartInfo = psi;
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                    p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        return new RunResult(-1, sb.ToString() + "\n(timed out)");
                    }
                    p.WaitForExit();
                    return new RunResult(p.ExitCode, sb.ToString());
                }
            }
            catch (Exception ex) { return new RunResult(-1, ex.Message); }
        }

        public static Process[] FindProcesses(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return new Process[0];
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            try { return Process.GetProcessesByName(name); } catch { return new Process[0]; }
        }

        public static string Md5(string s)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
                return BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(s ?? ""))).Replace("-", "");
        }

        public static string Slug(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in (s ?? "").ToLowerInvariant())
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
                else if (sb.Length > 0 && sb[sb.Length - 1] != '-') sb.Append('-');
            }
            string r = sb.ToString().Trim('-');
            return r.Length == 0 ? "job" : r;
        }
    }

    // ------------------------------------------------------------------ storage
    static class Store
    {
        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CloudBiSync"); }
        }
        static string JobsFile { get { return Path.Combine(Dir, "jobs.json"); } }

        public static string JobDir(Job j)
        {
            string d = Path.Combine(Path.Combine(Dir, "jobs"), j.Id);
            Directory.CreateDirectory(d);
            return d;
        }
        public static string FilterFile(Job j) { return Path.Combine(JobDir(j), "filters.txt"); }
        public static string LogFile(Job j) { return Path.Combine(JobDir(j), "sync.log"); }
        static string StatusFile(Job j) { return Path.Combine(JobDir(j), "status.txt"); }

        public static List<Job> Load()
        {
            try
            {
                if (!File.Exists(JobsFile)) return new List<Job>();
                var list = new JavaScriptSerializer().Deserialize<List<Job>>(File.ReadAllText(JobsFile, Encoding.UTF8));
                return list ?? new List<Job>();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not read jobs.json:\n" + ex.Message, "Cloud BiSync");
                return new List<Job>();
            }
        }

        public static void Save(List<Job> jobs)
        {
            Directory.CreateDirectory(Dir);
            string tmp = JobsFile + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(jobs), new UTF8Encoding(false));
            if (File.Exists(JobsFile)) File.Delete(JobsFile);
            File.Move(tmp, JobsFile);
        }

        public static void SetStatus(Job j, string result)
        {
            try { File.WriteAllText(StatusFile(j), DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "|" + result, Encoding.UTF8); }
            catch { }
        }

        // Records a successful First sync straight in jobs.json (by Id), independent of any open window's list.
        public static void MarkInitialized(string id)
        {
            var list = Load();
            var j = list.FirstOrDefault(x => x.Id == id);
            if (j == null) return;
            j.Initialized = true;
            j.FilterHash = Util.Md5(BuildFilters(j.Excludes));
            Save(list);
        }

        public static long LogLength(Job j)
        {
            try { var f = new FileInfo(LogFile(j)); return f.Exists ? f.Length : 0; } catch { return 0; }
        }

        // Text the log got after position 'from' (if the log was rotated meanwhile, the whole new log).
        public static string LogSince(Job j, long from)
        {
            try
            {
                using (var fs = new FileStream(LogFile(j), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (from > fs.Length) from = 0;
                    fs.Seek(from, SeekOrigin.Begin);
                    return new StreamReader(fs, Encoding.UTF8).ReadToEnd();
                }
            }
            catch { return ""; }
        }

        // Changes only the result text; the time stays the time of the last real sync.
        public static void SetStatusKeepTime(Job j, string result)
        {
            string t = GetStatus(j)[0];
            try { File.WriteAllText(StatusFile(j), t + "|" + result, Encoding.UTF8); }
            catch { }
        }

        public static string[] GetStatus(Job j)
        {
            try
            {
                string f = StatusFile(j);
                if (File.Exists(f))
                {
                    var parts = File.ReadAllText(f, Encoding.UTF8).Split(new[] { '|' }, 2);
                    if (parts.Length == 2) return parts;
                }
            }
            catch { }
            return new[] { "-", "-" };
        }

        public static void RotateLog(Job j)
        {
            try
            {
                var fi = new FileInfo(LogFile(j));
                if (fi.Exists && fi.Length > 5 * 1024 * 1024)
                {
                    string old = fi.FullName + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    fi.MoveTo(old);
                }
            }
            catch { }
        }

        // Converts the friendly exclude list into an rclone filters file.
        public static string BuildFilters(string excludes)
        {
            var sb = new StringBuilder();
            foreach (var raw in (excludes ?? "").Split('\n'))
            {
                string l = raw.Trim();
                if (l.Length == 0 || l.StartsWith("#")) continue;
                if (l.StartsWith("- ") || l.StartsWith("+ ")) { sb.Append(l).Append('\n'); continue; }
                l = l.Replace('\\', '/');
                if (l.EndsWith("/")) sb.Append("- ").Append(l).Append("**\n");
                else if (l.Contains("*")) sb.Append("- ").Append(l).Append('\n');
                else { sb.Append("- ").Append(l).Append('\n'); sb.Append("- ").Append(l).Append("/**\n"); }
            }
            return sb.ToString();
        }

        public static string WriteFilters(Job j)
        {
            string content = BuildFilters(j.Excludes);
            File.WriteAllText(FilterFile(j), content, new UTF8Encoding(false));
            return Util.Md5(content);
        }
    }

    // ------------------------------------------------------------------ rclone
    static class Rclone
    {
        public static string Exe()
        {
            string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var list = new List<string>();
            list.Add(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "rclone.exe"));
            list.Add(Path.Combine(lad, @"Microsoft\WinGet\Links\rclone.exe"));
            foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                if (d.Trim().Length > 0) list.Add(Path.Combine(d.Trim().Trim('"'), "rclone.exe"));
            foreach (var c in list) { try { if (File.Exists(c)) return c; } catch { } }
            try
            {
                string pk = Path.Combine(lad, @"Microsoft\WinGet\Packages");
                if (Directory.Exists(pk))
                    foreach (var d in Directory.GetDirectories(pk, "Rclone.Rclone*"))
                    {
                        var f = Directory.GetFiles(d, "rclone.exe", SearchOption.AllDirectories);
                        if (f.Length > 0) return f[0];
                    }
            }
            catch { }
            return null;
        }

        public static string Version()
        {
            string exe = Exe();
            if (exe == null) return null;
            var r = Util.Run(exe, "version", 15000, true);
            var first = (r.Output ?? "").Split('\n').FirstOrDefault();
            return (first ?? "").Trim();
        }

        public static List<string> Remotes()
        {
            var res = new List<string>();
            string exe = Exe();
            if (exe == null) return res;
            var r = Util.Run(exe, "listremotes", 15000, true);
            if (r.Code != 0) return res;
            foreach (var line in r.Output.Split('\n'))
            {
                string l = line.Trim();
                if (l.EndsWith(":")) res.Add(l.TrimEnd(':'));
            }
            return res;
        }

        // mode: normal | dry | first
        // rclone messages that mean the saved state is gone/broken and only --resync helps.
        public static bool NeedsResync(string text)
        {
            return text.Contains("Must run --resync") || text.Contains("cannot find prior Path1 or Path2 listings");
        }

        public static string BisyncArgs(Job j, string mode, bool toLogFile)
        {
            string a = "bisync " + Util.Q(j.LocalPath) + " " + Util.Q(j.GetRemoteFull())
                     + " --filters-file " + Util.Q(Store.FilterFile(j)) + " --drive-skip-gdocs --color NEVER --fast-list";
            if (mode == "normal") a += " --conflict-resolve newer --resilient --recover --max-lock 2m";
            else a += " --resync --resync-mode newer";
            if (mode == "dry") a += " --dry-run";
            a += toLogFile ? " --log-file " + Util.Q(Store.LogFile(j)) + " --log-level INFO" : " -v";
            return a;
        }
    }

    // ------------------------------------------------------------------ background sync (Task Scheduler)
    static class SyncRunner
    {
        public static Mutex TryLock(Job j)
        {
            var m = new Mutex(false, "Local\\CloudBiSync_" + j.Id);
            try { if (m.WaitOne(0)) return m; }
            catch (AbandonedMutexException) { return m; }
            m.Dispose();
            return null;
        }

        static int RunRclone(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            using (var p = Process.Start(psi)) { p.WaitForExit(); return p.ExitCode; }
        }

        public static int RunSilent(string id)
        {
            List<Job> jobs;
            try
            {
                string f = Path.Combine(Store.Dir, "jobs.json");
                jobs = new JavaScriptSerializer().Deserialize<List<Job>>(File.ReadAllText(f, Encoding.UTF8));
            }
            catch { return 2; }
            var j = jobs.FirstOrDefault(x => x.Id == id);
            if (j == null) return 2;
            if (!j.Initialized) { Store.SetStatus(j, "Waiting: do First sync"); return 3; }
            // While the app is open it keeps writing its files (databases); copying them then gives
            // half-written copies in the cloud. Skip this round; the next round after the app closes syncs.
            if (!string.IsNullOrEmpty(j.CheckProcess) && Util.FindProcesses(j.CheckProcess).Length > 0)
            {
                Store.SetStatusKeepTime(j, "Waiting: " + j.CheckProcess + " is open (syncs after you close it)");
                return 0;
            }
            string exe = Rclone.Exe();
            if (exe == null) { Store.SetStatus(j, "Error: rclone not found"); return 4; }

            var m = TryLock(j);
            if (m == null) return 0; // another sync of this job is already running
            try
            {
                Store.WriteFilters(j);
                Store.RotateLog(j);
                long logStart = Store.LogLength(j);
                int code = RunRclone(exe, Rclone.BisyncArgs(j, "normal", true));
                string result = code == 0 ? "OK (auto)" : "Error (code " + code + ") - see log";
                // A broken earlier run makes bisync refuse to continue until --resync.
                // Repair it automatically: resync merges both sides, the newer file wins.
                if (code != 0 && Rclone.NeedsResync(Store.LogSince(j, logStart)))
                {
                    code = RunRclone(exe, Rclone.BisyncArgs(j, "first", true));
                    result = code == 0 ? "OK (auto-repaired)" : "Error (code " + code + ") - repair failed, see log";
                }
                Store.SetStatus(j, result);
                return code;
            }
            catch (Exception ex) { Store.SetStatus(j, "Error: " + ex.Message); return 5; }
            finally { m.ReleaseMutex(); m.Dispose(); }
        }
    }

    // ------------------------------------------------------------------ Task Scheduler
    static class Scheduler
    {
        static string TaskName(Job j) { return "CloudBiSync - " + j.Id; }

        public static bool IsOn(Job j)
        {
            return Util.Run("schtasks", "/query /tn " + Util.Q(TaskName(j)), 15000, false).Code == 0;
        }

        public static void Apply(Job j)
        {
            if (j.AutoSync && j.Initialized) Enable(j); else Disable(j);
        }

        public static void Disable(Job j)
        {
            if (IsOn(j)) Util.Run("schtasks", "/delete /tn " + Util.Q(TaskName(j)) + " /f", 15000, false);
        }

        public static void Enable(Job j)
        {
            int mins = Math.Max(1, j.IntervalMin);
            string user = Environment.UserDomainName + "\\" + Environment.UserName;
            string xml =
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>Cloud BiSync auto sync: " + SecurityElement.Escape(j.Name) + "</Description></RegistrationInfo>\r\n" +
"  <Triggers>\r\n" +
"    <TimeTrigger>\r\n" +
"      <Repetition><Interval>PT" + mins + "M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>\r\n" +
"      <StartBoundary>2020-01-01T00:00:00</StartBoundary>\r\n" +
"      <Enabled>true</Enabled>\r\n" +
"    </TimeTrigger>\r\n" +
"  </Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + SecurityElement.Escape(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
"    <RunOnlyIfNetworkAvailable>true</RunOnlyIfNetworkAvailable>\r\n" +
"    <ExecutionTimeLimit>PT1H</ExecutionTimeLimit>\r\n" +
"    <Enabled>true</Enabled>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\">\r\n" +
"    <Exec><Command>" + SecurityElement.Escape(typeof(Scheduler).Assembly.Location) + "</Command><Arguments>--sync " + SecurityElement.Escape(j.Id) + "</Arguments></Exec>\r\n" +
"  </Actions>\r\n" +
"</Task>\r\n";
            string tmp = Path.Combine(Path.GetTempPath(), "cloudbisync-task.xml");
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            var r = Util.Run("schtasks", "/create /tn " + Util.Q(TaskName(j)) + " /xml " + Util.Q(tmp) + " /f", 20000, false);
            try { File.Delete(tmp); } catch { }
            if (r.Code != 0) MessageBox.Show("Could not turn on auto sync:\n" + r.Output, "Cloud BiSync", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // ------------------------------------------------------------------ folder link (junction)
    static class Linker
    {
        public static string Describe(string link)
        {
            try
            {
                var attr = File.GetAttributes(link);
                return (attr & FileAttributes.ReparsePoint) != 0 ? "link" : "folder";
            }
            catch { return "none"; }
        }

        // Returns null on success, otherwise an error message.
        public static string MakeLink(Job j)
        {
            string link = Util.CleanPath(j.LinkPath);
            string kind = Describe(link);
            if (kind == "folder")
                return "'" + link + "' is a real folder (not a link).\n\nTo keep your data safe, nothing was changed.\n"
                     + "Rename it first (for example to '" + Path.GetFileName(link) + "-old'), then press Link folder again.";
            if (kind == "link")
            {
                var r = Util.Run("cmd.exe", "/c rmdir " + Util.Q(link), 15000, false);
                if (r.Code != 0) return "Could not remove the old link:\n" + r.Output;
            }
            string parent = Path.GetDirectoryName(link);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            var mk = Util.Run("cmd.exe", "/c mklink /J " + Util.Q(link) + " " + Util.Q(j.LocalPath), 15000, false);
            return mk.Code == 0 ? null : "mklink failed:\n" + mk.Output;
        }
    }

    // ------------------------------------------------------------------ run window (live output)
    class RunForm : Form
    {
        readonly Job job; readonly string mode; readonly bool backup;
        readonly TextBox box; readonly Button closeBtn, cancelBtn; readonly Label head;
        volatile Process running; volatile bool cancelled;

        void CancelRun()
        {
            var p = running;
            if (p == null) return;
            if (MessageBox.Show(this, "Stop now?\n\nNothing is lost. If this was a sync, just run it again later.", "Cancel",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            cancelled = true;
            cancelBtn.Enabled = false;
            Append("Cancelling...");
            try { if (!p.HasExited) p.Kill(); } catch { }
        }
        StreamWriter log; readonly object logLock = new object();
        volatile bool done;
        readonly string titleText;
        public int ExitCode = -1;

        public RunForm(Job j, string mode, bool backup)
        {
            job = j; this.mode = mode; this.backup = backup;
            string title = mode == "dry" ? "First sync - PREVIEW (nothing is changed)" : mode == "first" ? "First sync" : "Sync now";
            Text = title + " - " + j.Name;
            titleText = Text;
            Size = new Size(900, 560); StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 9.5f);

            head = new Label { Dock = DockStyle.Top, Height = 34, Padding = new Padding(8, 8, 8, 0), Text = "Working... please wait.", Font = new Font("Segoe UI", 10.5f, FontStyle.Bold) };
            box = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9.5f), BackColor = Color.White };
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 46 };
            closeBtn = new Button { Text = "Close", Enabled = false, Width = 110, Height = 30, Anchor = AnchorStyles.Right | AnchorStyles.Top };
            closeBtn.Location = new Point(bottom.Width - 125, 8);
            closeBtn.Click += (s, e) => Close();
            cancelBtn = new Button { Text = "Cancel", Width = 110, Height = 30, Anchor = AnchorStyles.Right | AnchorStyles.Top };
            cancelBtn.Location = new Point(bottom.Width - 245, 8);
            cancelBtn.Click += (s, e) => CancelRun();
            bottom.Controls.Add(closeBtn); bottom.Controls.Add(cancelBtn);
            bottom.Resize += (s, e) => { closeBtn.Left = bottom.Width - 125; cancelBtn.Left = bottom.Width - 245; };
            Controls.Add(box); Controls.Add(head); Controls.Add(bottom);

            FormClosing += (s, e) => { if (!done) e.Cancel = true; };
            Shown += (s, e) => { var t = new Thread(Work); t.IsBackground = true; t.Start(); };
        }

        volatile bool needsResync;

        int RunRclone(string exe, string args)
        {
            Append("> rclone " + args);
            Append("");
            var psi = new ProcessStartInfo(exe, args);
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8; psi.StandardErrorEncoding = Encoding.UTF8;
            using (var p = new Process())
            {
                p.StartInfo = psi;
                p.OutputDataReceived += (s, e) => { if (e.Data != null) { if (Rclone.NeedsResync(e.Data)) needsResync = true; Append(e.Data); } };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) { if (Rclone.NeedsResync(e.Data)) needsResync = true; Append(e.Data); } };
                p.Start(); running = p; p.BeginOutputReadLine(); p.BeginErrorReadLine();
                p.WaitForExit();
                running = null;
                return p.ExitCode;
            }
        }

        void Append(string line)
        {
            lock (logLock) { try { if (log != null) { log.WriteLine(line); log.Flush(); } } catch { } }
            try { BeginInvoke(new Action(() => box.AppendText(line + Environment.NewLine))); } catch { }
        }

        void Work()
        {
            int code = -1;
            Mutex m = SyncRunner.TryLock(job);
            if (m == null) { Append("Another sync of this job is running right now. Try again in a minute."); Finish(-1); return; }
            try
            {
                string exe = Rclone.Exe();
                if (exe == null) { Append("rclone was not found. Click 'Install rclone' first."); Finish(-1); return; }
                Store.RotateLog(job);
                lock (logLock) log = new StreamWriter(Store.LogFile(job), true, new UTF8Encoding(false));
                Append("");
                Append("==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + titleText + " ====");
                Store.WriteFilters(job);
                string rules = File.ReadAllText(Store.FilterFile(job)).Trim();
                Append(rules.Length == 0 ? "Don't sync list: (empty - everything is synced)"
                                         : "Don't sync list:\r\n  " + rules.Replace("\n", "\r\n  "));

                if (backup && Directory.Exists(job.LocalPath))
                {
                    string dst = job.LocalPath + "-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmm");
                    Append("Backing up local folder to: " + dst);
                    var b = Util.Run("robocopy", Util.Q(job.LocalPath) + " " + Util.Q(dst) + " /E /R:1 /W:1 /NFL /NDL /NJH /NJS /NP", -1, false);
                    if (b.Code >= 8) { Append(b.Output); Append("Backup FAILED, so nothing else was done."); Finish(-1); return; }
                    Append("Backup done.");
                }

                if (mode != "normal")
                {
                    Directory.CreateDirectory(job.LocalPath);
                    Append("Making sure the cloud folder exists (creates an empty folder if missing)...");
                    var mk = Util.Run(exe, "mkdir " + Util.Q(job.GetRemoteFull()), 120000, true);
                    if (mk.Code != 0) Append(mk.Output);
                }

                code = RunRclone(exe, Rclone.BisyncArgs(job, mode, false));
                if (mode == "normal" && code != 0 && !cancelled && needsResync)
                {
                    Append("");
                    Append("An earlier sync was interrupted. Repairing automatically (merge both sides, newer file wins)...");
                    code = RunRclone(exe, Rclone.BisyncArgs(job, "first", false));
                }
            }
            catch (Exception ex) { Append("Error: " + ex.Message); code = -1; }
            finally { m.ReleaseMutex(); m.Dispose(); }

            if (cancelled) code = -2;
            if (mode != "dry") Store.SetStatus(job, code == 0 ? "OK" : cancelled ? "Cancelled" : "Error (code " + code + ") - see log");
            if (mode == "first" && code == 0)
            {
                try { Store.MarkInitialized(job.Id); job.Initialized = true; }
                catch (Exception ex) { Append("Could not save 'First sync done' in jobs.json: " + ex.Message); }
            }
            Finish(code);
        }

        void Finish(int code)
        {
            ExitCode = code;
            Append(code == 0 ? "==== SUCCESS ====" : code == -2 ? "==== CANCELLED ====" : "==== FINISHED WITH ERRORS (code " + code + ") ====");
            lock (logLock) { try { if (log != null) log.Dispose(); } catch { } log = null; }
            done = true;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    closeBtn.Enabled = true; cancelBtn.Enabled = false;
                    head.Text = code == 0 ? "Done - success." : code == -2 ? "Cancelled." : "Finished with errors - read the text below.";
                    head.ForeColor = code == 0 ? Color.ForestGreen : Color.Firebrick;
                }));
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ add / edit job
    class JobForm : Form
    {
        public Job Result;
        readonly TextBox name, local, remotePath, excludes, link, proc;
        readonly ComboBox remote;
        readonly CheckBox auto;
        readonly NumericUpDown interval;

        public JobForm(Job j, bool isNew)
        {
            Result = j;
            Text = isNew ? "New sync job" : "Edit sync job - " + j.Name;
            Font = new Font("Segoe UI", 9.5f);
            Size = new Size(860, 760); MinimumSize = new Size(720, 600);
            StartPosition = FormStartPosition.CenterParent;

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(12), AutoScroll = true };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
            Controls.Add(t);

            name = new TextBox { Dock = DockStyle.Fill, Text = j.Name };
            AddRow(t, "Name", name, null, "Any name, e.g. Gemini, Cursor settings, Notes");

            local = new TextBox { Dock = DockStyle.Fill, Text = j.LocalPath };
            AddRow(t, "Local folder", local, BrowseBtn(local), "The real folder on this PC (keep it on a non-C: drive if you want it safe from Windows reinstall)");

            remote = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown, Text = j.Remote };
            var remoteBtns = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            var refresh = new Button { Text = "Refresh", Width = 110 };
            refresh.Click += (s, e) => LoadRemotes();
            var add = new Button { Text = "Add account", Width = 110 };
            add.Click += (s, e) => { using (var f = new AccountsForm()) f.ShowDialog(this); LoadRemotes(); };
            remoteBtns.Controls.Add(refresh); remoteBtns.Controls.Add(add);
            AddRow(t, "Cloud account", remote, remoteBtns, "Google Drive, OneDrive, Dropbox, S3... added with 'Add account'");

            remotePath = new TextBox { Dock = DockStyle.Fill, Text = j.RemotePath };
            var test = new Button { Text = "Test", Width = 110 };
            test.Click += (s, e) => TestRemote();
            AddRow(t, "Folder in cloud", remotePath, test, "Path inside the cloud, e.g. Programme-data/.gemini (created if missing)");

            excludes = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, Height = 110, Text = (j.Excludes ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n") };
            AddRow(t, "Don't sync", excludes, null, "One per line.  Folder: logs/    Pattern: *.tmp    Anything named X: X");

            var autoPanel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            auto = new CheckBox { Text = "Sync automatically every", AutoSize = true, Checked = j.AutoSync, Margin = new Padding(3, 6, 3, 3) };
            interval = new NumericUpDown { Minimum = 1, Maximum = 1440, Value = Math.Max(1, Math.Min(1440, j.IntervalMin)), Width = 70 };
            var minLbl = new Label { Text = "minutes", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
            autoPanel.Controls.Add(auto); autoPanel.Controls.Add(interval); autoPanel.Controls.Add(minLbl);
            AddRow(t, "Auto sync", autoPanel, null, "Runs in the background (even with this app closed), starting after First sync.");

            link = new TextBox { Dock = DockStyle.Fill, Text = j.LinkPath };
            AddRow(t, "App folder link (optional)", link, BrowseBtn(link), "Where the app expects its data, e.g. C:\\Users\\you\\.gemini. It will point to the Local folder.");

            proc = new TextBox { Dock = DockStyle.Fill, Text = j.CheckProcess };
            AddRow(t, "App to close (optional)", proc, null, "Process name, e.g. Antigravity. First sync / Link won't run while it is open.");

            var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 48, Padding = new Padding(8) };
            var cancel = new Button { Text = "Cancel", Width = 100, DialogResult = DialogResult.Cancel };
            var ok = new Button { Text = "Save", Width = 100 };
            ok.Click += (s, e) => OnSave();
            btns.Controls.Add(cancel); btns.Controls.Add(ok);
            Controls.Add(btns);
            AcceptButton = ok; CancelButton = cancel;

            Shown += (s, e) => LoadRemotes();
        }

        static void AddRow(TableLayoutPanel t, string label, Control c, Control right, string hint)
        {
            int row = t.RowCount;
            t.RowCount += 1;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 3, 3), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) }, 0, row);
            if (hint != null)
            {
                var stack = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, AutoSize = true, Margin = new Padding(0) };
                stack.Controls.Add(c, 0, 0);
                stack.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(3, 0, 3, 8), MaximumSize = new Size(500, 0) }, 0, 1);
                t.Controls.Add(stack, 1, row);
            }
            else t.Controls.Add(c, 1, row);
            if (right != null) t.Controls.Add(right, 2, row);
        }

        static Button BrowseBtn(TextBox target)
        {
            var b = new Button { Text = "Browse...", Width = 110 };
            b.Click += (s, e) =>
            {
                using (var d = new FolderBrowserDialog())
                {
                    d.ShowNewFolderButton = true;
                    if (Directory.Exists(target.Text)) d.SelectedPath = target.Text;
                    if (d.ShowDialog() == DialogResult.OK) target.Text = d.SelectedPath;
                }
            };
            return b;
        }

        void LoadRemotes()
        {
            string cur = remote.Text;
            Cursor = Cursors.WaitCursor;
            var list = Rclone.Remotes().Distinct().ToList();
            Cursor = Cursors.Default;
            remote.Items.Clear();
            foreach (var r in list) remote.Items.Add(r);
            remote.Text = cur.Length > 0 ? cur : (list.Count > 0 ? list[0] : "");
        }

        void TestRemote()
        {
            string exe = Rclone.Exe();
            if (exe == null) { MessageBox.Show(this, "rclone is not installed yet.", "Test"); return; }
            if (remote.Text.Trim().Length == 0) { MessageBox.Show(this, "Choose a cloud account first.", "Test"); return; }
            string full = remote.Text.Trim() + ":" + remotePath.Text.Trim().Trim('/');
            Cursor = Cursors.WaitCursor;
            var r = Util.Run(exe, "lsf " + Util.Q(full) + " --max-depth 1", 60000, true);
            Cursor = Cursors.Default;
            if (r.Code == 0)
            {
                var items = r.Output.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                MessageBox.Show(this, "Connected. '" + full + "' has " + items.Length + " item(s):\n\n" + string.Join("\n", items.Take(15).ToArray()) + (items.Length > 15 ? "\n..." : ""), "Test OK");
            }
            else if (r.Output.Contains("directory not found"))
                MessageBox.Show(this, "Connected, but '" + full + "' does not exist yet.\nIt will be created on First sync.", "Test");
            else
                MessageBox.Show(this, "Could not reach the cloud:\n\n" + r.Output, "Test failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        void OnSave()
        {
            string n = name.Text.Trim(), l = Util.CleanPath(local.Text), r = remote.Text.Trim().TrimEnd(':');
            string rp = remotePath.Text.Trim().Replace('\\', '/').Trim('/');
            if (n.Length == 0 || l.Length == 0 || r.Length == 0)
            { MessageBox.Show(this, "Name, Local folder and Cloud account are required.", "Missing"); return; }
            if (!Path.IsPathRooted(l)) { MessageBox.Show(this, "Local folder must be a full path like E:\\Data\\folder", "Local folder"); return; }
            string lk = Util.CleanPath(link.Text);
            if (lk.Length > 0 && string.Equals(lk, l, StringComparison.OrdinalIgnoreCase))
            { MessageBox.Show(this, "App folder link cannot be the same as the Local folder.", "Link"); return; }

            Result.Name = n; Result.LocalPath = l; Result.Remote = r; Result.RemotePath = rp;
            Result.Excludes = excludes.Text.Replace("\r\n", "\n").Trim();
            Result.AutoSync = auto.Checked; Result.IntervalMin = (int)interval.Value;
            Result.LinkPath = lk; Result.CheckProcess = proc.Text.Trim();
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    // ------------------------------------------------------------------ cloud accounts (one-click browser login)
    class AccountsForm : Form
    {
        readonly ListBox list;
        readonly ComboBox type;
        readonly TextBox newName, clientId, clientSecret;
        readonly Label busy;

        static readonly string[][] Types = new[]
        {
            new[] { "Google Drive", "drive", "gdrive" },
            new[] { "OneDrive", "onedrive", "onedrive" },
            new[] { "Dropbox", "dropbox", "dropbox" },
            new[] { "Box", "box", "box" },
            new[] { "pCloud", "pcloud", "pcloud" },
            new[] { "Yandex Disk", "yandex", "yandex" },
            new[] { "Google Photos", "googlephotos", "gphotos" },
        };

        public AccountsForm()
        {
            Text = "Cloud accounts";
            Font = new Font("Segoe UI", 9.5f);
            Size = new Size(640, 560); MinimumSize = new Size(560, 520);
            StartPosition = FormStartPosition.CenterParent;

            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            Controls.Add(t);

            t.Controls.Add(Bold("Your accounts"), 0, 0);
            list = new ListBox { Dock = DockStyle.Fill, Height = 130, IntegralHeight = false };
            t.Controls.Add(list, 0, 1);
            var side = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            var reconnect = new Button { Text = "Login again", Width = 160, Height = 30 };
            reconnect.Click += (s, e) => Reconnect();
            var remove = new Button { Text = "Remove", Width = 160, Height = 30 };
            remove.Click += (s, e) => Remove();
            side.Controls.Add(reconnect); side.Controls.Add(remove);
            t.Controls.Add(side, 1, 1);

            t.Controls.Add(Bold("Add a new account"), 0, 2);
            var addGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true };
            addGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            addGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            type = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            foreach (var x in Types) type.Items.Add(x[0]);
            type.SelectedIndexChanged += (s, e) => { newName.Text = SuggestName(); UpdateGoogleFields(); };
            newName = new TextBox { Dock = DockStyle.Fill };
            clientId = new TextBox { Dock = DockStyle.Fill };
            clientSecret = new TextBox { Dock = DockStyle.Fill };
            AddPair(addGrid, "Cloud", type);
            AddPair(addGrid, "Account name", newName);
            AddPair(addGrid, "Client ID (optional)", clientId);
            AddPair(addGrid, "Client secret (optional)", clientSecret);
            t.Controls.Add(addGrid, 0, 3);
            var login = new Button { Text = "Login in browser", Width = 160, Height = 40, Font = new Font("Segoe UI", 10f, FontStyle.Bold) };
            login.Click += (s, e) => AddAccount();
            t.Controls.Add(login, 1, 3);

            busy = new Label { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(560, 0), Margin = new Padding(3, 10, 3, 3),
                Text = "Click 'Login in browser': your browser opens, log in and click Allow. That's all.\n" +
                       "Client ID / secret: leave empty. Only fill them for Google Drive if Google says rclone's shared app no longer works." };
            t.Controls.Add(busy, 0, 4);
            t.SetColumnSpan(busy, 2);

            var adv = new LinkLabel { Text = "Other clouds / advanced settings (rclone setup window)", AutoSize = true, Margin = new Padding(3, 10, 3, 3) };
            adv.LinkClicked += (s, e) => { MainForm.OpenRcloneConfig(this); };
            t.Controls.Add(adv, 0, 5);
            t.SetColumnSpan(adv, 2);

            var close = new Button { Text = "Close", Width = 100, DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Right };
            t.Controls.Add(close, 1, 6);
            CancelButton = close;

            Shown += (s, e) => { type.SelectedIndex = 0; LoadList(); };
            Activated += (s, e) => LoadList();
        }

        static Label Bold(string s) { return new Label { Text = s, AutoSize = true, Font = new Font("Segoe UI", 10f, FontStyle.Bold), Margin = new Padding(3, 8, 3, 4) }; }

        static void AddPair(TableLayoutPanel g, string label, Control c)
        {
            int r = g.RowCount; g.RowCount += 1;
            g.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 3, 3) }, 0, r);
            g.Controls.Add(c, 1, r);
        }

        void UpdateGoogleFields()
        {
            bool g = type.SelectedIndex >= 0 && Types[type.SelectedIndex][1] == "drive";
            clientId.Enabled = g; clientSecret.Enabled = g;
        }

        string SuggestName()
        {
            if (type.SelectedIndex < 0) return "";
            string baseName = Types[type.SelectedIndex][2], n = baseName; int i = 2;
            while (list.Items.Contains(n)) n = baseName + (i++);
            return n;
        }

        bool loading;
        void LoadList()
        {
            // Guard: waiting for rclone can let the Activated event re-enter here,
            // which used to add every account twice.
            if (loading) return;
            loading = true;
            List<string> remotes;
            try { remotes = Rclone.Remotes(); } finally { loading = false; }
            object sel = list.SelectedItem;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var r in remotes.Distinct()) list.Items.Add(r);
            list.EndUpdate();
            if (sel != null && list.Items.Contains(sel)) list.SelectedItem = sel;
            else if (list.Items.Count > 0) list.SelectedIndex = 0;
        }

        // Opens a small console window running rclone; the browser opens automatically.
        void RunVisible(string args)
        {
            string exe = Rclone.Exe();
            if (exe == null) { MessageBox.Show(this, "rclone is not installed yet. Click 'Install rclone' first.", "Cloud accounts"); return; }
            string cmd = "/c \"title Cloud login & echo Your browser will open. Log in and click Allow. & echo. & "
                       + Util.Q(exe) + " " + args
                       + " & echo. & echo ==== Finished. Press any key to close this window. ==== & pause >nul\"";
            Process p;
            try { p = Process.Start("cmd.exe", cmd); } catch (Exception ex) { MessageBox.Show(this, ex.Message); return; }
            Enabled = false;
            var th = new Thread(() =>
            {
                try { p.WaitForExit(); } catch { }
                try { BeginInvoke(new Action(() => { Enabled = true; LoadList(); Activate(); })); } catch { }
            });
            th.IsBackground = true; th.Start();
        }

        void AddAccount()
        {
            if (type.SelectedIndex < 0) return;
            string name = newName.Text.Trim();
            bool okName = name.Length > 0 && name.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_');
            if (!okName) { MessageBox.Show(this, "Account name: use only letters, numbers, - and _ (no spaces).", "Cloud accounts"); return; }
            if (list.Items.Contains(name)) { MessageBox.Show(this, "'" + name + "' already exists. Choose another name, or select it above and click 'Login again'.", "Cloud accounts"); return; }
            string backend = Types[type.SelectedIndex][1];
            string args = "config create " + name + " " + backend;
            if (backend == "drive")
            {
                args += " scope=drive";
                if (clientId.Text.Trim().Length > 0) args += " client_id=" + Util.Q(clientId.Text.Trim());
                if (clientSecret.Text.Trim().Length > 0) args += " client_secret=" + Util.Q(clientSecret.Text.Trim());
            }
            RunVisible(args + " --auto-confirm");
        }

        void Reconnect()
        {
            if (list.SelectedItem == null) { MessageBox.Show(this, "Select an account first.", "Cloud accounts"); return; }
            RunVisible("config reconnect " + list.SelectedItem + ": --auto-confirm");
        }

        void Remove()
        {
            if (list.SelectedItem == null) return;
            string n = list.SelectedItem.ToString();
            if (MessageBox.Show(this, "Remove account '" + n + "' from this PC?\n\nNo files are deleted in the cloud. Jobs using it will stop syncing until you pick another account.", "Remove account", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            var r = Util.Run(Rclone.Exe(), "config delete " + n, 15000, true);
            if (r.Code != 0) MessageBox.Show(this, r.Output, "Remove account");
            LoadList();
        }
    }

    // ------------------------------------------------------------------ main window
    class MainForm : Form
    {
        List<Job> jobs;
        readonly ListView lv;
        readonly ToolStripStatusLabel status;
        readonly ToolStripButton autoBtn;

        public MainForm()
        {
            Text = "Cloud BiSync";
            Font = new Font("Segoe UI", 9.5f);
            Size = new Size(1100, 560); MinimumSize = new Size(800, 400);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var ts = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 4, 6, 4), ImageScalingSize = new Size(1, 1) };
            AddBtn(ts, "New job", "Add a folder to sync", (s, e) => NewJob());
            AddBtn(ts, "Edit", "Change the selected job", (s, e) => EditJob());
            AddBtn(ts, "Delete", "Remove the selected job (your files are not deleted)", (s, e) => DeleteJob());
            ts.Items.Add(new ToolStripSeparator());
            AddBtn(ts, "1. First sync PREVIEW", "Shows what the first sync would copy. Changes nothing.", (s, e) => FirstSync(true));
            AddBtn(ts, "2. First sync", "Merges local and cloud for the first time (newer file wins)", (s, e) => FirstSync(false));
            AddBtn(ts, "3. Link app folder", "Points the app's folder to the Local folder", (s, e) => LinkJob());
            ts.Items.Add(new ToolStripSeparator());
            AddBtn(ts, "Sync now", "Two-way sync the selected job right now", (s, e) => SyncNow());
            autoBtn = new ToolStripButton("Auto sync: ON") { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = "Turn automatic background sync on or off for the selected job", Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
            autoBtn.Click += (s, e) => ToggleAuto();
            ts.Items.Add(autoBtn);
            AddBtn(ts, "Log", "Open the sync log", (s, e) => OpenLog());
            AddBtn(ts, "Open folder", "Open the local folder", (s, e) => OpenFolder());
            ts.Items.Add(new ToolStripSeparator());
            AddBtn(ts, "Cloud accounts", "Add or manage cloud accounts (Google Drive, OneDrive, Dropbox...)", (s, e) => { using (var f = new AccountsForm()) f.ShowDialog(this); FixMissingAccounts(); });
            AddBtn(ts, "Install rclone", "Install rclone with winget", (s, e) => InstallRclone());
            AddBtn(ts, "Help", "How to use", (s, e) => ShowHelp());
            AddBtn(ts, "About", "About Cloud BiSync and its developer", (s, e) => { using (var f = new AboutForm()) f.ShowDialog(this); });

            lv = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, GridLines = true };
            lv.Columns.Add("Name", 140);
            lv.Columns.Add("Local folder", 230);
            lv.Columns.Add("Cloud", 250);
            lv.Columns.Add("State", 150);
            lv.Columns.Add("Last sync", 130);
            lv.Columns.Add("Result", 190);
            lv.DoubleClick += (s, e) => EditJob();
            lv.SelectedIndexChanged += (s, e) => UpdateAutoBtn();

            var ss = new StatusStrip();
            status = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            ss.Items.Add(status);

            Controls.Add(lv); Controls.Add(ts); Controls.Add(ss);

            var timer = new System.Windows.Forms.Timer { Interval = 15000 };
            timer.Tick += (s, e) => RefreshStatusOnly();
            timer.Start();

            Shown += (s, e) => { Reload(); RepairTasks(); CheckRclone(); FixMissingAccounts(); };
            Activated += (s, e) => RefreshStatusOnly();
        }

        // Re-creates every job's background task from jobs.json, so the tasks always match the app
        // (right exe path, interval, on/off) even if something outside the app changed them.
        void RepairTasks()
        {
            foreach (var j in jobs) { try { Scheduler.Apply(j); } catch { } }
        }

        void UpdateAutoBtn()
        {
            var j = Selected();
            autoBtn.Enabled = j != null;
            bool on = j != null && j.AutoSync && j.Initialized;
            autoBtn.Text = on ? "Auto sync: ON" : "Auto sync: OFF";
            autoBtn.ForeColor = on ? Color.ForestGreen : Color.Firebrick;
        }

        void ToggleAuto()
        {
            var j = NeedSelected(); if (j == null) return;
            if (!j.Initialized) { MessageBox.Show(this, "Do '2. First sync' first. Auto sync starts after that.", "Auto sync"); return; }
            j.AutoSync = !j.AutoSync;
            SaveAll();
            Scheduler.Apply(j);
            Reload();
            MessageBox.Show(this, j.AutoSync
                ? "Auto sync is ON.\nIt syncs every " + j.IntervalMin + " min in the background (and waits while " + (j.CheckProcess.Length > 0 ? j.CheckProcess : "the app") + " is open)."
                : "Auto sync is OFF.\nNothing syncs by itself now. Use 'Sync now' when you want to sync.", "Auto sync");
        }

        static void AddBtn(ToolStrip ts, string text, string tip, EventHandler click)
        {
            var b = new ToolStripButton(text) { DisplayStyle = ToolStripItemDisplayStyle.Text, ToolTipText = tip };
            b.Click += click;
            ts.Items.Add(b);
        }

        void CheckRclone()
        {
            string v = Rclone.Version();
            status.Text = v == null
                ? "rclone is NOT installed - click 'Install rclone', then reopen this app."
                : v + "   |   " + Rclone.Exe() + "   |   Settings: " + Store.Dir + "   |   Cloud BiSync " + AppInfo.Version + " by " + AppInfo.Developer;
            status.ForeColor = v == null ? Color.Firebrick : Color.Black;
        }

        void Reload()
        {
            jobs = Store.Load();
            string sel = Selected() != null ? Selected().Id : null;
            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (var j in jobs)
            {
                var it = new ListViewItem(j.Name) { Tag = j };
                it.SubItems.Add(j.LocalPath);
                it.SubItems.Add(j.GetRemoteFull());
                it.SubItems.Add(""); it.SubItems.Add(""); it.SubItems.Add("");
                FillStatus(it, j);
                lv.Items.Add(it);
                if (j.Id == sel) it.Selected = true;
            }
            if (lv.SelectedItems.Count == 0 && lv.Items.Count > 0) lv.Items[0].Selected = true;
            lv.EndUpdate();
            UpdateAutoBtn();
        }

        static void FillStatus(ListViewItem it, Job j)
        {
            string state = !j.Initialized ? "Needs First sync" : j.AutoSync ? "Auto ON (every " + j.IntervalMin + " min)" : "Auto OFF (Sync now only)";
            var st = Store.GetStatus(j);
            it.SubItems[3].Text = state;
            it.SubItems[4].Text = st[0];
            it.SubItems[5].Text = st[1];
            it.ForeColor = !j.Initialized ? Color.DarkOrange : st[1].StartsWith("Error") ? Color.Firebrick : Color.Black;
        }

        void RefreshStatusOnly()
        {
            foreach (ListViewItem it in lv.Items) FillStatus(it, (Job)it.Tag);
        }

        Job Selected()
        {
            if (lv == null || lv.SelectedItems.Count == 0) return null;
            return (Job)lv.SelectedItems[0].Tag;
        }

        Job NeedSelected()
        {
            var j = Selected();
            if (j == null) MessageBox.Show(this, "Select a job in the list first (or click 'New job').", "Cloud BiSync");
            return j;
        }

        void SaveAll() { Store.Save(jobs); }

        void NewJob()
        {
            var j = new Job { AutoSync = true, IntervalMin = 5 };
            using (var f = new JobForm(j, true))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                string baseId = Util.Slug(j.Name), id = baseId; int n = 2;
                while (jobs.Any(x => x.Id == id)) id = baseId + "-" + (n++);
                j.Id = id;
                jobs.Add(j); SaveAll(); Reload();
                MessageBox.Show(this, "Job saved.\n\nNext: click '1. First sync PREVIEW' to see what will happen, then '2. First sync'.", "Cloud BiSync");
            }
        }

        void EditJob()
        {
            var j = NeedSelected(); if (j == null) return;
            var copy = j.Clone();
            using (var f = new JobForm(copy, false))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                bool pathsChanged = !string.Equals(copy.LocalPath, j.LocalPath, StringComparison.OrdinalIgnoreCase) || copy.GetRemoteFull() != j.GetRemoteFull();
                bool filtersChanged = Store.BuildFilters(copy.Excludes) != Store.BuildFilters(j.Excludes);
                if (copy.Initialized && (pathsChanged || filtersChanged))
                {
                    copy.Initialized = false;
                    MessageBox.Show(this, "You changed the folders or the 'Don't sync' list.\nRun 'First sync' again for this job before syncing.", "Cloud BiSync");
                }
                jobs[jobs.IndexOf(j)] = copy;
                SaveAll();
                Scheduler.Apply(copy);
                Reload();
            }
        }

        void DeleteJob()
        {
            var j = NeedSelected(); if (j == null) return;
            if (MessageBox.Show(this, "Remove job '" + j.Name + "'?\n\nYour files on this PC and in the cloud are NOT deleted.\nAuto sync for this job is turned off.", "Delete job", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Scheduler.Disable(j);
            jobs.Remove(j); SaveAll(); Reload();
        }

        bool AppClosedCheck(Job j)
        {
            var procs = Util.FindProcesses(j.CheckProcess);
            if (procs.Length == 0) return true;
            bool anyWindow = procs.Any(p => { try { return p.MainWindowHandle != IntPtr.Zero; } catch { return false; } });
            string msg = anyWindow
                ? j.CheckProcess + " is open (" + procs.Length + " process(es)).\n\nPlease save your work in it first.\nClose it now?"
                : j.CheckProcess + " has no window open, but " + procs.Length + " of its background process(es) are still running.\n\nClose them now?";
            if (MessageBox.Show(this, msg, "Close " + j.CheckProcess, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return false;
            Cursor = Cursors.WaitCursor;
            foreach (var p in procs) { try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { } }
            Thread.Sleep(3000);
            foreach (var p in Util.FindProcesses(j.CheckProcess)) { try { p.Kill(); } catch { } }
            Thread.Sleep(1000);
            Cursor = Cursors.Default;
            if (Util.FindProcesses(j.CheckProcess).Length == 0) return true;
            MessageBox.Show(this, "Could not close every " + j.CheckProcess + " process.\nClose it from Task Manager, then try again.", "Close " + j.CheckProcess, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        bool RcloneReady()
        {
            if (Rclone.Exe() == null)
            {
                MessageBox.Show(this, "rclone is not installed yet. Click 'Install rclone' first.", "Cloud BiSync");
                return false;
            }
            var j = Selected();
            if (j != null && !Rclone.Remotes().Contains(j.Remote))
            {
                FixMissingAccounts();
                j = Selected();
                if (j == null || !Rclone.Remotes().Contains(j.Remote)) return false;
            }
            return true;
        }

        // A job points to a cloud account that doesn't exist on this PC (e.g. a different name,
        // or the job was copied from another PC). Offer to fix it right away.
        void FixMissingAccounts()
        {
            if (Rclone.Exe() == null || jobs == null) return;
            var remotes = Rclone.Remotes();
            bool changed = false;
            foreach (var j in jobs)
            {
                if (remotes.Contains(j.Remote)) continue;
                if (remotes.Count == 0)
                {
                    if (MessageBox.Show(this, "Job '" + j.Name + "' needs a cloud account, but none is connected on this PC yet.\n\nConnect one now? (your browser will open for login)",
                        "Cloud account needed", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    {
                        using (var f = new AccountsForm()) f.ShowDialog(this);
                        remotes = Rclone.Remotes();
                    }
                    if (remotes.Count == 0) return;
                }
                if (remotes.Count == 1)
                {
                    if (MessageBox.Show(this, "Job '" + j.Name + "' uses cloud account '" + j.Remote + "', which doesn't exist on this PC.\n\nUse your account '" + remotes[0] + "' instead?",
                        "Cloud account", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    {
                        if (j.Initialized) j.Initialized = false; // different cloud => must merge again
                        j.Remote = remotes[0]; changed = true;
                    }
                }
                else
                {
                    MessageBox.Show(this, "Job '" + j.Name + "' uses cloud account '" + j.Remote + "', which doesn't exist on this PC.\n\nThe job window will open: pick the right account under 'Cloud account' and click Save.",
                        "Cloud account", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    foreach (ListViewItem it in lv.Items) it.Selected = ((Job)it.Tag).Id == j.Id;
                    EditJob();
                    return;
                }
            }
            if (changed) { SaveAll(); Reload(); }
        }

        void FirstSync(bool preview)
        {
            var j = NeedSelected(); if (j == null || !RcloneReady()) return;
            bool backup = false;
            if (!preview)
            {
                if (!AppClosedCheck(j)) return;
                var ans = MessageBox.Show(this,
                    "First sync merges the two sides:\n" +
                    "  - files only in the cloud are downloaded\n" +
                    "  - files only on this PC are uploaded\n" +
                    "  - if a file is on both sides, the NEWER one wins\n\n" +
                    "Make a backup copy of the local folder first? (recommended)",
                    "First sync - " + j.Name, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (ans == DialogResult.Cancel) return;
                backup = ans == DialogResult.Yes;
            }
            int code;
            using (var f = new RunForm(j, preview ? "dry" : "first", backup)) { f.ShowDialog(this); code = f.ExitCode; }
            if (preview || code != 0) { RefreshStatusOnly(); return; }

            Reload();   // RunForm already saved Initialized; take the fresh copy from jobs.json
            j = jobs.FirstOrDefault(x => x.Id == j.Id) ?? j;
            Scheduler.Apply(j);
            if (j.LinkPath.Length > 0 && Linker.Describe(j.LinkPath) != "link")
                MessageBox.Show(this, "First sync done.\n\nNext: click '3. Link app folder' so the app uses the Local folder.", "Cloud BiSync");
            else if (j.LinkPath.Length > 0)
                MessageBox.Show(this, "First sync done.\n\nIf the app folder link does not point to the Local folder yet, click '3. Link app folder'.", "Cloud BiSync");
            else
                MessageBox.Show(this, "First sync done." + (j.AutoSync ? "\nAuto sync is ON." : ""), "Cloud BiSync");
        }

        void SyncNow()
        {
            var j = NeedSelected(); if (j == null || !RcloneReady()) return;
            if (!j.Initialized) { MessageBox.Show(this, "Do '2. First sync' for this job first.", "Cloud BiSync"); return; }
            if (!AppClosedCheck(j)) return;
            using (var f = new RunForm(j, "normal", false)) f.ShowDialog(this);
            RefreshStatusOnly();
        }

        void LinkJob()
        {
            var j = NeedSelected(); if (j == null) return;
            if (j.LinkPath.Length == 0) { MessageBox.Show(this, "This job has no 'App folder link'. Set it with Edit.", "Link"); return; }
            if (!j.Initialized) { MessageBox.Show(this, "Do '2. First sync' first, so the Local folder has all your data.", "Link"); return; }
            if (!AppClosedCheck(j)) return;
            if (MessageBox.Show(this, "Make\n  " + j.LinkPath + "\npoint to\n  " + j.LocalPath + " ?\n\n(Only an old link is replaced. A real folder is never deleted.)", "Link app folder", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            string err = Linker.MakeLink(j);
            if (err == null) MessageBox.Show(this, "Done. " + j.LinkPath + " now points to " + j.LocalPath + ".\nYou can open the app now.", "Link app folder");
            else MessageBox.Show(this, err, "Link app folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        void OpenLog()
        {
            var j = NeedSelected(); if (j == null) return;
            string f = Store.LogFile(j);
            if (!File.Exists(f)) { MessageBox.Show(this, "No log yet. It is created on the first sync.", "Log"); return; }
            Process.Start("notepad.exe", Util.Q(f));
        }

        void OpenFolder()
        {
            var j = NeedSelected(); if (j == null) return;
            if (Directory.Exists(j.LocalPath)) Process.Start("explorer.exe", Util.Q(j.LocalPath));
            else MessageBox.Show(this, "Folder does not exist yet: " + j.LocalPath, "Open folder");
        }

        public static void OpenRcloneConfig(IWin32Window owner)
        {
            string exe = Rclone.Exe();
            if (exe == null) { MessageBox.Show(owner, "rclone is not installed yet. Click 'Install rclone' first.", "Cloud accounts"); return; }
            MessageBox.Show(owner,
                "A black window will open with rclone's setup.\n\n" +
                "To add an account:\n" +
                "  n  (new remote)  ->  type a short name, e.g. gdrive / onedrive / dropbox\n" +
                "  choose the storage type (e.g. drive = Google Drive, onedrive, dropbox)\n" +
                "  press Enter for the questions you don't understand (defaults are fine)\n" +
                "  say y to 'use web browser' and log in + Allow in the browser\n" +
                "  y to keep it, then q to quit.\n\n" +
                "Then click 'Refresh' in the job window.", "Cloud accounts");
            Process.Start("cmd.exe", "/k \"" + Util.Q(exe) + " config\"");
        }

        void InstallRclone()
        {
            if (Rclone.Exe() != null && MessageBox.Show(this, "rclone is already installed. Install/upgrade anyway?", "Install rclone", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            Process.Start("cmd.exe", "/k winget install -e --id Rclone.Rclone");
            MessageBox.Show(this, "A window opened to install rclone.\nWhen it says it is finished, close this app and open it again.", "Install rclone");
        }

        void ShowHelp()
        {
            MessageBox.Show(this,
                "SET UP ONCE (on each PC):\n" +
                "  1. Install rclone, then reopen this app.\n" +
                "  2. Cloud accounts: add your Google Drive / OneDrive / Dropbox...\n\n" +
                "FOR EACH FOLDER YOU WANT TO SYNC:\n" +
                "  New job  ->  choose Local folder, Cloud account and Folder in cloud.\n" +
                "  1. First sync PREVIEW  ->  check what will be copied.\n" +
                "  2. First sync  ->  merges both sides (newer file wins).\n" +
                "  3. Link app folder  ->  only if an app expects its data somewhere else\n" +
                "     (e.g. C:\\Users\\you\\.gemini).\n\n" +
                "AFTER THAT:\n" +
                "  Auto sync runs in the background (even when this window is closed).\n" +
                "  Before moving to another PC, click 'Sync now' once.\n\n" +
                "TIPS:\n" +
                "  - Don't use the same app on two PCs at the same time.\n" +
                "  - On the second PC, create the same job (its Local folder can be different).\n" +
                "  - If both sides changed the same file, the newer one wins and the other is kept\n" +
                "    as a '.conflict' copy.\n\n" +
                "Cloud BiSync " + AppInfo.Version + "  -  developed by " + AppInfo.Developer + "  (" + AppInfo.GitHubText + ")",
                "How to use Cloud BiSync");
        }
    }

    // ------------------------------------------------------------------ about / developer info
    static class AppInfo
    {
        public const string Developer = "Noushad Nipun";
        public const string GitHubText = "github.com/noushadnipun";
        public const string GitHubUrl = "https://github.com/noushadnipun";
        public static string Version
        {
            get { var v = typeof(AppInfo).Assembly.GetName().Version; return v.Major + "." + v.Minor + "." + v.Build; }
        }
    }

    class AboutForm : Form
    {
        public AboutForm()
        {
            Text = "About Cloud BiSync";
            Font = new Font("Segoe UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
            ClientSize = new Size(520, 470);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var pic = new PictureBox { Location = new Point(24, 22), Size = new Size(64, 64), SizeMode = PictureBoxSizeMode.StretchImage };
            try { pic.Image = Icon.ExtractAssociatedIcon(typeof(AboutForm).Assembly.Location).ToBitmap(); } catch { }

            var title = new Label { Text = "Cloud BiSync", Location = new Point(104, 22), AutoSize = true, Font = new Font("Segoe UI", 18f, FontStyle.Bold) };
            var ver = new Label { Text = "Version " + AppInfo.Version, Location = new Point(107, 62), AutoSize = true, ForeColor = Color.DimGray };

            var desc = new Label
            {
                Location = new Point(24, 104), Size = new Size(472, 150),
                Text = "Keeps any app's data folder the same on all your PCs by two-way syncing it with your cloud storage.\n\n" +
                       "  •  Two-way sync (bisync): newer file wins, nothing is lost\n" +
                       "  •  Google Drive, OneDrive, Dropbox, Box, pCloud and more\n" +
                       "  •  Auto sync in the background, waits while the app is open\n" +
                       "  •  Folder link (junction) so apps keep their usual path\n" +
                       "  •  Repairs an interrupted sync by itself"
            };

            var line = new Label { Location = new Point(24, 264), Size = new Size(472, 2), BorderStyle = BorderStyle.Fixed3D };

            var devHead = new Label { Text = "DEVELOPER", Location = new Point(24, 280), AutoSize = true, ForeColor = Color.DimGray, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold) };
            var dev = new Label { Text = AppInfo.Developer, Location = new Point(24, 300), AutoSize = true, Font = new Font("Segoe UI", 13f, FontStyle.Bold) };
            var gh = new LinkLabel { Text = AppInfo.GitHubText, Location = new Point(26, 330), AutoSize = true };
            gh.LinkClicked += (s, e) => { try { Process.Start(AppInfo.GitHubUrl); } catch { } };

            var tech = new Label
            {
                Location = new Point(24, 362), Size = new Size(472, 52), ForeColor = Color.DimGray,
                Text = "Built with C# / .NET Framework.  Sync engine: rclone (rclone.org, MIT license).\n" +
                       "Copyright © 2026 " + AppInfo.Developer + ". All rights reserved."
            };

            var ok = new Button { Text = "OK", Size = new Size(100, 30), Location = new Point(396, 424), DialogResult = DialogResult.OK };
            AcceptButton = ok; CancelButton = ok;

            Controls.AddRange(new Control[] { pic, title, ver, desc, line, devHead, dev, gh, tech, ok });
        }
    }

    // ------------------------------------------------------------------ entry
    static class Program
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length >= 2 && args[0] == "--sync") return SyncRunner.RunSilent(args[1]);
            try { SetProcessDPIAware(); } catch { }
            // Any unexpected error: write it to errors.log and tell the user, instead of a cryptic .NET dialog.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                try
                {
                    Directory.CreateDirectory(Store.Dir);
                    File.AppendAllText(Path.Combine(Store.Dir, "errors.log"), DateTime.Now + "  " + e.Exception + "\r\n\r\n");
                }
                catch { }
                MessageBox.Show("Something went wrong:\n\n" + e.Exception.Message + "\n\nDetails were saved to " + Path.Combine(Store.Dir, "errors.log"),
                    "Cloud BiSync", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }
    }
}
