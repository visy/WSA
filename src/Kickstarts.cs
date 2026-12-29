using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AmigaSubsystem;

// WHDLoad kickemu loads a second ROM inside the guest, independently of
// WinUAE's boot ROM. Only copy the pair the selected slave actually needs.
internal static class Kickstarts
{
    // Image identities from the pinned WinUAE rommgr.cpp. Never use an
    // archive-provided string as a Windows filename.
    sealed record Image(string Name, int Size, string Digest, params string[] Aliases);
    static readonly Image[] Known = [
        new("kick33180.A500", 262144, "11F9E62CF299F72184835B7B2A70A16333FC0D88", "kick12.rom", "amiga-os-120.rom"),
        new("kick34005.A500", 262144, "891E9A547772FE0C6C19B610BAF8BC4EA7FCB785", "kick13.rom", "amiga-os-130.rom"),
        new("kick40063.A600", 524288, "3B7F1493B27E212830F989F26CA76C02049F09CA", "amiga-os-310-a600.rom"),
        new("kick40068.A1200", 524288, "E21545723FE8374E91342617604F1B3D703094F1", "amiga-os-310-a1200.rom"),
        new("kick40068.A4000", 524288, "5FE04842D04A489720F0F4BB0E46948199406F49", "amiga-os-310-a4000.rom")
    ];

    // https://www.whdload.de/docs/autodoc.html (WHDLoadSlave v16+).
    // ws_kickname is a single name or a table of (CRC, name offset) pairs.
    static IEnumerable<Image> Requested(byte[] code)
    {
        int Word(int i) => BinaryPrimitives.ReadUInt16BigEndian(code.AsSpan(i));
        if (code.Length < 50 || Word(12) < 16 || Word(42) == 0) yield break;
        uint size = BinaryPrimitives.ReadUInt32BigEndian(code.AsSpan(44));
        bool table = Word(48) == 0xffff;
        for (int p = Word(42); p < code.Length; p += 4)
        {
            if (table && (p+4 > code.Length || Word(p) == 0)) yield break;
            int offset = table ? Word(p+2) : p;
            if (offset >= code.Length) yield break;
            int n = Array.IndexOf(code, (byte)0, offset, Math.Min(code.Length-offset, 20)) - offset;
            if (n > 0)
            {
                string name = Encoding.ASCII.GetString(code, offset, n);
                if (!name.StartsWith("kick", StringComparison.OrdinalIgnoreCase)) name = "kick" + name;
                foreach (var image in Known)
                    if (image.Size == size && image.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                        yield return image;
            }
            if (!table) yield break;
        }
    }

    static byte[]? Read(string path, int limit)
    {
        if (!File.Exists(path)) return null;
        Mounts.CheckPath(path);
        using var s = File.OpenRead(path);
        if (s.Length == 0 || s.Length > limit) return null;
        var bytes = new byte[s.Length];
        s.ReadExactly(bytes);
        return bytes;
    }

    internal static byte[]? Match(byte[]? bytes, int size, string digest)
    {
        if (bytes == null) return null;
        // Some 256 KiB dumps repeat the same bank to fill a 512 KiB ROM.
        if (size == 262144 && bytes.Length == size*2 && bytes.AsSpan(0,size).SequenceEqual(bytes.AsSpan(size)))
            bytes = bytes[..size];
        return bytes.Length == size && Convert.ToHexString(SHA1.HashData(bytes)) == digest ? bytes : null;
    }

    internal static void Prepare(byte[] slave, string dataRoot, string boot, Settings settings)
    {
        Image[] choices = Requested(slave).Distinct().ToArray();
        if (choices.Length == 0) return;
        string target = Path.Combine(boot, "Devs", "Kickstarts");
        string user = Path.Combine(dataRoot, "Guest", "Devs", "Kickstarts");
        string[] sources = [user, Path.Combine(Settings.InstallDir, "Kickstarts")];
        var configured = new[] { settings.GameRom, settings.ProgramRom, settings.AgaRom }
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(Path.GetFullPath).ToArray();
        foreach (var image in choices)
        {
            string path = Path.Combine(target, image.Name);
            string rtb = image.Name + ".RTB";
            byte[]? rom = null, relocation = null;
            if (!File.Exists(path))
            {
                var candidates = sources.SelectMany(folder => image.Aliases.Prepend(image.Name)
                    .Select(name => Path.Combine(folder, name))).Concat(configured);
                rom = candidates.Select(file => Match(Read(file, 524288), image.Size, image.Digest))
                    .FirstOrDefault(data => data != null);
                if (rom == null) continue;
            }
            if (!File.Exists(path + ".RTB"))
            {
                relocation = sources.Concat(configured.Select(file => Path.GetDirectoryName(file)!))
                    .Select(folder => Read(Path.Combine(folder, rtb), 65536)).FirstOrDefault(data => data != null);
                if (relocation == null) continue;
            }
            Directory.CreateDirectory(target);
            if (rom != null) File.WriteAllBytes(path, rom);
            if (relocation != null) File.WriteAllBytes(path + ".RTB", relocation);
            return;
        }
        // Custom startup scripts can provide DEVS: or WHDCOMMON: themselves.
        if (!string.IsNullOrWhiteSpace(settings.SystemDrawer)) return;
        string pairs = string.Join(" or ", choices.Select(i => i.Name + " and " + i.Name + ".RTB"));
        throw new FileNotFoundException($"This WHDLoad game needs {pairs}.\n\n" +
            $"Put the original Kickstart ROM and matching SKick relocation file in {user} " +
            "or in a Kickstarts folder beside AmigaSubsystem.exe.");
    }
}
