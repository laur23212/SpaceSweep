using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualBasic.FileIO;

namespace SpaceSweep
{
    public sealed class MainForm : Form
    {
        // Icon-font glyphs (Segoe MDL2 Assets / Segoe Fluent Icons)
        const string GFolderOpen = "\uE838", GFolder = "\uE8B7", GDelete = "\uE74D", GRefresh = "\uE72C",
                     GAdmin = "\uE7EF", GFile = "\uE8A5", GApps = "\uE71D", GDownload = "\uE896",
                     GClock = "\uE823", GDrive = "\uEDA2", GSystem = "\uE770", GWarn = "\uE7BA";

        static readonly Color[] Palette = {
            Color.FromArgb(30, 160, 255), Color.FromArgb(246, 183, 10), Color.FromArgb(61, 196, 59),
            Color.FromArgb(47, 212, 224), Color.FromArgb(181, 124, 255), Color.FromArgb(255, 94, 87),
            Color.FromArgb(255, 150, 50)
        };
        static readonly Color Grey = Color.FromArgb(120, 136, 180);
        static readonly Color Danger = Color.FromArgb(255, 110, 100);

        readonly StorageScreen screen;
        readonly string shotDir;
        readonly StringBuilder log = new StringBuilder();

        List<InstalledProgram> programs;
        readonly Dictionary<string, ScanResult> scans = new Dictionary<string, ScanResult>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Analysis> analyses = new Dictionary<string, Analysis>(StringComparer.OrdinalIgnoreCase);
        string currentDrive;
        Scanner scanner;
        long scanUsedBytes;
        readonly Timer progressTimer = new Timer();
        readonly Timer watchTimer = new Timer();
        InstalledProgram watching;
        DateTime watchStart;
        bool iconsLoaded;

        public MainForm(string shotDir)
        {
            this.shotDir = shotDir;
            Text = "SpaceSweep";
            BackColor = Color.FromArgb(6, 28, 86);
            float scale;
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;
            ClientSize = new Size((int)(1240 * scale), (int)(820 * scale));
            MinimumSize = new Size((int)(860 * scale), (int)(560 * scale));
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            KeyPreview = false;

            screen = new StorageScreen { Dock = DockStyle.Fill };
            Controls.Add(screen);

            progressTimer.Interval = 150;
            progressTimer.Tick += (o, e) => UpdateProgress();
            watchTimer.Interval = 2000;
            watchTimer.Tick += (o, e) => CheckUninstall();

            screen.TopButtons.Add(new RowButton { Glyph = GRefresh, Text = "Rescan", Tip = "Scan this drive again", Click = () => { if (currentDrive != null && !screen.Busy) StartScan(currentDrive); } });
            if (!Native.IsAdmin())
                screen.TopButtons.Add(new RowButton { Glyph = GAdmin, Text = "Run as admin", Primary = true, Tip = "Restart with administrator rights so protected folders can be measured too", Click = RestartAsAdmin });

            if (shotDir != null) Log("SpaceSweep self-test " + DateTime.Now.ToString("u"));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            screen.Focus();
            BuildDrivePills();
            string sys = Path.GetPathRoot(Environment.SystemDirectory);
            StartScan(string.IsNullOrEmpty(sys) ? @"C:\" : sys);
        }

        void BuildDrivePills()
        {
            screen.DrivePills.Clear();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                    string root = d.Name;
                    screen.DrivePills.Add(new KeyValuePair<string, Action>(root.TrimEnd('\\'), () => SwitchDrive(root)));
                }
                catch { }
            }
        }

        void SwitchDrive(string root)
        {
            if (screen.Busy) return;
            if (analyses.ContainsKey(root)) ShowDrive(root);
            else StartScan(root);
        }

