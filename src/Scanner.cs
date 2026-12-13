using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace SpaceSweep
{
    public sealed class FileEntry
    {
        public string Name;
        public long Size;
        public DirNode Dir;

        public string FullPath
        {
            get { return DirNode.Join(Dir.FullPath, Name); }
        }
    }

    /// <summary>One folder in the scanned tree. Only folders are kept in memory; files are summed,
    /// except big files which are remembered so they can be listed.</summary>
    public sealed class DirNode
    {
        public string Name;
        public DirNode Parent;
        public List<DirNode> Children;   // null when the folder has no subfolders
        public List<FileEntry> BigFiles; // files >= Scanner.BigFileThreshold, null when none
        public long Size;                // everything inside, including subfolders
        public long FilesSize;           // files directly in this folder
        public int FileCount;            // files directly in this folder
        public long TotalFiles;          // files including subfolders
        public bool Denied;              // could not be read (permissions)

        public string FullPath
        {
            get
            {
                if (Parent == null) return Name;
                var parts = new List<string>();
                DirNode n = this;
                while (n.Parent != null) { parts.Add(n.Name); n = n.Parent; }
                var sb = new StringBuilder(n.Name.TrimEnd('\\'));
                for (int i = parts.Count - 1; i >= 0; i--) { sb.Append('\\'); sb.Append(parts[i]); }
                return sb.ToString();
            }
        }

        public int ChildCount { get { return Children == null ? 0 : Children.Count; } }

        public DirNode Child(string name)
        {
            if (Children == null) return null;
            foreach (var c in Children)
                if (string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) return c;
            return null;
        }

        public bool IsAncestorOf(DirNode other)
        {
            for (var n = other.Parent; n != null; n = n.Parent) if (n == this) return true;
            return false;
        }

        public static string Join(string dir, string name)
        {
            return dir.EndsWith("\\") ? dir + name : dir + "\\" + name;
        }
    }

    public sealed class ScanResult
    {
        public DirNode Root;
        public string Drive;        // e.g. "C:\"
        public string VolumeLabel;
        public long TotalBytes;
        public long FreeBytes;
        public TimeSpan Elapsed;
        public long DeniedFolders;
        public long Files;

        public long UsedBytes { get { return Math.Max(0, TotalBytes - FreeBytes); } }

        public DirNode Find(string path)
        {
            return Tree.Find(Root, path);
        }
    }

    public static class Tree
    {
        public static DirNode Find(DirNode root, string path)
        {
            if (root == null || string.IsNullOrEmpty(path)) return null;
            string rootPath = root.FullPath.TrimEnd('\\');
            path = path.Trim().TrimEnd('\\');
            if (string.Equals(path, rootPath, StringComparison.OrdinalIgnoreCase)) return root;
            if (!path.StartsWith(rootPath + "\\", StringComparison.OrdinalIgnoreCase)) return null;
            string rest = path.Substring(rootPath.Length + 1);
            DirNode n = root;
            foreach (var part in rest.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                n = n.Child(part);
                if (n == null) return null;
            }
            return n;
        }

        /// <summary>Post-order pass: total sizes, file counts, and children sorted largest first.</summary>
        public static void ComputeTotals(DirNode d)
        {
            long s = d.FilesSize;
            long f = d.FileCount;
            if (d.Children != null)
            {
                foreach (var c in d.Children)
                {
                    ComputeTotals(c);
                    s += c.Size;
                    f += c.TotalFiles;
                }
                d.Children.Sort(BySizeDesc);
            }
            if (d.BigFiles != null) d.BigFiles.Sort((a, b) => b.Size.CompareTo(a.Size));
            d.Size = s;
            d.TotalFiles = f;
        }

        public static int BySizeDesc(DirNode a, DirNode b)
        {
            return b.Size.CompareTo(a.Size);
        }

        /// <summary>Removes a folder from the tree and updates the sizes of everything above it.</summary>
        public static void Remove(DirNode n)
        {
            var p = n.Parent;
            if (p == null || p.Children == null) return;
            p.Children.Remove(n);
            Propagate(p, -n.Size, -n.TotalFiles);
        }

        public static void RemoveFile(FileEntry f)
        {
            var d = f.Dir;
            if (d.BigFiles != null) d.BigFiles.Remove(f);
            d.FilesSize -= f.Size;
            d.FileCount--;
            Propagate(d, -f.Size, -1);
        }

        /// <summary>Puts a freshly scanned copy of a folder in place of the old one.</summary>
        public static void Replace(DirNode oldNode, DirNode fresh)
        {
            var p = oldNode.Parent;
            fresh.Name = oldNode.Name;
            fresh.Parent = p;
            if (p == null) return;
            int i = p.Children.IndexOf(oldNode);
            if (i >= 0) p.Children[i] = fresh; else p.Children.Add(fresh);
            Propagate(p, fresh.Size - oldNode.Size, fresh.TotalFiles - oldNode.TotalFiles);
        }

        static void Propagate(DirNode from, long sizeDelta, long filesDelta)
        {
            for (var a = from; a != null; a = a.Parent)
            {
                a.Size += sizeDelta;
                a.TotalFiles += filesDelta;
                if (a.Children != null) a.Children.Sort(BySizeDesc);
            }
        }

        public static IEnumerable<DirNode> All(DirNode root)
        {
            var st = new Stack<DirNode>();
            st.Push(root);
            while (st.Count > 0)
            {
                var n = st.Pop();
                yield return n;
                if (n.Children != null) foreach (var c in n.Children) st.Push(c);
            }
        }
    }

    /// <summary>Fast multi-threaded folder scanner built on FindFirstFileEx.</summary>
    public sealed class Scanner
    {
        public const long BigFileThreshold = 8L * 1024 * 1024;

        public long FilesScanned;
        public long BytesScanned;
        public long DirsScanned;
        public long DeniedDirs;
        public volatile string CurrentPath = "";
        public volatile bool Cancel;

        ConcurrentStack<DirNode> work;
        int pending;

        public DirNode Scan(string rootPath)
        {
            var root = new DirNode { Name = rootPath };
            work = new ConcurrentStack<DirNode>();
            pending = 1;
            work.Push(root);
            int n = Math.Max(4, Math.Min(16, Environment.ProcessorCount * 2)); // disks answer faster with several requests in flight
            var threads = new Thread[n];
            for (int i = 0; i < n; i++)
            {
                threads[i] = new Thread(Worker);
                threads[i].IsBackground = true;
                threads[i].Start();
            }
            foreach (var t in threads) t.Join();
            Tree.ComputeTotals(root);
            return root;
        }

        public ScanResult ScanDrive(string drive)
        {
            var sw = Stopwatch.StartNew();
            var res = new ScanResult { Drive = drive };
            try
            {
                var di = new DriveInfo(drive);
                res.TotalBytes = di.TotalSize;
                res.FreeBytes = di.TotalFreeSpace;
                res.VolumeLabel = di.VolumeLabel;
            }
            catch { }
            res.Root = Scan(drive);
            res.Elapsed = sw.Elapsed;
            res.DeniedFolders = DeniedDirs;
            res.Files = FilesScanned;
            return res;
        }

        void Worker()
        {
            int idle = 0;
            while (true)
            {
                DirNode d;
                if (work.TryPop(out d))
                {
                    idle = 0;
                    if (!Cancel)
                    {
                        try { ScanOne(d); }
                        catch { d.Denied = true; }
                    }
                    Interlocked.Decrement(ref pending);
                }
                else
                {
                    if (Thread.VolatileRead(ref pending) == 0) return;
                    Thread.Sleep(idle++ < 20 ? 0 : 1);
                }
            }
        }

        void ScanOne(DirNode d)
        {
            string path = d.FullPath;
            CurrentPath = path;
            string search = Native.LongPath(path.EndsWith("\\") ? path + "*" : path + "\\*");
            WIN32_FIND_DATA fd;
            IntPtr h = Native.FindFirstFileExW(search, Native.FindExInfoBasic, out fd,
                Native.FindExSearchNameMatch, IntPtr.Zero, Native.FIND_FIRST_EX_LARGE_FETCH);
            if (h == Native.INVALID_HANDLE_VALUE)
            {
                d.Denied = true;
                Interlocked.Increment(ref DeniedDirs);
                return;
            }
            long files = 0, bytes = 0;
            try
            {
                do
                {
                    string name = fd.cFileName;
                    uint a = fd.dwFileAttributes;
                    if ((a & Native.ATTR_DIRECTORY) != 0)
                    {
                        if (name == "." || name == "..") continue;
                        // Junctions and symbolic links point at folders that are counted elsewhere.
                        if ((a & Native.ATTR_REPARSE_POINT) != 0) continue;
                        var c = new DirNode { Name = name, Parent = d };
                        if (d.Children == null) d.Children = new List<DirNode>();
                        d.Children.Add(c);
                        Interlocked.Increment(ref pending);
                        work.Push(c);
                    }
                    else
                    {
                        long size = ((long)fd.nFileSizeHigh << 32) | fd.nFileSizeLow;
                        // Cloud placeholders (OneDrive "online-only" files) take no space on the disk.
                        if ((a & (Native.ATTR_RECALL_ON_DATA_ACCESS | Native.ATTR_RECALL_ON_OPEN | Native.ATTR_OFFLINE)) != 0)
                            size = 0;
                        d.FilesSize += size;
                        d.FileCount++;
                        files++;
                        bytes += size;
                        if (size >= BigFileThreshold)
                        {
                            if (d.BigFiles == null) d.BigFiles = new List<FileEntry>();
                            d.BigFiles.Add(new FileEntry { Name = name, Size = size, Dir = d });
                        }
                    }
                } while (!Cancel && Native.FindNextFileW(h, out fd));
            }
            finally
            {
                Native.FindClose(h);
            }
            Interlocked.Add(ref FilesScanned, files);
            Interlocked.Add(ref BytesScanned, bytes);
            Interlocked.Increment(ref DirsScanned);
        }
    }
}
