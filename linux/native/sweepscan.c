/*
 * sweepscan - fast directory-tree size scanner for SpaceSweep (Linux).
 *
 * Walks one directory tree physically (never following symlinks, never
 * crossing into another mounted filesystem) and prints, for every directory,
 * the total size of everything inside it, plus every file at or above a byte
 * threshold. The Python side rebuilds the folder tree from this stream.
 *
 * Output (tab-separated; the path is last and is the rest of the line):
 *   d <subtree_bytes> <subtree_files> <direct_bytes> <direct_files> <denied> <path>
 *   f <size> <path>
 *   s <total_bytes> <total_files> <denied_dirs>          (final summary)
 *
 * Build: cc -O2 -o sweepscan sweepscan.c
 */
#define _XOPEN_SOURCE 700
#define _FILE_OFFSET_BITS 64
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <dirent.h>
#include <sys/stat.h>
#include <errno.h>

static long long BIG = 8LL * 1024 * 1024;
static dev_t root_dev;
static int same_fs_only = 1;

static long long total_bytes = 0, total_files = 0, denied_dirs = 0;
static long long entries_seen = 0;

static void maybe_progress(void)
{
    /* Periodic progress to stderr so the UI can show a bar: p <bytes> <files> */
    if ((++entries_seen & ((1 << 17) - 1)) == 0)
        fprintf(stderr, "p\t%lld\t%lld\n", total_bytes, total_files);
}

/* One growable path buffer shared by the whole walk. */
static char *P;
static size_t Pcap;

static void ensure(size_t need)
{
    if (need > Pcap) {
        while (Pcap < need) Pcap *= 2;
        P = (char *)realloc(P, Pcap);
        if (!P) { perror("sweepscan"); exit(1); }
    }
}

struct node {
    long long subtree_bytes, subtree_files, direct_bytes, direct_files;
    int denied;
};

/* Walks the directory whose path is P[0..len). */
static void walk(size_t len, struct node *acc)
{
    DIR *d = opendir(P);
    if (!d) { acc->denied = 1; denied_dirs++; return; }

    struct dirent *e;
    while ((e = readdir(d)) != NULL) {
        const char *name = e->d_name;
        if (name[0] == '.' && (name[1] == '\0' || (name[1] == '.' && name[2] == '\0')))
            continue;
        size_t nlen = strlen(name);
        ensure(len + 1 + nlen + 1);
        size_t clen = len;
        if (clen == 0 || P[clen - 1] != '/') P[clen++] = '/';
        memcpy(P + clen, name, nlen + 1);
        clen += nlen;

        struct stat st;
        if (lstat(P, &st) != 0) continue;
        maybe_progress();

        if (S_ISDIR(st.st_mode)) {
            if (same_fs_only && st.st_dev != root_dev) continue;
            struct node child = {0, 0, 0, 0, 0};
            walk(clen, &child);
            P[clen] = '\0'; /* deeper recursion left extra text in the buffer */
            fprintf(stdout, "d\t%lld\t%lld\t%lld\t%lld\t%d\t%s\n",
                    child.subtree_bytes, child.subtree_files, child.direct_bytes,
                    child.direct_files, child.denied, P);
            acc->subtree_bytes += child.subtree_bytes;
            acc->subtree_files += child.subtree_files;
        } else if (S_ISREG(st.st_mode)) {
            long long sz = (long long)st.st_size;
            acc->direct_bytes += sz;
            acc->direct_files += 1;
            acc->subtree_bytes += sz;
            acc->subtree_files += 1;
            total_bytes += sz;
            total_files += 1;
            if (sz >= BIG)
                fprintf(stdout, "f\t%lld\t%s\n", sz, P);
        }
    }
    closedir(d);
}

int main(int argc, char **argv)
{
    if (argc < 2) {
        fprintf(stderr, "usage: sweepscan <dir> [big_bytes] [--cross-fs]\n");
        return 2;
    }
    const char *root = argv[1];
    for (int i = 2; i < argc; i++) {
        if (strcmp(argv[i], "--cross-fs") == 0) same_fs_only = 0;
        else BIG = atoll(argv[i]);
    }
    struct stat st;
    if (lstat(root, &st) != 0) {
        fprintf(stderr, "sweepscan: cannot stat %s: %s\n", root, strerror(errno));
        return 1;
    }
    root_dev = st.st_dev;

    static char buf[1 << 20];
    setvbuf(stdout, buf, _IOFBF, sizeof(buf));

    Pcap = 4096;
    P = (char *)malloc(Pcap);
    size_t rlen = strlen(root);
    ensure(rlen + 2);
    memcpy(P, root, rlen + 1);
    while (rlen > 1 && P[rlen - 1] == '/') P[--rlen] = '\0';

    struct node top = {0, 0, 0, 0, 0};
    walk(rlen, &top);
    P[rlen] = '\0';
    fprintf(stdout, "d\t%lld\t%lld\t%lld\t%lld\t%d\t%s\n",
            top.subtree_bytes, top.subtree_files, top.direct_bytes, top.direct_files, top.denied, P);
    fprintf(stdout, "s\t%lld\t%lld\t%lld\n", total_bytes, total_files, denied_dirs);
    fflush(stdout);
    return 0;
}
