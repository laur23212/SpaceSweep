using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SpaceSweep
{
    public sealed class ReleaseInfo
    {
        public string Version = "";
        public string Tag = "";
        public string Notes = "";
        public string PageUrl = "";
        public string ExeUrl = "";
        public string SumsUrl = "";
        public string Sha256 = "";   // from the asset's digest, when GitHub gives one
        public long Size;
    }

    /// <summary>Install, update and uninstall. Modelled on Dafin's updater: the feed is GitHub's
    /// releases/latest, downloads are checked against SHA-256 before anything runs, and a helper
    /// (the new SpaceSweep.exe itself) waits for the running copy to close, swaps the file, and puts
    /// the old version back if the new one doesn't start.</summary>
    public static class Updater
    {
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SpaceSweep";

        public static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\SpaceSweep"); }
        }

        public static string InstalledExe { get { return Path.Combine(InstallDir, "SpaceSweep.exe"); } }

        public static string CurrentExe { get { return Application.ExecutablePath; } }

        public static bool IsInstalled
        {
            get
            {
                try { return string.Equals(Path.GetFullPath(CurrentExe), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            }
        }

        public static bool InstalledElsewhere { get { return !IsInstalled && File.Exists(InstalledExe); } }

        static string UpdatesDir { get { string d = Path.Combine(Settings.DataDir, "updates"); Directory.CreateDirectory(d); return d; } }
        public static string ResultFile { get { return Path.Combine(Settings.DataDir, "update-result.txt"); } }
        public static string StartedMarker(string version) { return Path.Combine(Settings.DataDir, "started-" + version + ".txt"); }

        // ------------------------------------------------------------ versions
        public static int Compare(string a, string b)
        {
            var pa = Parts(a); var pb = Parts(b);
            for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
            {
                int x = i < pa.Length ? pa[i] : 0, y = i < pb.Length ? pb[i] : 0;
                if (x != y) return x.CompareTo(y);
            }
            return 0;
        }

        static int[] Parts(string v)
        {
            v = (v ?? "").Trim().TrimStart('v', 'V');
            int dash = v.IndexOfAny(new[] { '-', '+', ' ' });
            if (dash >= 0) v = v.Substring(0, dash);
            return v.Split('.').Select(s => { int n; return int.TryParse(s, out n) ? n : 0; }).ToArray();
        }

        // ------------------------------------------------------------ checking
        static void PrepareNet()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { } // TLS 1.2
        }

        static HttpWebRequest Request(string url)
        {
            PrepareNet();
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "SpaceSweep/" + AppInfo.Version;
            req.Accept = "application/vnd.github+json";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 60000;
            req.AllowAutoRedirect = true;
            return req;
        }

        public static string GetText(string url)
        {
            using (var resp = (HttpWebResponse)Request(url).GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }

        public static ReleaseInfo FetchLatest()
        {
            return ParseRelease(GetApi("/releases/latest"));
        }

        public static ReleaseInfo FetchTag(string version)
        {
            return ParseRelease(GetApi("/releases/tags/v" + version));
        }

        /// <summary>Asks the repository's API; if it isn't found under its new name, tries the old one.</summary>
        static string GetApi(string tail)
        {
            try { return GetText("https://api.github.com/repos/" + AppInfo.Repo + tail); }
            catch (WebException ex)
            {
                var r = ex.Response as HttpWebResponse;
                if (r == null || r.StatusCode != HttpStatusCode.NotFound) throw;
                return GetText("https://api.github.com/repos/" + AppInfo.OldRepo + tail);
            }
        }

        public static ReleaseInfo ParseRelease(string json)
        {
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var o = js.Deserialize<Dictionary<string, object>>(json);
            var r = new ReleaseInfo();
            r.Tag = Str(o, "tag_name");
            r.Version = r.Tag.TrimStart('v', 'V');
            r.Notes = Str(o, "body");
            r.PageUrl = Str(o, "html_url");
            object assetsObj;
            if (o.TryGetValue("assets", out assetsObj) && assetsObj is System.Collections.IEnumerable)
            {
                foreach (var a in (System.Collections.IEnumerable)assetsObj)
                {
                    var d = a as Dictionary<string, object>;
                    if (d == null) continue;
                    string name = Str(d, "name");
                    string url = Str(d, "browser_download_url");
                    if (name.Equals("SpaceSweep.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        r.ExeUrl = url;
                        long sz; long.TryParse(Str(d, "size"), out sz); r.Size = sz;
                        string digest = Str(d, "digest");
                        if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) r.Sha256 = digest.Substring(7).ToLowerInvariant();
                    }
                    else if (name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase) || name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                        r.SumsUrl = url;
                }
            }
            return r;
        }

        static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? v.ToString() : "";
        }

        public static string FromSums(string sums, string fileName)
        {
            foreach (var line in (sums ?? "").Split('\n'))
            {
                var t = line.Trim();
                if (t.Length < 66) continue;
                string hash = t.Substring(0, 64);
                string name = t.Substring(64).Trim().TrimStart('*');
                if (name.Equals(fileName, StringComparison.OrdinalIgnoreCase)) return hash.ToLowerInvariant();
            }
            return "";
        }

        public static string Sha256Of(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>Downloads the release's SpaceSweep.exe and checks its SHA-256. Returns the verified file.</summary>
        public static string Download(ReleaseInfo r, Action<long, long> progress, Func<bool> cancelled)
        {
            if (string.IsNullOrEmpty(r.ExeUrl)) throw new InvalidOperationException("This release has no SpaceSweep.exe to download.");
            string expected = r.Sha256;
            if (expected.Length == 0 && r.SumsUrl.Length > 0) expected = FromSums(GetText(r.SumsUrl), "SpaceSweep.exe");
            if (expected.Length == 0) throw new InvalidOperationException("The release has no SHA-256 checksum, so it can't be checked. Download it from the releases page instead.");

            string target = Path.Combine(UpdatesDir, "SpaceSweep-" + r.Version + ".exe");
            if (File.Exists(target) && Sha256Of(target) == expected) return target;
            string part = target + ".part";
            var req = Request(r.ExeUrl);
            req.Accept = "application/octet-stream";
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var input = resp.GetResponseStream())
            using (var output = File.Create(part))
            {
                long total = resp.ContentLength > 0 ? resp.ContentLength : r.Size;
                long done = 0;
                var buf = new byte[81920];
                int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    if (cancelled != null && cancelled()) throw new OperationCanceledException();
                    output.Write(buf, 0, n);
                    done += n;
                    if (progress != null) progress(done, total);
                }
            }
            string got = Sha256Of(part);
            if (got != expected)
            {
                try { File.Delete(part); } catch { }
                throw new InvalidOperationException("The download didn't match its SHA-256 checksum and was thrown away.");
            }
            if (File.Exists(target)) File.Delete(target);
            File.Move(part, target);
            // Defence in depth: once this copy is signed, only accept an update from the same publisher.
            string mine = PublisherOf(CurrentExe);
            if (mine != null)
            {
                string theirs = PublisherOf(target);
                if (theirs == null || !string.Equals(mine, theirs, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(target); } catch { }
                    throw new InvalidOperationException("The downloaded update isn't signed by the same publisher as this copy, so it was rejected.");
                }
            }
            return target;
        }

        /// <summary>The Authenticode signer of an exe (its certificate subject), or null when unsigned.</summary>
        public static string PublisherOf(string path)
        {
            try
            {
                using (var c = new X509Certificate2(X509Certificate.CreateFromSignedFile(path)))
                    return c.Subject;
            }
            catch { return null; }
        }

        /// <summary>Starts the verified new exe as the update helper. It waits for this process to exit.</summary>
        public static void StartApply(string stagedExe, bool relaunch)
        {
            string args = "--apply-update --pid " + Process.GetCurrentProcess().Id + " --target \"" + CurrentExe + "\"" + (relaunch ? " --relaunch" : "");
            Process.Start(new ProcessStartInfo(stagedExe, args) { UseShellExecute = false });
        }

        // ------------------------------------------------------------ helper (runs as the NEW exe)
        public static int ApplyUpdate(int pid, string target, bool relaunch)
        {
            string me = CurrentExe;
            string previous = Path.Combine(Path.GetDirectoryName(target), "SpaceSweep.previous.exe");
            try
            {
                try
                {
                    using (var p = Process.GetProcessById(pid)) p.WaitForExit(120000);
                }
                catch { }
                Thread.Sleep(500);
                bool copied = false;
                Exception last = null;
                for (int i = 0; i < 40 && !copied; i++)
                {
                    try
                    {
                        File.Copy(target, previous, true);
                        File.Copy(me, target, true);
                        copied = true;
                    }
                    catch (Exception ex) { last = ex; Thread.Sleep(500); }
                }
                if (!copied) { WriteResult("failed:" + (last != null ? last.Message : "the old version was still in use")); return 2; }
                RegisterUninstall(target);
                if (!relaunch) { WriteResult("ok"); return 0; }

                string marker = StartedMarker(AppInfo.Version);
                try { File.Delete(marker); } catch { }
                var started = Process.Start(new ProcessStartInfo(target, "--after-update") { UseShellExecute = false });
                var sw = Stopwatch.StartNew();
                while (sw.Elapsed.TotalSeconds < 60)
                {
                    if (File.Exists(marker)) { WriteResult("ok"); return 0; }
                    if (started != null && started.HasExited) break;
                    Thread.Sleep(500);
                }
                if (File.Exists(marker)) { WriteResult("ok"); return 0; }
                if (started != null && !started.HasExited) { WriteResult("ok"); return 0; } // slow start, still alive
                // The new version died without starting: put the old one back.
                File.Copy(previous, target, true);
                WriteResult("rolledback");
                Process.Start(new ProcessStartInfo(target, "") { UseShellExecute = false });
                return 3;
            }
            catch (Exception ex)
            {
                WriteResult("failed:" + ex.Message);
                return 1;
            }
        }

        static void WriteResult(string r)
        {
            try { File.WriteAllText(ResultFile, r); } catch { }
        }

        public static string TakeResult()
        {
            try
            {
                if (!File.Exists(ResultFile)) return null;
                string r = File.ReadAllText(ResultFile).Trim();
                File.Delete(ResultFile);
                return r;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------ install / uninstall
        public static void RegisterUninstall(string exe)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "SpaceSweep");
                k.SetValue("DisplayVersion", AppInfo.Version);
                k.SetValue("Publisher", "SpaceSweep");
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", Path.GetDirectoryName(exe));
                k.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                k.SetValue("QuietUninstallString", "\"" + exe + "\" --uninstall --silent");
                k.SetValue("URLInfoAbout", "https://github.com/" + AppInfo.Repo);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                try { k.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord); } catch { }
            }
        }

        static string StartMenuLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "SpaceSweep.lnk"); } }
        static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SpaceSweep.lnk"); } }

        static void MakeShortcut(string lnk, string target)
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            object sh = Activator.CreateInstance(t);
            try
            {
                object link = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                var lt = link.GetType();
                lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
                lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(target) });
                lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { target + ",0" });
                lt.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Find what fills your drives and clean it up" });
                lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                Marshal.FinalReleaseComObject(link);
            }
            finally { Marshal.FinalReleaseComObject(sh); }
        }

        /// <summary>Reads where a .lnk shortcut points.</summary>
        public static string ShortcutTarget(string lnk)
        {
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                object sh = Activator.CreateInstance(t);
                try
                {
                    object link = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                    string target = (string)link.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, link, null);
                    Marshal.FinalReleaseComObject(link);
                    return target ?? "";
                }
                finally { Marshal.FinalReleaseComObject(sh); }
            }
            catch { return ""; }
        }

        /// <summary>Copies this exe to %LOCALAPPDATA%\Programs\SpaceSweep, adds Start menu and desktop
        /// shortcuts and an entry in Windows' installed apps. No administrator rights needed.</summary>
        public static string Install(bool desktopShortcut)
        {
            Directory.CreateDirectory(InstallDir);
            if (!IsInstalled) File.Copy(CurrentExe, InstalledExe, true);
            RegisterUninstall(InstalledExe);
            try { MakeShortcut(StartMenuLink, InstalledExe); } catch { }
            if (desktopShortcut) try { MakeShortcut(DesktopLink, InstalledExe); } catch { }
            Settings.Set("lastRunVersion", AppInfo.Version);
            return InstalledExe;
        }

        static string PsQuote(string text)
        {
            return "'" + (text ?? "").Replace("'", "''") + "'";
        }

        public static void Uninstall()
        {
            try { File.Delete(StartMenuLink); } catch { }
            try { if (File.Exists(DesktopLink) && ShortcutTarget(DesktopLink).Equals(InstalledExe, StringComparison.OrdinalIgnoreCase)) File.Delete(DesktopLink); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            try { Directory.Delete(Path.Combine(Settings.DataDir, "updates"), true); } catch { }
            Settings.DeleteAll();
            // The running exe can't remove its own folder, so a short helper waits for this process to
            // exit and then deletes it. It waits on the real process id (not a ping-as-timer, which
            // antivirus heuristics treat as a self-delete signature) and names what it does plainly.
            if (Directory.Exists(InstallDir))
            {
                int pid = Process.GetCurrentProcess().Id;
                string script = "Wait-Process -Id " + pid + " -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 400; "
                    + "Remove-Item -LiteralPath " + PsQuote(InstallDir) + " -Recurse -Force -ErrorAction SilentlyContinue";
                Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -WindowStyle Hidden -Command \"" + script + "\"")
                {
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Path.GetTempPath()
                });
            }
        }
    }
}
