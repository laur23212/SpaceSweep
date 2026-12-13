using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SpaceSweep
{
    public sealed partial class MainForm : Form
    {
        // Icon-font glyphs (Segoe MDL2 Assets / Segoe Fluent Icons)
        const string GFolderOpen = "\uE838", GFolder = "\uE8B7", GDelete = "\uE74D", GRefresh = "\uE72C",
                     GAdmin = "\uE7EF", GFile = "\uE8A5", GApps = "\uE71D", GDownload = "\uE896",
                     GClock = "\uE823", GDrive = "\uEDA2", GSystem = "\uE770", GWarn = "\uE7BA",
                     GHome = "\uE80F", GUser = "\uE77B", GSettings = "\uE713", GBroom = "\uE7BA", GPie = "\uEB05";

        static readonly Color[] Palette = {
            Color.FromArgb(76, 201, 240), Color.FromArgb(255, 181, 71), Color.FromArgb(139, 124, 255),
            Color.FromArgb(62, 230, 181), Color.FromArgb(244, 114, 182), Color.FromArgb(255, 107, 107),
            Color.FromArgb(190, 214, 90)
        };
        static readonly Color Grey = Color.FromArgb(104, 114, 130);
        static readonly Color Danger = Color.FromArgb(255, 107, 107);
        static readonly string[] CatGlyphs = { "\uE71D", "\uE77B", "\uE713", "\uE7BA", "\uE770", "\uE74D", "\uE8B7" };

        readonly StorageScreen screen;
        readonly string shotDir;
        readonly StringBuilder log = new StringBuilder();

        List<InstalledProgram> programs;
        readonly Dictionary<string, ScanResult> scans = new Dictionary<string, ScanResult>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Analysis> analyses = new Dictionary<string, Analysis>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> drives = new List<string>();        // every fixed drive, system drive first
        readonly string systemDrive;
        Dictionary<string, Scanner> running;                      // scans in progress
        readonly Dictionary<string, long> runningUsed = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        readonly Timer progressTimer = new Timer();
        readonly Timer watchTimer = new Timer();
        InstalledProgram watching;
        DateTime watchStart;
        bool iconsLoaded;
        bool scanningShotTaken;

        public MainForm(string shotDir)
        {
            this.shotDir = shotDir;
            Text = "SpaceSweep";
            BackColor = Theme.Bg;
            float scale;
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;
            ClientSize = new Size((int)(1280 * scale), (int)(840 * scale));
            MinimumSize = new Size((int)(940 * scale), (int)(580 * scale));
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            screen = new StorageScreen { Dock = DockStyle.Fill };
            Controls.Add(screen);

            progressTimer.Interval = 150;
            progressTimer.Tick += (o, e) => UpdateProgress();
            watchTimer.Interval = 2000;
            watchTimer.Tick += (o, e) => CheckUninstall();

            string sys = Path.GetPathRoot(Environment.SystemDirectory);
            systemDrive = string.IsNullOrEmpty(sys) ? @"C:\" : sys;

            screen.SideButtons.Add(new RowButton { Glyph = GRefresh, Text = "Rescan", Tip = "Scan again (this drive, or all drives from Overview)", Click = Rescan });
            if (!Native.IsAdmin())
                screen.SideButtons.Add(new RowButton { Glyph = GAdmin, Text = "Run as admin", Primary = true, Tip = "Restart with administrator rights so protected folders can be measured too", Click = RestartAsAdmin });

            if (shotDir != null) Log("SpaceSweep self-test " + DateTime.Now.ToString("u"));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            screen.Focus();
            FindDrives();
            BuildNav();
            StartupUpdateWork();
            StartScan(drives, null);
        }

        void FindDrives()
        {
            drives.Clear();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.IsReady && d.DriveType == DriveType.Fixed) drives.Add(d.Name);
                }
                catch { }
            }
            if (!drives.Contains(systemDrive, StringComparer.OrdinalIgnoreCase)) drives.Insert(0, systemDrive);
            drives.Sort((a, b) =>
            {
                bool sa = a.Equals(systemDrive, StringComparison.OrdinalIgnoreCase), sb = b.Equals(systemDrive, StringComparison.OrdinalIgnoreCase);
                if (sa != sb) return sa ? -1 : 1;
                return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            });
        }

        static string Letter(string drive) { return drive.TrimEnd('\\'); }

        string DriveName(string drive)
        {
            string label = "";
            ScanResult r;
            if (scans.TryGetValue(drive, out r)) label = r.VolumeLabel;
            else try { label = new DriveInfo(drive).VolumeLabel; } catch { }
            if (string.IsNullOrEmpty(label)) label = drive.Equals(systemDrive, StringComparison.OrdinalIgnoreCase) ? "Windows" : "Local Disk";
            return label + " (" + Letter(drive) + ")";
        }

        static string DriveOf(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length < 2 || path[1] != ':') return null;
            return char.ToUpperInvariant(path[0]) + @":\";
        }

        // ------------------------------------------------------------------ sidebar
        void BuildNav()
        {
            var nav = new List<NavItem>();
            nav.Add(new NavItem { Key = "overview", Glyph = GHome, Text = "Overview", Click = ShowOverview });
            nav.Add(new NavItem { Text = "Drives" });
            foreach (var d in drives)
            {
                string drive = d;
                var item = new NavItem { Key = "drive:" + drive, Glyph = GDrive, Text = DriveName(drive), Click = () => OpenDrive(drive, false) };
                ScanResult r;
                if (scans.TryGetValue(drive, out r))
                {
                    item.Sub = Fmt.Size(r.FreeBytes) + " free of " + Fmt.Size(r.TotalBytes);
                    item.Fraction = r.TotalBytes > 0 ? (double)r.UsedBytes / r.TotalBytes : 0;
                }
                else item.Sub = running != null && running.ContainsKey(drive) ? "Scanning…" : "Not scanned";
                nav.Add(item);
            }
            nav.Add(new NavItem { Text = "Clean up" });
            nav.Add(new NavItem { Key = "programs", Glyph = GApps, Text = "Programs", Sub = programs != null ? programs.Count + " installed" : null, Click = () => ShowRootView(BuildPrograms, "programs") });
            long left = analyses.Values.Sum(a => a.LeftoverBytes);
            nav.Add(new NavItem { Key = "leftovers", Glyph = GBroom, Text = "Leftovers", Sub = analyses.Count > 0 ? Fmt.Size(left) + " to check" : null, Click = () => ShowRootView(BuildLeftovers, "leftovers") });
            nav.Add(new NavItem { Key = "files", Glyph = GFile, Text = "Largest files", Click = () => ShowRootView(BuildLargestFiles, "files") });
            nav.Add(new NavItem { Key = "running", Glyph = GTask, Text = "Running programs", Sub = "Find and end a program", Click = () => ShowRootView(BuildRunning, "running", true) });
            nav.Add(new NavItem { Text = "App" });
            nav.Add(new NavItem
            {
                Key = "settings", Glyph = GGear, Text = "Settings",
                Sub = available != null ? "Update " + available.Version + " available" : "Updates and install",
                Click = () => ShowRootView(BuildSettings, "settings", true)
            });
            screen.Nav = nav;
            screen.Invalidate();
        }

        void ShowRootView(Func<ViewModel> builder, string key)
        {
            ShowRootView(builder, key, false);
        }

        void ShowRootView(Func<ViewModel> builder, string key, bool worksWithoutScan)
        {
            if (screen.Busy || (analyses.Count == 0 && !worksWithoutScan)) return;
            var vm = builder();
            vm.Rebuild = builder;
            vm.NavKey = key;
            screen.ShowRoot(vm);
            UpdateStatus();
        }

        void ShowOverview()
        {
            ShowRootView(BuildOverview, "overview");
        }

        void OpenDrive(string drive, bool fromOverview)
        {
            if (screen.Busy) return;
            if (!analyses.ContainsKey(drive)) { StartScan(new List<string> { drive }, drive); return; }
            Func<ViewModel> b = () => BuildDrive(drive);
            var vm = b();
            vm.Rebuild = b;
            vm.NavKey = "drive:" + drive;
            if (fromOverview) screen.Navigate(vm); else screen.ShowRoot(vm);
            UpdateStatus();
        }

        void Rescan()
        {
            if (screen.Busy) return;
            string key = screen.Current != null ? screen.Current.NavKey : null;
            if (key == "running" || key == "settings") { screen.RefreshAll(); return; }
            if (key != null && key.StartsWith("drive:")) StartScan(new List<string> { key.Substring(6) }, key.Substring(6));
            else StartScan(drives, null);
        }

        // ------------------------------------------------------------------ scanning
        /// <summary>Scans the given drives at the same time; each drive gets its own result.</summary>
        void StartScan(List<string> list, string showAfter)
        {
            var targets = list.ToList();
            running = new Dictionary<string, Scanner>(StringComparer.OrdinalIgnoreCase);
            runningUsed.Clear();
            foreach (var d in targets)
            {
                running[d] = new Scanner();
                long used = 0;
                try { var di = new DriveInfo(d); used = di.TotalSize - di.TotalFreeSpace; } catch { }
                runningUsed[d] = used;
            }
            var mine = running;
            screen.Busy = true;
            screen.BusyTitle = targets.Count == 1 ? "Scanning " + DriveName(targets[0]) : "Scanning " + targets.Count + " drives";
            screen.BusyLine1 = "Starting";
            screen.BusyLine2 = "The first scan of a big drive can take a few minutes.";
            screen.BusyDetails = new List<string>();
            screen.BusyProgress = 0;
            screen.BusyCancel = () => { foreach (var sc in mine.Values) sc.Cancel = true; screen.BusyTitle = "Stopping…"; };
            BuildNav();
            progressTimer.Start();
            bool needPrograms = programs == null;

            var loadPrograms = Task.Factory.StartNew(() => needPrograms ? ProgramCatalog.Load() : null);
            var tasks = targets.Select(d => Task.Factory.StartNew(() => mine[d].ScanDrive(d), TaskCreationOptions.LongRunning)).ToArray();
            var all = new List<Task>(tasks);
            all.Add(loadPrograms);
            Task.Factory.ContinueWhenAll(all.ToArray(), done =>
            {
                progressTimer.Stop();
                screen.Busy = false;
                screen.BusyCancel = null;
                running = null;
                if (loadPrograms.Status == TaskStatus.RanToCompletion && loadPrograms.Result != null) programs = loadPrograms.Result;
                bool cancelled = mine.Values.Any(x => x.Cancel);
                for (int i = 0; i < targets.Count; i++)
                {
                    var t = tasks[i];
                    if (t.IsFaulted)
                    {
                        var ex = t.Exception.GetBaseException();
                        Log("SCAN ERROR " + targets[i] + ": " + ex);
                        ShowError("Scanning " + targets[i] + " failed:\n\n" + ex.Message);
                        continue;
                    }
                    if (cancelled) continue;
                    var res = t.Result;
                    scans[targets[i]] = res;
                    Log(string.Format("Scanned {0}: {1} files, {2} in {3:0.0}s, {4} unreadable folders",
                        targets[i], res.Files, Fmt.Size(res.Root.Size), res.Elapsed.TotalSeconds, res.DeniedFolders));
                }
                Reanalyze();
                BuildNav();
                if (analyses.Count == 0) { ShowNothing(cancelled); return; }
                if (showAfter != null && analyses.ContainsKey(showAfter)) OpenDrive(showAfter, false);
                else ShowOverview();
                if (shotDir != null)
                {
                    foreach (var p in programs) { try { p.Icon = ProgramCatalog.LoadIcon(p); } catch { } }
                    iconsLoaded = true;
                    screen.RefreshAll();
                    RunShots();
                }
                else if (!iconsLoaded) LoadIconsAsync();
            }, System.Threading.CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void UpdateProgress()
        {
            var mine = running;
            if (mine == null || !screen.Busy) return;
            long bytes = 0, used = 0, files = 0;
            var details = new List<string>();
            string current = "";
            foreach (var kv in mine)
            {
                long b = System.Threading.Interlocked.Read(ref kv.Value.BytesScanned);
                long f = System.Threading.Interlocked.Read(ref kv.Value.FilesScanned);
                long u = runningUsed[kv.Key];
                bytes += b; files += f; used += u;
                details.Add(Letter(kv.Key) + "   " + Fmt.Count(f) + " files  ·  " + Fmt.Size(b) + (u > 0 ? " of about " + Fmt.Size(u) : ""));
                string cp = kv.Value.CurrentPath;
                if (!string.IsNullOrEmpty(cp)) current = cp;
            }
            screen.BusyProgress = used > 0 ? Math.Min(0.99, (double)bytes / used) : 0;
            screen.BusyLine1 = Fmt.Count(files) + " files found";
            screen.BusyDetails = details;
            screen.BusyLine2 = current;
            if (shotDir != null && !scanningShotTaken && screen.BusyProgress > 0.15)
            {
                scanningShotTaken = true;
                Directory.CreateDirectory(shotDir);
                Shot("00-scanning.png");
            }
        }

        void ShowNothing(bool cancelled)
        {
            var vm = new ViewModel { Title = "Overview", NavKey = "overview", Subtitle = cancelled ? "The scan was cancelled." : "No drives could be scanned." };
            vm.Rows.Add(new Row { Text = "Scan all drives", IconGlyph = GRefresh, Marker = Theme.Accent, Open = () => StartScan(drives, null) });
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

        void UpdateStatus()
        {
            var r = scans.Values.ToList();
            if (r.Count == 0) { screen.StatusText = ""; return; }
            long files = r.Sum(x => x.Files), denied = r.Sum(x => x.DeniedFolders);
            double secs = r.Max(x => x.Elapsed.TotalSeconds);
            string st = "Scanned " + Fmt.Count(files) + " files on " + r.Count + (r.Count == 1 ? " drive" : " drives") + " in " + Math.Max(1, (int)secs) + " s";
            if (denied > 0)
                st += "  ·  " + Fmt.Count(denied) + " protected folders skipped" + (Native.IsAdmin() ? "" : " (run as admin to include)");
            screen.StatusText = st;
        }

        Analysis Of(string drive) { Analysis a; return drive != null && analyses.TryGetValue(drive, out a) ? a : null; }

        // ------------------------------------------------------------------ views
        List<Segment> CategorySegments(Analysis a)
        {
            var l = new List<Segment>();
            for (int i = 0; i < a.CatBytes.Length; i++)
                l.Add(new Segment { Label = Analysis.CatNames[i], Bytes = a.CatBytes[i], Color = Analysis.CatColors[i] });
            return l;
        }

        Row DriveCard(string drive)
        {
            var a = Of(drive);
            string d = drive;
            if (a == null)
                return new Row
                {
                    Kind = RowKind.Drive, Text = DriveName(drive), SubText = "Not scanned yet — open it to scan", RingText = "?",
                    Open = () => OpenDrive(d, true)
                };
            var r = a.Drive;
            int pct = r.TotalBytes > 0 ? (int)Math.Round(100.0 * r.UsedBytes / r.TotalBytes) : 0;
            return new Row
            {
                Kind = RowKind.Drive,
                Text = DriveName(drive),
                SubText = Fmt.Size(r.UsedBytes) + " used  ·  " + Fmt.Size(r.FreeBytes) + " free  ·  " + Fmt.Count(r.Files) + " files",
                SizeText = Fmt.Size(r.TotalBytes),
                RingText = pct + "%",
                Segments = CategorySegments(a),
                SegTotal = r.TotalBytes,
                Open = () => OpenDrive(d, true),
                Tag = drive
            };
        }

        ViewModel BuildOverview()
        {
            var vm = new ViewModel { Title = "Overview" };
            long used = 0, total = 0;
            foreach (var a in analyses.Values) { used += a.Drive.UsedBytes; total += a.Drive.TotalBytes; }
            vm.Subtitle = drives.Count + (drives.Count == 1 ? " drive" : " drives") + "  ·  " + Fmt.Size(used) + " used of " + Fmt.Size(total) + "  ·  open a drive to see what's on it";
            foreach (var d in drives) vm.Rows.Add(DriveCard(d));

            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "Worth a look" });
            long left = analyses.Values.Sum(a => a.LeftoverBytes);
            int leftCount = analyses.Values.Sum(a => a.Leftovers.Count);
            vm.Rows.Add(new Row
            {
                Text = "Possible leftovers", SubText = "Folders no installed program seems to own — often left by programs you removed",
                IconGlyph = GBroom, Marker = Analysis.CatColors[3], SizeText = Fmt.Size(left),
                Badge = leftCount + (leftCount == 1 ? " folder" : " folders"),
                Open = () => NavigateTo(BuildLeftovers, "leftovers")
            });
            long filesTotal = analyses.Values.Sum(a => Analysis.LargestFiles(a.Drive.Root, 50).Sum(f => f.Size));
            vm.Rows.Add(new Row
            {
                Text = "Largest files", SubText = "The biggest single files on each drive",
                IconGlyph = GFile, Marker = Palette[1], SizeText = Fmt.Size(filesTotal), Open = () => NavigateTo(BuildLargestFiles, "files")
            });
            var sys = Of(systemDrive);
            if (sys != null) AddTempAndDownloads(vm, sys);
            long recycle = analyses.Values.Sum(a => a.RecycleNode != null ? a.RecycleNode.Size : 0);
            if (recycle >= 1024L * 1024)
                vm.Rows.Add(new Row
                {
                    Text = "Recycle Bin", SubText = "Deleted files still use space until the Recycle Bin is emptied",
                    IconGlyph = GDelete, Marker = Analysis.CatColors[5], SizeText = Fmt.Size(recycle), Open = EmptyRecycleBin,
                    Buttons = { new RowButton { Glyph = GDelete, Text = "Empty", Primary = true, Danger = true, Tip = "Empty the Recycle Bin on all drives", Click = EmptyRecycleBin } }
                });

            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "Programs  ·  largest first  ·  size includes the data they keep", SizeText = programs.Count + " programs" });
            foreach (var p in programs) vm.Rows.Add(ProgramRow(p));
            if (programs.Count == 0) vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "No installed programs were found in the registry." });
            return vm;
        }

        void AddTempAndDownloads(ViewModel vm, Analysis a)
        {
            if (a.TempNode != null && a.TempNode.Size > 0)
            {
                var t = a.TempNode;
                vm.Rows.Add(new Row
                {
                    Text = "Temporary files", SubText = "Your Temp folder. Close programs before deleting things here.",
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
        }

        ViewModel BuildDrive(string drive)
        {
            var a = Of(drive);
            var d = a.Drive;
            var vm = new ViewModel { Title = DriveName(drive) };
            vm.Subtitle = Fmt.Size(d.UsedBytes) + " used  ·  " + Fmt.Size(d.FreeBytes) + " free  ·  " + Fmt.Count(d.Files) + " files";
            vm.Bar = CategorySegments(a);
            vm.BarTotal = d.TotalBytes;
            vm.BarRightText = Fmt.Size(d.TotalBytes);

            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "What's on this drive" });
            for (int i = 0; i < a.CatBytes.Length; i++)
            {
                var cat = (Cat)i;
                if (a.CatBytes[i] <= 0 && cat != Cat.Apps) continue;
                if (cat == Cat.Recycle && a.CatBytes[i] < 1024L * 1024) continue;
                var row = new Row
                {
                    Text = Analysis.CatNames[i], SizeText = Fmt.Size(a.CatBytes[i]), Marker = Analysis.CatColors[i], IconGlyph = CatGlyphs[i],
                    Fraction = d.TotalBytes > 0 ? (double)a.CatBytes[i] / d.TotalBytes : -1
                };
                row.Open = () => OpenCategory(drive, cat);
                if (cat == Cat.Leftovers) row.Badge = a.Leftovers.Count + (a.Leftovers.Count == 1 ? " folder" : " folders");
                if (cat == Cat.Recycle)
                    row.Buttons.Add(new RowButton { Glyph = GDelete, Text = "Empty", Primary = true, Danger = true, Tip = "Empty the Recycle Bin", Click = EmptyRecycleBin });
                vm.Rows.Add(row);
            }
            vm.Rows.Add(new Row { Text = "Free space", SizeText = Fmt.Size(d.FreeBytes), Marker = Color.FromArgb(120, 130, 146), IconGlyph = GDrive, Fraction = d.TotalBytes > 0 ? (double)d.FreeBytes / d.TotalBytes : -1 });

            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "Worth a look" });
            var files = Analysis.LargestFiles(d.Root, 50);
            vm.Rows.Add(new Row
            {
                Text = "Largest files", SubText = "The 50 biggest single files on " + Letter(drive),
                IconGlyph = GFile, Marker = Palette[1], SizeText = Fmt.Size(files.Sum(f => f.Size)), Open = () => NavigateTo(() => BuildFilesOf(drive), null)
            });
            vm.Rows.Add(new Row
            {
                Text = "Browse the whole drive", SubText = "Every folder on " + Letter(drive) + ", biggest first. Double-click to go deeper.",
                IconGlyph = GFolderOpen, Marker = Palette[0], SizeText = Fmt.Size(d.Root.Size), Open = () => OpenFolder(d.Root)
            });
            if (drive.Equals(systemDrive, StringComparison.OrdinalIgnoreCase)) AddTempAndDownloads(vm, a);

            var here = ProgramsOn(drive);
            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "Programs installed on " + Letter(drive), SizeText = here.Count + " programs" });
            foreach (var p in here) vm.Rows.Add(ProgramRow(p));
            if (here.Count == 0) vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "No registered programs are installed on this drive." });
            return vm;
        }

        List<InstalledProgram> ProgramsOn(string drive)
        {
            bool isSys = drive.Equals(systemDrive, StringComparison.OrdinalIgnoreCase);
            return programs.Where(p =>
            {
                var pd = DriveOf(p.InstallLocation);
                return pd == null ? isSys : pd.Equals(drive, StringComparison.OrdinalIgnoreCase);
            }).ToList();
        }

        void NavigateTo(Func<ViewModel> builder, string navKey)
        {
            var vm = builder();
            vm.Rebuild = builder;
            if (navKey != null) vm.NavKey = navKey;
            screen.Navigate(vm);
        }

        void NavigateTo(Func<ViewModel> builder)
        {
            NavigateTo(builder, null);
        }

        void OpenCategory(string drive, Cat cat)
        {
            switch (cat)
            {
                case Cat.Apps: NavigateTo(() => BuildProgramsOn(drive)); break;
                case Cat.User: NavigateTo(() => BuildNodeList("Your files", DriveName(drive) + "  ·  everything in your user folders except app data", Of(drive).UserNodes)); break;
                case Cat.AppData: NavigateTo(() => BuildNodeList("App data & settings", DriveName(drive) + "  ·  what programs store in AppData and ProgramData", Of(drive).AppDataNodes)); break;
                case Cat.Leftovers: NavigateTo(() => BuildLeftoversOn(drive)); break;
                case Cat.Windows: NavigateTo(() => BuildWindows(drive)); break;
                case Cat.Recycle: NavigateTo(() => BuildRecycle(drive)); break;
                case Cat.Other: NavigateTo(() => BuildNodeList("Other", DriveName(drive) + "  ·  folders that are not programs, user files or Windows", Of(drive).OtherNodes)); break;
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
            var pd = DriveOf(p.InstallLocation);
            if (pd != null && !pd.Equals(systemDrive, StringComparison.OrdinalIgnoreCase)) sub.Add("on " + Letter(pd));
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

        ViewModel ProgramList(string title, string subtitle, List<InstalledProgram> list)
        {
            var vm = new ViewModel { Title = title, Subtitle = subtitle };
            long total = list.Sum(p => p.TotalBytes);
            vm.Bar = TopSegments(list.Select(p => new KeyValuePair<string, long>(p.Name, p.TotalBytes)), total);
            vm.BarTotal = Math.Max(1, total);
            vm.BarRightText = Fmt.Size(total);
            foreach (var p in list) vm.Rows.Add(ProgramRow(p));
            if (list.Count == 0) vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "No programs here." });
            return vm;
        }

        ViewModel BuildPrograms()
        {
            return ProgramList("Programs", programs.Count + " installed programs on all drives  ·  sizes include the data each one keeps in AppData, ProgramData and Documents", programs);
        }

        ViewModel BuildProgramsOn(string drive)
        {
            var l = ProgramsOn(drive);
            return ProgramList("Programs on " + Letter(drive), DriveName(drive) + "  ·  " + l.Count + " programs, largest first", l);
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

            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "Program files", SizeText = Fmt.Size(p.InstallBytes) });
            var inst = Analysis.FindAnywhere(scans.Values, p.InstallLocation);
            if (inst != null) vm.Rows.Add(FolderRow(inst, p.TotalBytes, inst.FullPath, Analysis.CatColors[0]));
            else if (p.InstallLocation.Length > 0)
                vm.Rows.Add(new Row { Text = p.InstallLocation, SubText = "This drive hasn't been scanned — size is Windows' estimate", SizeText = Fmt.Size(p.InstallBytes), IconGlyph = GFolder, Marker = Analysis.CatColors[0], Buttons = { OpenButton(p.InstallLocation) } });
            else
                vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Windows doesn't say where this program is installed. The size shown is Windows' own estimate." });

            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "Data it keeps outside its folder (downloads, caches, assets, settings)", SizeText = Fmt.Size(p.DataBytes) });
            int n = 0;
            foreach (var path in p.DataFolders)
            {
                var node = Analysis.FindAnywhere(scans.Values, path);
                if (node == null) continue;
                vm.Rows.Add(FolderRow(node, p.TotalBytes, node.FullPath, Analysis.CatColors[2]));
                n++;
            }
            if (n == 0) vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "No separate data folders found for this program." });
            else vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Matched by folder name. Open a folder and check it before deleting." });

            if (p.SharedFolders.Count > 0)
            {
                vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "Company folders — not counted, other " + (p.Publisher.Length > 0 ? p.Publisher + " " : "") + "programs may use them", SizeText = Fmt.Size(p.SharedBytes) });
                foreach (var path in p.SharedFolders)
                {
                    var node = Analysis.FindAnywhere(scans.Values, path);
                    if (node != null) vm.Rows.Add(FolderRow(node, 0, node.FullPath, Grey));
                }
                var others = programs.Where(o => o != p && o.SharedFolders.Intersect(p.SharedFolders, StringComparer.OrdinalIgnoreCase).Any()).Select(o => o.Name).ToList();
                vm.Rows.Add(new Row { Kind = RowKind.Note, Text = others.Count > 0 ? "Other programs from the same company: " + string.Join(", ", others) : "Named after the company, not this program, so its size isn't added to the program." });
            }

            if (installed)
            {
                AddCleanRows(vm, p);
                vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "Remove" });
                vm.Rows.Add(new Row
                {
                    Text = "Uninstall " + p.Name,
                    SubText = "Runs the program's own uninstaller. When it finishes, you'll see what it left behind.",
                    IconGlyph = GDelete, Marker = Danger,
                    Open = () => Uninstall(p),
                    Buttons = { new RowButton { Glyph = GDelete, Text = "Uninstall", Primary = true, Danger = true, Click = () => Uninstall(p) } }
                });
                vm.Rows.Add(new Row
                {
                    Text = "Force remove",
                    SubText = "If the uninstaller is broken or missing: ends the program and removes its folders, services, shortcuts and Windows entry",
                    IconGlyph = GStop, Marker = Danger,
                    Open = () => ShowForceRemove(p),
                    Buttons = { new RowButton { Glyph = GStop, Text = "Force remove", Danger = true, Click = () => ShowForceRemove(p) } }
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

        List<Crumb> CrumbsFor(string path)
        {
            var list = new List<Crumb>();
            string root = DriveOf(path);
            if (root == null) return null;
            string acc = root;
            list.Add(new Crumb { Text = Letter(root), Click = () => NavigateTo(() => BuildFolder(root)) });
            foreach (var part in path.Substring(root.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                acc = DirNode.Join(acc, part);
                string target = acc;
                list.Add(new Crumb { Text = part, Click = () => NavigateTo(() => BuildFolder(target)) });
            }
            return list;
        }

        ViewModel BuildFolder(string path)
        {
            var n = Analysis.FindAnywhere(scans.Values, path);
            var vm = new ViewModel { Title = Path.GetFileName(path.TrimEnd('\\')) };
            if (string.IsNullOrEmpty(vm.Title)) vm.Title = DriveName(DriveOf(path) ?? path);
            vm.Crumbs = CrumbsFor(path);
            if (n == null)
            {
                vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "This folder no longer exists." });
                return vm;
            }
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
                vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Some contents couldn't be read." + (Native.IsAdmin() ? "" : " Use “Run as admin” (bottom left) to include them.") });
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

        ViewModel BuildNodeList(string title, string subtitle, List<DirNode> nodes)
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

        void AddLeftoverRows(ViewModel vm, Analysis a, long total, Dictionary<string, Color> colorOf)
        {
            foreach (var l in a.Leftovers)
            {
                Color c;
                if (!colorOf.TryGetValue(l.Node.FullPath, out c)) c = Grey;
                vm.Rows.Add(FolderRow(l.Node, total, l.Where + "  ·  " + l.Node.FullPath, c));
            }
        }

        ViewModel BuildLeftovers()
        {
            var vm = new ViewModel { Title = "Possible leftovers", Subtitle = "Folders that no installed program seems to own — often left behind by programs you removed" };
            var all = analyses.Values.SelectMany(a => a.Leftovers).ToList();
            long total = all.Sum(l => l.Node.Size);
            vm.Bar = TopSegments(all.Select(l => new KeyValuePair<string, long>(l.Node.FullPath, l.Node.Size)), total);
            vm.BarTotal = Math.Max(1, total);
            vm.BarRightText = Fmt.Size(total);
            var colorOf = new Dictionary<string, Color>();
            foreach (var sg in vm.Bar) colorOf[sg.Label] = sg.Color;
            foreach (var sg in vm.Bar) if (sg.Label.Length > 3 && sg.Label[1] == ':') sg.Label = Path.GetFileName(sg.Label);
            vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Matched by folder name, so open each one and check before deleting. Folders under 10 MB are not shown." });
            foreach (var d in drives)
            {
                var a = Of(d);
                if (a == null) continue;
                vm.Rows.Add(new Row { Kind = RowKind.Header, Text = DriveName(d), SizeText = Fmt.Size(a.LeftoverBytes) });
                AddLeftoverRows(vm, a, total, colorOf);
                if (a.Leftovers.Count == 0) vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Nothing found on this drive." });
            }
            return vm;
        }

        ViewModel BuildLeftoversOn(string drive)
        {
            var a = Of(drive);
            var vm = new ViewModel { Title = "Possible leftovers on " + Letter(drive), Subtitle = "Folders that no installed program seems to own" };
            vm.Bar = TopSegments(a.Leftovers.Select(l => new KeyValuePair<string, long>(l.Node.FullPath, l.Node.Size)), a.LeftoverBytes);
            vm.BarTotal = Math.Max(1, a.LeftoverBytes);
            vm.BarRightText = Fmt.Size(a.LeftoverBytes);
            var colorOf = new Dictionary<string, Color>();
            foreach (var sg in vm.Bar) colorOf[sg.Label] = sg.Color;
            foreach (var sg in vm.Bar) if (sg.Label.Length > 3 && sg.Label[1] == ':') sg.Label = Path.GetFileName(sg.Label);
            vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Matched by folder name, so open each one and check before deleting." });
            AddLeftoverRows(vm, a, a.LeftoverBytes, colorOf);
            if (a.Leftovers.Count == 0) vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "No leftovers found on this drive. Nice and clean." });
            return vm;
        }

        ViewModel BuildLargestFiles()
        {
            var vm = new ViewModel { Title = "Largest files", Subtitle = "The 50 biggest single files on each drive" };
            var perDrive = drives.Where(d => Of(d) != null).Select(d => new KeyValuePair<string, List<FileEntry>>(d, Analysis.LargestFiles(Of(d).Drive.Root, 50))).ToList();
            long total = perDrive.Sum(kv => kv.Value.Sum(f => f.Size));
            vm.Bar = perDrive.Select((kv, i) => new Segment { Label = Letter(kv.Key), Bytes = kv.Value.Sum(f => f.Size), Color = Palette[i % Palette.Length] }).ToList();
            vm.BarTotal = Math.Max(1, total);
            vm.BarRightText = Fmt.Size(total);
            foreach (var kv in perDrive)
            {
                vm.Rows.Add(new Row { Kind = RowKind.Header, Text = DriveName(kv.Key), SizeText = Fmt.Size(kv.Value.Sum(f => f.Size)) });
                long max = kv.Value.Count > 0 ? kv.Value[0].Size : 0;
                foreach (var f in kv.Value) vm.Rows.Add(FileRow(f, max, true));
            }
            return vm;
        }

        ViewModel BuildFilesOf(string drive)
        {
            var files = Analysis.LargestFiles(Of(drive).Drive.Root, 50);
            long total = files.Sum(f => f.Size);
            var vm = new ViewModel { Title = "Largest files on " + Letter(drive), Subtitle = DriveName(drive) };
            vm.Bar = TopSegments(files.Select(f => new KeyValuePair<string, long>(f.Name, f.Size)), total);
            vm.BarTotal = Math.Max(1, total);
            vm.BarRightText = Fmt.Size(total);
            foreach (var f in files) vm.Rows.Add(FileRow(f, files.Count > 0 ? files[0].Size : 0, true));
            return vm;
        }

        ViewModel BuildWindows(string drive)
        {
            var a = Of(drive);
            var vm = new ViewModel { Title = "Windows & system", Subtitle = "Don't delete things here by hand — use Disk Cleanup instead" };
            vm.Rows.Add(new Row
            {
                Text = "Disk Cleanup", SubText = "Windows' own tool for removing update leftovers, old Windows installs and system caches safely",
                IconGlyph = GSystem, Marker = Theme.Accent, Open = () => Launch("cleanmgr.exe", ""),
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

        ViewModel BuildRecycle(string drive)
        {
            var a = Of(drive);
            long size = a.RecycleNode != null ? a.RecycleNode.Size : 0;
            var vm = new ViewModel { Title = "Recycle Bin", Subtitle = "Deleted files still take up space until the Recycle Bin is emptied" };
            vm.Rows.Add(new Row
            {
                Text = "Recycle Bin on " + Letter(drive), SizeText = Fmt.Size(size), IconGlyph = GDelete, Marker = Analysis.CatColors[5],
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
            Step("overview", () => { ShowOverview(); Shot("01-overview.png"); });
            Step("overview-programs", () =>
            {
                int idx = screen.Current.Rows.FindIndex(r => r.Tag is InstalledProgram);
                if (idx >= 0) screen.SelectRow(Math.Min(screen.Current.Rows.Count - 1, idx + 5));
                Shot("02-overview-programs.png");
                screen.SelectRow(0);
            });
            for (int i = 0; i < drives.Count && i < 3; i++)
            {
                string d = drives[i];
                int k = i;
                Step("drive " + d, () => { OpenDrive(d, false); Shot("03-drive-" + d[0] + ".png"); });
            }
            Step("your-files", () => { OpenDrive(systemDrive, false); OpenCategory(systemDrive, Cat.User); Shot("04-your-files.png"); });
            Step("leftovers", () =>
            {
                ShowRootView(BuildLeftovers, "leftovers");
                Shot("05-leftovers.png");
                var first = screen.Current.Rows.FirstOrDefault(r => r.Tag is DirNode && ((DirNode)r.Tag).Name.StartsWith("Lumina")) ??
                            screen.Current.Rows.FirstOrDefault(r => r.Tag is DirNode);
                if (first != null)
                {
                    first.Open();
                    var sub = screen.Current.Rows.FirstOrDefault(r => r.Tag is DirNode);
                    if (sub != null) { sub.Open(); Shot("06-folder-crumbs.png"); }
                }
            });
            Step("program", () =>
            {
                var p = programs.FirstOrDefault(x => x.Name.StartsWith("Wondershare")) ?? programs.FirstOrDefault(x => x.DataBytes > 0) ?? programs.FirstOrDefault();
                if (p != null) { ShowRootView(BuildPrograms, "programs"); NavigateTo(() => BuildProgram(p)); Shot("07-program.png"); }
            });
            Step("programs", () => { ShowRootView(BuildPrograms, "programs"); Shot("08-programs.png"); });
            Step("files", () => { ShowRootView(BuildLargestFiles, "files"); Shot("09-largest-files.png"); });
            Step("windows", () => { OpenDrive(systemDrive, false); OpenCategory(systemDrive, Cat.Windows); Shot("10-windows.png"); });
            Step("banner", () =>
            {
                ShowOverview();
                screen.BannerText = "Waiting for the uninstaller of Example App to finish…";
                screen.BannerButtons.Add(new RowButton { Text = "Stop waiting" });
                screen.Toast("Moved 1.20 GB to the Recycle Bin — empty it to free the space");
                Shot("11-banner-toast.png");
                screen.BannerText = null;
                screen.BannerButtons.Clear();
            });

            RunToolShots();

            foreach (var a in analyses.Values)
            {
                Log("");
                Log("CATEGORIES on " + a.Drive.Drive + " (" + a.Drive.VolumeLabel + ")");
                for (int i = 0; i < a.CatBytes.Length; i++) Log("  " + Analysis.CatNames[i] + ": " + Fmt.Size(a.CatBytes[i]));
                Log("  Free: " + Fmt.Size(a.Drive.FreeBytes) + "  Total: " + Fmt.Size(a.Drive.TotalBytes) + "  Unaccounted: " + Fmt.Size(a.Unaccounted));
                Log("  LEFTOVERS (" + a.Leftovers.Count + "):");
                foreach (var l in a.Leftovers.Take(20)) Log("    " + Fmt.Size(l.Node.Size).PadLeft(10) + "  " + l.Where + "  " + l.Node.FullPath);
            }
            Log("");
            Log("PROGRAMS (" + programs.Count + "), top 15:");
            foreach (var p in programs.Take(15))
                Log(string.Format("  {0,-55} {1,10} measured={2} data={3} [{4}]", p.Name, Fmt.Size(p.TotalBytes), p.SizeMeasured, Fmt.Size(p.DataBytes),
                    string.Join("; ", p.DataFolders.Take(4))));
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
            var r = running;
            if (r != null) foreach (var sc in r.Values) sc.Cancel = true;
            base.OnFormClosing(e);
        }
    }
}
