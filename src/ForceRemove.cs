using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace SpaceSweep
{
    public enum RemovalKind { Folder, Service, Shortcut, StartupEntry, UninstallEntry }

    public sealed class RemovalItem
    {
        public RemovalKind Kind;
        public string Label = "";
        public string Detail = "";
        public string Path = "";        // folder or shortcut path
        public long Size;
        public bool Selected = true;
        public bool NeedsAdmin;
        public string ServiceName;
        public RegistryHive Hive;
        public RegistryView View;
        public string KeyPath;          // registry key (without hive)
        public string ValueName;        // for startup entries
    }

    /// <summary>Removes a program whose own uninstaller is broken: its running processes, folders,
    /// services, shortcuts, startup entries and finally its entry in Windows' list of installed apps.</summary>
    public static class ForceRemove
    {
        public static List<RemovalItem> Plan(InstalledProgram p, Func<string, long> sizeOf)
        {
            var items = new List<RemovalItem>();
            string dir = ProgramCatalog.IsUsableInstallDir(p.InstallLocation) && Directory.Exists(p.InstallLocation) ? p.InstallLocation.TrimEnd('\\') : null;
            if (dir != null)
                items.Add(new RemovalItem
                {
                    Kind = RemovalKind.Folder, Label = "Program folder", Path = dir, Detail = dir, Size = sizeOf(dir),
                    NeedsAdmin = NeedsAdminPath(dir)
                });
            foreach (var f in p.DataFolders.Where(Directory.Exists))
                items.Add(new RemovalItem { Kind = RemovalKind.Folder, Label = "Data folder", Path = f, Detail = f, Size = sizeOf(f), NeedsAdmin = NeedsAdminPath(f) });
            foreach (var f in p.SharedFolders.Where(Directory.Exists))
                items.Add(new RemovalItem
                {
                    Kind = RemovalKind.Folder, Label = "Company folder", Path = f, Size = sizeOf(f), Selected = false,
                    Detail = f + "  ·  may hold data of other programs from " + (p.Publisher.Length > 0 ? p.Publisher : "this company"),
                    NeedsAdmin = NeedsAdminPath(f)
                });

            if (dir != null)
            {
                string prefix = dir + "\\";
                // Windows services that run from the program folder
                try
                {
                    using (var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                        if (services != null)
                            foreach (var name in services.GetSubKeyNames())
                            {
                                try
                                {
                                    using (var k = services.OpenSubKey(name))
                                    {
                                        var img = k == null ? null : k.GetValue("ImagePath") as string;
                                        if (string.IsNullOrEmpty(img)) continue;
                                        string path = Environment.ExpandEnvironmentVariables(img).Trim().Trim('"');
                                        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && img.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) < 0) continue;
                                        string disp = k.GetValue("DisplayName") as string;
                                        items.Add(new RemovalItem
                                        {
                                            Kind = RemovalKind.Service, Label = "Windows service", ServiceName = name, NeedsAdmin = true,
                                            Detail = (string.IsNullOrEmpty(disp) || disp.StartsWith("@") ? name : disp + " (" + name + ")")
                                        });
                                    }
                                }
                                catch { }
                            }
                }
                catch { }

                // Shortcuts in the Start menu and on desktops
                var linkRoots = new List<KeyValuePair<string, bool>>
                {
                    new KeyValuePair<string, bool>(Environment.GetFolderPath(Environment.SpecialFolder.Programs), false),
                    new KeyValuePair<string, bool>(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), true),
                    new KeyValuePair<string, bool>(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), false),
                    new KeyValuePair<string, bool>(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), true)
                };
                foreach (var root in linkRoots)
                {
                    if (string.IsNullOrEmpty(root.Key) || !Directory.Exists(root.Key)) continue;
                    IEnumerable<string> links;
                    try { links = Directory.GetFiles(root.Key, "*.lnk", SearchOption.AllDirectories); }
                    catch { continue; }
                    foreach (var lnk in links)
                    {
                        string t = Updater.ShortcutTarget(lnk);
                        if (t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            items.Add(new RemovalItem { Kind = RemovalKind.Shortcut, Label = "Shortcut", Path = lnk, Detail = lnk, NeedsAdmin = root.Value });
                    }
                }

                // Programs that start with Windows
                foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                    foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    {
                        try
                        {
                            using (var b = RegistryKey.OpenBaseKey(hive, view))
                            using (var run = b.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                            {
                                if (run == null) continue;
                                foreach (var v in run.GetValueNames())
                                {
                                    var data = run.GetValue(v) as string;
                                    if (data == null || data.IndexOf(prefix, StringComparison.OrdinalIgnoreCase) < 0) continue;
                                    if (items.Any(x => x.Kind == RemovalKind.StartupEntry && x.ValueName == v && x.Hive == hive)) continue;
                                    items.Add(new RemovalItem
                                    {
                                        Kind = RemovalKind.StartupEntry, Label = "Starts with Windows", Detail = v + "  ·  " + data,
                                        Hive = hive, View = view, KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run", ValueName = v,
                                        NeedsAdmin = hive == RegistryHive.LocalMachine
                                    });
                                }
                            }
                        }
                        catch { }
                    }
            }

            items.Add(new RemovalItem
            {
                Kind = RemovalKind.UninstallEntry, Label = "Entry in Windows' installed apps", Detail = p.Name,
                Hive = p.Hive, View = p.View, KeyPath = ProgramCatalog.UninstallPath + "\\" + p.KeyName,
                NeedsAdmin = p.Hive == RegistryHive.LocalMachine
            });
            return items;
        }

        static bool NeedsAdminPath(string path)
        {
            foreach (var f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.Windows })
            {
                string d = Environment.GetFolderPath(f);
                if (d.Length > 0 && path.StartsWith(d.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
            string pf64 = Environment.GetEnvironmentVariable("ProgramW6432");
            return !string.IsNullOrEmpty(pf64) && path.StartsWith(pf64.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsDone(RemovalItem it)
        {
            try
            {
                switch (it.Kind)
                {
                    case RemovalKind.Folder: return !Directory.Exists(it.Path);
                    case RemovalKind.Shortcut: return !File.Exists(it.Path);
                    case RemovalKind.Service:
                        using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + it.ServiceName)) return k == null;
                    case RemovalKind.StartupEntry:
                        using (var b = RegistryKey.OpenBaseKey(it.Hive, it.View))
                        using (var k = b.OpenSubKey(it.KeyPath)) return k == null || k.GetValue(it.ValueName) == null;
                    case RemovalKind.UninstallEntry:
                        using (var b = RegistryKey.OpenBaseKey(it.Hive, it.View))
                        using (var k = b.OpenSubKey(it.KeyPath)) return k == null;
                }
            }
            catch { }
            return false;
        }

        static void ClearReadOnly(string dir)
        {
            try
            {
                foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            }
            catch { }
        }

        /// <summary>Does the removal. Returns the items that could not be removed; message explains why when known.</summary>
        public static List<RemovalItem> Run(List<RemovalItem> all, out string message)
        {
            message = null;
            var items = all.Where(i => i.Selected).ToList();

            // 1) End whatever runs from or holds files in the folders.
            var lockers = new List<LockInfo>();
            foreach (var f in items.Where(i => i.Kind == RemovalKind.Folder))
                foreach (var l in Locks.Find(f.Path))
                    if (!lockers.Any(x => x.Pid == l.Pid)) lockers.Add(l);
            if (lockers.Count > 0)
            {
                string m;
                Locks.End(lockers, out m);
                if (m != null) message = m;
            }

            // 2) Everything that doesn't need administrator rights.
            var admin = new List<RemovalItem>();
            foreach (var it in items)
            {
                if (it.NeedsAdmin) { admin.Add(it); continue; }
                try
                {
                    switch (it.Kind)
                    {
                        case RemovalKind.Folder: ClearReadOnly(it.Path); Directory.Delete(it.Path, true); break;
                        case RemovalKind.Shortcut: File.Delete(it.Path); break;
                        case RemovalKind.StartupEntry:
                            using (var b = RegistryKey.OpenBaseKey(it.Hive, it.View))
                            using (var k = b.OpenSubKey(it.KeyPath, true)) if (k != null) k.DeleteValue(it.ValueName, false);
                            break;
                        case RemovalKind.UninstallEntry:
                            using (var b = RegistryKey.OpenBaseKey(it.Hive, it.View)) b.DeleteSubKeyTree(it.KeyPath, false);
                            break;
                    }
                }
                catch { }
                if (!IsDone(it)) admin.Add(it);
            }

            // 3) One administrator prompt for the rest.
            if (admin.Count > 0)
            {
                var sb = new StringBuilder();
                sb.AppendLine("@echo off");
                sb.AppendLine("chcp 65001 >nul");
                foreach (var it in admin.Where(i => i.Kind == RemovalKind.Service))
                    sb.AppendLine("sc stop \"" + it.ServiceName + "\" >nul 2>&1");
                if (admin.Any(i => i.Kind == RemovalKind.Service)) sb.AppendLine("ping 127.0.0.1 -n 4 >nul");
                foreach (var it in admin)
                {
                    switch (it.Kind)
                    {
                        case RemovalKind.Service: sb.AppendLine("sc delete \"" + it.ServiceName + "\" >nul 2>&1"); break;
                        case RemovalKind.Folder:
                            sb.AppendLine("attrib -r -s -h \"" + it.Path + "\\*\" /s /d >nul 2>&1");
                            sb.AppendLine("rmdir /s /q \"" + it.Path + "\" >nul 2>&1");
                            break;
                        case RemovalKind.Shortcut: sb.AppendLine("del /f /q \"" + it.Path + "\" >nul 2>&1"); break;
                        case RemovalKind.StartupEntry:
                            sb.AppendLine("reg delete \"" + HiveName(it.Hive) + "\\" + it.KeyPath + "\" /v \"" + it.ValueName + "\" /f " + ViewSwitch(it.View) + " >nul 2>&1");
                            break;
                        case RemovalKind.UninstallEntry:
                            sb.AppendLine("reg delete \"" + HiveName(it.Hive) + "\\" + it.KeyPath + "\" /f " + ViewSwitch(it.View) + " >nul 2>&1");
                            break;
                    }
                }
                string script = System.IO.Path.Combine(Settings.DataDir, "force-remove.cmd");
                File.WriteAllText(script, sb.ToString(), new UTF8Encoding(false));
                try
                {
                    var psi = new ProcessStartInfo("cmd.exe", "/c \"\"" + script + "\"\"")
                    {
                        UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                        WorkingDirectory = System.IO.Path.GetTempPath()
                    };
                    using (var p = Process.Start(psi)) if (p != null) p.WaitForExit(180000);
                }
                catch (Win32Exception ex)
                {
                    message = ex.NativeErrorCode == 1223 ? "The administrator prompt was declined, so the protected parts were left in place." : ex.Message;
                }
                try { File.Delete(script); } catch { }
            }
            return items.Where(i => !IsDone(i)).ToList();
        }

        static string HiveName(RegistryHive h) { return h == RegistryHive.LocalMachine ? "HKLM" : "HKCU"; }
        static string ViewSwitch(RegistryView v) { return v == RegistryView.Registry32 ? "/reg:32" : "/reg:64"; }
    }
}
