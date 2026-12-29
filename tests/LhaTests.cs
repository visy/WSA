using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace AmigaSubsystem;

public static class LhaTests
{
    static void Check(bool success, string scenario)
    {
        if (!success) throw new Exception("LHA test failed: " + scenario);
    }

    // Generate independent Amiga level 1 headers including a drawer extension
    // and an optional compressed bitstream. No external files are required.
    static byte[] Member(string name, byte[] raw, string drawer = "", byte[]? packed = null, string method = "-lh5-")
    {
        var storage = packed ?? raw;
        var ext = drawer.Length == 0 ? Array.Empty<byte>() : Encoding.Latin1.GetBytes("\x02" + drawer.Replace('/', '\xff') + "\0\0");
        var header = new byte[name.Length + 27];
        header[0] = (byte)(header.Length - 2);
        Encoding.ASCII.GetBytes(packed == null ? "-lh0-" : method).CopyTo(header, 2);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(7), ext.Length + storage.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(11), raw.Length);
        header[20] = 1;
        header[21] = (byte)name.Length;
        Encoding.Latin1.GetBytes(name).CopyTo(header, 22);
        ushort crc = 0;
        foreach (byte value in raw)
        {
            crc ^= value;
            for (int i = 0; i < 8; ++i) crc = (ushort)((crc >> 1) ^ ((crc & 1) != 0 ? 0xa001 : 0));
        }
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(^5), crc);
        header[^3] = (byte)'A';
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(^2), (ushort)ext.Length);
        header[1] = (byte)(header.Skip(2).Sum(b => (int)b) & 255);
        return [.. header, .. ext, .. storage];
    }

    static byte[] Compressed(int windowBits = 0)
    {
        // Constant Huffman trees. Start with A and copy six bytes from it,
        // either overlapping at distance 1 or across an entire LH6/7 window.
        List<byte> buffer = [];
        int used = 0;
        void Write(int n, int value)
        {
            for (int i = n - 1; i >= 0; --i)
            {
                if (used % 8 == 0) buffer.Add(0);
                buffer[^1] |= (byte)(((value >> i) & 1) << (7 - used++ % 8));
            }
        }
        int field = windowBits == 0 ? 4 : 5;
        void Block(int count, int symbol, int slot = 0)
        {
            Write(16, count);
            Write(10, 0);
            Write(9, 0);
            Write(9, symbol);
            Write(field, 0);
            Write(field, slot);
        }
        Block(1, 65);
        if (windowBits > 0) Block((1 << windowBits) - 1, 66);
        Block(1, 259, windowBits);
        if (windowBits > 0) Write(windowBits - 1, (1 << (windowBits - 1)) - 1);
        return buffer.ToArray();
    }

    public static void Run(string root)
    {
        string work = Path.Combine(Path.GetFullPath(root), "lha-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string path = Path.Combine(work, "test.lha");
            byte[] generated = [
                .. Member("Test.Slave\0Comment", [0, 0, 3, 243], "Game/"),
                .. Member("Disk.1", "AAAAAAA"u8.ToArray(), "Game/data/", Compressed()),
                .. Member("", [], "Game/saves/"),
                .. Member("desktop.ini", [1]), .. Member("evil.lnk", [2]), .. Member("evil.exe", "MZ"u8.ToArray()),
                .. Member("safe.exe", [0, 0, 3, 243]), .. Member("CON", [3]), 0
            ];
            File.WriteAllBytes(path, generated);
            var list = Lha.List(path);
            Check(list.Length == 8 && list[0] == "Game/Test.Slave" && list[1] == "Game/data/Disk.1", "paths and comments");
            string? first = null, second = null;
            Parallel.Invoke(() => first = Lha.Extract(path, work), () => second = Lha.Extract(path, work));
            Check(first != null && first == second, "serialized extraction");
            string stage = first!;
            Check(File.ReadAllText(Path.Combine(stage, "Game/data/Disk.1")) == "AAAAAAA", "LH5 back reference");
            Check(Directory.Exists(Path.Combine(stage, "Game/saves")), "empty drawer");
            foreach (string item in new[] { "desktop.ini.amiga-data", "evil.lnk.amiga-data", "evil.exe.amiga-data", "safe.exe", "_CON" })
                Check(File.Exists(Path.Combine(stage, item)), "Windows filename safety for " + item);
            string save = Path.Combine(stage, "Game/saves/local");
            File.WriteAllText(save, "user");
            Check(stage == Lha.Extract(path, work) && File.ReadAllText(save) == "user", "persistent local edits");
            Check(File.ReadAllBytes(path).SequenceEqual(generated), "unchanged input");

            void Reject(byte[] bad)
            {
                File.WriteAllBytes(path, bad);
                try { Lha.Extract(path, work); }
                catch (InvalidDataException) { return; }
                throw new Exception("LHA test unexpectedly accepted invalid data.");
            }
            Reject(Member("..\\escape", [1]));
            Reject(Member("file", [1], "Game/../"));
            Reject(Member("C:stream", [1]));
            Reject(Member("/rooted", [1]));
            Reject(Member("bad", [1], packed: [0, 0]));
            Reject(Member("short", [1], packed: [0, 1]));
            Reject(Member("outside", new byte[65542], packed: Compressed(16), method: "-lh6-"));
            Reject(generated[..^2]);
            var corrupt = Member("bad", [5]);
            corrupt[^1] ^= 1;
            Reject(corrupt);
            generated[1] ^= 2;
            Reject(generated);
            Check(Directory.GetDirectories(Path.Combine(work, "Archives")).Length == 1, "failed imports cleaned up");
            File.WriteAllBytes(path, Member("new", [1]));
            Check(Lha.Extract(path, work) != stage && File.ReadAllText(save) == "user", "changed archive isolation");

            var old = Member("App.exe\0 ", [0, 0, 3, 243]).ToList();
            old.RemoveRange(old[0] - 1, 3); // Strip level 1 OS id and extension link.
            old[0] -= 3;
            old[20] = 0;
            old[1] = (byte)(old.Skip(2).Take(old[0]).Sum(b => (int)b) & 255);
            File.WriteAllBytes(path, old.ToArray());
            Check(Lha.List(path).Single() == "App.exe" &&
                File.Exists(Path.Combine(Lha.Extract(path, work), "App.exe")), "level 0 Amiga file note");

            foreach (var (method, bits) in new[] { ("-lh6-", 15), ("-lh7-", 16) })
            {
                string text = "A" + new string('B', (1 << bits) - 1) + "ABBBBB";
                File.WriteAllBytes(path, Member("far", Encoding.ASCII.GetBytes(text), packed: Compressed(bits), method: method));
                Check(File.ReadAllText(Path.Combine(Lha.Extract(path, work), "far")) == text, method + " maximum distance");
            }
            string official = Path.Combine("media", "WHDLoad_usr_small.lha");
            if (File.Exists(official)) CheckWHDLoad(official, work);
            string? samples = Environment.GetEnvironmentVariable("WSA_LHA_SAMPLES");
            if (!string.IsNullOrWhiteSpace(samples)) CheckSamples(samples, work);
        }
        finally { Directory.Delete(work, true); }
    }

    // Optional official 21.0 small user archive. No guest program is executed.
    static void CheckWHDLoad(string path, string work)
    {
        string folder = Lha.Extract(path, work);
        Check(Path.GetFileName(folder) == "98F746AF008E49E2ACC1FEFD4A037585D262A8AE0332D9B75BCB35F6CB042AF2",
              "expected the pinned WHDLoad 21.0 small archive");
        Check(Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length == 210, "WHDLoad archive contents");
        using var loader = File.OpenRead(Path.Combine(folder, "WHDLoad", "C", "WHDLoad"));
        Check(Convert.ToHexString(SHA256.HashData(loader)) ==
            "36B04D7A90A5A5AC7D8E7A487E48A07429CEAFE4AB66895F2566E99864627242", "WHDLoad loader digest");
        Console.WriteLine("PASS  WHDLoad 21.0 archive, 210 files and loader digest");
    }

    // Optional read-only corpus check. Supply a directory of user-owned LHAs.
    static void CheckSamples(string samples, string work)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var paths = Directory.GetFiles(samples, "*.lha", options);
        Check(paths.Length > 0, "external samples are empty");
        int entries = paths.AsParallel().WithDegreeOfParallelism(4).Sum(Lha.Verify);
        foreach (var path in paths.Take(3))
        {
            var list = Lha.List(path);
            var dir = Lha.Extract(path, work);
            foreach (var slave in list.Where(n => n.EndsWith(".slave", StringComparison.OrdinalIgnoreCase)))
                Check(File.Exists(Path.Combine(dir, slave)), "staged WHDLoad slave");
        }
        Console.WriteLine($"PASS  {paths.Length} LHA archives, {entries} member headers and file CRCs");
    }
}
