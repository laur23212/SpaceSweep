using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.VisualBasic.FileIO;

namespace SpaceSweep
{
    public sealed partial class MainForm
    {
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
            Action go = () => DoDeleteFolder(path, permanent);
            if (NothingLocks(path, "folder", go)) go();
        }

        /// <summary>True when no program is using path. Otherwise shows who is, with End task buttons;
        /// proceed runs once they are ended.</summary>
        bool NothingLocks(string path, string what, Action proceed)
        {
            List<LockInfo> lockers;
            Cursor = Cursors.WaitCursor;
            try { lockers = Locks.Find(path); }
            catch (Exception ex) { Log("lock check failed: " + ex.Message); lockers = new List<LockInfo>(); }
            finally { Cursor = Cursors.Default; }
            if (lockers.Count == 0) return true;
            NavigateTo(() => BuildLockers(path, what, proceed));
            return false;
        }

        void DoDeleteFolder(string path, bool permanent)
        {
            var n = Analysis.FindAnywhere(scans.Values, path);
            long before = n != null ? n.Size : 0;
            try
            {
                FileSystem.DeleteDirectory(path, UIOption.AllDialogs,
                    permanent ? RecycleOption.DeletePermanently : RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
            }
            catch (Exception ex) { Log("delete failed: " + ex.Message); }
            Cursor = Cursors.WaitCursor;
            try
            {
                if (n != null)
                {
                    if (!Directory.Exists(path)) Tree.Remove(n);
                    else if (n.Parent != null) Tree.Replace(n, new Scanner().Scan(path));
                }
                var remaining = Directory.Exists(path) ? Analysis.FindAnywhere(scans.Values, path) : null;
                long freed = before - (remaining != null ? remaining.Size : 0);
                AfterChange(!permanent);
                if (freed > 0)
                    screen.Toast(permanent ? "Deleted " + Fmt.Size(freed) : "Moved " + Fmt.Size(freed) + " to the Recycle Bin — empty it to free the space");
            }
            finally { Cursor = Cursors.Default; }
            if (Directory.Exists(path))
            {
                Action retry = () => DoDeleteFolder(path, permanent);
                if (NothingLocks(path, "folder", retry))
                    ShowError("Couldn't delete everything in\n" + path + "\n\nNo running program seems to be using it. If it is open in a File Explorer window, close that window and try again.");
            }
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
            Action go = () => DoDeleteFile(f, permanent);
            if (NothingLocks(path, "file", go)) go();
        }

        void DoDeleteFile(FileEntry f, bool permanent)
        {
            string path = f.FullPath;
            try
            {
                FileSystem.DeleteFile(path, UIOption.AllDialogs,
                    permanent ? RecycleOption.DeletePermanently : RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
            }
            catch (Exception ex) { Log("delete failed: " + ex.Message); }
            if (!File.Exists(path))
            {
                Tree.RemoveFile(f);
                AfterChange(!permanent);
                screen.Toast(permanent ? "Deleted " + Fmt.Size(f.Size) : "Moved " + Fmt.Size(f.Size) + " to the Recycle Bin — empty it to free the space");
            }
            else
            {
                Action retry = () => DoDeleteFile(f, permanent);
                if (NothingLocks(path, "file", retry)) ShowError("Couldn't delete the file:\n\n" + path);
            }
        }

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
            BuildNav();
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
        Process uninstallProc;
        DateTime? uninstallExited;
        bool uninstallStuck, stuckDismissed;

        void Uninstall(InstalledProgram p)
        {
            if (watching != null)
            {
                MessageBox.Show(this, "Still waiting for the uninstaller of " + watching.Name + ". Finish that one first (or click “Stop waiting”).", "SpaceSweep");
                return;
            }
            if (!p.CanUninstall)
            {
                if (MessageBox.Show(this, p.Name + " didn't register an uninstaller.\n\nForce remove it instead? You'll see exactly what would be removed first.", "SpaceSweep", MessageBoxButtons.YesNo) == DialogResult.Yes)
                    ShowForceRemove(p);
                return;
            }
            string data = p.DataBytes > 0 ? "\n\nSpaceSweep also found " + Fmt.Size(p.DataBytes) + " of data it keeps outside its folder. Uninstallers usually leave that behind — you'll get a list afterwards." : "";
            if (MessageBox.Show(this, "Uninstall " + p.Name + "?\n\nThe program's own uninstaller will open. Follow its steps." + data,
                "SpaceSweep", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Process proc;
            try { proc = ProgramCatalog.StartUninstall(p); }
            catch (Exception ex)
            {
                if (MessageBox.Show(this, "The uninstaller of " + p.Name + " couldn't start:\n\n" + ex.Message + "\n\nForce remove it instead? You'll see exactly what would be removed first.",
                    "SpaceSweep", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) ShowForceRemove(p);
                return;
            }
            if (proc == null) return;
            watching = p;
            watchStart = DateTime.Now;
            uninstallProc = proc;
            uninstallExited = null;
            uninstallStuck = false;
            stuckDismissed = false;
            RefreshBanner();
            watchTimer.Start();
        }

        void StopWatching()
        {
            watchTimer.Stop();
            watching = null;
            uninstallProc = null;
            uninstallStuck = false;
            RefreshBanner();
        }

        static bool UninstallerHelperRunning()
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string n = p.ProcessName.ToLowerInvariant();
                    if (n.StartsWith("_iu") || n.StartsWith("au_") || n.StartsWith("unins") || n.StartsWith("uninst") || n.Contains("uninstall")) return true;
                }
                catch { }
                finally { p.Dispose(); }
            }
            return false;
        }

        void CheckUninstall()
        {
            var p = watching;
            if (p == null) { watchTimer.Stop(); return; }
            if (!ProgramCatalog.StillInstalled(p))
            {
                StopWatching();
                OnUninstalled(p);
                return;
            }
            try
            {
                if (uninstallProc != null && uninstallExited == null && uninstallProc.HasExited) uninstallExited = DateTime.Now;
            }
            catch { uninstallExited = uninstallExited ?? DateTime.Now; }
            // The uninstaller closed but the program is still there: it probably failed (e.g. a missing DLL).
            if (!uninstallStuck && !stuckDismissed && uninstallExited != null && (DateTime.Now - uninstallExited.Value).TotalSeconds > 15 && !UninstallerHelperRunning())
            {
                uninstallStuck = true;
                RefreshBanner();
            }
            if ((DateTime.Now - watchStart).TotalMinutes > 60) StopWatching();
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
            screen.BusyDetails = new List<string>();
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

    }
}
