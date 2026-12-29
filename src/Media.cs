using System.Buffers.Binary;

namespace AmigaSubsystem;

internal static class Media
{
    internal static string Extension(string path) => Path.GetExtension(path).ToLowerInvariant();
    internal static bool IsFloppy(string path) => Extension(path) is ".adf" or ".scp";
    internal static bool IsDisk(string path) => IsFloppy(path) || Extension(path) is ".hdf" or ".rdb";

    // Match the native menu probe. The host checks again after Explorer hands off.
    internal static bool IsProgram(string path) => IsProgram(path, out _, out _);

    internal static bool IsProgram(string path, out int codeOffset, out long codeSize)
    {
        codeOffset = 0;
        codeSize = 0;
        using var s = File.OpenRead(path);
        if (s.Length < 36) return false;
        int n = (int)Math.Min(s.Length / 4, 1024);
        byte[] prefix = new byte[4*n];
        s.ReadExactly(prefix);
        uint Word(int at) => BinaryPrimitives.ReadUInt32BigEndian(prefix.AsSpan(at*4));
        if (Word(0) != 0x3f3) return false;
        int pos = 1;
        while (pos < n && Word(pos) != 0)
        {
            uint words = Word(pos++);
            if (words > n-pos) return false;
            pos += (int)words;
        }
        if (++pos + 3 > n) return false;
        uint slots = Word(pos++), first = Word(pos++), last = Word(pos++);
        if (slots is 0 or > 65536 || last < first || last >= slots) return false;
        uint capacity = 0;
        for (uint i = first; i <= last; ++i)
        {
            if (pos >= n) return false;
            uint hunk = Word(pos++);
            if (i == first) capacity = hunk & 0x3fffffff;
            if ((hunk >> 30) == 3) ++pos;
        }
        if (pos+2 > n || (Word(pos) & 0x3fffffff) != 0x3e9 ||
            Word(pos+1) == 0 || Word(pos+1) > capacity || pos + 2L + Word(pos+1) > s.Length/4)
            return false;
        codeOffset = (pos+2)*4;
        codeSize = Word(pos+1)*4L;
        return true;
    }

    internal static bool HasToolIcon(string path)
    {
        if (!File.Exists(path)) return false;
        using var s = File.OpenRead(path);
        Span<byte> header = stackalloc byte[49];
        if (s.Length < 78) return false;
        s.ReadExactly(header);
        return header[0] == 0xe3 && header[1] == 0x10 && header[48] == 3;
    }

    internal static bool IsRdb(string path)
    {
        using var s = File.OpenRead(path);
        Span<byte> type = stackalloc byte[4];
        for (int i = 0; i < 16 && i*512 < s.Length; ++i)
        {
            s.Position = i * 512;
            if (s.Read(type) == 4 && type.SequenceEqual("RDSK"u8)) return true;
        }
        return false;
    }

    internal static string PathToCommand(string path)
    {
        // AmigaDOS performs expansion even inside quotes. Reject control characters,
        // command substitution and wildcards. Do not pass an untrusted shell fragment.
        if (path.Length > 224 || path.Any(c => c < 32 || c > 255 || "\"*?#[]\u0060$\u007f<>|;".Contains(c)))
            throw new InvalidDataException("This Amiga path needs a shorter, literal Latin-1 filename without shell metacharacters.");
        return "\"" + path + "\"";
    }
}
