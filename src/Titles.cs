using System.Text.RegularExpressions;

namespace AmigaSubsystem;

// Display fallback only. Keep the original paths for opening files and finding companion disks.
internal static class Titles
{
    const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    static readonly Regex Tags = new(@"\([^()]*\)|\[[^\[\]]*\]|\{[^{}]*\}", Options);
    static readonly Regex Package = new(@"_v\d+(?:\.\d+)+(?:-?[a-z])?(?:_.*)?$", Options);
    static readonly Regex CatalogNumber = new(@"_\d{3,}\s*$", Options);
    static readonly Regex Tail = new(
        @"[\s_-]+(?:" +
        @"(?:dis[ck]|side|d)\s*#?\s*(?:\d+[a-z]?|[a-z])(?:\s*(?:of|-)\s*\d+)?|" +
        @"\d+\s*(?:of\s*\d+|dis[ck]s?)|" +
        @"(?:crc(?:32)?[\s-]*)?(?:0x)?[a-f0-9]{8}|#\d+|0\d{3}|19[89]\d|20\d{2}|\d{5,})$", Options);
    static readonly Regex Spaces = new(@"[\s_]+", Options);

    internal static string FromPath(string file)
    {
        string title = Path.GetFileName(file).Trim();
        // Path.GetFileNameWithoutExtension alone would turn PT2.3D into PT2.
        bool archive = false;
        while (Path.GetExtension(title).ToLowerInvariant() is
            ".info" or ".slave" or ".exe" or ".run" or ".hunk" or ".adf" or ".adz" or ".scp" or
            ".hdf" or ".rdb" or ".ipf" or ".dms" or ".lha" or ".lzh" or ".zip" or ".gz")
        {
            archive |= title.EndsWith(".lha", StringComparison.OrdinalIgnoreCase);
            title = Path.GetFileNameWithoutExtension(title).TrimEnd();
        }
        // WHDLoad packages append installer versions and catalogue IDs after _v.
        if (archive) title = Package.Replace(title, "");
        string fallback = Spaces.Replace(title, " ").Trim();
        title = CatalogNumber.Replace(Tags.Replace(title, " "), "");
        title = Spaces.Replace(title, " ").Trim(' ', '-');
        while (title.Length > 0)
        {
            string shorter = Tail.Replace(title, "").TrimEnd(' ', '-');
            if (shorter.Length == 0 || shorter == title) return title;
            title = shorter;
        }
        return fallback.Length > 0 ? fallback : "Amiga";
    }
}
