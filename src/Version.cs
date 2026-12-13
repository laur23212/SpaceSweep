using System.Reflection;

[assembly: AssemblyTitle("SpaceSweep")]
[assembly: AssemblyProduct("SpaceSweep")]
[assembly: AssemblyCompany("SpaceSweep")]
[assembly: AssemblyDescription("Find what fills your drives and clean it up")]
[assembly: AssemblyVersion("1.2.1.0")]
[assembly: AssemblyFileVersion("1.2.1.0")]
[assembly: AssemblyInformationalVersion("1.2.1")]

namespace SpaceSweep
{
    public static class AppInfo
    {
        // Bump this (and the attributes above) for every release. The GitHub build publishes
        // a release tagged v<Version>; installed copies update to it.
        public const string Version = "1.2.1";
        public const string Repo = "laur23212/SpaceSweep";
        // The repository's old name: GitHub only redirects old -> new, so this covers the time before the rename.
        public const string OldRepo = "laur23212/Cadra";
        public const string FeedUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";
        public const string ReleasesPage = "https://github.com/" + Repo + "/releases";
    }
}