        // ------------------------------------------------------------------ scanning
        void StartScan(string drive)
        {
            var sc = new Scanner();
            scanner = sc;
            scanUsedBytes = 0;
            try { var di = new DriveInfo(drive); scanUsedBytes = di.TotalSize - di.TotalFreeSpace; } catch { }
            screen.ActiveDrive = drive.TrimEnd('\\');
            screen.Busy = true;
            screen.BusyTitle = "Scanning " + drive.TrimEnd('\\') + " …";
            screen.BusyLine1 = "Starting";
            screen.BusyLine2 = "The first scan of a big drive can take a few minutes.";
            screen.BusyProgress = 0;
            screen.BusyCancel = () => { sc.Cancel = true; screen.BusyTitle = "Stopping…"; };
            progressTimer.Start();
            bool needPrograms = programs == null;
            var task = Task.Factory.StartNew(() =>
            {
                if (needPrograms)
                {
                    var p = ProgramCatalog.Load();
                    programs = p;
                }
                return sc.ScanDrive(drive);
            });
            task.ContinueWith(t =>
            {
                progressTimer.Stop();
                screen.Busy = false;
                screen.BusyCancel = null;
                if (t.IsFaulted)
                {
                    var ex = t.Exception.GetBaseException();
                    Log("SCAN ERROR: " + ex);
                    ShowError("Scanning " + drive + " failed:\n\n" + ex.Message);
                    if (shotDir != null) FinishShots(false);
                    return;
                }
                if (sc.Cancel)
                {
                    if (currentDrive != null && analyses.ContainsKey(currentDrive)) ShowDrive(currentDrive);
                    else ShowCancelled(drive);
                    return;
                }
                var res = t.Result;
                scans[drive] = res;
                Reanalyze();
                ShowDrive(drive);
                Log(string.Format("Scanned {0}: {1} files, {2} in {3:0.0}s, {4} unreadable folders",
                    drive, res.Files, Fmt.Size(res.Root.Size), res.Elapsed.TotalSeconds, res.DeniedFolders));
                if (shotDir != null)
                {
                    // Self-test: load icons first so the screenshots show them.
                    foreach (var p in programs) { try { p.Icon = ProgramCatalog.LoadIcon(p); } catch { } }
                    iconsLoaded = true;
                    screen.RefreshAll();
                    RunShots();
                }
                else if (!iconsLoaded) LoadIconsAsync();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void UpdateProgress()
        {
            var sc = scanner;
            if (sc == null || !screen.Busy) return;
            long bytes = System.Threading.Interlocked.Read(ref sc.BytesScanned);
            long files = System.Threading.Interlocked.Read(ref sc.FilesScanned);
            screen.BusyProgress = scanUsedBytes > 0 ? Math.Min(0.99, (double)bytes / scanUsedBytes) : 0;
            screen.BusyLine1 = Fmt.Count(files) + " files  ·  " + Fmt.Size(bytes) + (scanUsedBytes > 0 ? " of about " + Fmt.Size(scanUsedBytes) : "");
            screen.BusyLine2 = sc.CurrentPath;
        }

        void ShowCancelled(string drive)
        {
            var vm = new ViewModel { Title = "System Storage", Subtitle = "Scan of " + drive + " was cancelled." };
            vm.Rows.Add(new Row { Text = "Scan " + drive + " again", IconGlyph = GRefresh, Open = () => StartScan(drive) });
            screen.ShowRoot(vm);
        }

        void Reanalyze()
        {
            if (programs == null) programs = new List<InstalledProgram>();
            Analysis.MeasurePrograms(programs, scans.Values);
            programs.Sort((a, b) => b.TotalBytes.CompareTo(a.TotalBytes));
            analyses.Clear();
            foreach (var kv in scans) analyses[kv.Key] = Analysis.Build(kv.Value, programs, scans.Values);
        }

        void LoadIconsAsync()
        {
            iconsLoaded = true;
            var list = programs.ToList();
            Task.Factory.StartNew(() =>
            {
                foreach (var p in list)
                {
                    try { p.Icon = ProgramCatalog.LoadIcon(p); } catch { }
                }
            }).ContinueWith(t => { if (!IsDisposed) screen.RefreshAll(); }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void ShowDrive(string drive)
        {
            currentDrive = drive;
            screen.ActiveDrive = drive.TrimEnd('\\');
            UpdateStatus();
            Func<ViewModel> b = BuildHome;
            var vm = b();
            vm.Rebuild = b;
            screen.ShowRoot(vm);
        }

        void UpdateStatus()
        {
            ScanResult r;
            if (currentDrive == null || !scans.TryGetValue(currentDrive, out r)) { screen.StatusText = ""; return; }
            string st = "Scanned " + Fmt.Count(r.Files) + " files in " + Math.Max(1, (int)r.Elapsed.TotalSeconds) + " s";
            if (r.DeniedFolders > 0)
                st += "  ·  " + Fmt.Count(r.DeniedFolders) + " protected folders skipped" + (Native.IsAdmin() ? "" : " (run as admin to include)");
            screen.StatusText = st;
        }

        Analysis Cur { get { Analysis a; return currentDrive != null && analyses.TryGetValue(currentDrive, out a) ? a : null; } }

        // ------------------------------------------------------------------ views
        ViewModel BuildHome()
        {
            var a = Cur;
            var d = a.Drive;
            var vm = new ViewModel { Title = "System Storage" };
            string label = string.IsNullOrEmpty(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel;
            vm.Subtitle = label + " (" + d.Drive.TrimEnd('\\') + ")  ·  " + Fmt.Size(d.UsedBytes) + " used of " + Fmt.Size(d.TotalBytes);
            vm.Bar = new List<Segment>();
            for (int i = 0; i < a.CatBytes.Length; i++)
                vm.Bar.Add(new Segment { Label = Analysis.CatNames[i], Bytes = a.CatBytes[i], Color = Analysis.CatColors[i] });
            vm.BarTotal = d.TotalBytes;
            vm.BarRightText = Fmt.Size(d.TotalBytes);

            for (int i = 0; i < a.CatBytes.Length; i++)
            {
                var cat = (Cat)i;
                if (a.CatBytes[i] <= 0 && cat != Cat.Apps) continue;
                if (cat == Cat.Recycle && a.CatBytes[i] < 1024L * 1024) continue;
                var row = new Row { Text = Analysis.CatNames[i], SizeText = Fmt.Size(a.CatBytes[i]), Marker = Analysis.CatColors[i] };
                row.Open = () => OpenCategory(cat);
                if (cat == Cat.Leftovers) row.Badge = a.Leftovers.Count + (a.Leftovers.Count == 1 ? " folder" : " folders");
                if (cat == Cat.Recycle)
                    row.Buttons.Add(new RowButton { Glyph = GDelete, Text = "Empty", Primary = true, Danger = true, Tip = "Empty the Recycle Bin", Click = EmptyRecycleBin });
                vm.Rows.Add(row);
            }
            vm.Rows.Add(new Row { Text = "Free Space", SizeText = Fmt.Size(d.FreeBytes), Marker = Color.FromArgb(90, 112, 178) });

            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "WORTH A LOOK" });
            var files = Analysis.LargestFiles(d.Root, 100);
            long filesSum = files.Sum(f => f.Size);
            vm.Rows.Add(new Row
            {
                Text = "Largest files", SubText = "The 100 biggest single files on " + d.Drive.TrimEnd('\\'),
                IconGlyph = GFile, Marker = Palette[1], SizeText = Fmt.Size(filesSum), Open = () => NavigateTo(BuildLargestFiles)
            });
            vm.Rows.Add(new Row
            {
                Text = "Browse the whole drive", SubText = "Every folder on " + d.Drive.TrimEnd('\\') + ", biggest first. Double-click to go deeper.",
                IconGlyph = GDrive, Marker = Palette[0], SizeText = Fmt.Size(d.Root.Size), Open = () => OpenFolder(d.Root)
            });
            if (a.TempNode != null && a.TempNode.Size > 0)
            {
                var t = a.TempNode;
                vm.Rows.Add(new Row
                {
                    Text = "Temporary files", SubText = "Your Temp folder. Programs often forget to clean it; close programs before deleting things here.",
                    IconGlyph = GClock, Marker = Palette[3], SizeText = Fmt.Size(t.Size), Open = () => OpenFolder(t),
                    Buttons = { OpenButton(t.FullPath) }
                });
            }
            if (a.DownloadsNode != null && a.DownloadsNode.Size > 0)
            {
                var dl = a.DownloadsNode;
                vm.Rows.Add(new Row
                {
                    Text = "Downloads", SubText = "Old installers and archives pile up here.",
                    IconGlyph = GDownload, Marker = Palette[2], SizeText = Fmt.Size(dl.Size), Open = () => OpenFolder(dl),
                    Buttons = { OpenButton(dl.FullPath) }
                });
            }

            long progTotal = programs.Sum(p => p.TotalBytes);
            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "PROGRAMS  ·  LARGEST FIRST  ·  SIZE INCLUDES THE DATA THEY KEEP", SizeText = programs.Count + " programs" });
            foreach (var p in programs) vm.Rows.Add(ProgramRow(p));
            if (programs.Count == 0) vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "No installed programs were found in the registry." });
            return vm;
        }

