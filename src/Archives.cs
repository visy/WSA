using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace AmigaSubsystem;

internal sealed record LaunchPlan(string File, bool Boot, Model Model, IReadOnlyList<string> Disks, bool Browse = false,
                                  string? DiskTool = null);

/// Resolves inputs before a guest is started. Only Explorer opens a directory.
/// A selected archive member is always passed as data to Session, never to the Windows shell.
internal static class Archives
{
    static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly Regex AgaTag = new(@"(?:^|[^a-z0-9])(?:aga|a1200|cd32|68020|020)(?:$|[^a-z0-9])", IgnoreCase);
    static readonly Regex OcsTag = new(@"(?:^|[^a-z0-9])(?:ocs|ecs|a500)(?:$|[^a-z0-9])", IgnoreCase);
    static readonly Regex Companion = new(@"^(.+?)\s*\((program|art disk|animation)\)$", IgnoreCase);
    static readonly Regex AgaRequirement = new(
        @"\b(?:needs?|requires?|requirements?)\b[^\r\n]{0,40}\b(?:AGA|A1200|68020)\b|\bAGA\s+(?:machine|only|required|Workbench)\b", IgnoreCase);

    // Look for published requirements in a bounded prefix of an archive's
    // own ReadMe. A mere mention of AGA compatibility is not a requirement.
    static bool ReadmeNeedsAga(string[] files)
    {
        var buffer = new byte[8192];
        foreach (var path in files.Where(p => Media.Extension(p) == ".readme" ||
            Same.Equals(Path.GetFileName(p), "readme") || Same.Equals(Path.GetFileName(p), "readme.txt")).Take(8))
        {
            using var input = File.OpenRead(path);
            int n = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (AgaRequirement.IsMatch(Encoding.Latin1.GetString(buffer, 0, n))) return true;
        }
        return false;
    }

    // Validate the WHDLoad ID at offset four of the first HUNK_CODE, not a
    // filename or a string inside an unrelated executable. The two bytes at
    // offset 14 hold ws_Flags (WHDLF_Req68020 and WHDLF_ReqAGA).
    // https://www.whdload.de/docs/autodoc.html
    static int SlaveFlags(string path)
    {
        if (Media.Extension(path) != ".slave" || !File.Exists(path) || !Media.IsProgram(path))
            return -1;
        using var s = File.OpenRead(path);
        Span<byte> prefix = stackalloc byte[(int)Math.Min(s.Length, 4096)];
        s.ReadExactly(prefix);
        for (int i = 24; i + 24 <= prefix.Length; i += 4)
        {
            if ((BinaryPrimitives.ReadUInt32BigEndian(prefix[i..]) & 0x3fffffff) != 1001) continue;
            if (BinaryPrimitives.ReadUInt32BigEndian(prefix[(i+4)..]) < 4 ||
                !prefix.Slice(i+12, 8).SequenceEqual("WHDLOADS"u8)) continue;
            return BinaryPrimitives.ReadUInt16BigEndian(prefix[(i+22)..]);
        }
        return -1;
    }

    internal static bool IsSlave(string path) => SlaveFlags(path) >= 0;

    static Model Choose(string verb, string file, string tag, int flags)
    {
        // Prefer the 68020 for WHDLoad so that the quit key can work through
        // a relocatable vector table even on classic OCS titles.
        if (verb is "fast" or "boot-fast") return Model.Accelerated;
        if (verb is "aga" or "boot-aga" || (flags >= 0 && (flags & 0x30) != 0)) return Model.Aga;
        if (verb is "ocs" or "boot-ocs") return Model.Ocs;
        string names = tag + " " + Path.GetFileNameWithoutExtension(file);
        if (AgaTag.IsMatch(names)) return Model.Aga;
        return flags >= 0 && !OcsTag.IsMatch(names) ? Model.Aga : Model.Ocs;
    }

    // Natural ordering puts Disk 2 before Disk 10. Only collect named companion
    // disks beside a direct selection when they are part of the same product.
    static string SortKey(string path) =>
        Regex.Replace(Path.GetFileName(path), "[0-9]+", m => m.Value.PadLeft(12, '0'));

    static string[] Companions(string file)
    {
        var m = Companion.Match(Path.GetFileNameWithoutExtension(file));
        if (!m.Success) return [file];
        string name = m.Groups[1].Value;
        var disks = new List<string> { file };
        foreach (var role in new[] { "Program", "Art Disk", "Animation" })
        {
            string path = Path.Combine(Path.GetDirectoryName(file)!, $"{name} ({role}){Path.GetExtension(file)}");
            if (Same.Equals(path, file) || !File.Exists(path)) continue;
            Mounts.CheckPath(path);
            disks.Add(path);
        }
        return disks.ToArray();
    }

