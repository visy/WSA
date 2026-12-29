using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AmigaSubsystem;

public sealed record AmigaEntry(string Name, uint Block, bool IsDirectory, long Size, DateTime Modified);

/// <summary>One read-only OFS/FFS volume in a raw floppy, hardfile, or RDB disk image.</summary>
/// <remarks>
/// Layout references: https://adflib.github.io/FAQ/adf_info.html sections 4 and 6,
/// https://wiki.amigaos.net/wiki/DCFS_and_LNFS_Low_Level_Data_Structures .
/// All block numbers inside a filesystem are relative to its partition, unlike RDB links.
/// </remarks>
public sealed class AmigaVolume
{
    const uint FileType = unchecked((uint)-3);
    const int MaxBlockSize = 32768;
    readonly string path;
    public string Name { get; }
    public long Offset { get; }
    public long Length { get; }
    public int BlockSize { get; }
    public byte DosType { get; }
    public uint RootBlock { get; }
    public bool IsPartition { get; }
    int TableSize => BlockSize / 4 - 56;
    int DataStart => (DosType & 1) == 0 ? 24 : 0;
    int Payload => BlockSize - DataStart;

    AmigaVolume(string path, long offset, long length, int blockSize, byte dosType,
        uint root, bool partition, string name)
    {
        this.path = path;
        Offset = offset;
        Length = length;
        BlockSize = blockSize;
        DosType = dosType;
        RootBlock = root;
        IsPartition = partition;
        Name = name;
    }

    // Negative offsets count from the end of a block, independently of the block size.
    static uint Word(ReadOnlySpan<byte> b, int offset)
        => BinaryPrimitives.ReadUInt32BigEndian(b[(offset < 0 ? b.Length + offset : offset)..]);

    static bool Checksum(ReadOnlySpan<byte> b)
    {
        uint sum = 0;
        for (int i = 0; i < b.Length; i += 4) sum = unchecked(sum + Word(b, i));
        return sum == 0;
    }

    static string ReadName(ReadOnlySpan<byte> block, bool longName = false, bool volumeLabel = false)
    {
        var field = longName ? block[^184..] : block[^80..];
        if (field[0] == 0 || field[0] > (longName ? 107 : 30))
            throw new InvalidDataException("Invalid Amiga filename length.");
        string name = Encoding.Latin1.GetString(field.Slice(1, field[0]));
        if (volumeLabel)
        {
            // Some game disks put decorative slashes or NUL padding in
            // the label. This is display metadata, never a path component.
            string label = name.TrimEnd('\0', ' ').Replace('/', '_').Replace('\\', '_').Replace(':', '_');
            label = new string(label.Select(c => char.IsControl(c) ? '_' : c).ToArray());
            return label is "" or "." or ".." ? "Amiga" : label;
        }
        if (name is "." or ".." || name.IndexOfAny(['\0', '/', '\\', ':']) >= 0)
            throw new InvalidDataException("Invalid path component in Amiga image.");
        return name;
    }

    static DateTime ReadDate(ReadOnlySpan<byte> block, bool longName)
    {
        int at = longName ? -60 : -92;
        uint days = Word(block, at), minutes = Word(block, at + 4), ticks = Word(block, at + 8);
        DateTime epoch = new(1978, 1, 1);
        if (days > (DateTime.MaxValue - epoch).Days || minutes >= 1440 || ticks >= 3000)
            return epoch;
        return epoch.AddDays(days).AddMinutes(minutes).AddMilliseconds(ticks * 20);
    }

    static void ReadAt(FileStream image, long offset, Span<byte> bytes)
    {
        if (offset < 0 || offset > image.Length - bytes.Length)
            throw new InvalidDataException("Amiga disk block is outside the image.");
        image.Position = offset;
        image.ReadExactly(bytes);
    }

    static void VerifyRdb(ReadOnlySpan<byte> block, ReadOnlySpan<byte> tag)
    {
        uint words = Word(block, 4);
        if (!block.StartsWith(tag) || words < 64 || words > block.Length / 4 ||
            !Checksum(block[..((int)words * 4)]))
            throw new InvalidDataException("Invalid Amiga rigid disk or partition header.");
    }

    static bool ValidSize(long size) => size is >= 512 and <= MaxBlockSize && (size & (size - 1)) == 0;

