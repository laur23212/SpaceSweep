using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SpaceSweep
{
    public sealed partial class MainForm
    {
        const string GTask = "\uE7C4", GCheck = "\uE73E", GInfo = "\uE946", GGear = "\uE713", GStop = "\uE711";

        // ================================================================== programs that lock a folder
        ViewModel BuildLockers(string path, string what, Action proceed)
        {
            var lockers = Locks.Find(path);
            string name = Path.GetFileName(path.TrimEnd('\\'));
            var vm = new ViewModel { Title = "In use: " + name, Subtitle = path };
            if (lockers.Count == 0)
            {
                vm.Rows.Add(new Row { Kind = RowKind.Para, Text = "Nothing is using this " + what + " any more." });
                vm.Rows.Add(new Row
                {
                    Text = "Delete " + name, SubText = path, IconGlyph = GDelete, Marker = Danger,
                    Open = () => { screen.Back(); proceed(); },
                    Buttons = { new RowButton { Glyph = GDelete, Text = "Delete now", Primary = true, Danger = true, Click = () => { screen.Back(); proceed(); } } }
                });
                return vm;
            }
            var endable = lockers.Where(l => !l.Critical).ToList();
            vm.Rows.Add(new Row
            {
                Kind = RowKind.Para,
                Text = "Windows can't delete this " + what + " because the programs below are using it. End them and SpaceSweep deletes it right away. " +
                       "Ending a program closes it without saving, so save your work in it first if you can."
            });
            if (endable.Count > 0)
                vm.Rows.Add(new Row
                {
                    Text = endable.Count == 1 ? "End " + endable[0].Name + " and delete" : "End all " + endable.Count + " and delete",
                    SubText = "Then " + (what == "file" ? "the file" : "the folder") + " is deleted the way you chose",
                    IconGlyph = GStop, Marker = Danger,
                    Open = () => EndLockers(endable, path, proceed),
                    Buttons = { new RowButton { Glyph = GStop, Text = "End and delete", Primary = true, Danger = true, Click = () => EndLockers(endable, path, proceed) } }
                });
            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "Programs using it", SizeText = lockers.Count + (lockers.Count == 1 ? " program" : " programs") });
            foreach (var l in lockers)
            {
                var it = l;
                var row = new Row
                {
                    Text = it.Name,
                    SubText = "PID " + it.Pid + "  ·  " + it.Why + (it.ExePath.Length > 0 ? "  ·  " + it.ExePath : ""),
                    Icon = Locks.IconOf(it.ExePath), IconGlyph = GTask, Marker = Danger, Tag = it
                };
                if (it.ExePath.Length > 0) row.Buttons.Add(OpenFileButton(it.ExePath));
                if (it.Critical) row.Badge = "Part of Windows";
                else
                {
                    string label = it.IsExplorer ? "Restart Explorer" : it.Service != null ? "Stop service" : "End task";
                    row.Buttons.Add(new RowButton { Glyph = GStop, Text = label, Primary = true, Danger = true, Click = () => EndLockers(new List<LockInfo> { it }, path, null) });
                }
                vm.Rows.Add(row);
            }
            if (lockers.Any(l => l.Critical))
                vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "Parts of Windows can't be ended here. Restart the PC, then delete it before opening other programs." });
            return vm;
        }

        void EndLockers(List<LockInfo> list, string path, Action proceed)
        {
            string msg;
            List<LockInfo> still;
            Cursor = Cursors.WaitCursor;
            try { still = Locks.End(list, out msg); }
            finally { Cursor = Cursors.Default; }
            if (still.Count > 0)
                ShowError("Couldn't end " + string.Join(", ", still.Select(x => x.Name).Distinct()) + "." + (msg != null ? "\n\n" + msg : ""));
            else if (msg != null) ShowError(msg);
            if (proceed != null && Locks.Find(path).Count == 0)
            {
                screen.Back();
                proceed();
                return;
            }
            screen.Toast(still.Count == 0 ? "Ended " + (list.Count == 1 ? list[0].Name : list.Count + " programs") : "Some programs are still running");
            screen.RefreshAll();
        }

        // ================================================================== running programs
        ViewModel BuildRunning()
        {
            var groups = Locks.Running();
            long total = groups.Sum(g => g.Memory);
            var vm = new ViewModel
            {
                Title = "Running programs", Searchable = true, SearchHint = "Type a program name…",
                Subtitle = groups.Count + " programs  ·  " + Fmt.Size(total) + " of memory  ·  biggest first"
            };
            vm.Bar = TopSegments(groups.Select(g => new KeyValuePair<string, long>(g.Name, g.Memory)), total);
            vm.BarTotal = Math.Max(1, total);
            vm.BarRightText = Fmt.Size(total);
            foreach (var grp in groups)
            {
                var g = grp;
                var sub = new List<string> { g.ExeName };
                if (g.Pids.Count > 1) sub.Add(g.Pids.Count + " processes");
                else sub.Add("PID " + g.Pids[0]);
                if (g.ExePath.Length > 0) sub.Add(Path.GetDirectoryName(g.ExePath));
                var row = new Row
                {
                    Text = g.Name, SubText = string.Join("  ·  ", sub), SizeText = Fmt.Size(g.Memory),
                    Icon = g.Icon, IconGlyph = GTask, Marker = Palette[0], Tag = g,
                    Fraction = groups.Count > 0 && groups[0].Memory > 0 ? (double)g.Memory / groups[0].Memory : -1
                };
                if (g.ExePath.Length > 0)
                {
                    row.Buttons.Add(OpenFileButton(g.ExePath));
                    row.Open = () => ShowInExplorer(g.ExePath, true);
                }
                if (g.Critical) row.Badge = "Part of Windows";
                else row.Buttons.Add(new RowButton { Glyph = GStop, Text = g.IsExplorer ? "Restart" : "End task", Primary = true, Danger = true, Click = () => EndGroup(g) });
                vm.Rows.Add(row);
            }
            return vm;
        }

        void EndGroup(ProcGroup g)
        {
            string what = g.IsExplorer
                ? "Restart Windows Explorer? The taskbar and open folder windows disappear for a moment."
                : "End " + g.Name + (g.Pids.Count > 1 ? " (" + g.Pids.Count + " processes)" : "") + "?\n\nIt closes immediately — anything unsaved in it is lost.";
            if (MessageBox.Show(this, what, "SpaceSweep", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            string msg;
            List<LockInfo> still;
            Cursor = Cursors.WaitCursor;
            try { still = Locks.End(Locks.AsLocks(g), out msg); }
            finally { Cursor = Cursors.Default; }
            if (still.Count > 0 || msg != null) ShowError("Couldn't end " + g.Name + "." + (msg != null ? "\n\n" + msg : ""));
            else screen.Toast((g.IsExplorer ? "Restarted " : "Ended ") + g.Name);
            screen.RefreshAll();
        }

        // ================================================================== force remove
        void ShowForceRemove(InstalledProgram p)
        {
            List<RemovalItem> plan;
            Cursor = Cursors.WaitCursor;
            try
            {
                plan = ForceRemove.Plan(p, path => { var n = Analysis.FindAnywhere(scans.Values, path); return n != null ? n.Size : 0; });
            }
            finally { Cursor = Cursors.Default; }
            NavigateTo(() => BuildForceRemove(p, plan));
        }

        ViewModel BuildForceRemove(InstalledProgram p, List<RemovalItem> plan)
        {
            var vm = new ViewModel { Title = "Force remove " + p.Name, Subtitle = "For programs whose own uninstaller is broken or missing" };
            long bytes = plan.Where(i => i.Selected && i.Kind == RemovalKind.Folder).Sum(i => i.Size);
            vm.Rows.Add(new Row
            {
                Kind = RowKind.Para,
                Text = "SpaceSweep ends the program if it is running, then removes what is switched on below and finally its entry in Windows' installed apps. " +
                       "Folders are deleted permanently, not moved to the Recycle Bin. Protected parts (Program Files, services) need one administrator prompt."
            });
            vm.Rows.Add(new Row
            {
                Text = "Force remove now", SubText = plan.Count(i => i.Selected) + " items  ·  frees about " + Fmt.Size(bytes),
                IconGlyph = GDelete, Marker = Danger, Open = () => RunForceRemove(p, plan),
                Buttons = { new RowButton { Glyph = GDelete, Text = "Force remove", Primary = true, Danger = true, Click = () => RunForceRemove(p, plan) } }
            });
            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "What will be removed", SizeText = "click Remove / Keep to change" });
            foreach (var item in plan)
            {
                var it = item;
                string glyph = it.Kind == RemovalKind.Folder ? GFolder : it.Kind == RemovalKind.Service ? GGear : it.Kind == RemovalKind.Shortcut ? "" : it.Kind == RemovalKind.StartupEntry ? "" : GApps;
                var row = new Row
                {
                    Text = it.Label, SubText = it.Detail + (it.NeedsAdmin ? "  ·  needs administrator" : ""),
                    SizeText = it.Kind == RemovalKind.Folder ? Fmt.Size(it.Size) : null,
                    IconGlyph = glyph, Marker = it.Selected ? Danger : Grey, Tag = it
                };
                if (it.Kind == RemovalKind.Folder) row.Buttons.Add(OpenButton(it.Path));
                if (it.Kind == RemovalKind.UninstallEntry)
                    row.Badge = "always";
                else
                {
                    Action toggle = () => { it.Selected = !it.Selected; screen.RefreshAll(); };
                    row.Open = toggle;
                    row.Buttons.Add(new RowButton { Glyph = it.Selected ? GCheck : null, Text = it.Selected ? "Remove" : "Keep", Primary = it.Selected, Danger = it.Selected, Click = toggle });
                }
                vm.Rows.Add(row);
            }
            return vm;
        }

        void RunForceRemove(InstalledProgram p, List<RemovalItem> plan)
        {
            if (MessageBox.Show(this, "Force remove " + p.Name + "?\n\nThis deletes the selected folders permanently and can't be undone.",
                "SpaceSweep", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            ExecuteForceRemove(p, plan, null);
        }

        void ExecuteForceRemove(InstalledProgram p, List<RemovalItem> plan, Action<List<RemovalItem>, string> done)
        {
            if (watching == p) StopWatching();
            screen.Busy = true;
            screen.BusyTitle = "Removing " + p.Name + "…";
            screen.BusyLine1 = "Ending its processes and deleting its files";
            screen.BusyLine2 = "";
            screen.BusyDetails = new List<string>();
            screen.BusyProgress = 0;
            screen.BusyCancel = null;
            long freed = plan.Where(i => i.Selected && i.Kind == RemovalKind.Folder).Sum(i => i.Size);
            string msg = null;
            Task.Factory.StartNew(() => ForceRemove.Run(plan, out msg)).ContinueWith(t =>
            {
                screen.Busy = false;
                var failed = t.IsFaulted ? plan.Where(i => i.Selected).ToList() : t.Result;
                if (t.IsFaulted) msg = t.Exception.GetBaseException().Message;
                foreach (var it in plan.Where(i => i.Selected && i.Kind == RemovalKind.Folder && !failed.Contains(i)))
                {
                    var n = Analysis.FindAnywhere(scans.Values, it.Path);
                    if (n != null) Tree.Remove(n);
                }
                if (!ProgramCatalog.StillInstalled(p)) programs.Remove(p);
                AfterChange(false);
                Log("force remove " + p.Name + ": " + failed.Count + " items left" + (msg != null ? " (" + msg + ")" : ""));
                if (done != null) { done(failed, msg); return; }
                if (failed.Count == 0)
                {
                    screen.Back();
                    screen.Toast("Removed " + p.Name + (freed > 0 ? " — freed " + Fmt.Size(freed) : ""));
                }
                else
                {
                    ShowError("Some parts of " + p.Name + " couldn't be removed:\n\n" + string.Join("\n", failed.Select(f => f.Label + ": " + f.Detail)) + (msg != null ? "\n\n" + msg : ""));
                    screen.RefreshAll();
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        // ================================================================== clear cache / reset
        DirNode FindNode(string path) { return Analysis.FindAnywhere(scans.Values, path); }

        void AddCleanRows(ViewModel vm, InstalledProgram p)
        {
            var cache = AppClean.CachePlan(p, FindNode);
            long cacheBytes = cache.Where(i => i.Kind == CleanKind.Cache).Sum(i => i.Size);
            int cacheCount = cache.Count(i => i.Kind == CleanKind.Cache);
            long dl = cache.Where(i => i.Kind == CleanKind.Download).Sum(i => i.Size);
            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "Clean up" });
            vm.Rows.Add(new Row
            {
                Text = "Clear cache",
                SubText = cacheCount == 0 && dl == 0 ? "No cache folders found in its data"
                        : Fmt.Size(cacheBytes) + " in " + cacheCount + " cache folders" + (dl > 0 ? " (+ " + Fmt.Size(dl) + " downloaded content, optional)" : "") + "  ·  settings and sign-ins stay",
                SizeText = cacheBytes > 0 ? Fmt.Size(cacheBytes) : null,
                IconGlyph = GDelete, Marker = Palette[3],
                Open = () => ShowClean(p, false),
                Buttons = { new RowButton { Glyph = GDelete, Text = "Clear cache", Primary = true, Disabled = cacheCount == 0 && dl == 0, Click = () => ShowClean(p, false) } }
            });
            var reset = AppClean.ResetPlan(p, FindNode);
            long resetBytes = reset.Sum(i => i.Size);
            vm.Rows.Add(new Row
            {
                Text = "Reset to fresh install",
                SubText = reset.Count == 0 ? "No settings or data found for it"
                        : "Removes its settings and data (" + Fmt.Size(resetBytes) + ") so it starts like it was just installed  ·  the program stays",
                IconGlyph = GRefresh, Marker = Theme.Warn,
                Open = () => ShowClean(p, true),
                Buttons = { new RowButton { Glyph = GRefresh, Text = "Reset", Disabled = reset.Count == 0, Click = () => ShowClean(p, true) } }
            });
        }

        void ShowClean(InstalledProgram p, bool reset)
        {
            var plan = reset ? AppClean.ResetPlan(p, FindNode) : AppClean.CachePlan(p, FindNode);
            if (plan.Count == 0) { screen.Toast(reset ? "Nothing to reset for " + p.Name : "No cache found for " + p.Name); return; }
            NavigateTo(() => BuildClean(p, plan, reset));
        }

        List<ProcGroup> RunningFrom(InstalledProgram p)
        {
            if (p.InstallLocation.Length == 0) return new List<ProcGroup>();
            string prefix = p.InstallLocation.TrimEnd('\\') + "\\";
            return Locks.Running().Where(g => g.ExePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        ViewModel BuildClean(InstalledProgram p, List<CleanItem> plan, bool reset)
        {
            var vm = new ViewModel
            {
                Title = (reset ? "Reset " : "Clear cache of ") + p.Name,
                Subtitle = reset ? "Make it start like it was just installed" : "Remove files it can rebuild by itself"
            };
            long sel = plan.Where(i => i.Selected).Sum(i => i.Size);
            vm.Rows.Add(new Row
            {
                Kind = RowKind.Para,
                Text = reset
                    ? "Removes everything " + p.Name + " keeps about you: its settings, sign-ins, history and data, plus its settings in the registry. The program itself stays installed and starts like new. Folders go to the Recycle Bin, so you can restore them."
                    : "Cache folders only hold files the app rebuilds when it needs them, so your settings and sign-ins stay. They're deleted directly. Downloaded content (for example stock footage) is kept unless you switch it on; the app can download it again."
            });
            var running = RunningFrom(p);
            if (running.Count > 0)
                vm.Rows.Add(new Row { Kind = RowKind.Note, Text = p.Name + " is running — it will be closed first. Save your work in it now." });
            vm.Rows.Add(new Row
            {
                Text = reset ? "Reset now" : "Clear now",
                SubText = plan.Count(i => i.Selected) + " items  ·  " + Fmt.Size(sel),
                IconGlyph = reset ? GRefresh : GDelete, Marker = reset ? Theme.Warn : Palette[3],
                Open = () => RunClean(p, plan, reset),
                Buttons = { new RowButton { Glyph = reset ? GRefresh : GDelete, Text = reset ? "Reset now" : "Clear now", Primary = true, Danger = reset, Click = () => RunClean(p, plan, reset) } }
            });
            foreach (var group in plan.GroupBy(i => i.Kind))
            {
                string head = group.Key == CleanKind.Cache ? "Cache folders" : group.Key == CleanKind.Download ? "Downloaded content (can be downloaded again)"
                            : group.Key == CleanKind.Data ? "Its data folders" : "Its settings in the registry";
                vm.Rows.Add(new Row { Kind = RowKind.Header, Text = head, SizeText = group.Key == CleanKind.Registry ? null : Fmt.Size(group.Sum(i => i.Size)) });
                foreach (var item in group)
                {
                    var it = item;
                    Action toggle = () => { it.Selected = !it.Selected; screen.RefreshAll(); };
                    var row = new Row
                    {
                        Text = it.Kind == CleanKind.Registry ? it.Label : it.Label,
                        SubText = it.Kind == CleanKind.Registry ? "Registry key" : it.Path,
                        SizeText = it.Kind == CleanKind.Registry ? null : Fmt.Size(it.Size),
                        IconGlyph = it.Kind == CleanKind.Registry ? GGear : GFolder,
                        Marker = it.Selected ? (reset ? Theme.Warn : Palette[3]) : Grey,
                        Open = toggle
                    };
                    if (it.Kind != CleanKind.Registry) row.Buttons.Add(OpenButton(it.Path));
                    row.Buttons.Add(new RowButton { Glyph = it.Selected ? GCheck : null, Text = it.Selected ? "Remove" : "Keep", Primary = it.Selected, Click = toggle });
                    vm.Rows.Add(row);
                }
            }
            return vm;
        }

        void RunClean(InstalledProgram p, List<CleanItem> plan, bool reset)
        {
            var chosen = plan.Where(i => i.Selected).ToList();
            if (chosen.Count == 0) { screen.Toast("Nothing selected"); return; }
            long bytes = chosen.Sum(i => i.Size);
            string q = reset
                ? "Reset " + p.Name + "?\n\nIts settings, sign-ins and data (" + Fmt.Size(bytes) + ") go to the Recycle Bin and it will start like it was just installed."
                : "Clear " + Fmt.Size(bytes) + " of cache from " + p.Name + "?";
            if (RunningFrom(p).Count > 0) q += "\n\n" + p.Name + " is running and will be closed first.";
            if (MessageBox.Show(this, q, "SpaceSweep", MessageBoxButtons.YesNo, reset ? MessageBoxIcon.Warning : MessageBoxIcon.Question) != DialogResult.Yes) return;
            var failed = DoClean(p, plan);
            long freed = chosen.Where(i => !failed.Contains(i)).Sum(i => i.Size);
            if (failed.Count > 0)
                ShowError("Some items couldn't be removed (still in use or protected):\n\n" + string.Join("\n", failed.Select(f => f.Path)));
            screen.Back();
            screen.Toast(reset ? p.Name + " was reset — it will start like new" : "Cleared " + Fmt.Size(freed) + " of cache from " + p.Name);
        }

        /// <summary>Ends the app if needed, removes the selected items and updates the sizes. Returns what's left.</summary>
        List<CleanItem> DoClean(InstalledProgram p, List<CleanItem> plan)
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                var blockers = AppClean.Blockers(p, plan).Where(l => !l.Critical).ToList();
                if (blockers.Count > 0) { string m; Locks.End(blockers, out m); if (m != null) Log("clean: " + m); }
                var failed = AppClean.Run(plan);
                bool recycled = false;
                foreach (var it in plan.Where(i => i.Selected && i.Kind != CleanKind.Registry))
                {
                    var n = FindNode(it.Path);
                    if (n == null) continue;
                    if (!Directory.Exists(it.Path)) Tree.Remove(n);
                    else if (n.Parent != null) Tree.Replace(n, new Scanner().Scan(it.Path));
                    if (it.Kind != CleanKind.Cache) recycled = true;
                }
                AfterChange(recycled);
                return failed;
            }
            finally { Cursor = Cursors.Default; }
        }

        // ================================================================== updates (modelled on Dafin)
        ReleaseInfo available;
        string stagedExe;
        bool updateChecking, downloading, cancelDownload, installOnClose, applying, availableDismissed;
        long dlDone, dlTotal;
        string updateStatus = "";
        string whatsNewVersion;
        bool whatsNewBanner, installPrompt;
        string updateProblem;
        readonly Timer updateTimer = new Timer();

        bool CheckEnabled { get { return Settings.GetBool("updates.check", true); } }
        bool AutoInstall { get { return Settings.GetBool("updates.auto", false); } }
        int IntervalHours { get { return Settings.GetInt("updates.interval", 24); } }

        bool CheckDue()
        {
            int h = IntervalHours;
            if (h <= 0) return true;
            var last = Settings.GetTime("updates.lastCheck");
            return last == null || (DateTime.UtcNow - last.Value.ToUniversalTime()).TotalHours >= h;
        }

        /// <summary>Runs once the window is up: what's-new after an update, the helper's result, the install offer and the scheduled check.</summary>
        void StartupUpdateWork()
        {
            if (shotDir == null)
            {
                // Tell an update helper that this version started fine.
                var marker = new Timer { Interval = 6000 };
                marker.Tick += (o, e) =>
                {
                    marker.Stop();
                    try { File.WriteAllText(Updater.StartedMarker(AppInfo.Version), DateTime.Now.ToString("o")); } catch { }
                };
                marker.Start();
            }
            string result = Updater.TakeResult();
            if (result == "rolledback") updateProblem = "The new version didn't start, so SpaceSweep went back to the version you had.";
            else if (result != null && result.StartsWith("failed:")) updateProblem = "The last update didn't install: " + result.Substring(7);

            string last = Settings.Get("lastRunVersion", null);
            Settings.Set("lastRunVersion", AppInfo.Version);
            if (last != null && Updater.Compare(AppInfo.Version, last) > 0) { whatsNewVersion = AppInfo.Version; whatsNewBanner = true; }
            installPrompt = !Updater.IsInstalled && !Settings.GetBool("installPromptDismissed", false) && shotDir == null;

            updateTimer.Interval = 400;
            updateTimer.Tick += (o, e) =>
            {
                if (downloading) RefreshBanner();
                if (!updateChecking && !downloading && stagedExe == null && CheckEnabled && IntervalHours > 0 && CheckDue() && (DateTime.Now - lastPeriodic).TotalMinutes >= 30)
                {
                    lastPeriodic = DateTime.Now;
                    CheckForUpdates(false);
                }
            };
            lastPeriodic = DateTime.Now;
            updateTimer.Start();
            if (CheckEnabled && CheckDue() && shotDir == null)
            {
                var t = new Timer { Interval = 5000 };
                t.Tick += (o, e) => { t.Stop(); CheckForUpdates(false); };
                t.Start();
            }
            RefreshBanner();
        }
        DateTime lastPeriodic;

        void CheckForUpdates(bool manual)
        {
            if (updateChecking || downloading) return;
            updateChecking = true;
            updateStatus = "Checking…";
            screen.RefreshAll();
            Task.Factory.StartNew(() => Updater.FetchLatest()).ContinueWith(t =>
            {
                updateChecking = false;
                Settings.SetTime("updates.lastCheck", DateTime.UtcNow);
                if (t.IsFaulted)
                {
                    var ex = t.Exception.GetBaseException();
                    var we = ex as System.Net.WebException;
                    var resp = we != null ? we.Response as System.Net.HttpWebResponse : null;
                    updateStatus = resp != null && resp.StatusCode == System.Net.HttpStatusCode.NotFound
                        ? "No releases have been published yet."
                        : "Couldn't check for updates: " + ex.Message;
                    Log("update check: " + updateStatus);
                    if (manual) screen.Toast(updateStatus);
                }
                else
                {
                    var r = t.Result;
                    Log("update check: latest is " + r.Version + " (exe " + (r.ExeUrl.Length > 0) + ", sha " + (r.Sha256.Length > 0 || r.SumsUrl.Length > 0) + ")");
                    if (Updater.Compare(r.Version, AppInfo.Version) > 0)
                    {
                        bool skipped = Settings.Get("updates.skip", "") == r.Version;
                        updateStatus = "SpaceSweep " + r.Version + " is available" + (skipped && !manual ? " (skipped)" : "");
                        if (!skipped || manual)
                        {
                            available = r;
                            availableDismissed = false;
                            if (AutoInstall && Updater.IsInstalled && !manual) StartDownload(true);
                        }
                    }
                    else
                    {
                        updateStatus = "You're up to date — SpaceSweep " + AppInfo.Version + " is the newest version.";
                        if (manual) screen.Toast("SpaceSweep is up to date");
                    }
                }
                RefreshBanner();
                screen.RefreshAll();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void StartDownload(bool onClose)
        {
            var r = available;
            if (r == null || downloading) return;
            if (!Updater.IsInstalled)
            {
                ShowInstallOffer("Install SpaceSweep on this PC first, so it can update itself. Or download the new version from GitHub.");
                return;
            }
            downloading = true;
            cancelDownload = false;
            dlDone = 0;
            dlTotal = r.Size;
            RefreshBanner();
            Task.Factory.StartNew(() => Updater.Download(r, (d, tot) => { dlDone = d; dlTotal = tot; }, () => cancelDownload)).ContinueWith(t =>
            {
                downloading = false;
                if (t.IsFaulted)
                {
                    var ex = t.Exception.GetBaseException();
                    if (!(ex is OperationCanceledException))
                    {
                        updateStatus = "The download failed: " + ex.Message;
                        ShowError(updateStatus);
                    }
                    RefreshBanner();
                    return;
                }
                stagedExe = t.Result;
                Settings.Set("updates.pendingVersion", r.Version);
                Settings.Set("updates.pendingNotes", r.Notes);
                Log("update downloaded and verified: " + stagedExe);
                if (onClose) { installOnClose = true; RefreshBanner(); }
                else ApplyNow();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void ApplyNow()
        {
            if (stagedExe == null) { StartDownload(false); return; }
            try
            {
                Updater.StartApply(stagedExe, true);
                applying = true;
                Close();
            }
            catch (Exception ex) { ShowError("Couldn't start the update: " + ex.Message); }
        }

        void UpdateButtonClicked()
        {
            if (available == null) return;
            if (!Updater.IsInstalled) { Launch(string.IsNullOrEmpty(available.PageUrl) ? AppInfo.ReleasesPage : available.PageUrl, ""); return; }
            if (stagedExe != null) ApplyNow();
            else StartDownload(false);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (!applying && stagedExe != null && installOnClose && shotDir == null)
                try { Updater.StartApply(stagedExe, false); } catch { }
        }

        /// <summary>One banner at a time, most important first.</summary>
        void RefreshBanner()
        {
            var b = new List<RowButton>();
            string text = null;
            if (watching != null)
            {
                var p = watching;
                if (uninstallStuck)
                {
                    text = "The uninstaller of " + p.Name + " closed, but it's still installed. If it showed an error, use Force remove.";
                    b.Add(new RowButton { Glyph = GDelete, Text = "Force remove", Primary = true, Danger = true, Click = () => { StopWatching(); ShowForceRemove(p); } });
                    b.Add(new RowButton { Text = "Keep waiting", Click = () => { uninstallStuck = false; stuckDismissed = true; RefreshBanner(); } });
                }
                else
                {
                    text = "Waiting for the uninstaller of " + p.Name + " to finish…";
                    b.Add(new RowButton { Text = "Force remove", Danger = true, Click = () => { StopWatching(); ShowForceRemove(p); } });
                }
                b.Add(new RowButton { Text = "Stop waiting", Click = StopWatching });
            }
            else if (updateProblem != null)
            {
                text = updateProblem;
                b.Add(new RowButton { Text = "OK", Click = () => { updateProblem = null; RefreshBanner(); } });
            }
            else if (downloading)
            {
                int pct = dlTotal > 0 ? (int)(100 * dlDone / dlTotal) : 0;
                text = "Downloading SpaceSweep " + available.Version + "…  " + pct + "%  (" + Fmt.Size(dlDone) + (dlTotal > 0 ? " of " + Fmt.Size(dlTotal) : "") + ")";
                b.Add(new RowButton { Text = "Cancel", Click = () => { cancelDownload = true; } });
            }
            else if (stagedExe != null && available != null)
            {
                text = installOnClose
                    ? "SpaceSweep " + available.Version + " is downloaded and will be installed when you close SpaceSweep."
                    : "SpaceSweep " + available.Version + " is ready to install.";
                b.Add(new RowButton { Text = "What's new", Click = () => ShowWhatsNew(available.Version, available.Notes) });
                b.Add(new RowButton { Glyph = GRefresh, Text = "Restart and update", Primary = true, Click = ApplyNow });
            }
            else if (available != null && !availableDismissed)
            {
                text = "SpaceSweep " + available.Version + " is available (you have " + AppInfo.Version + ").";
                b.Add(new RowButton { Text = "What's new", Click = () => ShowWhatsNew(available.Version, available.Notes) });
                b.Add(new RowButton { Glyph = GDownload, Text = Updater.IsInstalled ? "Update now" : "Download", Primary = true, Click = UpdateButtonClicked });
                b.Add(new RowButton { Text = "Skip this version", Click = () => { Settings.Set("updates.skip", available.Version); availableDismissed = true; RefreshBanner(); } });
                b.Add(new RowButton { Text = "Later", Click = () => { availableDismissed = true; RefreshBanner(); } });
            }
            else if (whatsNewBanner)
            {
                text = "SpaceSweep was updated to " + whatsNewVersion + ".";
                b.Add(new RowButton { Text = "What's new", Primary = true, Click = () => { whatsNewBanner = false; RefreshBanner(); ShowWhatsNew(whatsNewVersion, Settings.Get("updates.pendingNotes", "")); } });
                b.Add(new RowButton { Text = "OK", Click = () => { whatsNewBanner = false; RefreshBanner(); } });
            }
            else if (installPrompt)
            {
                text = "SpaceSweep isn't installed on this PC. Install it for a Start menu shortcut and automatic updates.";
                b.Add(new RowButton { Glyph = GDownload, Text = "Install", Primary = true, Click = InstallHere });
                b.Add(new RowButton { Text = "Not now", Click = () => { installPrompt = false; Settings.SetBool("installPromptDismissed", true); RefreshBanner(); } });
            }
            screen.BannerText = text;
            screen.BannerButtons = b;
            screen.Invalidate();
        }

        void ShowInstallOffer(string why)
        {
            var r = MessageBox.Show(this, why + "\n\nInstall SpaceSweep on this PC now?", "SpaceSweep", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Yes) InstallHere();
            else if (r == DialogResult.No && available != null) Launch(available.PageUrl.Length > 0 ? available.PageUrl : AppInfo.ReleasesPage, "");
        }

        void InstallHere()
        {
            if (Updater.IsInstalled) { screen.Toast("SpaceSweep is already installed"); return; }
            if (MessageBox.Show(this, "Install SpaceSweep on this PC?\n\nIt goes into your user folder (no administrator rights needed), gets a Start menu shortcut and appears in Windows' installed apps, so it can update itself.\n\n" + Updater.InstallDir,
                "SpaceSweep", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            bool desktop = MessageBox.Show(this, "Add a SpaceSweep shortcut to the desktop too?", "SpaceSweep", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            try
            {
                string exe = Updater.Install(desktop);
                installPrompt = false;
                Settings.SetBool("installPromptDismissed", true);
                if (MessageBox.Show(this, "SpaceSweep is installed.\n\nOpen the installed copy now? This window will close; you can delete the file you downloaded.", "SpaceSweep", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                {
                    Process.Start(exe);
                    Close();
                    return;
                }
                RefreshBanner();
                screen.RefreshAll();
            }
            catch (Exception ex) { ShowError("Installing failed: " + ex.Message); }
        }

        void ShowWhatsNew(string version, string notes)
        {
            string v = version;
            if (string.IsNullOrWhiteSpace(notes))
            {
                Cursor = Cursors.WaitCursor;
                try { notes = Updater.FetchTag(v).Notes; } catch { notes = ""; }
                finally { Cursor = Cursors.Default; }
            }
            string n = notes;
            NavigateTo(() => BuildWhatsNew(v, n));
        }

        ViewModel BuildWhatsNew(string version, string notes)
        {
            var vm = new ViewModel { Title = "What's new in SpaceSweep " + version, Subtitle = "Release notes from GitHub" };
            foreach (var raw in (notes ?? "").Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim().Replace("**", "").Replace("`", "");
                if (line.Length == 0) continue;
                if (line.StartsWith("#")) vm.Rows.Add(new Row { Kind = RowKind.Header, Text = line.TrimStart('#', ' ') });
                else if (line.StartsWith("- ") || line.StartsWith("* ")) vm.Rows.Add(new Row { Kind = RowKind.Para, Text = "•   " + line.Substring(2), Marker = Theme.Text });
                else vm.Rows.Add(new Row { Kind = RowKind.Para, Text = line });
            }
            if (vm.Rows.Count == 0) vm.Rows.Add(new Row { Kind = RowKind.Note, Text = "No notes were published for this version." });
            vm.Rows.Add(new Row
            {
                Text = "All versions on GitHub", SubText = AppInfo.ReleasesPage, IconGlyph = GInfo, Marker = Theme.Accent,
                Open = () => Launch(AppInfo.ReleasesPage, ""), Buttons = { new RowButton { Text = "Open", Click = () => Launch(AppInfo.ReleasesPage, "") } }
            });
            return vm;
        }

        // ================================================================== settings
        static RowButton Toggle(bool on, Action click, bool disabled)
        {
            return new RowButton { Glyph = on ? "" : null, Text = on ? "On" : "Off", Primary = on && !disabled, Disabled = disabled, Click = disabled ? null : click };
        }

        ViewModel BuildSettings()
        {
            var vm = new ViewModel { Title = "Settings", Subtitle = "SpaceSweep " + AppInfo.Version + (Updater.IsInstalled ? "  ·  installed" : "  ·  portable copy") };
            bool installed = Updater.IsInstalled;
            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "Updates" });
            vm.Rows.Add(new Row
            {
                Text = "Check for updates automatically",
                SubText = "Looks on GitHub (" + AppInfo.Repo + ") for a newer SpaceSweep. Nothing else is sent.",
                IconGlyph = GRefresh, Marker = Theme.Accent,
                Buttons = { Toggle(CheckEnabled, () => { Settings.SetBool("updates.check", !CheckEnabled); screen.RefreshAll(); }, false) }
            });
            vm.Rows.Add(new Row
            {
                Text = "Install updates automatically",
                SubText = installed ? "Downloads in the background and installs when you close SpaceSweep. Off: you're asked first."
                                    : "Needs SpaceSweep installed on this PC (see below).",
                IconGlyph = GDownload, Marker = Theme.Accent,
                Buttons = { Toggle(AutoInstall && installed, () => { Settings.SetBool("updates.auto", !AutoInstall); screen.RefreshAll(); }, !installed || !CheckEnabled) }
            });
            int h = IntervalHours;
            string often = h <= 0 ? "Every time SpaceSweep starts" : h <= 24 ? "Once a day" : "Once a week";
            vm.Rows.Add(new Row
            {
                Text = "How often to check", SubText = often, IconGlyph = GClock, Marker = Theme.Accent,
                Buttons = { new RowButton { Text = "Change", Disabled = !CheckEnabled, Click = CheckEnabled ? (Action)(() => { Settings.Set("updates.interval", (h <= 0 ? 24 : h <= 24 ? 168 : 0).ToString()); screen.RefreshAll(); }) : null } }
            });
            var last = Settings.GetTime("updates.lastCheck");
            string status = updateStatus.Length > 0 ? updateStatus : (last != null ? "Last checked " + last.Value.ToLocalTime().ToString("g") : "Not checked yet");
            vm.Rows.Add(new Row
            {
                Text = "Check now", SubText = status, IconGlyph = GCheck, Marker = Theme.Accent,
                Open = () => CheckForUpdates(true),
                Buttons = { new RowButton { Glyph = GRefresh, Text = updateChecking ? "Checking…" : "Check now", Primary = true, Disabled = updateChecking, Click = () => CheckForUpdates(true) } }
            });
            if (available != null)
                vm.Rows.Add(new Row
                {
                    Text = "SpaceSweep " + available.Version + " is available", SubText = stagedExe != null ? "Downloaded and checked — ready to install" : "You have " + AppInfo.Version,
                    IconGlyph = GDownload, Marker = Theme.Warn,
                    Buttons =
                    {
                        new RowButton { Text = "What's new", Click = () => ShowWhatsNew(available.Version, available.Notes) },
                        new RowButton { Glyph = GDownload, Text = installed ? (stagedExe != null ? "Restart and update" : "Update now") : "Download", Primary = true, Click = UpdateButtonClicked }
                    }
                });
            if (Settings.Get("updates.skip", "").Length > 0)
                vm.Rows.Add(new Row
                {
                    Text = "Skipped version " + Settings.Get("updates.skip", ""), SubText = "It won't be offered again; a newer one will.", IconGlyph = GInfo, Marker = Grey,
                    Buttons = { new RowButton { Text = "Offer it again", Click = () => { Settings.Set("updates.skip", null); screen.RefreshAll(); } } }
                });
            vm.Rows.Add(new Row
            {
                Text = "What's new in this version", SubText = "SpaceSweep " + AppInfo.Version, IconGlyph = GInfo, Marker = Theme.Accent,
                Open = () => ShowWhatsNew(AppInfo.Version, ""),
                Buttons = { new RowButton { Text = "Show", Click = () => ShowWhatsNew(AppInfo.Version, "") } }
            });

            vm.Rows.Add(new Row { Kind = RowKind.Header, Text = "This copy" });
            if (installed)
                vm.Rows.Add(new Row
                {
                    Text = "Installed on this PC", SubText = Updater.InstalledExe, IconGlyph = GCheck, Marker = Theme.Accent,
                    Buttons =
                    {
                        OpenButton(Updater.InstallDir),
                        new RowButton { Glyph = GDelete, Text = "Uninstall SpaceSweep", Danger = true, Primary = true, Click = () => { Process.Start(Updater.InstalledExe, "--uninstall"); } }
                    }
                });
            else
            {
                vm.Rows.Add(new Row
                {
                    Text = "Install SpaceSweep on this PC",
                    SubText = Updater.InstalledElsewhere ? "An installed copy already exists in " + Updater.InstallDir + " — installing replaces it with this one."
                                                         : "Copies it to your user folder, adds a Start menu shortcut and lets it update itself. No administrator rights needed.",
                    IconGlyph = GDownload, Marker = Theme.Accent, Open = InstallHere,
                    Buttons = { new RowButton { Glyph = GDownload, Text = "Install", Primary = true, Click = InstallHere } }
                });
                if (Updater.InstalledElsewhere)
                    vm.Rows.Add(new Row
                    {
                        Text = "Open the installed SpaceSweep", SubText = Updater.InstalledExe, IconGlyph = GApps, Marker = Theme.Accent,
                        Buttons = { new RowButton { Text = "Open", Click = () => { Process.Start(Updater.InstalledExe); Close(); } } }
                    });
            }
            vm.Rows.Add(new Row
            {
                Text = "SpaceSweep on GitHub", SubText = "https://github.com/" + AppInfo.Repo, IconGlyph = GInfo, Marker = Grey,
                Open = () => Launch("https://github.com/" + AppInfo.Repo, ""),
                Buttons = { new RowButton { Text = "Open", Click = () => Launch("https://github.com/" + AppInfo.Repo, "") } }
            });
            return vm;
        }

        // Self-test (GitHub build): exercises the new tools for real and takes screenshots.
        void RunToolShots()
        {
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string lumina = Path.Combine(docs, "Lumina Video Assets");
            Step("in-use", () =>
            {
                ShowOverview();
                var l = Locks.Find(lumina);
                Log("LOCKERS of " + lumina + ": " + l.Count);
                foreach (var x in l) Log("  pid " + x.Pid + "  " + x.Name + "  [" + x.Why + "]  " + x.ExePath + (x.Critical ? "  CRITICAL" : ""));
                NavigateTo(() => BuildLockers(lumina, "folder", () => Log("  proceed called")));
                Shot("12-in-use.png");
                string m;
                var still = Locks.End(l.Where(x => !x.Critical).ToList(), out m);
                Log("  ended them: still running=" + still.Count + (m != null ? " msg=" + m : ""));
                Log("  lockers after ending: " + Locks.Find(lumina).Count);
                try { Directory.Delete(lumina, true); } catch (Exception ex) { Log("  delete error: " + ex.Message); }
                Log("  folder deleted: " + !Directory.Exists(lumina));
            });
            Step("running", () =>
            {
                ShowRootView(BuildRunning, "running", true);
                Shot("13-running.png");
                screen.SetFilter("power");
                Log("running programs matching 'power': " + screen.Current.Rows.Count(r => r.Kind == RowKind.Item));
                Shot("14-running-search.png");
                screen.SetFilter("");
            });
            Step("shared", () =>
            {
                foreach (var p in programs.Where(x => x.Name.StartsWith("Wondershare")))
                    Log("WONDERSHARE " + p.Name + ": own data " + Fmt.Size(p.DataBytes) + " [" + string.Join("; ", p.DataFolders) + "]  shared " + Fmt.Size(p.SharedBytes) + " [" + string.Join("; ", p.SharedFolders) + "]");
                var rep = programs.FirstOrDefault(x => x.Name.StartsWith("Wondershare Repairit"));
                if (rep != null) { ShowRootView(BuildPrograms, "programs"); NavigateTo(() => BuildProgram(rep)); Shot("15-program-shared.png"); }
            });
            Step("force-remove", () =>
            {
                var p = programs.FirstOrDefault(x => x.Name.StartsWith("Wondershare Repairit"));
                if (p == null) { Log("no Repairit test program"); return; }
                ShowRootView(BuildPrograms, "programs");
                ShowForceRemove(p);
                Shot("16-force-remove.png");
                var plan = ForceRemove.Plan(p, path => 0);
                foreach (var it in plan) Log("  plan: " + it.Kind + " " + (it.Selected ? "REMOVE" : "keep") + "  " + it.Detail);
                string msg;
                var failed = ForceRemove.Run(plan, out msg);
                Log("FORCE REMOVE: failed=" + failed.Count + " msg=" + msg + " stillInstalled=" + ProgramCatalog.StillInstalled(p) + " folderExists=" + Directory.Exists(p.InstallLocation));
            });
            Step("precise-data", () =>
            {
                foreach (var p in programs.Where(x => x.Name.StartsWith("Quick Share") || x.Name.StartsWith("Google Chrome") || x.Name.StartsWith("Wondershare")))
                    Log("DATA " + p.Name + ": install=" + p.InstallLocation + " (" + Fmt.Size(p.InstallBytes) + ", measured=" + p.SizeMeasured + ")  own=" + Fmt.Size(p.DataBytes) +
                        " [" + string.Join("; ", p.DataFolders) + "]  company(not counted)=[" + string.Join("; ", p.SharedFolders) + "]");
                var qs = programs.FirstOrDefault(x => x.Name.StartsWith("Quick Share"));
                if (qs != null) { ShowRootView(BuildPrograms, "programs"); NavigateTo(() => BuildProgram(qs)); Shot("20-quick-share.png"); }
            });
            Step("clean", () =>
            {
                var p = programs.FirstOrDefault(x => x.Name.StartsWith("Wondershare Filmora"));
                if (p == null) { Log("no Filmora test program"); return; }
                ShowRootView(BuildPrograms, "programs");
                NavigateTo(() => BuildProgram(p));
                screen.SelectRow(screen.Current.Rows.FindIndex(r => r.Text == "Clear cache"));
                Shot("21-program-cleanup.png");
                var cache = AppClean.CachePlan(p, FindNode);
                foreach (var it in cache) Log("  cache plan: " + it.Kind + " " + (it.Selected ? "REMOVE" : "keep") + " " + Fmt.Size(it.Size) + " " + it.Path);
                NavigateTo(() => BuildClean(p, cache, false));
                Shot("22-clear-cache.png");
                var failed = DoClean(p, cache);
                string loc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wondershare Filmora");
                Log("CLEAR CACHE: failed=" + failed.Count + " cacheGone=" + (!Directory.Exists(Path.Combine(loc, "Cache")) || !Directory.EnumerateFiles(Path.Combine(loc, "Cache")).Any()) +
                    " settingsKept=" + File.Exists(Path.Combine(loc, @"profile\settings.json")) + " downloadsKept=" + Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"Wondershare Filmora\Downloads")));
                var reset = AppClean.ResetPlan(p, FindNode);
                foreach (var it in reset) Log("  reset plan: " + it.Kind + " " + (it.Selected ? "REMOVE" : "keep") + " " + it.Path);
                NavigateTo(() => BuildClean(p, reset, true));
                Shot("23-reset.png");
                failed = DoClean(p, reset);
                bool regGone;
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Wondershare\Filmora")) regGone = k == null;
                Log("RESET: failed=" + failed.Count + " dataGone=" + !Directory.Exists(loc) + " registryGone=" + regGone + " programFilesKept=" + Directory.Exists(p.InstallLocation) +
                    " documentsKept=" + Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Wondershare Filmora")));
            });
            Step("settings", () => { ShowRootView(BuildSettings, "settings", true); Shot("17-settings.png"); });
            Step("update-banner", () =>
            {
                FakeAvailableUpdate();
                ShowOverview();
                Shot("18-update-banner.png");
                ShowWhatsNew("9.9.0", available.Notes);
                Shot("19-whats-new.png");
                ClearFakeUpdate();
            });
            Step("update-feed", () =>
            {
                try { var r = Updater.FetchLatest(); Log("GitHub latest release: tag=" + r.Tag + " exe=" + r.ExeUrl + " sha=" + r.Sha256 + " sums=" + r.SumsUrl); }
                catch (Exception ex) { Log("GitHub latest release: " + ex.Message); }
            });
            Step("update-helpers", () =>
            {
                Log("Compare(1.2.0,1.10.0)=" + Updater.Compare("1.2.0", "1.10.0") + "  Compare(v1.2,1.2.0)=" + Updater.Compare("v1.2", "1.2.0") + "  Compare(1.3.0,1.2.9)=" + Updater.Compare("1.3.0", "1.2.9"));
                string sums = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef  SpaceSweep.exe\n";
                Log("FromSums=" + Updater.FromSums(sums, "SpaceSweep.exe"));
                var rr = Updater.ParseRelease("{\"tag_name\":\"v1.3.0\",\"body\":\"- x\",\"html_url\":\"https://github.com/a/b/releases/tag/v1.3.0\",\"assets\":[{\"name\":\"SpaceSweep.exe\",\"browser_download_url\":\"https://x/SpaceSweep.exe\",\"size\":123,\"digest\":\"sha256:ABCDEF\"},{\"name\":\"SHA256SUMS\",\"browser_download_url\":\"https://x/SHA256SUMS\"}]}");
                Log("ParseRelease: version=" + rr.Version + " exe=" + rr.ExeUrl + " size=" + rr.Size + " sha=" + rr.Sha256 + " sums=" + rr.SumsUrl);
                Log("IsInstalled=" + Updater.IsInstalled + " InstallDir=" + Updater.InstallDir);
            });
        }

        // Self-test hooks
        void FakeAvailableUpdate()
        {
            available = new ReleaseInfo
            {
                Version = "9.9.0", PageUrl = AppInfo.ReleasesPage,
                Notes = "## New\n- Example feature one\n- **Example** feature two with a longer line of text that should wrap onto a second line when the window is narrow enough to need it\n\n## Fixed\n- An example fix"
            };
            availableDismissed = false;
            RefreshBanner();
        }

        void ClearFakeUpdate()
        {
            available = null;
            RefreshBanner();
        }
    }
}
