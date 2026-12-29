using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AmigaSubsystem;

public static class MountTests
{
    static void Check(bool success, string scenario)
    {
        if (!success) throw new Exception("Amiga mount test failed: " + scenario);
    }

    static string FreshFolder(string root)
    {
        string folder = Path.Combine(Path.GetFullPath(root), "test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    // Exercises real image reads, metadata publication and edits without touching drive mappings.
    public static void Run(string root)
    {
        string folder = FreshFolder(root);
        try
        {
            string path = Path.Combine(folder, "Check.adf");
            string data = Path.Combine(folder, "AmigaSubsystem");
            var service = new Mounts(data);
            byte[] original = TestImage();
            File.WriteAllBytes(path, original);
            Mounted? a = null, b = null;
            Parallel.Invoke(() => a = service.Prepare(path).Single(), () => b = new Mounts(data).Prepare(path).Single());
            Check(a != null && a == b && a.Letter == "" && a.Label == "Test Disk", "concurrent preparation");
            string mirror = a!.Folder;
            bool Found(string name) => File.Exists(Path.Combine(mirror, name));
            Check(Found("Test.exe") && Found("Test.exe.info"), "Amiga HUNK and icon preserved");
            Check(Found("Run") && Found("run~4") && Found("_NUL") && Found("a_b"), "case collision and device names");
            foreach (string unsafeName in new[] { "desktop.ini", "Autorun.inf", "foo.lnk", "boo.URL", "host.exe", "bad.bat", "MZpayload" })
                Check(!Found(unsafeName) && Found(unsafeName + ".amiga-data"), "neutralized " + unsafeName);

            string saved = Path.Combine(mirror, "User data");
            File.WriteAllText(saved, "saved");
            File.Delete(Path.Combine(mirror, "Run"));
            Check(service.Prepare(path).Single() == a && File.ReadAllText(saved) == "saved" && !Found("Run"),
                "local additions and deletions survive");
            Check(File.ReadAllBytes(path).SequenceEqual(original), "original image unmodified");
            CheckMappings(data, path, original);
            original[^1] = 77;
            File.WriteAllBytes(path, original);
            Check(service.Prepare(path).Single().Folder != mirror && File.ReadAllText(saved) == "saved", "new image version");
            int before = Directory.GetDirectories(Path.Combine(data, "Mounts")).Length;
            original[4 * 512 + 56] ^= 35;
            File.WriteAllBytes(path, original);
            bool corrupt = false;
            try { service.Prepare(path); }
            catch (InvalidDataException) { corrupt = true; }
            Check(corrupt && Directory.GetDirectories(Path.Combine(data, "Mounts")).Length == before,
                "aborted copy left no partial mount");
        }
        finally { Directory.Delete(folder, true); }
    }

    sealed class DeviceTable : IDosDevices
    {
        public readonly Dictionary<string, string> Drives = new() { ["Z:"] = @"\Device\HarddiskVolume9" };
        public string? Refuse;
        public string? Target(string drive) => Drives.GetValueOrDefault(drive);
        public void Define(string drive, string target, bool remove)
        {
            if (remove)
            {
                Check(Target(drive) == target, "exact device removal");
                Drives.Remove(drive);
            }
            else
            {
                if (drive == Refuse) throw new IOException("Simulated unavailable letter.");
                Drives.Add(drive, target);
            }
        }
    }

    static void CheckMappings(string data, string path, byte[] original)
    {
        var devices = new DeviceTable();
        var mounts = new Mounts(data, devices);
        var first = mounts.Mount(path).Single();
        Check(first.Letter == "Y:" && mounts.Mount(path).Single() == first, "occupied letter and remount");
        var subsequent = new Mounts(data, devices);
        Check(subsequent.Active().Single() == first, "discovery by a new instance");
        subsequent.Eject("y:\\");
        Check(mounts.Active().Count == 0 && File.Exists(Path.Combine(first.Folder, "User data")), "edit after eject");
        mounts.Mount(path);
        devices.Drives["Y:"] = @"\??\C:\SomethingElse";
        mounts.Eject("Y:");
        mounts.EjectAll();
        Check(devices.Drives.Count == 2, "foreign drives untouched");

        string disk = Path.ChangeExtension(path, ".hdf");
        File.WriteAllBytes(disk, TwoPartitions(original));
        devices.Refuse = "W:";
        bool refused = false;
        try { mounts.Mount(disk); }
        catch (IOException) { refused = true; }
        Check(refused && devices.Drives.Count == 2, "multi-volume rollback");
        devices.Refuse = null;
        var partitions = mounts.Mount(disk);
        Check(partitions.Count == 2 && partitions[0].Letter == "X:" && partitions[1].Letter == "W:" &&
            partitions[0].Offset != partitions[1].Offset, "one drive per partition");
        mounts.Eject(partitions[0].Letter);
        Check(mounts.Active().Single() == partitions[1], "single partition eject");
        mounts.Mount(disk);
        mounts.Eject(disk);
        Check(mounts.Active().Count == 0 && devices.Drives.Count == 2, "image eject");
    }

    static byte[] TwoPartitions(byte[] raw)
    {
        byte[] image = new byte[44 * 512 + 2 * raw.Length];
        "RDSK"u8.CopyTo(image);
        Set(image, 4, 64); Set(image, 16, 512); Set(image, 28, 1);
        Seal(image.AsSpan(0, 256), 8);
        for (int i = 0; i < 2; i++)
        {
            Span<byte> part = image.AsSpan((1 + i) * 512, 256);
            "PART"u8.CopyTo(part);
            Set(part, 4, 64); Set(part, 16, i == 0 ? 2 : -1); Set(part, 128, 16);
            Set(part, 132, 128); Set(part, 140, 2); Set(part, 144, 1); Set(part, 148, 11);
            Set(part, 152, 2); Set(part, 164, 2 + i * 80); Set(part, 168, 81 + i * 80);
            Seal(part, 8);
            raw.CopyTo(image, 44 * 512 + i * raw.Length);
        }
        return image;
    }

    // Explicit Windows integration test. Maps one test disk and unmaps only this test's own device.
    public static string Smoke(string root)
    {
        string folder = FreshFolder(root);
        string path = Path.Combine(folder, "Drive.adf");
        var service = new Mounts(Path.Combine(folder, "AmigaSubsystem"));
        File.WriteAllBytes(path, TestImage());
        Mounted? drive = null;
        try
        {
            drive = service.Mount(path).Single();
            Check(service.Active().Single() == drive && service.Mount(path).Single() == drive, "idempotent drive mount");
            string mounted = drive.Letter + "\\";
            Check(File.Exists(mounted + "Test.exe"), "test file via mapped letter");
            string saved = Path.Combine(drive.Folder, "Sketch");
            File.WriteAllText(saved, "edited");
            Check(File.ReadAllText(mounted + "Sketch") == "edited", "mapped content");
            service.Eject(mounted);
            Check(!service.Active().Any(), "drive eject");
            Check(service.Mount(path).Single().Folder == drive.Folder && File.ReadAllText(saved) == "edited", "remount");
            service.Eject(path);
            Check(!service.Active().Any(), "image eject");
            return drive.Letter;
        }
        finally
        {
            if (drive != null) service.EjectAll();
            Directory.Delete(folder, true);
        }
    }

    static void Set(Span<byte> block, int offset, int number) =>
        BinaryPrimitives.WriteInt32BigEndian(block[offset..], number);

    static void Seal(Span<byte> block, int checksum)
    {
        int sum = 0;
        for (int i = 0; i < block.Length; i += 4)
            sum = unchecked(sum + BinaryPrimitives.ReadInt32BigEndian(block[i..]));
        Set(block, checksum, unchecked(-sum));
    }

    // Minimal FFS fixture with a test HUNK_HEADER, one root bucket and a chain of file entries.
    static byte[] TestImage()
    {
        string[] names = ["Run", "run", "Test.exe", "Test.exe.info", "desktop.ini", "Autorun.inf", "foo.lnk",
            "boo.URL", "host.exe", "bad.bat", "MZpayload", "NUL", "a?b"];
        byte[] image = new byte[1760 * 512];
        "DOS\u0001"u8.CopyTo(image);
        static void Finish(Span<byte> block, string name, int subtype)
        {
            Set(block, 0, 2);
            Set(block, 508, subtype);
            block[432] = (byte)Encoding.Latin1.GetBytes(name, block[433..]);
            Seal(block, 20);
        }
        var root = image.AsSpan(880 * 512, 512);
        Set(root, 12, 72);
        Set(root, 24, 3);
        Finish(root, "Test Disk", 1);
        for (int i = 0; i < names.Length; ++i)
        {
            int id = i + 3;
            var file = image.AsSpan(id * 512, 512);
            Set(file, 4, id);
            Set(file, 8, 1);
            Set(file, 308, 100 + i);
            Set(file, 324, 4);
            Set(file, 500, 880);
            if (i + 1 < names.Length) Set(file, 496, id + 1);
            Finish(file, names[i], -3);
            int bytes = names[i] switch
            {
                "Test.exe" => 0x3f3,
                "Test.exe.info" => unchecked((int)0xe3100001),
                "host.exe" or "MZpayload" => 0x4d5a0000,
                _ => 0x41424344
            };
            Set(image, (100 + i) * 512, bytes);
        }
        return image;
    }
}
