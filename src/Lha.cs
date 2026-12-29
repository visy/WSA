using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace AmigaSubsystem;

/// <summary>Amiga LHA level 0/1 reader. No external process or guest code is involved.</summary>
public static class Lha
{
    const int MiB = 1024 * 1024;
    sealed record Member(string Path, string Method, long Position, int Packed, int Size, ushort Crc);

    public static string[] List(string file)
    {
        using var stream = Open(file);
        return Headers(stream).Select(m => m.Path).ToArray();
    }

    // Validate an entire archive without materializing guest content on the host.
    internal static int Verify(string file)
    {
        using var stream = Open(file);
        var members = Headers(stream);
        var decoder = new Decoder();
        foreach (var member in members)
            if (member.Method != "-lhd-") decoder.Read(stream, member);
        return members.Count;
    }

    static FileStream Open(string file)
    {
        string path = Path.GetFullPath(file);
        Mounts.CheckPath(path);
        var stream = File.OpenRead(path);
        if (stream.Length <= 1024L * MiB) return stream;
        stream.Dispose();
        throw new InvalidDataException("LHA archive exceeds 1 GiB.");
    }

    /// <summary>Unpack once per archive digest and keep subsequent edits across launches.</summary>
    public static string Extract(string file, string dataRoot)
    {
        using var stream = Open(file);
        var members = Headers(stream);
        stream.Position = 0;
        string key = Convert.ToHexString(SHA256.HashData(stream));
        string root = Path.Combine(Path.GetFullPath(dataRoot), "Archives");
        string destination = Path.Combine(root, key);
        using var guard = new Mutex(false, @"Local\AmigaSubsystem.Archive." + key);
        try
        {
            if (!guard.WaitOne(TimeSpan.FromMinutes(2))) throw new IOException("Archive extraction is busy.");
        }
        catch (AbandonedMutexException) { /* Only fully decoded directories are published. */ }
        try
        {
            Mounts.CheckPath(root, allowMissing: true);
            Directory.CreateDirectory(root);
            if (Directory.Exists(destination))
            {
                int count = 0;
                Mounts.CheckTree(destination, 0, ref count);
                return destination;
            }
            if (members.Sum(m => (long)m.Size) + 32L * MiB > new DriveInfo(root).AvailableFreeSpace)
                throw new IOException("Insufficient space to extract the Amiga archive.");

            string staging = Path.Combine(root, "new-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                var decoder = new Decoder();
                foreach (var member in members)
                {
                    string parent = staging;
                    string[] parts = member.Path.Split('/');
                    bool directory = member.Method == "-lhd-";
                    for (int i = 0; i < parts.Length - (directory ? 0 : 1); ++i)
                    {
                        parent = Path.Combine(parent, Mounts.WindowsName(parts[i], null));
                        Directory.CreateDirectory(parent);
                        Mounts.CheckAttributes(parent);
                    }
                    if (directory) continue;
                    byte[] data = decoder.Read(stream, member);
                    using var prefix = new MemoryStream(data, writable: false);
                    string name = Mounts.WindowsName(parts[^1], prefix);
                    string path = Path.Combine(parent, name);
                    // Windows folds trailing dots, short names and case. Preserve
                    // both payloads without replacing an earlier archive member.
                    if (Path.Exists(path)) path += $"~{member.Position:X}";
                    using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                    target.Write(data);
                }
                Directory.Move(staging, destination);
            }
            catch
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                throw;
            }
            return destination;
        }
        finally { guard.ReleaseMutex(); }
    }

    // Level 1's skip size includes the chained extension headers. Each link
    // stores its own type and payload followed by the next link's size.
    // https://github.com/jca02266/lha/blob/master/header.doc.md
    static List<Member> Headers(FileStream input)
    {
        List<Member> entries = [];
        long expanded = 0;
        while (input.Position < input.Length)
        {
            int length = input.ReadByte();
            if (length == 0) break;
            if (length < 22 || length + 1 > input.Length - input.Position)
                throw new InvalidDataException("Invalid LHA header length.");
            var header = new byte[length + 2];
            header[0] = (byte)length;
            input.ReadExactly(header.AsSpan(1));
            int sum = 0;
            foreach (byte value in header.AsSpan(2)) sum += value;
            if ((sum & 255) != header[1]) throw new InvalidDataException("LHA header checksum mismatch.");
            string method = Encoding.ASCII.GetString(header, 2, 5);
            if (method is not ("-lh0-" or "-lh5-" or "-lh6-" or "-lh7-" or "-lhd-"))
                throw new InvalidDataException($"Unsupported LHA method {method}.");
            long packed = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(7));
            long size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(11));
            int level = header[20], n = header[21];
            if (level > 1 || header.Length < (level == 1 ? 27 : 24) + n)
                throw new InvalidDataException("Expected a level 0 or level 1 LHA header with CRC.");
            if (packed > input.Length - input.Position || size > 128 * MiB || packed > 128 * MiB ||
                (expanded += size) > 1024L * MiB || entries.Count >= 32768)
                throw new InvalidDataException("Truncated or oversized LHA archive.");
            string filename = Encoding.Latin1.GetString(header, 22, n);
            // Amiga LhA can append a filenote to the filename after a NUL byte.
            int nul = filename.IndexOf('\0');
            if (nul >= 0 && (level == 0 || header[24 + n] == 'A'))
                filename = filename[..nul];
            ushort crc = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(22 + n));
            int next = level == 1 ? BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(^2)) : 0;
            string drawer = "";
            ushort? headerCrc = null;
            ushort running = Crc(header);
            int extensions = 0;
            while (next != 0)
            {
                if (next < 3 || next > packed || ++extensions > 64)
                    throw new InvalidDataException("Invalid LHA extension header.");
                packed -= next;
                var ext = new byte[next];
                input.ReadExactly(ext);
                var value = ext.AsSpan(1, next - 3);
                switch (ext[0])
                {
                    case 0:
                        if (value.Length < 2 || headerCrc != null) throw new InvalidDataException("Bad LHA header CRC field.");
                        headerCrc = BinaryPrimitives.ReadUInt16LittleEndian(value);
                        value[..2].Clear();
                        break;
                    case 1:
                        filename = Encoding.Latin1.GetString(value);
                        break;
                    case 2:
                        drawer = Encoding.Latin1.GetString(value).Replace('\u00ff', '/');
                        if (!drawer.EndsWith('/')) drawer += "/";
                        break;
                }
                running = Crc(ext, running);
                next = BinaryPrimitives.ReadUInt16LittleEndian(ext.AsSpan(^2));
            }
            if (headerCrc.HasValue && headerCrc != running) throw new InvalidDataException("LHA extension checksum mismatch.");
            // Amiga LhA can encode an empty drawer as an unnamed stored file.
            if (level == 1 && header[24 + n] == 'A' && method == "-lh0-" && size == 0 &&
                packed == 0 && filename.Length == 0 && drawer.Length > 0) method = "-lhd-";
            if ((method == "-lh0-" && size != packed) || (method == "-lhd-" && (size != 0 || packed != 0)))
                throw new InvalidDataException("Inconsistent LHA member size.");
            string path = (drawer + filename).Replace('\\', '/');
            if (method == "-lhd-") path = path.TrimEnd('/');
            string[] parts = path.Split('/');
            if (path.Length > 1024 || parts.Length > 64 || path.Contains(':') || path.Contains('\0') ||
                parts.Any(p => p.Length is 0 or > 200 || p.Trim(' ') is "." or ".."))
                throw new InvalidDataException("Unsafe member path in an Amiga archive.");
            entries.Add(new(path, method, input.Position, (int)packed, (int)size, crc));
            input.Position += packed;
        }
        if (entries.Count == 0) throw new InvalidDataException("Empty LHA archive.");
        return entries;
    }

    static readonly ushort[] CrcTable = Enumerable.Range(0, 256).Select(b =>
    {
        for (int i = 0; i < 8; i++) b = (b >> 1) ^ ((b & 1) == 1 ? 0xa001 : 0);
        return (ushort)b;
    }).ToArray();

    static ushort Crc(ReadOnlySpan<byte> bytes, ushort value = 0)
    {
        foreach (byte b in bytes) value = (ushort)((value >> 8) ^ CrcTable[(value ^ b) & 255]);
        return value;
    }

    // LH5/6/7 use the same MSB-first codes with 8/32/64 KiB windows.
    // Tables are reused across blocks and members, never across extractions.
    sealed class Decoder
    {
        readonly Huffman literals = new(), offsets = new(), lengths = new();

        public byte[] Read(FileStream input, Member member)
        {
            input.Position = member.Position;
            byte[] data = new byte[member.Packed];
            input.ReadExactly(data);
            int windowBits = member.Method switch { "-lh5-" => 13, "-lh6-" => 15, "-lh7-" => 16, _ => 0 };
            if (windowBits != 0) data = Inflate(data, member.Size, windowBits);
            if (Crc(data) != member.Crc) throw new InvalidDataException($"Bad LHA data CRC for {member.Path}.");
            return data;
        }

        byte[] Inflate(byte[] source, int size, int windowBits)
        {
            var bits = new Bits(source);
            byte[] result = new byte[size];
            int index = 0;
            while (index < size)
            {
                int count = bits.Take(16);
                if (count == 0) throw new InvalidDataException("Empty LHA block.");
                lengths.ReadWidths(ref bits, 19, 5, true);
                literals.ReadLengths(ref bits, lengths);
                offsets.ReadWidths(ref bits, windowBits + 1, windowBits == 13 ? 4 : 5, false);
                while (count-- > 0)
                {
                    int symbol = literals.Decode(ref bits);
                    if (index >= size) throw new InvalidDataException("LHA block exceeds file size.");
                    if (symbol < 256)
                    {
                        result[index++] = (byte)symbol;
                        continue;
                    }
                    int run = symbol - 253;
                    int slot = offsets.Decode(ref bits);
                    int distance = slot == 0 ? 1 : 1 + (1 << (slot - 1)) + bits.Take(slot - 1);
                    if (run > size - index) throw new InvalidDataException("LHA match exceeds file size.");
                    for (int i = 0; i < run; i++, index++)
                        result[index] = index < distance ? (byte)0x20 : result[index - distance];
                }
            }
            return result;
        }
    }

    ref struct Bits(ReadOnlySpan<byte> input)
    {
        readonly ReadOnlySpan<byte> source = input;
        uint cache;
        int available, index;

        public int Peek(int count)
        {
            uint mask = (1u << count) - 1;
            while (available < count)
            {
                // Zero padding is only for table lookahead, never actual data.
                if (index == source.Length) return (int)((cache << (count - available)) & mask);
                cache = (cache << 8) | source[index++];
                available += 8;
            }
            return (int)((cache >> (available - count)) & mask);
        }

        public void Skip(int count)
        {
            if ((available -= count) < 0) throw new InvalidDataException("Truncated LHA bitstream.");
        }

        public int Take(int count)
        {
            int n = Peek(count);
            Skip(count);
            return n;
        }
    }

    sealed class Huffman
    {
        // A table cell stores its decoded symbol in the high bits and the
        // number of consumed bits in the low five. Single-symbol trees use 0.
        readonly ushort[] table = new ushort[65536];
        int width;

        public int Decode(ref Bits bits)
        {
            int cell = table[bits.Peek(width)];
            bits.Skip(cell & 31);
            return cell >> 5;
        }

        void Constant(int symbol, int limit)
        {
            if (symbol >= limit) throw new InvalidDataException("Invalid LHA constant symbol.");
            width = 0;
            table[0] = (ushort)(symbol << 5);
        }

        public void ReadWidths(ref Bits bits, int limit, int field, bool special)
        {
            int n = bits.Take(field);
            if (n == 0) { Constant(bits.Take(field), limit); return; }
            if (n > limit) throw new InvalidDataException("Oversized LHA code table.");
            Span<byte> widths = stackalloc byte[19];
            widths.Clear();
            int i = 0;
            while (i < n)
            {
                int span = bits.Take(3);
                if (span == 7)
                    while (bits.Take(1) != 0)
                        if (++span > 16) throw new InvalidDataException("Excessive LHA code length.");
                widths[i++] = (byte)span;
                if (special && i == 3) i += bits.Take(2);
            }
            Build(widths[..n]);
        }

        public void ReadLengths(ref Bits bits, Huffman lengths)
        {
            int n = bits.Take(9);
            if (n == 0) { Constant(bits.Take(9), 510); return; }
            if (n > 510) throw new InvalidDataException("Oversized LHA literal table.");
            Span<byte> widths = stackalloc byte[510];
            widths.Clear();
            int i = 0;
            while (i < n)
            {
                int symbol = lengths.Decode(ref bits);
                if (symbol > 2) widths[i++] = (byte)(symbol - 2);
                else i += symbol switch { 0 => 1, 1 => 3 + bits.Take(4), _ => 20 + bits.Take(9) };
            }
            if (i != n) throw new InvalidDataException("Invalid LHA code length run.");
            Build(widths[..n]);
        }

        void Build(ReadOnlySpan<byte> lengths)
        {
            width = 0;
            foreach (byte length in lengths) width = Math.Max(width, length);
            int index = 0, limit = 1 << width;
            for (int bits = 1; bits <= width; bits++)
            {
                int copies = 1 << (width - bits);
                for (int symbol = 0; symbol < lengths.Length; ++symbol)
                {
                    if (lengths[symbol] != bits) continue;
                    if (index + copies > limit) throw new InvalidDataException("Oversubscribed LHA tree.");
                    table.AsSpan(index, copies).Fill((ushort)((symbol << 5) | bits));
                    index += copies;
                }
            }
            if (index != limit) throw new InvalidDataException("Incomplete LHA tree.");
        }
    }
}
