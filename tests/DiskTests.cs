using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;

namespace AmigaSubsystem;

public static class DiskTests
{
    const string LongName = "Long AmigaDOS file name over thirty characters";
    const int FileBlock = 20;

    static void Check(bool success, string scenario)
    {
        if (!success) throw new Exception("Amiga disk test failed: " + scenario);
    }

    static void ExpectInvalid(Action action, string scenario)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Expected rejection of " + scenario);
    }

    public static void Run()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".adf");
        byte[] expected = new byte[76_103]; // Includes multiple extensions in a 512-byte filesystem.
        new Random(68000).NextBytes(expected);
        try
        {
            foreach (byte mode in new byte[] { 0, 1, 2, 3, 4, 5, 6, 7 })
            {
                byte[] disk = MakeVolume(mode, 512, "Workbench", expected);
                File.WriteAllBytes(path, disk);
                var volume = AmigaVolume.Open(path).Single();
                Check(!volume.IsPartition && volume.Name == "Workbench" && volume.DosType == mode, "raw volume");
                VerifyFile(volume, expected);
                Check(File.ReadAllBytes(path).SequenceEqual(disk), "image preserved");
            }

            byte[] padded = MakeVolume(0, 512, "Games/Tools\0", expected);
            Span<byte> last = padded.AsSpan((64 + (expected.Length - 1) / 488) * 512, 512);
            Put(last, 12, 488);
            Seal(last);
            File.WriteAllBytes(path, padded);
            var decorated = AmigaVolume.Open(path).Single();
            Check(decorated.Name == "Games_Tools", "decorative volume label");
            VerifyFile(decorated, expected);
            Put(last, 12, 489);
            Seal(last);
            File.WriteAllBytes(path, padded);
            ExpectInvalid(() => ReadFile(path), "excessive OFS data size");

            byte[] flat = MakeVolume(1, 1024, "System", expected);
            File.WriteAllBytes(path, flat);
            var largeBlock = AmigaVolume.Open(path).Single();
            Check(largeBlock.BlockSize == 1024, "flat HDF block size");
            VerifyFile(largeBlock, expected);

            var rdb = MakeRdb(MakeVolume(0, 512, "Games", expected), flat);
            File.WriteAllBytes(path, rdb);
            var partitions = AmigaVolume.Open(path);
            Check(partitions.Count == 2 && partitions.All(p => p.IsPartition), "two RDB partitions");
            Check(partitions[0].Name == "Games" && partitions[0].Offset == 44 * 512 &&
                partitions[1].Name == "System" && partitions[1].Offset == 1804 * 512 &&
                partitions[1].Length == flat.Length && partitions[1].BlockSize == 1024, "partition geometry");
            foreach (var volume in partitions) VerifyFile(volume, expected);

            Put(rdb, 2 * 512 + 16, 1);
            Seal(rdb.AsSpan(2 * 512, 256), 8);
            File.WriteAllBytes(path, rdb);
            ExpectInvalid(() => AmigaVolume.Open(path), "cyclic partition chain");
            Put(rdb, 512 + 168, uint.MaxValue);
            Seal(rdb.AsSpan(512, 256), 8);
            File.WriteAllBytes(path, rdb);
            ExpectInvalid(() => AmigaVolume.Open(path), "out-of-range partition");

            File.WriteAllBytes(path, new byte[901120]);
            Check(AmigaVolume.Open(path).Count == 0, "non-DOS floppy");
            var raw = MakeVolume(0, 512, "Games", expected);
            raw[880 * 512 + 5] ^= 1;
            File.WriteAllBytes(path, raw);
            Check(AmigaVolume.Open(path).Count == 0, "DOS signature without a valid root");
            raw[880 * 512 + 5] ^= 1;
            raw[64 * 512 + 24] ^= 1;
            File.WriteAllBytes(path, raw);
            ExpectInvalid(() => ReadFile(path), "OFS data checksum");
            raw[64 * 512 + 24] ^= 1;

            var header = raw.AsSpan(FileBlock * 512, 512);
            Put(header, 308, 2000);
            Seal(header);
            File.WriteAllBytes(path, raw);
            ExpectInvalid(() => ReadFile(path), "out-of-range file pointer");
            Put(header, 308, 64);
            Put(header, 504, FileBlock);
            Seal(header);
            File.WriteAllBytes(path, raw);
            ExpectInvalid(() => ReadFile(path), "cyclic extension chain");
            Put(header, 496, FileBlock);
            Seal(header);
            File.WriteAllBytes(path, raw);
            ExpectInvalid(() => AmigaVolume.Open(path).Single().List(10).ToArray(), "cyclic hash chain");
            Name(header, 432, "..");
            Seal(header);
            File.WriteAllBytes(path, raw);
            ExpectInvalid(() => AmigaVolume.Open(path).Single().List(10).First(), "path traversal");
        }
        finally { File.Delete(path); }
    }

    static void ReadFile(string path)
    {
        var volume = AmigaVolume.Open(path).Single();
        using Stream file = volume.OpenRead(volume.List(10).First());
        file.CopyTo(Stream.Null);
    }

    static void VerifyFile(AmigaVolume volume, byte[] expected)
    {
        var drawer = volume.List().Single();
        Check(drawer.IsDirectory && drawer.Name == "Tools", "drawer");
        var files = volume.List(drawer.Block).ToArray();
        Check(files.Length == 2 && files[1].Size == 0, "hash collision and ignored link");
        Check(files[0].Name == (volume.DosType >= 6 ? LongName : "Éditeur"), "filename");
        Check(files[0].Modified == new DateTime(1978, 1, 2, 2, 3, 4, 20), "Amiga date stamp");
        using var empty = volume.OpenRead(files[1]);
        Check(empty.ReadByte() == -1, "empty file");
        using var stream = volume.OpenRead(files[0]);
        Check(!stream.CanWrite && stream.Length == expected.Length, "read-only length");
        stream.Seek(-1, SeekOrigin.End);
        Check(stream.ReadByte() == expected[^1] && stream.ReadByte() == -1, "seek to final byte");
        stream.Position = 0;
        using MemoryStream output = new();
        stream.CopyTo(output, 127);
        Check(output.ToArray().SequenceEqual(expected), "all file blocks, including extensions");
        stream.Seek(35_100 - stream.Position, SeekOrigin.Current);
        Span<byte> slice = stackalloc byte[3000];
        stream.ReadExactly(slice);
        Check(slice.SequenceEqual(expected.AsSpan(35_100, slice.Length)), "backward seek across blocks");
    }

    static void Put(Span<byte> b, int pos, long value) =>
        BinaryPrimitives.WriteUInt32BigEndian(b[pos..], unchecked((uint)value));

    static void Seal(Span<byte> b, int checksum = 20)
    {
        Put(b, checksum, 0);
        long sum = 0;
        for (int i = 0; i < b.Length; i += 4) sum += BinaryPrimitives.ReadUInt32BigEndian(b[i..]);
        Put(b, checksum, -sum);
    }

    static void Name(Span<byte> b, int pos, string name) =>
        b[pos] = (byte)Encoding.Latin1.GetBytes(name, b[(pos + 1)..]);

    // Only the blocks needed by the reader are populated. These fixtures
    // have no boot code, free space bitmap or application payloads.
    static byte[] MakeVolume(byte mode, int size, string label, byte[] payload)
    {
        byte[] bytes = new byte[1760 * size];
        int pointers = size / 4 - 56;
        int nameOffset = size - (mode >= 6 ? 184 : 80);
        int start = (mode & 1) == 1 ? 0 : 24;
        int capacity = size - start;
        int count = (payload.Length + capacity - 1) / capacity;
        Span<byte> Block(int i) => bytes.AsSpan(i * size, size);
        "DOS"u8.CopyTo(bytes);
        bytes[3] = mode;
        Put(bytes, 8, 880);

        Span<byte> root = Block(880);
        Put(root, 0, 2); Put(root, 12, pointers); Put(root, 24, 10);
        Name(root, size - 80, label); Put(root, size - 4, 1); Seal(root);
        Span<byte> drawer = Block(10);
        Put(drawer, 0, 2); Put(drawer, 4, 10); Put(drawer, 24, FileBlock);
        Name(drawer, nameOffset, "Tools"); Put(drawer, size - 12, 880); Put(drawer, size - 4, 2); Seal(drawer);
        foreach (int i in new[] { 11, 12 })
        {
            Span<byte> other = Block(i);
            Put(other, 0, 2); Put(other, 4, i); Put(other, size - 12, 10);
            Name(other, nameOffset, i == 11 ? "Empty" : "Link");
            Put(other, size - 4, i == 11 ? -3 : 3);
            if (i == 11) Put(other, size - 16, 12);
            Seal(other);
        }

        for (int first = 0; first < count; first += pointers)
        {
            int id = FileBlock + first / pointers;
            Span<byte> table = Block(id);
            int take = Math.Min(pointers, count - first);
            Put(table, 0, first == 0 ? 2 : 16); Put(table, 4, id); Put(table, 8, take);
            Put(table, size - 4, -3); Put(table, size - 12, first == 0 ? 10 : FileBlock);
            if (first + take < count) Put(table, size - 8, id + 1);
            if (first == 0)
            {
                Put(table, 16, 64); Put(table, size - 188, payload.Length); Put(table, size - 16, 11);
                int date = size - (mode >= 6 ? 60 : 92);
                Put(table, date, 1); Put(table, date + 4, 123); Put(table, date + 8, 201);
                Name(table, nameOffset, mode >= 6 ? LongName : "Éditeur");
            }
            for (int j = 0; j < take; j++)
            {
                int n = first + j;
                int length = Math.Min(payload.Length - n * capacity, capacity);
                Put(table, size - 204 - 4 * j, 64 + n);
                Span<byte> data = Block(64 + n);
                payload.AsSpan(n * capacity, length).CopyTo(data[start..]);
                if (start != 0)
                {
                    Put(data, 0, 8); Put(data, 4, FileBlock); Put(data, 8, n + 1); Put(data, 12, length);
                    if (n + 1 < count) Put(data, 16, 65 + n);
                    Seal(data);
                }
            }
            Seal(table);
        }
        return bytes;
    }

    static byte[] MakeRdb(byte[] first, byte[] second)
    {
        byte[] disk = new byte[44 * 512 + first.Length + second.Length];
        "RDSK"u8.CopyTo(disk);
        Put(disk, 4, 64); Put(disk, 16, 512); Put(disk, 28, 1); Seal(disk.AsSpan(0, 256), 8);
        for (int i = 1; i <= 2; i++)
        {
            Span<byte> part = disk.AsSpan(i * 512, 256);
            "PART"u8.CopyTo(part);
            Put(part, 4, 64); Put(part, 16, i == 1 ? 2 : -1); Put(part, 128, 16);
            Put(part, 132, 128); Put(part, 140, 2); Put(part, 144, i); Put(part, 148, 11);
            Put(part, 152, 2); Put(part, 164, i == 1 ? 2 : 82); Put(part, 168, i == 1 ? 81 : 241);
            Seal(part, 8);
        }
        first.CopyTo(disk, 44 * 512);
        second.CopyTo(disk, 44 * 512 + first.Length);
        return disk;
    }
}
