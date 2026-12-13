using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace SpaceSweep
{
    public enum Cat { Apps = 0, User = 1, AppData = 2, Leftovers = 3, Windows = 4, Recycle = 5, Other = 6 }

    public sealed class DataRoot
    {
        public string Path;
        public string Label;
        public bool ProgramFiles; // Program Files style root (install folders live here)
    }

    public sealed class Leftover
    {
        public DirNode Node;
        public string Where;
    }

    /// <summary>Everything derived from the scans: program sizes, the data each program keeps,
    /// probable leftovers and the storage categories for the bar.</summary>
    public sealed class Analysis
    {
        public static readonly string[] CatNames = {
            "Applications", "Your files", "App data & settings", "Possible leftovers", "Windows & system", "Recycle Bin", "Other"
        };
        public static readonly Color[] CatColors = {
            Color.FromArgb(76, 201, 240),   // Applications - sky
            Color.FromArgb(255, 181, 71),   // Your files - amber
            Color.FromArgb(139, 124, 255),  // App data - violet
            Color.FromArgb(255, 107, 107),  // Leftovers - coral
            Color.FromArgb(124, 135, 152),  // Windows - slate
            Color.FromArgb(244, 114, 182),  // Recycle - pink
            Color.FromArgb(190, 214, 90)    // Other - olive
        };

        public ScanResult Drive;
        public long[] CatBytes = new long[7];
        public List<InstalledProgram> Programs;
        public List<Leftover> Leftovers = new List<Leftover>();
        public long LeftoverBytes;
        public List<DirNode> UserNodes = new List<DirNode>();
        public List<DirNode> AppDataNodes = new List<DirNode>();
        public List<DirNode> OtherNodes = new List<DirNode>();
        public DirNode WindowsNode, RecycleNode, TempNode, DownloadsNode;
        public long Unaccounted;

        static readonly HashSet<string> NotLeftovers = new HashSet<string>(new[] {
            "microsoft","windows","packages","temp","tmp","crashdumps","d3dscache","connecteddevicesplatform","comms","programs",
            "publishers","virtualstore","history","temporaryinternetfiles","inetcache","elevateddiagnostics","peerdistrepub",
            "placeholdertilelogofolder","squirreltemp","packagecache","ssh","usoshared","usoprivate","softwaredistribution",
            "fontcache","identities","notifications","assembly","templates","startmenu","recent","sendto","networkshortcuts",
            "printershortcuts","cookies","applicationdata","localappdata","desktop","documents","mymusic","mypictures",
            "myvideos","customofficetemplates","commonfiles","internetexplorer","referenceassemblies","msbuild",
            "uninstallinformation","modifiablewindowsapps","windowsapps","dotnet","iisexpress","iis","regid199106commicrosoft",
            "fonts","languages","diagnosis","gameexplorer","devicemetadatacache","devicemetadata","isolatedstorage","wer",
            "desktopini","lowlevel","pkicache","sentinel","mozillamaintenanceservice","intelgraphicsprofiles","nvidiacorporation",
            "soundrecordings","savedgames","links","contacts","favorites","searches","onedrive","3dobjects","videos","pictures",
            "music","downloads","outlookfiles","myebooks","zoomus","wsl","dbg","symbols","symcache"
        });

        public static List<DataRoot> DataRoots()
        {
            var l = new List<DataRoot>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string, string, bool> add = (p, label, pf) =>
            {
                if (string.IsNullOrEmpty(p)) return;
                p = p.TrimEnd('\\');
                if (!seen.Add(p)) return;
                l.Add(new DataRoot { Path = p, Label = label, ProgramFiles = pf });
            };
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"AppData\Roaming", false);
            add(local, @"AppData\Local", false);
            if (local.Length > 0)
            {
                add(Path.Combine(Path.GetDirectoryName(local), "LocalLow"), @"AppData\LocalLow", false);
                add(Path.Combine(local, "Programs"), @"AppData\Local\Programs", true);
            }
            add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ProgramData", false);
            add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Documents", false);
            add(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "Public Documents", false);
            string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (up.Length > 0) add(Path.Combine(up, "Documents"), "Documents", false);
            add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Program Files", true);
            add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Program Files (x86)", true);
            string pf64 = Environment.GetEnvironmentVariable("ProgramW6432");
            add(pf64, "Program Files", true);
            return l;
        }

        public static DirNode FindAnywhere(IEnumerable<ScanResult> scans, string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            foreach (var s in scans)
            {
                var n = s.Find(path);
                if (n != null) return n;
            }
            return null;
        }

        static bool Overlaps(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            a = a.TrimEnd('\\') + "\\";
            b = b.TrimEnd('\\') + "\\";
            return a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Measures programs and finds the data folders each one keeps, using every scan done so far.</summary>
        public static void MeasurePrograms(List<InstalledProgram> programs, ICollection<ScanResult> scans)
        {
            var roots = DataRoots();
            foreach (var p in programs)
            {
                p.DataFolders.Clear();
                p.DataBytes = 0;
                p.SharedFolders.Clear();
                p.SharedBytes = 0;
                FixCompanyInstallFolder(p, programs, scans);
                var node = FindAnywhere(scans, p.InstallLocation);
                if (node != null && node.Size > 0) { p.InstallBytes = node.Size; p.SizeMeasured = true; }
                else { p.InstallBytes = p.EstimatedBytes; p.SizeMeasured = false; }
            }
            // Program Files style roots first, so install folders that Windows didn't record are known.
            roots.Sort((x, y) => y.ProgramFiles.CompareTo(x.ProgramFiles));
            foreach (var r in roots)
            {
                var rn = FindAnywhere(scans, r.Path);
                if (rn == null || rn.Children == null) continue;
                foreach (var c in rn.Children) Consider(c, r.ProgramFiles, 0, programs);
            }
            foreach (var p in programs)
            {
                p.DataBytes = 0;
                foreach (var f in p.DataFolders) { var n = FindAnywhere(scans, f); if (n != null) p.DataBytes += n.Size; }
                p.SharedBytes = 0;
                foreach (var f in p.SharedFolders) { var n = FindAnywhere(scans, f); if (n != null) p.SharedBytes += n.Size; }
            }
        }

        /// <summary>When Windows says a program lives in a company folder (C:\Program Files\Google), use the
        /// program's own subfolder inside it, or nothing (Windows' estimate) when there isn't one.</summary>
        static void FixCompanyInstallFolder(InstalledProgram p, List<InstalledProgram> programs, ICollection<ScanResult> scans)
        {
            if (p.InstallLocation.Length == 0) return;
            string leaf = ProgramCatalog.Norm(Path.GetFileName(p.InstallLocation.TrimEnd('\\')));
            if (!p.PublisherKeys.Contains(leaf)) return;
            var node = FindAnywhere(scans, p.InstallLocation);
            if (node == null || node.Children == null) return;
            DirNode own = null;
            foreach (var c in node.Children)
                if (ProgramCatalog.NameScore(c.Name, p) >= 3) { own = c; break; }
            if (own != null) { p.InstallLocation = own.FullPath; return; }
            bool othersInside = programs.Any(o => o != p && o.InstallLocation.Length > 0 &&
                o.InstallLocation.StartsWith(p.InstallLocation.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
            if (othersInside || node.Children.Count > 1) p.InstallLocation = "";
        }

        static bool IsInsideOrEqual(string path, string folder)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folder)) return false;
            string a = path.TrimEnd('\\') + "\\", b = folder.TrimEnd('\\') + "\\";
            return a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Decides who a folder belongs to. Only a folder named after the program counts as its data.
        /// A folder named after the company is never counted for anyone; SpaceSweep looks one level inside it
        /// for the program's own subfolder instead, and lists the company folder as "not counted".</summary>
        static void Consider(DirNode c, bool pf, int depth, List<InstalledProgram> programs)
        {
            Consider(c, pf, depth, programs, programs);
        }

        /// <param name="candidates">Inside a company folder, only that company's programs.</param>
        static void Consider(DirNode c, bool pf, int depth, List<InstalledProgram> programs, List<InstalledProgram> candidates)
        {
            string norm = ProgramCatalog.Norm(c.Name);
            if (depth == 0 && (NotLeftovers.Contains(norm) || norm.StartsWith("microsoft") || norm.StartsWith("windows"))) return;
            string cp = c.FullPath;
            // Part of some program's install folder: not data.
            if (programs.Any(p => IsInsideOrEqual(cp, p.InstallLocation))) return;
            bool holdsInstalls = programs.Any(p => p.InstallLocation.Length > 0 && IsInsideOrEqual(p.InstallLocation, cp));

            var named = candidates.Where(p => ProgramCatalog.NameScore(c.Name, p) >= 3).ToList();
            if (named.Count > 0 && !holdsInstalls)
            {
                if (pf && named.Count == 1 && !named[0].SizeMeasured)
                {
                    // Windows didn't say where it's installed, but this folder is named after it.
                    named[0].InstallLocation = cp;
                    named[0].InstallBytes = c.Size;
                    named[0].SizeMeasured = true;
                    return;
                }
                foreach (var p in named) if (!p.DataFolders.Contains(cp)) p.DataFolders.Add(cp);
                return;
            }
            if (depth > 0) return;
            var company = programs.Where(p => p.PublisherKeys.Contains(norm)).ToList();
            if (company.Count == 0) return;
            if (c.Children != null)
                foreach (var gc in c.Children) Consider(gc, pf, depth + 1, programs, company);
            if (!holdsInstalls)
                foreach (var p in company) if (!p.SharedFolders.Contains(cp)) p.SharedFolders.Add(cp);
        }

        public static Analysis Build(ScanResult drive, List<InstalledProgram> programs, ICollection<ScanResult> scans)
        {
            var a = new Analysis { Drive = drive, Programs = programs };
            var root = drive.Root;
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory);
            bool isSystem = string.Equals(sysRoot, drive.Drive, StringComparison.OrdinalIgnoreCase);

            // ---- Possible leftovers: folders in AppData/ProgramData/Documents/Program Files that no installed program claims.
            var allTokens = new HashSet<string>();
            foreach (var p in programs)
            {
                foreach (var t in ProgramCatalog.Tokens(p.Name)) allTokens.Add(t);
                foreach (var t in ProgramCatalog.Tokens(p.Publisher)) allTokens.Add(t);
            }
            var roots = DataRoots();
            var seenNodes = new HashSet<DirNode>();
            foreach (var r in roots)
            {
                var rn = drive.Find(r.Path);
                if (rn == null || rn.Children == null) continue;
                foreach (var c in rn.Children)
                {
                    if (c.Size < 10L * 1024 * 1024 || seenNodes.Contains(c)) continue;
                    if (IsClaimed(c, programs, allTokens)) continue;
                    seenNodes.Add(c);
                    a.Leftovers.Add(new Leftover { Node = c, Where = r.Label });
                }
            }
            // Program Files folders on other drives too (e.g. D:\Program Files)
            foreach (var pfName in new[] { "Program Files", "Program Files (x86)" })
            {
                var pf = root.Child(pfName);
                if (pf == null || pf.Children == null) continue;
                foreach (var c in pf.Children)
                {
                    if (c.Size < 10L * 1024 * 1024 || seenNodes.Contains(c)) continue;
                    if (IsClaimed(c, programs, allTokens)) continue;
                    seenNodes.Add(c);
                    a.Leftovers.Add(new Leftover { Node = c, Where = pfName });
                }
            }
            a.Leftovers.Sort((x, y) => y.Node.Size.CompareTo(x.Node.Size));
            foreach (var l in a.Leftovers) a.LeftoverBytes += l.Node.Size;

            // ---- Categories
            var tags = new Dictionary<DirNode, Cat>();
            Action<string, Cat> tagPath = (path, cat) =>
            {
                var n = drive.Find(path);
                if (n != null) tags[n] = cat;
            };
            var users = root.Child("Users");
            if (users != null)
            {
                tags[users] = Cat.User;
                if (users.Children != null)
                    foreach (var u in users.Children)
                    {
                        var ad = u.Child("AppData");
                        if (ad != null)
                        {
                            tags[ad] = Cat.AppData;
                            var lp = ad.Child("Local");
                            if (lp != null)
                            {
                                var progs = lp.Child("Programs");
                                if (progs != null) tags[progs] = Cat.Apps;
                                var tmp = lp.Child("Temp");
                                if (tmp != null && string.Equals(u.Name, Environment.UserName, StringComparison.OrdinalIgnoreCase)) a.TempNode = tmp;
                            }
                            if (u.Children != null)
                                foreach (var c in u.Children) if (c != ad) a.UserNodes.Add(c);
                            foreach (var c in ad.Children ?? new List<DirNode>())
                                if (c.Children != null) a.AppDataNodes.AddRange(c.Children);
                        }
                        else a.UserNodes.Add(u);
                    }
            }
            var pd = root.Child("ProgramData");
            if (pd != null)
            {
                tags[pd] = Cat.AppData;
                if (pd.Children != null) a.AppDataNodes.AddRange(pd.Children);
            }
            var winName = Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            a.WindowsNode = isSystem ? root.Child(string.IsNullOrEmpty(winName) ? "Windows" : winName) : null;
            if (a.WindowsNode != null) tags[a.WindowsNode] = Cat.Windows;
            foreach (var n in new[] { "Program Files", "Program Files (x86)" })
            {
                var pf = root.Child(n);
                if (pf != null) tags[pf] = Cat.Apps;
            }
            foreach (var p in programs)
            {
                if (!ProgramCatalog.IsUsableInstallDir(p.InstallLocation)) continue;
                var n = drive.Find(p.InstallLocation);
                if (n != null && n.Parent != null) tags[n] = Cat.Apps;
            }
            a.RecycleNode = root.Child("$Recycle.Bin");
            if (a.RecycleNode != null) tags[a.RecycleNode] = Cat.Recycle;
            foreach (var l in a.Leftovers) tags[l.Node] = Cat.Leftovers;

            string dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            a.DownloadsNode = drive.Find(dl);

            // Root files (pagefile.sys, hiberfil.sys ...) belong to Windows on the system drive.
            a.CatBytes[(int)(isSystem ? Cat.Windows : Cat.Other)] += root.FilesSize;
            if (root.Children != null)
                foreach (var c in root.Children)
                {
                    Cat start;
                    if (!tags.TryGetValue(c, out start)) { start = Cat.Other; a.OtherNodes.Add(c); }
                    Accumulate(c, start, tags, a.CatBytes);
                }

            long scanned = root.Size;
            a.Unaccounted = Math.Max(0, drive.UsedBytes - scanned);
            a.CatBytes[(int)Cat.Windows] += a.Unaccounted; // System Restore, shadow copies, unreadable folders

            a.UserNodes.Sort(Tree.BySizeDesc);
            a.AppDataNodes.Sort(Tree.BySizeDesc);
            a.OtherNodes.Sort(Tree.BySizeDesc);
            return a;
        }

        static bool IsClaimed(DirNode c, List<InstalledProgram> programs, HashSet<string> allTokens)
        {
            string norm = ProgramCatalog.Norm(c.Name);
            if (norm.Length < 2) return true;
            if (NotLeftovers.Contains(norm)) return true;
            if (norm.StartsWith("microsoft") || norm.StartsWith("windows")) return true;
            string cp = c.FullPath;
            foreach (var p in programs)
            {
                if (Overlaps(cp, p.InstallLocation)) return true;
                if (ProgramCatalog.StrongMatch(c.Name, p)) return true;
                if (norm.Length >= 5 && p.NameKey.Length >= 5 && (p.NameKey.Contains(norm) || norm.Contains(p.NameKey))) return true;
            }
            foreach (var t in ProgramCatalog.Tokens(c.Name)) if (allTokens.Contains(t)) return true;
            return false;
        }

        static void Accumulate(DirNode n, Cat cat, Dictionary<DirNode, Cat> tags, long[] bytes)
        {
            // Iterative walk: categories are inherited from the closest tagged parent.
            var st = new Stack<KeyValuePair<DirNode, Cat>>();
            st.Push(new KeyValuePair<DirNode, Cat>(n, cat));
            while (st.Count > 0)
            {
                var kv = st.Pop();
                Cat c = kv.Value;
                Cat t;
                if (tags.TryGetValue(kv.Key, out t)) c = t;
                bytes[(int)c] += kv.Key.FilesSize;
                if (kv.Key.Children != null)
                    foreach (var ch in kv.Key.Children) st.Push(new KeyValuePair<DirNode, Cat>(ch, c));
            }
        }

        public static List<FileEntry> LargestFiles(DirNode root, int max)
        {
            var all = new List<FileEntry>();
            foreach (var n in Tree.All(root)) if (n.BigFiles != null) all.AddRange(n.BigFiles);
            all.Sort((x, y) => y.Size.CompareTo(x.Size));
            if (all.Count > max) all.RemoveRange(max, all.Count - max);
            return all;
        }
    }
}