        void NavigateTo(Func<ViewModel> builder)
        {
            var vm = builder();
            vm.Rebuild = builder;
            screen.Navigate(vm);
        }

        void OpenCategory(Cat cat)
        {
            var a = Cur;
            switch (cat)
            {
                case Cat.Apps: NavigateTo(BuildPrograms); break;
                case Cat.User: NavigateTo(() => BuildNodeList("Your files", "Everything in your user folders except app data.", Cur.UserNodes, Analysis.CatColors[1])); break;
                case Cat.AppData: NavigateTo(() => BuildNodeList("App data & settings", "What programs store in AppData and ProgramData. Largest first.", Cur.AppDataNodes, Analysis.CatColors[2])); break;
                case Cat.Leftovers: NavigateTo(BuildLeftovers); break;
                case Cat.Windows: NavigateTo(BuildWindows); break;
                case Cat.Recycle: NavigateTo(BuildRecycle); break;
                case Cat.Other: NavigateTo(() => BuildNodeList("Other", "Folders on this drive that are not programs, user files or Windows.", Cur.OtherNodes, Analysis.CatColors[6])); break;
            }
        }

        void OpenFolder(DirNode n)
        {
            string path = n.FullPath;
            NavigateTo(() => BuildFolder(path));
        }

        RowButton OpenButton(string path)
        {
            return new RowButton { Glyph = GFolderOpen, Text = "Open", Tip = "Open in File Explorer", Click = () => ShowInExplorer(path, false) };
        }

        RowButton OpenFileButton(string path)
        {
            return new RowButton { Glyph = GFolderOpen, Text = "Show", Tip = "Show this file in File Explorer", Click = () => ShowInExplorer(path, true) };
        }

        Row ProgramRow(InstalledProgram p)
        {
            var sub = new List<string>();
            if (p.Publisher.Length > 0) sub.Add(p.Publisher);
            if (p.Version.Length > 0) sub.Add("v" + p.Version.TrimStart('v', 'V'));
            if (p.InstallBytes > 0 && p.DataBytes > 0) sub.Add("program " + Fmt.Size(p.InstallBytes) + " + data " + Fmt.Size(p.DataBytes));
            else if (!p.SizeMeasured && p.InstallBytes > 0) sub.Add("size as reported by Windows");
            var row = new Row
            {
                Text = p.Name,
                SubText = string.Join("  ·  ", sub),
                SizeText = p.TotalBytes > 0 ? Fmt.Size(p.TotalBytes) : "—",
                Icon = p.Icon,
                IconGlyph = GApps,
                Marker = Analysis.CatColors[0],
                Tag = p,
                Open = () => NavigateTo(() => BuildProgram(p))
            };
            if (p.DataBytes >= 50L * 1024 * 1024) row.Badge = "+" + Fmt.Size(p.DataBytes) + " data";
            if (p.InstallLocation.Length > 0 && Directory.Exists(p.InstallLocation))
                row.Buttons.Add(OpenButton(p.InstallLocation));
            row.Buttons.Add(new RowButton { Glyph = GDelete, Text = "Uninstall", Primary = true, Danger = true, Tip = "Run this program's uninstaller", Click = () => Uninstall(p) });
            return row;
        }

        ViewModel BuildPrograms()
        {
            var vm = new ViewModel { Title = "Applications" };
            long total = programs.Sum(p => p.TotalBytes);
            vm.Subtitle = programs.Count + " installed programs  ·  sizes include the data each program keeps in AppData, ProgramData and Documents";
            vm.Bar = TopSegments(programs.Select(p => new KeyValuePair<string, long>(p.Name, p.TotalBytes)), total);
            vm.BarTotal = total;
            vm.BarRightText = Fmt.Size(total);
            foreach (var p in programs) vm.Rows.Add(ProgramRow(p));
            return vm;
        }

        List<Segment> TopSegments(IEnumerable<KeyValuePair<string, long>> items, long total)
        {
            var segs = new List<Segment>();
            long used = 0;
            int i = 0;
            foreach (var kv in items.OrderByDescending(k => k.Value))
            {
                if (i >= Palette.Length || kv.Value <= 0) break;
                segs.Add(new Segment { Label = kv.Key, Bytes = kv.Value, Color = Palette[i] });
                used += kv.Value;
                i++;
            }
            if (total - used > 0) segs.Add(new Segment { Label = "Everything else", Bytes = total - used, Color = Grey });
            return segs;
        }