    /// <summary>Returns no volumes for non-DOS game disks and unsupported filesystems.</summary>
    public static IReadOnlyList<AmigaVolume> Open(string path)
    {
        path = Path.GetFullPath(path);
        using FileStream image = File.OpenRead(path);
        List<AmigaVolume> result = [];
        if (image.Length < 512) return result;
        byte[] sector = new byte[512];
        ReadAt(image, 0, sector);
        if (sector.AsSpan().StartsWith("DOS"u8))
        {
            Probe(image, result, path, 0, image.Length, 2, 0);
            return result;
        }

        // The RDB is in the first 16 physical sectors. Probe the union of possible
        // sector boundaries, since the actual physical sector size is in the RDB.
        for (int pos = 0, step = 512; pos <= 15 * MaxBlockSize && pos <= image.Length - 512; pos += step)
        {
            if (pos == 16 * step) step *= 2; // smaller sectors cannot have an RDB this far in
            if (pos != 0) ReadAt(image, pos, sector);
            if (!sector.AsSpan().StartsWith("RDSK"u8)) continue;
            long physical = Word(sector, 16);
            if (!ValidSize(physical) || pos % physical != 0 || pos / physical >= 16) continue;
            byte[] header = new byte[physical];
            ReadAt(image, pos, header);
            VerifyRdb(header, "RDSK"u8);
            uint next = Word(header, 28);
            HashSet<uint> seen = [];
            while (next != uint.MaxValue)
            {
                if (!seen.Add(next) || seen.Count > 256)
                    throw new InvalidDataException("Circular or excessive Amiga partition list.");
                ReadAt(image, next * physical, header);
                VerifyRdb(header, "PART"u8);
                next = Word(header, 16);
                long heads = Word(header, 140), sectors = Word(header, 148);
                long first = Word(header, 164), last = Word(header, 168);
                if (heads == 0 || sectors == 0 || first > last ||
                    image.Length / physical / sectors / heads <= last)
                    throw new InvalidDataException("Amiga partition lies outside image.");
                long cylinder = physical * heads * sectors;
                long offset = first * cylinder, length = (last - first + 1) * cylinder;
                long logical = Word(header, 132) * 4L;
                long ratio = Word(header, 144);
                if (!ValidSize(logical) || ratio < 1 || ratio > MaxBlockSize / logical) continue;
                Probe(image, result, path, offset, length, Word(header, 152), (int)(logical * ratio));
            }
            break;
        }
        return result;
    }

    static void Probe(FileStream image, List<AmigaVolume> volumes, string path,
        long offset, long length, uint reserved, int logicalSize)
    {
        Span<byte> boot = stackalloc byte[12];
        ReadAt(image, offset, boot);
        if (!boot.StartsWith("DOS"u8) || boot[3] > 7) return;
        bool partition = logicalSize != 0;
        for (int size = partition ? logicalSize : 512; size <= (partition ? logicalSize : MaxBlockSize); size *= 2)
        {
            long count = length / size;
            if (count < 4 || count > uint.MaxValue || reserved >= count) continue;
            long center = (count - 1 + reserved) / 2;
            // Some floppy captures have extra tracks, and flat UAE hardfiles
            // can have a partial final cylinder. Only trust a verified root.
            long[] candidates = [center, count / 2, Word(boot, 8), (count / 32) * 16];
            byte[] root = new byte[size];
            foreach (long number in candidates)
            {
                if (number < 1 || number >= count) continue;
                ReadAt(image, offset + number * size, root);
                if (Word(root, 0) != 2 || Word(root, -4) != 1 ||
                    Word(root, 12) != size / 4 - 56 || !Checksum(root)) continue;
                volumes.Add(new(path, offset, length, size, boot[3], (uint)number, partition, ReadName(root, volumeLabel: true)));
                return;
            }
        }
    }

    void ReadBlock(FileStream image, uint number, Span<byte> block, bool verify = true)
    {
        if (number == 0 || number >= Length / BlockSize)
            throw new InvalidDataException($"Block {number} is outside the Amiga volume.");
        ReadAt(image, Offset + number * (long)BlockSize, block);
        if (verify && !Checksum(block))
            throw new InvalidDataException($"Invalid checksum at Amiga block {number}.");
    }

    /// <summary>Lists one directory. Link objects are intentionally never followed.</summary>
    public IEnumerable<AmigaEntry> List(uint? directory = null)
    {
        using FileStream image = File.OpenRead(path);
        uint parent = directory ?? RootBlock;
        byte[] table = new byte[BlockSize];
        ReadBlock(image, parent, table);
        if (Word(table, 0) != 2 || Word(table, -4) != (parent == RootBlock ? 1u : 2u))
            throw new InvalidDataException($"Block {parent} is not an Amiga directory.");

        byte[] item = new byte[BlockSize];
        HashSet<uint> seen = [parent];
        for (int bucket = 0; bucket < TableSize; bucket++)
        {
            uint number = Word(table, 24 + 4 * bucket);
            while (number != 0)
            {
                if (!seen.Add(number) || seen.Count > 1_000_000)
                    throw new InvalidDataException("Circular or excessive Amiga directory.");
                ReadBlock(image, number, item);
                if (Word(item, 0) != 2 || Word(item, 4) != number || Word(item, -12) != parent)
                    throw new InvalidDataException($"Invalid Amiga directory entry at block {number}.");
                uint type = Word(item, -4);
                if (type is 2 or FileType)
                {
                    long size = type == 2 ? 0 : Word(item, -188);
                    if (size > Length / BlockSize * Payload)
                        throw new InvalidDataException("Amiga file exceeds its volume.");
                    yield return new(ReadName(item, DosType >= 6), number, type == 2, size, ReadDate(item, DosType >= 6));
                }
                number = Word(item, -16);
            }
        }
    }