    static LaunchPlan Select(string file, string verb, string tag, IReadOnlyList<string>? disks = null)
    {
        if (Media.Extension(file) == ".info" && !Media.IsProgram(file))
        {
            string stem = file[..^5];
            string sibling = Media.Extension(stem) == ".slave" ? stem : stem + ".slave";
            if (!File.Exists(stem) || Same.Equals(stem, sibling) || !Media.IsProgram(stem))
            {
                if (File.Exists(sibling)) Mounts.CheckPath(sibling);
                if (IsSlave(sibling)) file = sibling;
            }
        }
        int flags = SlaveFlags(file);
        if (flags < 0 && Media.Extension(file) == ".slave")
            throw new InvalidDataException("This file is missing a valid WHDLoad slave header.");
        bool boot = (flags < 0 && verb.StartsWith("boot", StringComparison.Ordinal)) ||
                    (Media.IsDisk(file) && !Media.IsProgram(file));
        var model = Choose(verb, file, tag, flags);
        // Detron's AGA build of 2.3d reaches its screen under the A1200
        // profile. Match only that build. An explicit OCS choice wins.
        if (!boot && verb=="open" && new FileInfo(file).Length==199120)
        {
            using var tracker=File.OpenRead(file);
            if (Convert.ToHexString(SHA256.HashData(tracker))==
                "6CF603B8D684C943A393175B2BA6D5530D7221C0CA04C63C61B8388E09372323")
                model=Model.Aga;
        }
        string? tool = null;
        // A program disk can boot to Workbench without opening the actual tool.
        // Identify the verified release by contents, never by a supplied guest
        // command line or just a filename. Explicit Autoboot always boots DF0.
        if (boot && verb=="open" && Media.IsFloppy(file) && new FileInfo(file).Length==41834996)
        {
            using var source=File.OpenRead(file);
            if (Convert.ToHexString(SHA256.HashData(source))==
                "C2C45B45AF379C74B649983A68228DB60D89E922A8253717C414C0B201FD0CD1")
                tool="DPaint";
        }
        return new(file, boot, model, disks ?? (boot && Media.IsFloppy(file) ? Companions(file) : []), DiskTool:tool);
    }

    internal static LaunchPlan Resolve(string file, string verb, string dataRoot)
    {
        if (verb is not ("open" or "ocs" or "aga" or "fast" or "boot" or "boot-ocs" or "boot-aga" or "boot-fast" or "browse"))
            throw new ArgumentException("Unknown action " + verb);
        file = Path.GetFullPath(file);
        Mounts.CheckPath(file);
        if (Media.Extension(file) != ".lha" || Media.IsProgram(file))
        {
            if (verb == "browse") throw new ArgumentException("Browse expects an LHA archive.");
            return Select(file, verb, "");
        }

        string folder = Lha.Extract(file, dataRoot);
        LaunchPlan Browse() => new(folder, false, Model.Ocs, [], true);
        if (verb == "browse") return Browse();
        string tag = Path.GetFileNameWithoutExtension(file);
        var files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions {
            RecurseSubdirectories = true, MaxRecursionDepth = 64, IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        }).ToArray();

        var slaves = files.Where(x => Media.Extension(x) == ".slave").ToArray();
        if (slaves.Length > 0) {
            if (slaves.Length != 1 || !IsSlave(slaves[0])) return Browse();
            return Select(slaves[0], verb, tag);
        }
        if (verb is "open" or "boot" && !OcsTag.IsMatch(tag) && ReadmeNeedsAga(files))
            tag += " AGA";
        var disks = files.Where(Media.IsFloppy).OrderBy(SortKey, Same).ThenBy(p => p, Same).ToArray();
        if (disks.Length > 0)
        {
            if (disks.Select(p => Path.GetDirectoryName(p)).Distinct(Same).Count() != 1 ||
                disks.Select(Media.Extension).Distinct().Count() != 1 ||
                disks.Any(p => new FileInfo(p).Length < 1024)) return Browse();
            int program = Array.FindIndex(disks, p => Path.GetFileNameWithoutExtension(p)
                .EndsWith("(Program)", StringComparison.OrdinalIgnoreCase));
            if (program > 0) (disks[0], disks[program]) = (disks[program], disks[0]);
            return Select(disks[0], verb, tag, disks);
        }
        if (verb.StartsWith("boot", StringComparison.Ordinal)) return Browse();

        // A release may include many HUNK files (fonts, libraries, helpers).
        // A unique Workbench tool icon is more useful than the first HUNK.
        var icons = files.Where(p => Media.Extension(p) == ".info" && Media.HasToolIcon(p))
            .Select(p => p[..^5]).Where(p => File.Exists(p) && Media.IsProgram(p)).ToArray();
        if (icons.Length == 1) return Select(icons[0], verb, tag);
        if (icons.Length > 1)
        {
            var matches = icons.Where(p => Same.Equals(Path.GetFileName(Path.GetDirectoryName(p)), tag) ||
                Same.Equals(Path.GetFileNameWithoutExtension(p), tag)).ToArray();
            if (matches.Length == 1) return Select(matches[0], verb, tag);
        }
        if (icons.Length > 1 || files.Length > 1024) return Browse();
        var apps = files.Where(p => Media.Extension(p) is not (".info" or ".library" or ".device" or ".font"))
            .Where(Media.IsProgram).Take(2).ToArray();
        return apps.Length == 1 ? Select(apps[0], verb, tag) : Browse();
    }
}