        ViewModel BuildProgram(InstalledProgram p)
        {
            var vm = new ViewModel { Title = p.Name };
            bool installed = programs.Contains(p);
            var sub = new List<string>();
            if (p.Publisher.Length > 0) sub.Add(p.Publisher);
            if (p.Version.Length > 0) sub.Add("version " + p.Version);
            if (!installed) sub.Add("uninstalled");
            vm.Subtitle = string.Join("  ·  ", sub);
            vm.Bar = new List<Segment>
            {
                new Segment { Label = "Program files", Bytes = p.InstallBytes, Color = Analysis.CatColors[0] },
                new Segment { Label = "Data it keeps", Bytes = p.DataBytes, Color = Analysis.CatColors[2] }
            };
            vm.BarTotal = Math.Max(1, p.TotalBytes);
            vm.BarRightText = Fmt.Size(p.TotalBytes);

            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "PROGRAM FILES", SizeText = Fmt.Size(p.InstallBytes) });
            var inst = Analysis.FindAnywhere(scans.Values, p.InstallLocation);
            if (inst != null) vm.Rows.Add(FolderRow(inst, p.TotalBytes, inst.FullPath, Analysis.CatColors[0]));
            else if (p.InstallLocation.Length > 0)
                vm.Rows.Add(new Row { Text = p.InstallLocation, SubText = "This drive hasn't been scanned — size is Windows' estimate", SizeText = Fmt.Size(p.InstallBytes), IconGlyph = GFolder, Marker = Analysis.CatColors[0], Buttons = { OpenButton(p.InstallLocation) } });
            else
                vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Windows doesn't say where this program is installed. The size shown is Windows' own estimate." });

            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "DATA IT KEEPS OUTSIDE ITS FOLDER (downloads, caches, assets, settings)", SizeText = Fmt.Size(p.DataBytes) });
            int n = 0;
            foreach (var path in p.DataFolders)
            {
                var node = Analysis.FindAnywhere(scans.Values, path);
                if (node == null) continue;
                vm.Rows.Add(FolderRow(node, p.TotalBytes, node.FullPath, Analysis.CatColors[2]));
                n++;
            }
            if (n == 0) vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "No separate data folders found for this program." });
            else vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Matched by name — a folder can belong to several programs from the same company. Check before deleting." });

            if (installed)
            {
                vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "REMOVE" });
                vm.Rows.Add(new Row
                {
                    Text = "Uninstall " + p.Name,
                    SubText = "Runs the program's own uninstaller. When it finishes, you'll see what it left behind.",
                    IconGlyph = GDelete, Marker = Danger,
                    Open = () => Uninstall(p),
                    Buttons = { new RowButton { Glyph = GDelete, Text = "Uninstall", Primary = true, Danger = true, Click = () => Uninstall(p) } }
                });
            }
            return vm;
        }

        Row FolderRow(DirNode n, long parentSize, string sub, Color marker)
        {
            string details = Fmt.Count(n.TotalFiles) + " files";
            if (n.ChildCount > 0) details += ", " + Fmt.Count(n.ChildCount) + (n.ChildCount == 1 ? " folder" : " folders");
            if (n.Denied) details += "  ·  some contents couldn't be read";
            var row = new Row
            {
                Text = n.Parent == null ? n.FullPath : n.Name,
                SubText = sub != null ? sub + "  ·  " + details : details,
                SizeText = Fmt.Size(n.Size),
                Fraction = parentSize > 0 ? (double)n.Size / parentSize : -1,
                IconGlyph = GFolder,
                Marker = marker,
                Tag = n
            };
            row.Open = () => OpenFolder(n);
            row.Delete = () => DeleteFolder(n);
            row.Buttons.Add(OpenButton(n.FullPath));
            row.Buttons.Add(new RowButton { Glyph = GDelete, Text = "Delete", Danger = true, Tip = "Move to Recycle Bin (hold Shift to delete permanently)", Click = () => DeleteFolder(n) });
            return row;
        }

        Row FileRow(FileEntry f, long parentSize, bool showDir)
        {
            string path = f.FullPath;
            var row = new Row
            {
                Text = f.Name,
                SubText = showDir ? f.Dir.FullPath : "File",
                SizeText = Fmt.Size(f.Size),
                Fraction = parentSize > 0 ? (double)f.Size / parentSize : -1,
                IconGlyph = GFile,
                Marker = Grey,
                Tag = f,
                Open = () => ShowInExplorer(path, true),
                Delete = () => DeleteFile(f)
            };
            row.Buttons.Add(OpenFileButton(path));
            row.Buttons.Add(new RowButton { Glyph = GDelete, Text = "Delete", Danger = true, Tip = "Move to Recycle Bin (hold Shift to delete permanently)", Click = () => DeleteFile(f) });
            return row;
        }

        ViewModel BuildFolder(string path)
        {
            var n = Analysis.FindAnywhere(scans.Values, path);
            var vm = new ViewModel { Title = Path.GetFileName(path.TrimEnd('\\')) };
            if (string.IsNullOrEmpty(vm.Title)) vm.Title = path;
            if (n == null)
            {
                vm.Subtitle = path;
                vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "This folder no longer exists." });
                return vm;
            }
            vm.Subtitle = n.FullPath + "  ·  " + Fmt.Count(n.TotalFiles) + " files";
            long bigSum = n.BigFiles == null ? 0 : n.BigFiles.Sum(f => f.Size);
            var items = new List<KeyValuePair<string, long>>();
            if (n.Children != null) items.AddRange(n.Children.Select(c => new KeyValuePair<string, long>(c.Name, c.Size)));
            if (n.FilesSize > 0) items.Add(new KeyValuePair<string, long>("Files in this folder", n.FilesSize));
            vm.Bar = TopSegments(items, n.Size);
            vm.BarTotal = Math.Max(1, n.Size);
            vm.BarRightText = Fmt.Size(n.Size);

            var colorOf = new Dictionary<string, Color>();
            foreach (var sg in vm.Bar) colorOf[sg.Label] = sg.Color;

            if (n.Denied)
                vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Some contents couldn't be read." + (Native.IsAdmin() ? "" : " Use “Run as admin” (top right) to include them.") });
            if (n.Children != null)
                foreach (var c in n.Children)
                {
                    Color col;
                    if (!colorOf.TryGetValue(c.Name, out col)) col = Grey;
                    vm.Rows.Add(FolderRow(c, n.Size, null, col));
                }
            if (n.BigFiles != null)
                foreach (var f in n.BigFiles) vm.Rows.Add(FileRow(f, n.Size, false));
            long small = n.FilesSize - bigSum;
            int smallCount = n.FileCount - (n.BigFiles == null ? 0 : n.BigFiles.Count);
            if (smallCount > 0)
                vm.Rows.Add(new Row
                {
                    Text = Fmt.Count(smallCount) + (n.BigFiles == null ? "" : " smaller") + (smallCount == 1 ? " file" : " files") + " in this folder",
                    SubText = "Each under " + Fmt.Size(Scanner.BigFileThreshold),
                    SizeText = Fmt.Size(small), IconGlyph = GFile, Marker = Grey,
                    Fraction = n.Size > 0 ? (double)small / n.Size : -1,
                    Buttons = { OpenButton(n.FullPath) }
                });
            if (vm.Rows.Count == 0) vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "This folder is empty." });
            return vm;
        }

        ViewModel BuildNodeList(string title, string subtitle, List<DirNode> nodes, Color color)
        {
            var vm = new ViewModel { Title = title, Subtitle = subtitle };
            var live = nodes.Where(x => x.Parent != null && x.Parent.Children != null && x.Parent.Children.Contains(x)).OrderByDescending(x => x.Size).ToList();
            long total = live.Sum(x => x.Size);
            vm.Bar = TopSegments(live.Select(x => new KeyValuePair<string, long>(x.Name, x.Size)), total);
            vm.BarTotal = Math.Max(1, total);
            vm.BarRightText = Fmt.Size(total);
            var colorOf = new Dictionary<string, Color>();
            foreach (var sg in vm.Bar) colorOf[sg.Label] = sg.Color;
            foreach (var x in live)
            {
                if (x.Size <= 0) continue;
                Color c;
                if (!colorOf.TryGetValue(x.Name, out c)) c = Grey;
                vm.Rows.Add(FolderRow(x, total, x.Parent.FullPath, c));
            }
            if (vm.Rows.Count == 0) vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Nothing here." });
            return vm;
        }

        ViewModel BuildLeftovers()
        {
            var a = Cur;
            var vm = new ViewModel
            {
                Title = "Possible leftovers",
                Subtitle = "Folders that no installed program seems to own — often left behind by programs you removed"
            };
            vm.Bar = TopSegments(a.Leftovers.Select(l => new KeyValuePair<string, long>(l.Node.Name, l.Node.Size)), a.LeftoverBytes);
            vm.BarTotal = Math.Max(1, a.LeftoverBytes);
            vm.BarRightText = Fmt.Size(a.LeftoverBytes);
            vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Matched by folder name, so check each one (open it) before deleting. Folders under 10 MB are not shown." });
            var colorOf = new Dictionary<string, Color>();
            foreach (var sg in vm.Bar) colorOf[sg.Label] = sg.Color;
            foreach (var l in a.Leftovers)
            {
                Color c;
                if (!colorOf.TryGetValue(l.Node.Name, out c)) c = Grey;
                vm.Rows.Add(FolderRow(l.Node, a.LeftoverBytes, l.Where + "  ·  " + l.Node.FullPath, c));
            }
            if (a.Leftovers.Count == 0) vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "No leftovers found on this drive. Nice and clean." });
            return vm;
        }

        ViewModel BuildLargestFiles()
        {
            var a = Cur;
            var files = Analysis.LargestFiles(a.Drive.Root, 100);
            long total = files.Sum(f => f.Size);
            var vm = new ViewModel { Title = "Largest files", Subtitle = "The biggest single files on " + a.Drive.Drive.TrimEnd('\\') };
            vm.Bar = TopSegments(files.Select(f => new KeyValuePair<string, long>(f.Name, f.Size)), total);
            vm.BarTotal = Math.Max(1, total);
            vm.BarRightText = Fmt.Size(total);
            foreach (var f in files) vm.Rows.Add(FileRow(f, files.Count > 0 ? files[0].Size : 0, true));
            return vm;
        }

        ViewModel BuildWindows()
        {
            var a = Cur;
            var vm = new ViewModel { Title = "Windows & system", Subtitle = "Don't delete things here by hand — use Disk Cleanup instead" };
            vm.Rows.Add(new Row
            {
                Text = "Disk Cleanup", SubText = "Windows' own tool for removing update leftovers, old Windows installs and system caches safely",
                IconGlyph = GSystem, Marker = Analysis.CatColors[4], Open = () => Launch("cleanmgr.exe", ""),
                Buttons = { new RowButton { Text = "Open", Primary = true, Click = () => Launch("cleanmgr.exe", "") } }
            });
            if (a.WindowsNode != null) vm.Rows.Add(FolderRow(a.WindowsNode, 0, a.WindowsNode.FullPath, Analysis.CatColors[4]));
            if (a.Drive.Root.BigFiles != null)
                foreach (var f in a.Drive.Root.BigFiles)
                {
                    string why = f.Name.Equals("pagefile.sys", StringComparison.OrdinalIgnoreCase) ? "Virtual memory (managed by Windows)" :
                                 f.Name.Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase) ? "Hibernation file — removed if you run “powercfg /hibernate off” as admin" :
                                 f.Name.Equals("swapfile.sys", StringComparison.OrdinalIgnoreCase) ? "Swap file (managed by Windows)" : "File at the top of the drive";
                    vm.Rows.Add(new Row { Text = f.Name, SubText = why, SizeText = Fmt.Size(f.Size), IconGlyph = GFile, Marker = Analysis.CatColors[4] });
                }
            if (a.Unaccounted > 0)
                vm.Rows.Add(new Row
                {
                    Text = "Hidden system areas", SubText = "System Restore points, shadow copies and folders that couldn't be read",
                    SizeText = Fmt.Size(a.Unaccounted), IconGlyph = GWarn, Marker = Analysis.CatColors[4],
                    Open = () => Launch("SystemPropertiesProtection.exe", ""),
                    Buttons = { new RowButton { Text = "Restore settings", Primary = true, Tip = "Change how much space System Restore may use", Click = () => Launch("SystemPropertiesProtection.exe", "") } }
                });
            return vm;
        }

        ViewModel BuildRecycle()
        {
            var a = Cur;
            long size = a.RecycleNode != null ? a.RecycleNode.Size : 0;
            var vm = new ViewModel { Title = "Recycle Bin", Subtitle = "Deleted files still take up space until the Recycle Bin is emptied" };
            vm.Rows.Add(new Row
            {
                Text = "Recycle Bin on " + a.Drive.Drive.TrimEnd('\\'), SizeText = Fmt.Size(size), IconGlyph = GDelete, Marker = Analysis.CatColors[5],
                Open = EmptyRecycleBin,
                Buttons = { new RowButton { Glyph = GDelete, Text = "Empty Recycle Bin", Primary = true, Danger = true, Click = EmptyRecycleBin } }
            });
            return vm;
        }

        ViewModel BuildLeftBehind(InstalledProgram p, List<string> paths)
        {
            var vm = new ViewModel { Title = "Left behind by " + p.Name, Subtitle = "The uninstaller has finished. These folders are still on your disk." };
            long total = 0;
            var nodes = new List<DirNode>();
            foreach (var path in paths)
            {
                var n = Analysis.FindAnywhere(scans.Values, path);
                if (n != null && n.Size > 0) { nodes.Add(n); total += n.Size; }
            }
            vm.Bar = TopSegments(nodes.Select(x => new KeyValuePair<string, long>(x.Name, x.Size)), total);
            vm.BarTotal = Math.Max(1, total);
            vm.BarRightText = Fmt.Size(total);
            foreach (var n in nodes) vm.Rows.Add(FolderRow(n, total, n.FullPath, Analysis.CatColors[3]));
            if (nodes.Count == 0) vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Nothing left behind — clean uninstall." });
            else vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Check each folder (Open) — some may hold your own projects or exports you want to keep." });
            return vm;
        }

        // ------------------------------------------------------------------ actions
        void ShowInExplorer(string path, bool select)
        {
            try
            {
                if (select) Process.Start("explorer.exe", "/select,\"" + path + "\"");
                else Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch (Exception ex) { ShowError("Couldn't open File Explorer:\n\n" + ex.Message); }
        }

        void Launch(string file, string args)
        {
            try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true }); }
            catch (Exception ex) { ShowError("Couldn't start " + file + ":\n\n" + ex.Message); }
        }

        static string ProtectedReason(string path)
        {
            path = path.TrimEnd('\\');
            if (path.Length <= 2) return "it is a whole drive";
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (win.Length > 0 && (path.Equals(win, StringComparison.OrdinalIgnoreCase) || path.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase)))
                return "it is part of Windows. Use Disk Cleanup instead";
            if (path.IndexOf(@"\WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0)
                return "it belongs to Microsoft Store apps. Uninstall the app from Windows Settings instead";
            var important = new List<string>();
            Action<Environment.SpecialFolder> add = f => { string p = Environment.GetFolderPath(f); if (!string.IsNullOrEmpty(p)) important.Add(p.TrimEnd('\\')); };
            add(Environment.SpecialFolder.ProgramFiles); add(Environment.SpecialFolder.ProgramFilesX86);
            add(Environment.SpecialFolder.CommonApplicationData); add(Environment.SpecialFolder.UserProfile);
            add(Environment.SpecialFolder.ApplicationData); add(Environment.SpecialFolder.LocalApplicationData);
            add(Environment.SpecialFolder.MyDocuments); add(Environment.SpecialFolder.Desktop);
            add(Environment.SpecialFolder.MyPictures); add(Environment.SpecialFolder.MyMusic);
            add(Environment.SpecialFolder.MyVideos); add(Environment.SpecialFolder.CommonProgramFiles);
            add(Environment.SpecialFolder.CommonProgramFilesX86); add(Environment.SpecialFolder.CommonDocuments);
            add(Environment.SpecialFolder.StartMenu); add(Environment.SpecialFolder.CommonStartMenu);
            string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (up.Length > 0)
            {
                important.Add(Path.GetDirectoryName(up).TrimEnd('\\'));          // C:\Users
                important.Add(Path.Combine(up, "Downloads"));
                important.Add(Path.Combine(up, "AppData"));
                important.Add(Path.Combine(up, @"AppData\LocalLow"));
                important.Add(Path.Combine(up, "OneDrive"));
            }
            string pf64 = Environment.GetEnvironmentVariable("ProgramW6432");
            if (!string.IsNullOrEmpty(pf64)) important.Add(pf64.TrimEnd('\\'));
            foreach (var p in important)
                if (path.Equals(p, StringComparison.OrdinalIgnoreCase))
                    return "it is an important Windows folder (you can delete things inside it)";
            string name = Path.GetFileName(path);
            if (path.Length > 3 && Path.GetDirectoryName(path) != null && Path.GetDirectoryName(path).Length <= 3)
            {
                foreach (var n in new[] { "$Recycle.Bin", "System Volume Information", "Recovery", "Boot", "Users", "ProgramData", "Program Files", "Program Files (x86)", "Windows" })
                    if (name.Equals(n, StringComparison.OrdinalIgnoreCase)) return "it is a system folder";
            }
            return null;
        }

        void DeleteFolder(DirNode n)
        {
            string path = n.FullPath;
            string why = ProtectedReason(path);
            if (why != null)
            {
                MessageBox.Show(this, "SpaceSweep won't delete this folder because " + why + ".\n\n" + path, "SpaceSweep", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            bool permanent = (Control.ModifierKeys & Keys.Shift) == Keys.Shift;
            string msg = (permanent ? "Permanently delete this folder? This can't be undone.\n\n" : "Move this folder to the Recycle Bin?\n\n") +
                         path + "\n\n" + Fmt.Size(n.Size) + "  ·  " + Fmt.Count(n.TotalFiles) + " files" +
                         (permanent ? "" : "\n\nThe space is freed when you empty the Recycle Bin. (Hold Shift while clicking Delete to delete permanently.)");
            if (MessageBox.Show(this, msg, "SpaceSweep", MessageBoxButtons.YesNo, permanent ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.Yes) return;
            long before = n.Size;
            try
            {
                FileSystem.DeleteDirectory(path, UIOption.AllDialogs,
                    permanent ? RecycleOption.DeletePermanently : RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
            }
            catch (Exception ex)
            {
                ShowError("Couldn't delete everything in\n" + path + "\n\n" + ex.Message + "\n\nIf a program is using these files, close it and try again.");
            }
            Cursor = Cursors.WaitCursor;
            try
            {
                if (!Directory.Exists(path)) Tree.Remove(n);
                else if (n.Parent != null) Tree.Replace(n, new Scanner().Scan(path));
                var remaining = Directory.Exists(path) ? Analysis.FindAnywhere(scans.Values, path) : null;
                long freed = before - (remaining != null ? remaining.Size : 0);
                AfterChange(!permanent);
                if (freed > 0)
                    screen.Toast(permanent ? "Deleted " + Fmt.Size(freed) : "Moved " + Fmt.Size(freed) + " to the Recycle Bin — empty it to free the space");
            }
            finally { Cursor = Cursors.Default; }
        }

        void DeleteFile(FileEntry f)
        {
            string path = f.FullPath;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (f.Dir.Parent == null || (win.Length > 0 && path.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, "SpaceSweep won't delete system files.\n\n" + path, "SpaceSweep", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            bool permanent = (Control.ModifierKeys & Keys.Shift) == Keys.Shift;
            string msg = (permanent ? "Permanently delete this file? This can't be undone.\n\n" : "Move this file to the Recycle Bin?\n\n") + path + "\n\n" + Fmt.Size(f.Size);
            if (MessageBox.Show(this, msg, "SpaceSweep", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                FileSystem.DeleteFile(path, UIOption.AllDialogs,
                    permanent ? RecycleOption.DeletePermanently : RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
            }
            catch (Exception ex) { ShowError("Couldn't delete the file:\n\n" + ex.Message); }
            if (!File.Exists(path))
            {
                Tree.RemoveFile(f);
                AfterChange(!permanent);
                screen.Toast(permanent ? "Deleted " + Fmt.Size(f.Size) : "Moved " + Fmt.Size(f.Size) + " to the Recycle Bin — empty it to free the space");
            }
        }

        /// <summary>After deleting: refresh free space, the Recycle Bin size and every open view.</summary>
        void AfterChange(bool recycleChanged)
        {
            foreach (var s in scans.Values)
            {
                try { var di = new DriveInfo(s.Drive); s.FreeBytes = di.TotalFreeSpace; s.TotalBytes = di.TotalSize; } catch { }
                if (recycleChanged)
                {
                    var rb = s.Root.Child("$Recycle.Bin");
                    try
                    {
                        if (rb != null) Tree.Replace(rb, new Scanner().Scan(rb.FullPath));
                        else if (Directory.Exists(Path.Combine(s.Drive, "$Recycle.Bin")))
                        {
                            var fresh = new Scanner().Scan(Path.Combine(s.Drive, "$Recycle.Bin"));
                            fresh.Name = "$Recycle.Bin";
                            fresh.Parent = s.Root;
                            if (s.Root.Children == null) s.Root.Children = new List<DirNode>();
                            s.Root.Children.Add(fresh);
                            for (var x = s.Root; x != null; x = x.Parent) { x.Size += fresh.Size; x.TotalFiles += fresh.TotalFiles; }
                        }
                    }
                    catch { }
                }
            }
            Reanalyze();
            UpdateStatus();
            screen.RefreshAll();
        }

        void EmptyRecycleBin()
        {
            try { Native.SHEmptyRecycleBinW(Handle, null, 0); } catch (Exception ex) { ShowError(ex.Message); }
            AfterChange(true);
        }

        void RestartAsAdmin()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = true, Verb = "runas" });
                Close();
            }
            catch { /* user said no */ }
        }

        // ------------------------------------------------------------------ uninstall
        void Uninstall(InstalledProgram p)
        {
            if (watching != null)
            {
                MessageBox.Show(this, "Still waiting for the uninstaller of " + watching.Name + ". Finish that one first (or click “Stop waiting”).", "SpaceSweep");
                return;
            }
            if (!p.CanUninstall)
            {
                if (MessageBox.Show(this, p.Name + " didn't register an uninstaller.\n\nOpen Windows Settings > Apps instead?", "SpaceSweep", MessageBoxButtons.YesNo) == DialogResult.Yes)
                    Launch("ms-settings:appsfeatures", "");
                return;
            }
            string data = p.DataBytes > 0 ? "\n\nSpaceSweep also found " + Fmt.Size(p.DataBytes) + " of data it keeps outside its folder. Uninstallers usually leave that behind — you'll get a list afterwards." : "";
            if (MessageBox.Show(this, "Uninstall " + p.Name + "?\n\nThe program's own uninstaller will open. Follow its steps." + data,
                "SpaceSweep", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Process proc;
            try { proc = ProgramCatalog.StartUninstall(p); }
            catch (Exception ex) { ShowError("Couldn't start the uninstaller:\n\n" + ex.Message); return; }
            if (proc == null) return;
            watching = p;
            watchStart = DateTime.Now;
            screen.BannerText = "Waiting for the uninstaller of " + p.Name + " to finish…";
            screen.BannerButtons.Clear();
            screen.BannerButtons.Add(new RowButton { Text = "Stop waiting", Click = StopWatching });
            screen.Invalidate();
            watchTimer.Start();
        }

        void StopWatching()
        {
            watchTimer.Stop();
            watching = null;
            screen.BannerText = null;
            screen.BannerButtons.Clear();
            screen.Invalidate();
        }

        void CheckUninstall()
        {
            var p = watching;
            if (p == null) { watchTimer.Stop(); return; }
            if (ProgramCatalog.StillInstalled(p))
            {
                if ((DateTime.Now - watchStart).TotalMinutes > 60) StopWatching();
                return;
            }
            StopWatching();
            OnUninstalled(p);
        }

        void OnUninstalled(InstalledProgram p)
        {
            var paths = new List<string>();
            if (p.InstallLocation.Length > 0) paths.Add(p.InstallLocation);
            paths.AddRange(p.DataFolders);
            programs.Remove(p);
            screen.Busy = true;
            screen.BusyTitle = "Checking what " + p.Name + " left behind…";
            screen.BusyLine1 = "";
            screen.BusyLine2 = "";
            screen.BusyProgress = 0;
            var nodes = paths.Select(x => Analysis.FindAnywhere(scans.Values, x)).ToList();
            Task.Factory.StartNew(() =>
            {
                var fresh = new List<KeyValuePair<DirNode, DirNode>>();
                for (int i = 0; i < paths.Count; i++)
                {
                    var old = nodes[i];
                    if (old == null) continue;
                    DirNode f = Directory.Exists(paths[i]) ? new Scanner().Scan(paths[i]) : null;
                    fresh.Add(new KeyValuePair<DirNode, DirNode>(old, f));
                }
                return fresh;
            }).ContinueWith(t =>
            {
                screen.Busy = false;
                if (!t.IsFaulted)
                    foreach (var kv in t.Result)
                    {
                        if (kv.Value == null) Tree.Remove(kv.Key);
                        else if (kv.Key.Parent != null) Tree.Replace(kv.Key, kv.Value);
                    }
                AfterChange(false);
                var still = paths.Where(Directory.Exists).ToList();
                NavigateTo(() => BuildLeftBehind(p, still));
                screen.Toast(p.Name + " was uninstalled");
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        // ------------------------------------------------------------------ misc
        void ShowError(string msg)
        {
            Log("ERROR: " + msg);
            if (shotDir != null) return;
            MessageBox.Show(this, msg, "SpaceSweep", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        void Log(string s)
        {
            log.AppendLine(s);
        }

        // ------------------------------------------------------------------ self-test (used by the GitHub build)
        void Shot(string name)
        {
            try
            {
                screen.SettleScroll();
                using (var bmp = screen.Snapshot()) bmp.Save(Path.Combine(shotDir, name), System.Drawing.Imaging.ImageFormat.Png);
                Log("shot " + name + ": " + (screen.Current != null ? screen.Current.Title + " (" + screen.Current.Rows.Count + " rows)" : "-"));
            }
            catch (Exception ex) { Log("SHOT FAILED " + name + ": " + ex); }
        }

        void Step(string what, Action a)
        {
            try { a(); }
            catch (Exception ex) { Log("STEP FAILED " + what + ": " + ex); }
        }

        void RunShots()
        {
            Directory.CreateDirectory(shotDir);
            var a = Cur;
            Step("home", () => Shot("01-home.png"));
            Step("home-programs", () =>
            {
                int idx = screen.Current.Rows.FindIndex(r => r.Tag is InstalledProgram);
                if (idx >= 0) screen.SelectRow(Math.Min(screen.Current.Rows.Count - 1, idx + 6));
                Shot("02-home-programs.png");
                screen.SelectRow(0);
            });
            Step("your-files", () => { OpenCategory(Cat.User); Shot("03-your-files.png"); screen.Back(); });
            Step("leftovers", () =>
            {
                OpenCategory(Cat.Leftovers);
                Shot("04-leftovers.png");
                var first = screen.Current.Rows.FirstOrDefault(r => r.Tag is DirNode);
                if (first != null)
                {
                    first.Open();
                    Shot("05-folder.png");
                    var sub = screen.Current.Rows.FirstOrDefault(r => r.Tag is DirNode);
                    if (sub != null) { sub.Open(); Shot("06-subfolder.png"); screen.Back(); }
                    screen.Back();
                }
                screen.Back();
            });
            Step("program", () =>
            {
                var p = programs.FirstOrDefault(x => x.DataBytes > 0) ?? programs.FirstOrDefault();
                if (p != null) { NavigateTo(() => BuildProgram(p)); Shot("07-program.png"); screen.Back(); }
            });
            Step("files", () => { NavigateTo(BuildLargestFiles); Shot("08-largest-files.png"); screen.Back(); });
            Step("windows", () => { OpenCategory(Cat.Windows); Shot("09-windows.png"); screen.Back(); });
            Step("apps", () => { OpenCategory(Cat.Apps); Shot("10-applications.png"); screen.Back(); });
            Step("banner", () =>
            {
                screen.BannerText = "Waiting for the uninstaller of Example App to finish…";
                screen.BannerButtons.Add(new RowButton { Text = "Stop waiting" });
                screen.Toast("Moved 1.20 GB to the Recycle Bin — empty it to free the space");
                Shot("11-banner-toast.png");
                screen.BannerText = null;
                screen.BannerButtons.Clear();
            });
            Step("helpers", () =>
            {
                Log("ProtectedReason(C:\\Windows\\System32) = " + ProtectedReason(@"C:\Windows\System32"));
                Log("ProtectedReason(C:\\Users) = " + ProtectedReason(@"C:\Users"));
                Log("ProtectedReason(Documents\\X) = " + ProtectedReason(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "X")));
                Log("Split(\"C:\\Program Files\\A B\\unins000.exe\" /S) = " + string.Join(" | ", ProgramCatalog.SplitCommand("\"C:\\Program Files\\A B\\unins000.exe\" /S")));
                Log("Split(MsiExec.exe /I{123}) = " + string.Join(" | ", ProgramCatalog.SplitCommand("MsiExec.exe /I{123}")));
                Log("Size(14.17GB) = " + Fmt.Size(15215000000L) + "; Size(366MB) = " + Fmt.Size(383900000L));
            });

            Log("");
            Log("CATEGORIES on " + a.Drive.Drive);
            for (int i = 0; i < a.CatBytes.Length; i++) Log("  " + Analysis.CatNames[i] + ": " + Fmt.Size(a.CatBytes[i]));
            Log("  Free: " + Fmt.Size(a.Drive.FreeBytes) + "  Total: " + Fmt.Size(a.Drive.TotalBytes) + "  Unaccounted: " + Fmt.Size(a.Unaccounted));
            Log("");
            Log("PROGRAMS (" + programs.Count + "), top 30:");
            foreach (var p in programs.Take(30))
                Log(string.Format("  {0,-55} {1,10} measured={2} data={3} [{4}]", p.Name, Fmt.Size(p.TotalBytes), p.SizeMeasured, Fmt.Size(p.DataBytes),
                    string.Join("; ", p.DataFolders.Take(4))));
            Log("");
            Log("LEFTOVERS (" + a.Leftovers.Count + "):");
            foreach (var l in a.Leftovers.Take(40)) Log("  " + Fmt.Size(l.Node.Size).PadLeft(10) + "  " + l.Where + "  " + l.Node.FullPath);
            FinishShots(true);
        }

        void FinishShots(bool ok)
        {
            Log(ok ? "SELFTEST OK" : "SELFTEST FAILED");
            try
            {
                Directory.CreateDirectory(shotDir);
                File.WriteAllText(Path.Combine(shotDir, "log.txt"), log.ToString());
            }
            catch { }
            BeginInvoke(new Action(Close));
        }

        public void LogUnhandled(Exception ex)
        {
            Log("UNHANDLED: " + ex);
            if (shotDir != null)
            {
                try { File.WriteAllText(Path.Combine(shotDir, "log.txt"), log.ToString()); } catch { }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (scanner != null) scanner.Cancel = true;
            base.OnFormClosing(e);
        }
    }
}
