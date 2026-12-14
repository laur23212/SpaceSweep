"""Folder-size tree model, built from the sweepscan stream. Mirrors the Windows DirNode/Tree."""
import os
import locale

BIG_FILE_THRESHOLD = 8 * 1024 * 1024

try:
    locale.setlocale(locale.LC_ALL, "")
except Exception:
    pass


def fmt_size(num):
    if num is None:
        return ""
    if num < 0:
        num = 0
    units = ("B", "KB", "MB", "GB", "TB", "PB")
    v = float(num)
    u = 0
    while v >= 1000 and u < len(units) - 1:
        v /= 1024.0
        u += 1
    if u == 0:
        return "%d %s" % (int(v), units[u])
    return ("%.1f %s" if v >= 100 else "%.2f %s") % (v, units[u])


def fmt_count(n):
    try:
        return "{:,}".format(int(n))
    except Exception:
        return str(n)


class FileEntry:
    __slots__ = ("name", "size", "dir")

    def __init__(self, name, size, d):
        self.name = name
        self.size = size
        self.dir = d

    @property
    def full_path(self):
        return os.path.join(self.dir.full_path, self.name)


class DirNode:
    __slots__ = ("name", "parent", "children", "big_files", "size",
                 "files_size", "file_count", "total_files", "denied", "_path")

    def __init__(self, name, path=None):
        self.name = name
        self.parent = None
        self.children = []
        self.big_files = []
        self.size = 0
        self.files_size = 0
        self.file_count = 0
        self.total_files = 0
        self.denied = False
        self._path = path

    @property
    def full_path(self):
        if self._path is not None:
            return self._path
        if self.parent is None:
            return self.name
        return os.path.join(self.parent.full_path, self.name)

    @property
    def child_count(self):
        return len(self.children)

    def child(self, name):
        for c in self.children:
            if c.name == name:
                return c
        return None

    def is_ancestor_of(self, other):
        n = other.parent
        while n is not None:
            if n is self:
                return True
            n = n.parent
        return False


def build_tree(stream, root_path):
    """Builds the DirNode tree from sweepscan's text output. `stream` yields lines."""
    nodes = {}
    big = {}
    summary = {"bytes": 0, "files": 0, "denied": 0}
    root_path = root_path.rstrip("/") or "/"

    for line in stream:
        if not line:
            continue
        kind = line[0]
        if kind == "d":
            # d <subtree> <files> <direct_b> <direct_f> <denied> <path>
            parts = line.rstrip("\n").split("\t", 6)
            if len(parts) < 7:
                continue
            _, sb, sf, db, df, den, path = parts
            n = DirNode(os.path.basename(path) or path, path)
            n.size = int(sb)
            n.total_files = int(sf)
            n.files_size = int(db)
            n.file_count = int(df)
            n.denied = den == "1"
            nodes[path] = n
        elif kind == "f":
            parts = line.rstrip("\n").split("\t", 2)
            if len(parts) < 3:
                continue
            _, sz, path = parts
            big.setdefault(os.path.dirname(path), []).append((os.path.basename(path), int(sz)))
        elif kind == "s":
            parts = line.rstrip("\n").split("\t")
            if len(parts) >= 4:
                summary = {"bytes": int(parts[1]), "files": int(parts[2]), "denied": int(parts[3])}

    root = nodes.get(root_path)
    if root is None:
        root = DirNode(os.path.basename(root_path) or root_path, root_path)
        nodes[root_path] = root

    # Link children to parents by directory name.
    for path, n in nodes.items():
        if path == root_path:
            continue
        parent = nodes.get(os.path.dirname(path))
        if parent is not None:
            n.parent = parent
            parent.children.append(n)

    # Attach big files.
    for dpath, files in big.items():
        d = nodes.get(dpath)
        if d is None:
            continue
        for name, sz in files:
            d.big_files.append(FileEntry(name, sz, d))

    for n in nodes.values():
        n.children.sort(key=lambda c: c.size, reverse=True)
        if n.big_files:
            n.big_files.sort(key=lambda f: f.size, reverse=True)

    return root, summary


def find(root, path):
    if root is None or not path:
        return None
    rp = root.full_path.rstrip("/") or "/"
    path = path.rstrip("/") or "/"
    if path == rp:
        return root
    prefix = rp + "/" if rp != "/" else "/"
    if not path.startswith(prefix):
        return None
    rest = path[len(prefix):]
    n = root
    for part in rest.split("/"):
        if not part:
            continue
        n = n.child(part)
        if n is None:
            return None
    return n


def find_in(scans, path):
    """scans: iterable of objects with .root."""
    if not path:
        return None
    for s in scans:
        n = find(s.root, path)
        if n is not None:
            return n
    return None


def all_nodes(root):
    stack = [root]
    while stack:
        n = stack.pop()
        yield n
        stack.extend(n.children)


def largest_files(root, limit):
    out = []
    for n in all_nodes(root):
        out.extend(n.big_files)
    out.sort(key=lambda f: f.size, reverse=True)
    return out[:limit]


def _propagate(node, size_delta, files_delta):
    a = node
    while a is not None:
        a.size += size_delta
        a.total_files += files_delta
        if a.children:
            a.children.sort(key=lambda c: c.size, reverse=True)
        a = a.parent


def remove_node(n):
    p = n.parent
    if p is None or n not in p.children:
        return
    p.children.remove(n)
    _propagate(p, -n.size, -n.total_files)


def remove_file(f):
    d = f.dir
    if f in d.big_files:
        d.big_files.remove(f)
    d.files_size -= f.size
    d.file_count -= 1
    _propagate(d, -f.size, -1)


def replace_node(old, fresh):
    p = old.parent
    fresh.name = old.name
    fresh.parent = p
    fresh._path = old._path
    if p is None:
        return
    try:
        i = p.children.index(old)
        p.children[i] = fresh
    except ValueError:
        p.children.append(fresh)
    _propagate(p, fresh.size - old.size, fresh.total_files - old.total_files)
