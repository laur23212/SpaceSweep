using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SpaceSweep
{
    public sealed class InstalledProgram
    {
        public string Name = "";
        public string Publisher = "";
        public string Version = "";
        public string InstallLocation = "";
        public string UninstallString = "";
        public string DisplayIcon = "";
        public long EstimatedBytes;

        public RegistryHive Hive;
        public RegistryView View;
        public string KeyName = "";

        public long InstallBytes;
        public bool SizeMeasured;
        public List<string> DataFolders = new List<string>();   // data that is clearly this program's
        public long DataBytes;
        public List<string> SharedFolders = new List<string>(); // company folders several programs share
        public long SharedBytes;

        public string NameKey = "";
        public HashSet<string> PublisherKeys = new HashSet<string>();
        public List<string> DistinctTokens = new List<string>();
        public Image Icon;

        public long TotalBytes { get { return InstallBytes + DataBytes; } }
        public bool CanUninstall { get { return !string.IsNullOrEmpty(UninstallString); } }
    }

    public static class ProgramCatalog
    {
        public const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        static readonly HashSet<string> Stop = new HashSet<string>(new[] {
            "the","and","for","with","from","version","edition","update","updates","x64","x86","bit","64bit","32bit","build",
            "setup","installer","launcher","program","programs","application","applications","app","apps","software","tool","tools",
            "free","pro","professional","home","premium","plus","lite","client","desktop","service","services","driver","drivers",
            "runtime","package","redistributable","microsoft","windows","common","files","file","data","user","users","system",
            "manager","support","components","component","sdk","kit","framework","library","plugin","plugins","player","studio",
            "games","game","online","beta","ultimate","standard","english","only","new","inc","ltd","llc","corp","corporation",
            "company","technologies","technology","visual","net","core","host","helper","updater","office","media","video",
            "audio","web","cloud","assistant","center","centre","control","panel","engine","shared","release","install",
            "uninstall","portable","mobile","device","devices","amd64","arm64","local","roaming","temp","cache","settings",
            "config","documents","assets","download","downloads","backup","logs","default","global","team","project","projects",
            "share","quick","smart","easy","fast","simple","power","connect","link","sync","drive","print","scan","photo","photos",
            "music","studio","creative","pack","help","tray","agent","monitor","remote","cleaner","viewer","editor","reader","writer"
        });

        static readonly HashSet<string> CompanyWords = new HashSet<string>(new[] {
            "inc","incorporated","ltd","limited","llc","corp","corporation","co","company","gmbh","sa","srl","ag","bv","plc",
            "sro","oy","ab","as","pty","kk","software","technologies","technology","tech","studios","studio","games",
            "entertainment","interactive","labs","group","international","systems","the","development","digital"
        });

        static readonly HashSet<string> GenericPublishers = new HashSet<string>(new[] {
            "microsoft","microsoftcorporation","windows","unknown","",
        });

        static readonly Regex VersionWord = new Regex(@"^v?\d+([.\-_]\d+)*[a-z]?$", RegexOptions.IgnoreCase);
        static readonly Regex Parens = new Regex(@"\([^)]*\)|\[[^\]]*\]");

        public static string Norm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s.ToLowerInvariant()) if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        public static List<string> Words(string s)
        {
            var res = new List<string>();
            if (string.IsNullOrEmpty(s)) return res;
            var sb = new StringBuilder();
            foreach (char c in s.ToLowerInvariant() + " ")
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
                else if (sb.Length > 0) { res.Add(sb.ToString()); sb.Length = 0; }
            }
            return res;
        }

        /// <summary>Meaningful words: at least 4 letters, not a version number, not a filler word.</summary>
        public static List<string> Tokens(string s)
        {
            var res = new List<string>();
            foreach (var w in Words(Parens.Replace(s ?? "", " ")))
            {
                if (w.Length < 4 || Stop.Contains(w) || VersionWord.IsMatch(w)) continue;
                bool digits = true;
                foreach (char c in w) if (!char.IsDigit(c)) { digits = false; break; }
                if (digits) continue;
                if (!res.Contains(w)) res.Add(w);
            }
            return res;
        }

        public static List<InstalledProgram> Load()
        {
            var list = new List<InstalledProgram>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ReadHive(list, seen, RegistryHive.LocalMachine, RegistryView.Registry64);
            ReadHive(list, seen, RegistryHive.LocalMachine, RegistryView.Registry32);
            ReadHive(list, seen, RegistryHive.CurrentUser, RegistryView.Registry64);
            ReadHive(list, seen, RegistryHive.CurrentUser, RegistryView.Registry32);
            foreach (var p in list) Prepare(p);
            // A word shared by many programs (e.g. "azure") doesn't identify any one of them.
            var freq = new Dictionary<string, int>();
            foreach (var p in list)
                foreach (var t in p.DistinctTokens) { int c; freq.TryGetValue(t, out c); freq[t] = c + 1; }
            foreach (var p in list) p.DistinctTokens.RemoveAll(t => freq[t] >= 3);
            return list;
        }

        static void ReadHive(List<InstalledProgram> list, HashSet<string> seen, RegistryHive hive, RegistryView view)
        {
            try
            {
                using (var b = RegistryKey.OpenBaseKey(hive, view))
                using (var root = b.OpenSubKey(UninstallPath))
                {
                    if (root == null) return;
                    foreach (var sub in root.GetSubKeyNames())
                    {
                        try
                        {
                            using (var k = root.OpenSubKey(sub))
                            {
                                if (k == null) continue;
                                string name = Str(k, "DisplayName");
                                if (name.Length == 0) continue;
                                if (Int(k, "SystemComponent") == 1) continue;
                                if (Str(k, "ParentKeyName").Length > 0) continue;
                                string rt = Str(k, "ReleaseType");
                                if (rt.IndexOf("update", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    rt.IndexOf("hotfix", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                string version = Str(k, "DisplayVersion");
                                string id = name + "|" + version;
                                if (!seen.Add(id)) continue;
                                var p = new InstalledProgram
                                {
                                    Name = name,
                                    Publisher = Str(k, "Publisher"),
                                    Version = version,
                                    InstallLocation = CleanPath(Str(k, "InstallLocation")),
                                    UninstallString = Str(k, "UninstallString"),
                                    DisplayIcon = Str(k, "DisplayIcon"),
                                    EstimatedBytes = Math.Max(0, (long)Int(k, "EstimatedSize")) * 1024L,
                                    Hive = hive,
                                    View = view,
                                    KeyName = sub
                                };
                                list.Add(p);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        static string Str(RegistryKey k, string name)
        {
            try
            {
                var v = k.GetValue(name);
                return v == null ? "" : v.ToString().Trim();
            }
            catch { return ""; }
        }

        static int Int(RegistryKey k, string name)
        {
            try
            {
                var v = k.GetValue(name);
                if (v == null) return 0;
                if (v is int) return (int)v;
                int r;
                return int.TryParse(v.ToString(), out r) ? r : 0;
            }
            catch { return 0; }
        }

        static string CleanPath(string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            p = p.Trim().Trim('"').Trim();
            try { p = Environment.ExpandEnvironmentVariables(p); } catch { }
            if (p.Length > 3) p = p.TrimEnd('\\', '/');
            return p;
        }

        static void Prepare(InstalledProgram p)
        {
            // Install folder: from the registry, else guessed from the icon or uninstaller location.
            if (!IsUsableInstallDir(p.InstallLocation))
            {
                p.InstallLocation = "";
                string guess = DirOfCommand(p.DisplayIcon);
                if (!IsUsableInstallDir(guess)) guess = DirOfCommand(p.UninstallString);
                if (IsUsableInstallDir(guess)) p.InstallLocation = guess;
            }

            var nameWords = new List<string>();
            foreach (var w in Words(Parens.Replace(p.Name, " ")))
                if (!VersionWord.IsMatch(w) && w != "x64" && w != "x86" && w != "64bit" && w != "32bit") nameWords.Add(w);
            p.NameKey = string.Join("", nameWords);

            var pub = Words(p.Publisher);
            string full = string.Join("", pub);
            string stripped = string.Join("", pub.Where(w => !CompanyWords.Contains(w)));
            if (full.Length >= 3 && !GenericPublishers.Contains(full) && !GenericPublishers.Contains(stripped)) p.PublisherKeys.Add(full);
            if (stripped.Length >= 3 && !GenericPublishers.Contains(stripped)) p.PublisherKeys.Add(stripped);

            var toks = Tokens(p.Name);
            for (int i = 0; i < toks.Count && p.DistinctTokens.Count < 2; i++) p.DistinctTokens.Add(toks[i]);
        }

        static string DirOfCommand(string cmd)
        {
            if (string.IsNullOrEmpty(cmd)) return "";
            string exe = SplitCommand(cmd)[0];
            int comma = exe.LastIndexOf(',');
            if (comma > 2 && exe.IndexOf('\\', comma) < 0) exe = exe.Substring(0, comma);
            exe = exe.Trim().Trim('"');
            if (exe.Length < 4 || exe.IndexOf('\\') < 0) return "";
            try { return CleanPath(Path.GetDirectoryName(exe)); } catch { return ""; }
        }

        static readonly string[] BadDirs = BuildBadDirs();

        static string[] BuildBadDirs()
        {
            var l = new List<string>();
            Action<string> add = s => { if (!string.IsNullOrEmpty(s)) l.Add(s.TrimEnd('\\')); };
            add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            add(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles));
            add(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86));
            add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
            add(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            add(Environment.GetFolderPath(Environment.SpecialFolder.Desktop));
            string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (up.Length > 0) { add(Path.GetDirectoryName(up)); add(Path.Combine(up, "Downloads")); }
            string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (lad.Length > 0) { add(Path.Combine(lad, "Programs")); add(Path.Combine(lad, "Temp")); }
            return l.ToArray();
        }

        public static bool IsUsableInstallDir(string d)
        {
            if (string.IsNullOrEmpty(d) || d.Length <= 3) return false;
            if (d.IndexOf(':') != 1 && !d.StartsWith(@"\\")) return false;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (win.Length > 0 && (d.Equals(win, StringComparison.OrdinalIgnoreCase) ||
                d.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase))) return false;
            foreach (var b in BadDirs) if (d.Equals(b, StringComparison.OrdinalIgnoreCase)) return false;
            if (d.IndexOf(@"\Package Cache", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (d.IndexOf(@"\Installer\", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (d.IndexOf(@"\Temp\", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return true;
        }

        /// <summary>Is this folder (a direct child of an AppData / ProgramData / Documents style folder) data of this program?</summary>
        public static bool StrongMatch(string folderName, InstalledProgram p)
        {
            return StrongMatch(folderName, p, false);
        }

        /// <param name="strict">For Program Files style folders: only whole-name or company-name matches.</param>
        public static bool StrongMatch(string folderName, InstalledProgram p, bool strict)
        {
            return MatchScore(folderName, p, strict) > 0;
        }

        /// <summary>3 when the folder is named after the program itself (not just its company), else 0.</summary>
        public static int NameScore(string folderName, InstalledProgram p)
        {
            string fk = Norm(folderName);
            if (fk.Length < 3) return 0;
            // A program named like its company (LLVM by LLVM, Zoom by Zoom): its folder is its own.
            if (p.NameKey.Length >= 3 && fk == p.NameKey) return 3;
            if (p.PublisherKeys.Contains(fk)) return 0;
            if (p.NameKey.Length >= 4)
            {
                if (fk.Length >= 5 && fk.StartsWith(p.NameKey)) return 3;
                // "Quick Share" in "Google Quick Share": the program's name without the company name
                foreach (var pk in p.PublisherKeys)
                    if (pk.Length >= 3 && p.NameKey.StartsWith(pk) && p.NameKey.Length - pk.Length >= 4)
                    {
                        string rest = p.NameKey.Substring(pk.Length);
                        if (fk == rest || (fk.Length >= 5 && fk.StartsWith(rest))) return 3;
                    }
            }
            var ft = Words(folderName);
            foreach (var t in p.DistinctTokens)
                if ((fk == t || ft.Contains(t)) && !p.PublisherKeys.Contains(t)) return 3;
            return 0;
        }

        /// <summary>3 = the folder is named after the program, 1 = only after its company, 0 = no match.</summary>
        public static int MatchScore(string folderName, InstalledProgram p, bool strict)
        {
            string fk = Norm(folderName);
            if (fk.Length < 3) return 0;
            if (p.NameKey.Length >= 4)
            {
                if (fk == p.NameKey) return 3;
                if (fk.Length >= 5 && fk.StartsWith(p.NameKey)) return 3;
                if (!strict && fk.Length >= 5 && p.NameKey.StartsWith(fk) && !p.PublisherKeys.Contains(fk)) return 3;
            }
            if (!strict)
            {
                var ft = Words(folderName);
                foreach (var t in p.DistinctTokens)
                    if ((fk == t || ft.Contains(t)) && !p.PublisherKeys.Contains(t)) return 3;
            }
            foreach (var pk in p.PublisherKeys) if (fk == pk) return 1;
            if (!strict && p.NameKey.Length >= 4 && fk.Length >= 5 && p.NameKey.StartsWith(fk)) return 1;
            return 0;
        }

        /// <summary>Splits an uninstall command line into program and arguments.</summary>
        public static string[] SplitCommand(string cmd)
        {
            cmd = (cmd ?? "").Trim();
            if (cmd.StartsWith("\""))
            {
                int end = cmd.IndexOf('"', 1);
                if (end > 0) return new[] { cmd.Substring(1, end - 1), cmd.Substring(end + 1).Trim() };
            }
            int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe > 0)
            {
                int cut = exe + 4;
                return new[] { cmd.Substring(0, cut).Trim(), cmd.Substring(cut).Trim() };
            }
            int sp = cmd.IndexOf(' ');
            if (sp > 0 && !File.Exists(cmd)) return new[] { cmd.Substring(0, sp), cmd.Substring(sp + 1) };
            return new[] { cmd, "" };
        }

        /// <summary>Starts the program's own uninstaller. Returns the started process, or null if the user cancelled.</summary>
        public static Process StartUninstall(InstalledProgram p)
        {
            string cmd = p.UninstallString;
            var parts = SplitCommand(cmd);
            string file = parts[0];
            string args = parts[1];
            if (Path.GetFileName(file).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) ||
                file.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
            {
                // Registry often says "/I{GUID}" (repair/change); "/X{GUID}" removes it.
                args = Regex.Replace(args, @"/I\s*\{", "/X{", RegexOptions.IgnoreCase);
            }
            var psi = new ProcessStartInfo(file, args) { UseShellExecute = true };
            if (p.Hive == RegistryHive.LocalMachine) psi.Verb = "runas";
            try
            {
                return Process.Start(psi);
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) return null; // user said No to the admin prompt
                // Last resort: let the command shell interpret the whole line.
                var psi2 = new ProcessStartInfo("cmd.exe", "/c \"" + cmd + "\"") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                if (p.Hive == RegistryHive.LocalMachine) psi2.Verb = "runas";
                return Process.Start(psi2);
            }
        }

        public static bool StillInstalled(InstalledProgram p)
        {
            try
            {
                using (var b = RegistryKey.OpenBaseKey(p.Hive, p.View))
                using (var k = b.OpenSubKey(UninstallPath + "\\" + p.KeyName))
                    return k != null;
            }
            catch { return true; }
        }

        public static Image LoadIcon(InstalledProgram p)
        {
            string src = p.DisplayIcon;
            if (string.IsNullOrEmpty(src)) return null;
            src = src.Trim();
            int index = 0;
            string file = src.Trim('"');
            int comma = src.LastIndexOf(',');
            if (comma > 2)
            {
                int idx;
                if (int.TryParse(src.Substring(comma + 1).Trim(), out idx)) { index = idx; file = src.Substring(0, comma).Trim().Trim('"'); }
            }
            try { file = Environment.ExpandEnvironmentVariables(file); } catch { }
            if (!File.Exists(file)) return null;
            var large = new IntPtr[1];
            try
            {
                int n = Native.ExtractIconExW(file, index, large, null, 1);
                if (n <= 0 || large[0] == IntPtr.Zero) return null;
                using (var ic = System.Drawing.Icon.FromHandle(large[0]))
                    return ic.ToBitmap();
            }
            catch { return null; }
            finally
            {
                if (large[0] != IntPtr.Zero) Native.DestroyIcon(large[0]);
            }
        }
    }
}
