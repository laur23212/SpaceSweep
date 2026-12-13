using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SpaceSweep
{
    /// <summary>A running program that keeps a folder or file busy.</summary>
    public sealed class LockInfo
    {
        public int Pid;
        public string Name = "";
        public string ExePath = "";
        public string Service;      // set when it is a Windows service
        public string Why = "";
        public bool Critical;       // part of Windows; never ended
        public bool IsExplorer;
    }

    /// <summary>A program in the "Running programs" list (all processes of one .exe).</summary>
    public sealed class ProcGroup
    {
        public string Key = "";
        public string Name = "";
        public string ExeName = "";
        public string ExePath = "";
        public List<int> Pids = new List<int>();
        public long Memory;
        public bool Critical;
        public bool IsExplorer;
        public Image Icon;
    }

    public static class Locks
    {
        // ---------------- Restart Manager (the API Windows Installer uses to find who holds a file)
        [StructLayout(LayoutKind.Sequential)]
        struct RM_UNIQUE_PROCESS
        {
            public int dwProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct RM_PROCESS_INFO
        {
            public RM_UNIQUE_PROCESS Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
        }

        const int RmService = 3, RmExplorer = 4, RmCritical = 1000;
        const int ERROR_MORE_DATA = 234;

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, StringBuilder strSessionKey);

        [DllImport("rstrtmgr.dll")]
        static extern int RmEndSession(uint pSessionHandle);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames,
            uint nApplications, RM_UNIQUE_PROCESS[] rgApplications, uint nServices, string[] rgsServiceNames);

        [DllImport("rstrtmgr.dll")]
        static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
            [In, Out] RM_PROCESS_INFO[] rgAffectedApps, ref uint lpdwRebootReasons);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        static readonly HashSet<string> CriticalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso",
            "svchost", "dwm", "fontdrvhost", "memory compression", "secure system", "sihost", "msmpeng",
            "spoolsv", "wudfhost", "conhost", "dllhost", "taskhostw", "runtimebroker", "searchindexer",
            "startmenuexperiencehost", "shellexperiencehost", "textinputhost", "ctfmon", "audiodg", "securityhealthservice"
        };

        public static bool IsCritical(string processName)
        {
            return CriticalNames.Contains(processName ?? "");
        }

        public static string ExePath(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return "";
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : "";
            }
            finally { CloseHandle(h); }
        }

        static List<string> FilesUnder(string path, int max, TimeSpan budget)
        {
            var files = new List<string>();
            if (File.Exists(path)) { files.Add(path); return files; }
            var sw = Stopwatch.StartNew();
            var dirs = new Stack<string>();
            dirs.Push(path);
            while (dirs.Count > 0 && files.Count < max && sw.Elapsed < budget)
            {
                string d = dirs.Pop();
                try
                {
                    foreach (var f in Directory.GetFiles(d)) { files.Add(f); if (files.Count >= max) break; }
                    foreach (var sub in Directory.GetDirectories(d))
                    {
                        try
                        {
                            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0) dirs.Push(sub);
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return files;
        }

        /// <summary>Programs that have files open inside path (a folder or a file), or run from it.</summary>
        public static List<LockInfo> Find(string path)
        {
            var result = new Dictionary<int, LockInfo>();
            int self = Process.GetCurrentProcess().Id;
            string folder = path.TrimEnd('\\') + "\\";

            // 1) Files held open (Restart Manager)
            var files = FilesUnder(path, 30000, TimeSpan.FromSeconds(6));
            if (files.Count > 0)
            {
                uint session;
                var key = new StringBuilder(64);
                if (RmStartSession(out session, 0, key) == 0)
                {
                    try
                    {
                        bool ok = true;
                        for (int i = 0; i < files.Count && ok; i += 500)
                        {
                            var batch = files.Skip(i).Take(500).ToArray();
                            ok = RmRegisterResources(session, (uint)batch.Length, batch, 0, null, 0, null) == 0;
                        }
                        uint needed, count = 0, reasons = 0;
                        int rc = RmGetList(session, out needed, ref count, null, ref reasons);
                        if (rc == ERROR_MORE_DATA && needed > 0)
                        {
                            var infos = new RM_PROCESS_INFO[needed + 4];
                            count = (uint)infos.Length;
                            rc = RmGetList(session, out needed, ref count, infos, ref reasons);
                            if (rc == 0)
                                for (int i = 0; i < count; i++)
                                {
                                    var pi = infos[i];
                                    int pid = pi.Process.dwProcessId;
                                    if (pid == self || pid == 0) continue;
                                    var li = new LockInfo { Pid = pid, Name = pi.strAppName ?? "", Why = "has files open here" };
                                    if (pi.ApplicationType == RmService && !string.IsNullOrEmpty(pi.strServiceShortName)) li.Service = pi.strServiceShortName;
                                    if (pi.ApplicationType == RmCritical) li.Critical = true;
                                    if (pi.ApplicationType == RmExplorer) li.IsExplorer = true;
                                    result[pid] = li;
                                }
                        }
                    }
                    finally { RmEndSession(session); }
                }
            }

            // 2) Programs whose .exe lives in this folder
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == self) continue;
                    string exe = ExePath(p.Id);
                    if (exe.Length == 0) continue;
                    bool inside = exe.StartsWith(folder, StringComparison.OrdinalIgnoreCase) || exe.Equals(path, StringComparison.OrdinalIgnoreCase);
                    if (!inside) continue;
                    LockInfo li;
                    if (!result.TryGetValue(p.Id, out li)) { li = new LockInfo { Pid = p.Id, Why = "runs from this folder" }; result[p.Id] = li; }
                    else li.Why = "runs from this folder and has files open here";
                }
                catch { }
                finally { p.Dispose(); }
            }

            // Fill in names, paths, flags
            foreach (var li in result.Values)
            {
                if (li.ExePath.Length == 0) li.ExePath = ExePath(li.Pid);
                string pname = "";
                try { using (var p = Process.GetProcessById(li.Pid)) pname = p.ProcessName; } catch { }
                if (pname.Equals("explorer", StringComparison.OrdinalIgnoreCase)) li.IsExplorer = true;
                if (IsCritical(pname)) li.Critical = true;
                if (string.IsNullOrEmpty(li.Name)) li.Name = Describe(li.ExePath, pname);
                if (li.Service != null) li.Name += " (service " + li.Service + ")";
            }
            return result.Values.OrderBy(x => x.Critical).ThenBy(x => x.Name).ToList();
        }

        static readonly Dictionary<string, string> descCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Image> iconCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);

        public static string Describe(string exePath, string processName)
        {
            if (!string.IsNullOrEmpty(exePath))
            {
                lock (descCache)
                {
                    string d;
                    if (descCache.TryGetValue(exePath, out d)) return d;
                    try
                    {
                        var vi = FileVersionInfo.GetVersionInfo(exePath);
                        d = !string.IsNullOrWhiteSpace(vi.FileDescription) ? vi.FileDescription.Trim() :
                            !string.IsNullOrWhiteSpace(vi.ProductName) ? vi.ProductName.Trim() : Path.GetFileNameWithoutExtension(exePath);
                    }
                    catch { d = Path.GetFileNameWithoutExtension(exePath); }
                    descCache[exePath] = d;
                    return d;
                }
            }
            return string.IsNullOrEmpty(processName) ? "Unknown program" : processName;
        }

        public static Image IconOf(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return null;
            lock (iconCache)
            {
                Image img;
                if (iconCache.TryGetValue(exePath, out img)) return img;
                try
                {
                    using (var ic = Icon.ExtractAssociatedIcon(exePath)) img = ic != null ? ic.ToBitmap() : null;
                }
                catch { img = null; }
                iconCache[exePath] = img;
                return img;
            }
        }

        /// <summary>Every running program, one entry per .exe, biggest memory first.</summary>
        public static List<ProcGroup> Running()
        {
            var groups = new Dictionary<string, ProcGroup>(StringComparer.OrdinalIgnoreCase);
            int self = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == 0 || p.Id == 4 || p.Id == self) continue;
                    string exe = ExePath(p.Id);
                    string name = p.ProcessName;
                    string key = exe.Length > 0 ? exe : name;
                    ProcGroup g;
                    if (!groups.TryGetValue(key, out g))
                    {
                        g = new ProcGroup
                        {
                            Key = key, ExePath = exe, ExeName = exe.Length > 0 ? Path.GetFileName(exe) : name + ".exe",
                            Name = Describe(exe, name), Critical = IsCritical(name),
                            IsExplorer = name.Equals("explorer", StringComparison.OrdinalIgnoreCase)
                        };
                        groups[key] = g;
                    }
                    g.Pids.Add(p.Id);
                    try { g.Memory += p.WorkingSet64; } catch { }
                }
                catch { }
                finally { p.Dispose(); }
            }
            foreach (var g in groups.Values) g.Icon = IconOf(g.ExePath);
            return groups.Values.OrderByDescending(g => g.Memory).ToList();
        }

        /// <summary>Ends the given programs (and stops services). Anything it can't end as you is retried
        /// with one administrator prompt. Returns the ones still running.</summary>
        public static List<LockInfo> End(IEnumerable<LockInfo> items, out string message)
        {
            message = null;
            var list = items.Where(i => !i.Critical).ToList();
            var needAdmin = new List<LockInfo>();
            bool restartExplorer = false;
            foreach (var it in list)
            {
                if (it.Service != null) { needAdmin.Add(it); continue; }
                try
                {
                    using (var p = Process.GetProcessById(it.Pid))
                    {
                        if (it.IsExplorer) restartExplorer = true;
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                }
                catch (ArgumentException) { /* already gone */ }
                catch (InvalidOperationException) { /* already gone */ }
                catch { needAdmin.Add(it); }
            }
            if (needAdmin.Count > 0)
            {
                var cmd = new StringBuilder();
                foreach (var it in needAdmin)
                {
                    if (cmd.Length > 0) cmd.Append(" & ");
                    if (it.Service != null) cmd.Append("net stop \"" + it.Service + "\" /y");
                    else cmd.Append("taskkill /F /T /PID " + it.Pid);
                }
                try
                {
                    var psi = new ProcessStartInfo("cmd.exe", "/c " + cmd) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                    using (var p = Process.Start(psi)) if (p != null) p.WaitForExit(30000);
                }
                catch (Win32Exception ex)
                {
                    message = ex.NativeErrorCode == 1223
                        ? "Some programs need administrator rights to be ended, and the permission prompt was declined."
                        : ex.Message;
                }
            }
            if (restartExplorer)
            {
                Thread.Sleep(1500);
                if (Process.GetProcessesByName("explorer").Length == 0)
                    try { Process.Start("explorer.exe"); } catch { }
            }
            var still = new List<LockInfo>();
            foreach (var it in list)
            {
                if (it.IsExplorer) continue; // it restarts itself
                try { using (var p = Process.GetProcessById(it.Pid)) if (!p.HasExited) still.Add(it); }
                catch { }
            }
            return still;
        }

        public static List<LockInfo> AsLocks(ProcGroup g)
        {
            return g.Pids.Select(pid => new LockInfo { Pid = pid, Name = g.Name, ExePath = g.ExePath, Critical = g.Critical, IsExplorer = g.IsExplorer }).ToList();
        }
    }
}