    /// <summary>Reads directly from image blocks. The caller owns the returned seekable stream.</summary>
    public Stream OpenRead(AmigaEntry entry)
    {
        if (entry.IsDirectory) throw new ArgumentException("Cannot read a directory as a file.", nameof(entry));
        FileStream image = File.OpenRead(path);
        try { return new EntryStream(this, image, entry); }
        catch { image.Dispose(); throw; }
    }

    sealed class EntryStream : Stream
    {
        readonly AmigaVolume volume;
        readonly FileStream image;
        readonly uint header;
        readonly byte[] table, data;
        readonly List<uint> pages = [];
        readonly HashSet<uint> seen = [];
        int currentPage = -1, currentData = -1;
        long position;
        bool disposed;

        public EntryStream(AmigaVolume volume, FileStream image, AmigaEntry entry)
        {
            this.volume = volume;
            this.image = image;
            header = entry.Block;
            Length = entry.Size;
            table = new byte[volume.BlockSize];
            data = new byte[volume.BlockSize];
            pages.Add(header);
            seen.Add(header);
            LoadPage(0);
            if (Word(table, -188) != Length || Length > volume.Length / volume.BlockSize * volume.Payload)
                throw new InvalidDataException("Invalid or changed Amiga file length.");
        }

        // Index only the extension blocks reached so far, not every data block.
        void LoadPage(int page)
        {
            if (page == currentPage) return;
            uint id = pages[page];
            currentPage = -1;
            volume.ReadBlock(image, id, table);
            if (Word(table, 0) != (page == 0 ? 2u : 16u) || Word(table, 4) != id ||
                Word(table, -4) != FileType || Word(table, 8) > volume.TableSize ||
                (page != 0 && Word(table, -12) != header))
                throw new InvalidDataException($"Invalid Amiga file table at block {id}.");
            currentPage = page;
        }

        void LoadData(int index)
        {
            if (currentData == index) return;
            int page = Math.DivRem(index, volume.TableSize, out int slot);
            while (pages.Count <= page)
            {
                LoadPage(pages.Count - 1);
                uint next = Word(table, -8);
                if (next == 0 || !seen.Add(next))
                    throw new InvalidDataException("Short or circular Amiga file extension chain.");
                pages.Add(next);
            }
            LoadPage(page);
            if (slot >= Word(table, 8)) throw new InvalidDataException("Missing Amiga file block.");
            uint id = Word(table, -204 - slot * 4);
            bool ofs = volume.DataStart != 0;
            currentData = -1;
            volume.ReadBlock(image, id, data, ofs);
            // A padded final OFS block may declare more data than the file
            // header uses. Read() always clips the result to the file length.
            if (ofs && (Word(data, 0) != 8 || Word(data, 4) != header || Word(data, 8) != index + 1 ||
                Word(data, 12) > volume.Payload ||
                Word(data, 12) < Math.Min(volume.Payload, Length - index * (long)volume.Payload)))
                throw new InvalidDataException($"Invalid OFS data at block {id}.");
            currentData = index;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            int total = 0;
            while (!buffer.IsEmpty && position < Length)
            {
                int start = (int)(position % volume.Payload);
                LoadData((int)(position / volume.Payload));
                int count = (int)Math.Min(Math.Min(buffer.Length, volume.Payload - start), Length - position);
                data.AsSpan(volume.DataStart + start, count).CopyTo(buffer);
                position += count;
                total += count;
                buffer = buffer[count..];
            }
            return total;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            long start = origin switch
            {
                SeekOrigin.Begin => 0,
                SeekOrigin.Current => position,
                SeekOrigin.End => Length,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (offset < -start || offset > long.MaxValue - start) throw new IOException("Invalid seek.");
            return position = start + offset;
        }

        public override bool CanRead => !disposed;
        public override bool CanSeek => !disposed;
        public override bool CanWrite => false;
        public override long Length { get; }
        public override long Position { get => position; set => Seek(value, SeekOrigin.Begin); }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed) image.Dispose();
            disposed = true;
            base.Dispose(disposing);
        }
    }
}
