using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace SpaceSweep
{
    public enum CleanKind { Cache, Download, Data, Registry }

    public sealed class CleanItem
    {
        public CleanKind Kind;
        public string Path = "";      // folder, or registry key under HKEY_CURRENT_USER
        public string Label = "";
        public long Size;
        public bool Selected = true;
    }

    /// <summary>Clear an app's cache, or reset it to how it was right after installing.</summary>
    public static class AppClean
    {
        static readonly HashSet<string> CacheNames = new HashSet<string>(new[] {
            "cache", "caches", "codecache", "gpucache", "shadercache", "grshadercache", "graphitedawncache", "dawncache",
            "dawnwebgpucache", "dawngraphitecache", "mediacache", "webcache", "inetcache", "crashpad", "crashdumps",
            "crashreports", "crashes", "crash", "logs", "log", "temp", "tmp", "cachestorage", "scriptcache", "jumplistcache",
            "updatecache", "squirreltemp", "thumbnailcache", "thumbcache", "thumbnails", "previewcache", "proxycache",
            "diskcache", "httpcache", "imagecache", "fontcache", "dxcache", "glcache", "vulkancache", "nvcache"
        });

        static readonly HashSet<string> DownloadNames = new HashSet<string>(new[] {
            "downloads", "download", "downloaded", "downloadedmedia", "stock", "stockmedia", "stockfootage",
            "onlineresources", "onlineresource", "resourcedownload", "assetsdownload", "downloadedassets"
        });

        static bool IsCacheName(string name)
        {
            string n = ProgramCatalog.Norm(name);
            return CacheNames.Contains(n) || (n.Length > 5 && n.EndsWith("cache"));
        }

        /// <summary>Cache folders (and re-downloadable content, off by default) inside the program's own data folders.</summary>
        public static List<CleanItem> CachePlan(InstalledProgram p, Func<string, DirNode> find)
        {
            var items = new List<CleanItem>();
            foreach (var folder in p.DataFolders)
            {
                var root = find(folder);
                if (root == null) continue;
                if (IsCacheName(root.Name)) { items.Add(Item(CleanKind.Cache, root)); continue; }
                var stack = new Stack<KeyValuePair<DirNode, int>>();
                stack.Push(new KeyValuePair<DirNode, int>(root, 0));
                while (stack.Count > 0)
                {
                    var kv = stack.Pop();
                    if (kv.Key.Children == null || kv.Value >= 8) continue;
                    foreach (var c in kv.Key.Children)
                    {
                        if (c.Size <= 0) continue;
                        if (IsCacheName(c.Name)) items.Add(Item(CleanKind.Cache, c));
                        else if (DownloadNames.Contains(ProgramCatalog.Norm(c.Name))) { var it = Item(CleanKind.Download, c); it.Selected = false; items.Add(it); }
                        else stack.Push(new KeyValuePair<DirNode, int>(c, kv.Value + 1));
                    }
                }
            }
            return items.OrderBy(i => i.Kind).ThenByDescending(i => i.Size).ToList();
        }

        static CleanItem Item(CleanKind k, DirNode n)
        {
            return new CleanItem { Kind = k, Path = n.FullPath, Label = n.Name, Size = n.Size };
        }

        /// <summary>Everything the program keeps about you: its own data folders and its settings in the registry.</summary>
        public static List<CleanItem> ResetPlan(InstalledProgram p, Func<string, DirNode> find)
        {
            var items = new List<CleanItem>();
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments).TrimEnd('\\') + "\\";
            foreach (var folder in p.DataFolders)
            {
                var n = find(folder);
                CleanItem it = null;
                if (n != null) it = Item(CleanKind.Data, n);
                else if (Directory.Exists(folder)) it = new CleanItem { Kind = CleanKind.Data, Path = folder, Label = System.IO.Path.GetFileName(folder) };
                if (it == null) continue;
                // Folders in Documents often hold your own projects and exports: kept unless you switch them on.
                if (folder.StartsWith(docs, StringComparison.OrdinalIgnoreCase))
                {
                    it.Selected = false;
                    it.Label += "  (in Documents — may hold your own projects)";
                }
                items.Add(it);
            }
            foreach (var key in RegistrySettings(p))
                items.Add(new CleanItem { Kind = CleanKind.Registry, Path = key, Label = @"HKEY_CURRENT_USER\" + key });
            return items;
        }

        static readonly HashSet<string> SkipKeys = new HashSet<string>(new[] {
            "microsoft", "classes", "policies", "wow6432node", "clients", "registeredapplications", "appdatalow", "khronos", "intel", "nvidia"
        });

        /// <summary>HKCU\Software\&lt;Program&gt; or HKCU\Software\&lt;Company&gt;\&lt;Program&gt;.</summary>
        public static List<string> RegistrySettings(InstalledProgram p)
        {
            var res = new List<string>();
            try
            {
                using (var sw = Registry.CurrentUser.OpenSubKey("Software"))
                {
                    if (sw == null) return res;
                    foreach (var name in sw.GetSubKeyNames())
                    {
                        string norm = ProgramCatalog.Norm(name);
                        if (SkipKeys.Contains(norm)) continue;
                        int score = ProgramCatalog.NameScore(name, p);
                        if (score >= 3) { res.Add(@"Software\" + name); continue; }
                        if (!p.PublisherKeys.Contains(norm)) continue;
                        using (var company = sw.OpenSubKey(name))
                        {
                            if (company == null) continue;
                            foreach (var sub in company.GetSubKeyNames())
                                if (ProgramCatalog.NameScore(sub, p) >= 3) res.Add(@"Software\" + name + @"\" + sub);
                        }
                    }
                }
            }
            catch { }
            return res;
        }

        /// <summary>Folders and files a program is running from or holding open, so they can be ended first.</summary>
        public static List<LockInfo> Blockers(InstalledProgram p, IEnumerable<CleanItem> items)
        {
            var all = new List<LockInfo>();
            var paths = items.Where(i => i.Selected && i.Kind != CleanKind.Registry).Select(i => i.Path).ToList();
            if (p.InstallLocation.Length > 0 && Directory.Exists(p.InstallLocation)) paths.Add(p.InstallLocation);
            foreach (var path in paths)
                foreach (var l in Locks.Find(path))
                    if (!all.Any(x => x.Pid == l.Pid)) all.Add(l);
            return all;
        }

        /// <summary>Removes the selected items. Caches are deleted outright (the app rebuilds them);
        /// data and downloads go to the Recycle Bin. Returns the items that are still there.</summary>
        public static List<CleanItem> Run(List<CleanItem> items)
        {
            var failed = new List<CleanItem>();
            foreach (var it in items.Where(i => i.Selected))
            {
                try
                {
                    switch (it.Kind)
                    {
                        case CleanKind.Cache:
                            DeleteContents(it.Path);
                            try { Directory.Delete(it.Path, false); } catch { }
                            break;
                        case CleanKind.Download:
                        case CleanKind.Data:
                            FileSystem.DeleteDirectory(it.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);
                            break;
                        case CleanKind.Registry:
                            Registry.CurrentUser.DeleteSubKeyTree(it.Path, false);
                            break;
                    }
                }
                catch { }
                if (StillThere(it)) failed.Add(it);
            }
            return failed;
        }

        static bool StillThere(CleanItem it)
        {
            if (it.Kind == CleanKind.Registry)
            {
                try { using (var k = Registry.CurrentUser.OpenSubKey(it.Path)) return k != null; } catch { return true; }
            }
            if (it.Kind == CleanKind.Cache)
            {
                // A cache folder that still exists but is (nearly) empty counts as cleared.
                try { return Directory.Exists(it.Path) && Directory.EnumerateFiles(it.Path, "*", System.IO.SearchOption.AllDirectories).Any(); }
                catch { return false; }
            }
            return Directory.Exists(it.Path);
        }

        /// <summary>Deletes everything inside a folder, skipping files that are in use instead of giving up.</summary>
        static void DeleteContents(string dir)
        {
            string[] files, dirs;
            try { files = Directory.GetFiles(dir); dirs = Directory.GetDirectories(dir); }
            catch { return; }
            foreach (var f in files)
            {
                try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } catch { }
            }
            foreach (var d in dirs)
            {
                try
                {
                    if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) { Directory.Delete(d, false); continue; }
                }
                catch { continue; }
                DeleteContents(d);
                try { Directory.Delete(d, false); } catch { }
            }
        }
    }
}
