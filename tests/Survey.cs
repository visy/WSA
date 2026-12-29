using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AmigaSubsystem;

/// <summary>Read-only ADF survey. No mounting, extraction, guest execution or file edits.</summary>
public static class Survey
{
    sealed class Counts
    {
        public int Images, ChecksumOk, Roots, Complete, Files, Hunks;
        public long Bytes;
    }

    static bool BootSum(ReadOnlySpan<byte> data)
    {
        if (data.Length != 1024) return false;
        uint sum = 0;
        for (int i = 0; i < data.Length; i += 4)
        {
            uint prev = sum;
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(data[i..]));
            if (sum < prev) sum++;
        }
        return sum == uint.MaxValue;
    }

    static string Category(ReadOnlySpan<byte> first)
    {
        if (first.StartsWith("UAE-1ADF"u8) || first.StartsWith("UAE--ADF"u8)) return "extended ADF";
        if (first.Length < 1024) return "short image";
        if (first.StartsWith("DOS"u8) && first[3] <= 7) return "DOS" + first[3];
        if (first.IndexOfAnyExcept((byte)0) < 0) return "empty boot area";
        return "custom / other";
    }

    static void CheckVolume(AmigaVolume volume, Counts counted, byte[] buffer)
    {
        HashSet<uint> visited = [];
        Stack<uint> pending = new();
        pending.Push(volume.RootBlock);
        while (pending.TryPop(out uint next))
        {
            if (!visited.Add(next) || visited.Count > 65536) throw new InvalidDataException("Repeated or excessive directory.");
            foreach (var member in volume.List(next))
            {
                if (member.IsDirectory) { pending.Push(member.Block); continue; }
                using var input = volume.OpenRead(member);
                long n = 0;
                bool hunk = false;
                int read;
                while ((read = input.Read(buffer)) != 0)
                {
                    if (n == 0 && read >= 4) hunk = BinaryPrimitives.ReadUInt32BigEndian(buffer) == 1011;
                    n += read;
                }
                if (n != member.Size) throw new InvalidDataException("Inconsistent file size.");
                counted.Files++;
                counted.Bytes += n;
                if (hunk) counted.Hunks++;
            }
        }
        counted.Complete++;
    }

    public static void Run(string folder)
    {
        string path = Path.GetFullPath(folder);
        Mounts.CheckPath(path);
        var options = new EnumerationOptions {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
        };
        var files = Directory.GetFiles(path, "*.adf", options);
        if (files.Length == 0) throw new FileNotFoundException("No ADF images found.");
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        SortedDictionary<string, Counts> rows = new();
        Dictionary<string, int> errors = [];
        byte[] first = new byte[1024], buffer = new byte[65536];
        int any = 0, bootAndReadable = 0, dd = 0;
        foreach (var file in files)
        {
            string stage = "open";
            try
            {
                using var input = File.OpenRead(file);
                int n = (int)Math.Min(first.Length, input.Length);
                input.ReadExactly(first.AsSpan(0, n));
                if (input.Length == 901120) dd++;
                string kind = Category(first.AsSpan(0, n));
                if (!rows.TryGetValue(kind, out var counted)) rows[kind] = counted = new();
                counted.Images++;
                bool validBoot = kind != "extended ADF" && BootSum(first.AsSpan(0, n));
                if (validBoot) counted.ChecksumOk++;
                stage = "root";
                var volumes = AmigaVolume.Open(file);
                if (volumes.Count == 0) continue;
                ++any;
                counted.Roots += volumes.Count;
                stage = "walk";
                foreach (var volume in volumes) CheckVolume(volume, counted, buffer);
                if (validBoot && kind.StartsWith("DOS", StringComparison.Ordinal)) bootAndReadable++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                var key = stage + " " + ex.GetType().Name;
                errors[key] = errors.GetValueOrDefault(key) + 1;
                if (errors[key] <= 3) Console.WriteLine($"{key}  {ex.Message}");
            }
        }
        Console.WriteLine("Type               Images  BootSum   Roots  AllRead    Files    Hunks         Bytes");
        void Print(string label, Counts c) =>
            Console.WriteLine($"{label,-18} {c.Images,6} {c.ChecksumOk,8} {c.Roots,7} {c.Complete,8} {c.Files,8} {c.Hunks,8} {c.Bytes,13}");
        foreach (var row in rows) Print(row.Key, row.Value);
        Print("Total", new Counts {
            Images = rows.Values.Sum(c => c.Images), ChecksumOk = rows.Values.Sum(c => c.ChecksumOk),
            Roots = rows.Values.Sum(c => c.Roots), Complete = rows.Values.Sum(c => c.Complete),
            Files = rows.Values.Sum(c => c.Files), Hunks = rows.Values.Sum(c => c.Hunks), Bytes = rows.Values.Sum(c => c.Bytes)
        });
        Console.WriteLine($"Scanned {files.Length} ADFs, {dd} standard 880 KiB. {any} images with supported volumes.");
        Console.WriteLine($"{bootAndReadable} DOS images with a valid boot checksum and fully readable volumes.");
        Console.WriteLine($"Read failures {errors.Values.Sum()}. BootSum checks raw bootblocks only. No software was booted.");
        foreach (var error in errors) Console.WriteLine($"{error.Key}  {error.Value}");
    }
}
