using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Tests")]

namespace AmigaSubsystem;

public sealed record Mounted(string Image, string Letter, string Folder, string Label, long Offset);

internal interface IDosDevices
{
    string? Target(string drive);
    void Define(string drive, string target, bool remove);
}

/// <summary>Maps persistent, editable mirrors into the current user's DOS device namespace.</summary>
public sealed class Mounts(string dataRoot)
{
    const string RawPrefix = @"\??\";
    const string Metadata = "image.json";
    const int MaxEntries = 250_000;
    const int MaxDepth = 64;
    const long GiB = 1L << 30;
    const string Letters = "ZYXWVUTSRQPONMLKJIHGFED"; // Don't take floppy slots or the system disk.
    static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    readonly IDosDevices devices = new WindowsDevices();
    readonly string storage = Path.Combine(Path.GetFullPath(dataRoot), "Mounts");
    sealed record VolumeInfo(long Offset, string Label);
    sealed record Manifest(string Image, string Digest, VolumeInfo[] Volumes);

    internal Mounts(string dataRoot, IDosDevices devices) : this(dataRoot) => this.devices = devices;

    // The device namespace is shared by every invocation in this logon session.
    static T Serialized<T>(Func<T> action)
    {
        using var mutex = new Mutex(false, @"Local\AmigaSubsystem.Mounts");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromMinutes(3)))
                throw new IOException("Another Amiga disk operation is still in progress.");
        }
        catch (AbandonedMutexException) { /* Acquired. Only complete cache directories are published. */ }
        try { return action(); }
        finally { mutex.ReleaseMutex(); }
    }

    /// <summary>Creates or reuses local mirrors without assigning Windows drive letters.</summary>
    public IReadOnlyList<Mounted> Prepare(string image) => Serialized(() => PrepareCore(Path.GetFullPath(image)));

    public IReadOnlyList<Mounted> Mount(string image) => Serialized(() =>
    {
        var mirrors = PrepareCore(Path.GetFullPath(image));
        if (mirrors.Count == 0) return mirrors;
        var current = Discover();
        List<Mounted> added = [], result = [];
        try
        {
            foreach (var mirror in mirrors)
            {
                var existing = current.FirstOrDefault(m => Same.Equals(m.Folder, mirror.Folder));
                if (existing != null)
                {
                    result.Add(existing);
                    continue;
                }
                var letter = Letters.Select(c => c + ":").FirstOrDefault(d => devices.Target(d) == null)
                    ?? throw new IOException("No free Windows drive letters for this Amiga disk.");
                var mapped = mirror with { Letter = letter };
                devices.Define(letter, RawPrefix + mirror.Folder, false);
                added.Add(mapped);
                if (!Matches(mapped)) throw new IOException($"Windows drive {letter} changed during mounting.");
                result.Add(mapped);
            }
            return (IReadOnlyList<Mounted>)result;
        }
        catch
        {
            // A partial multi-volume mount must not eject any pre-existing drive.
            foreach (var drive in added) Unmap(drive);
            throw;
        }
    });

    public IReadOnlyList<Mounted> Active() => Serialized(Discover);

    public void Eject(string imageOrDrive)
    {
        string value = imageOrDrive.TrimEnd('\\', '/');
        bool drive = value.Length == 2 && char.IsAsciiLetter(value[0]) && value[1] == ':';
        string key = drive ? value : Path.GetFullPath(imageOrDrive);
        EjectWhere(m => Same.Equals(drive ? m.Letter : m.Image, key));
    }

    public void EjectAll() => EjectWhere(_ => true);

    void EjectWhere(Func<Mounted, bool> predicate) => Serialized(() =>
    {
        foreach (var drive in Discover().Where(predicate)) Unmap(drive);
        return true;
    });

    // No drive-letter database can become stale. A drive counts as ours only
    // when the live substitution and the published volume metadata agree.
    IReadOnlyList<Mounted> Discover()
    {
        List<Mounted> active = [];
        string prefix = RawPrefix + storage + "\\";
        foreach (char c in Letters)
        {
            string drive = c + ":";
            string? target = devices.Target(drive);
            if (target == null || !target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string suffix = target[prefix.Length..];
            if (suffix.Length < 66 || suffix[64] != '\\' || !suffix[..64].All(char.IsAsciiHexDigit)) continue;
            string folder = Path.Combine(storage, suffix[..64]);
            if (!File.Exists(Path.Combine(folder, Metadata))) continue;
            var mounted = Mirrors(folder).SingleOrDefault(m => Same.Equals(target, RawPrefix + m.Folder));
            if (mounted != null) active.Add(mounted with { Letter = drive });
        }
        return active;
    }

    bool Matches(Mounted drive) => Same.Equals(devices.Target(drive.Letter), RawPrefix + drive.Folder);

    void Unmap(Mounted drive)
    {
        if (!Matches(drive)) return;
        devices.Define(drive.Letter, RawPrefix + drive.Folder, true);
    }

    sealed class WindowsDevices : IDosDevices
    {
        public string? Target(string drive)
        {
            var buffer = new StringBuilder(32768);
            if (QueryDosDeviceW(drive, buffer, buffer.Capacity) != 0) return buffer.ToString();
            int error = Marshal.GetLastWin32Error();
            if (error == 2) return null; // ERROR_FILE_NOT_FOUND is the only evidence of a free letter.
            throw new Win32Exception(error, $"Could not inspect Windows drive {drive}.");
        }

        public void Define(string drive, string target, bool remove)
        {
            const int rawTarget = 1, delete = 2, exact = 4;
            if (!DefineDosDeviceW(remove ? rawTarget | delete | exact : rawTarget, drive, target))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not {(remove ? "eject" : "mount")} Amiga disk {drive}.");
            SHChangeNotify(remove ? 0x80 : 0x100, 5, drive + "\\", IntPtr.Zero); // SHCNF_PATHW
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern bool DefineDosDeviceW(int flags, string drive, string target);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern uint QueryDosDeviceW(string drive, StringBuilder buffer, int capacity);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern void SHChangeNotify(int change, uint flags, string item, IntPtr unused);
    }

    // Versions of the same image have separate mirrors, so neither replacing
    // the original nor remounting an unchanged image destroys local edits.
    static string Identity(string path, string digest) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant() + "\0" + digest)));

    static string VolumeName(long offset) => $"Volume-{offset:X16}";

    static IReadOnlyList<Mounted> Mirrors(string folder)
    {
        string metadata = Path.Combine(folder, Metadata);
        CheckPath(metadata);
        using var input = File.OpenRead(metadata);
        if (input.Length > 128 * 1024) throw new InvalidDataException("Oversized Amiga mount metadata.");
        var m = JsonSerializer.Deserialize<Manifest>(input);
        if (m?.Image == null || m.Digest?.Length != 64 || m.Volumes == null ||
            !Same.Equals(Path.GetFileName(folder), Identity(m.Image, m.Digest)))
            throw new InvalidDataException("Invalid Amiga mount metadata.");
        return m.Volumes.Select(v => new Mounted(m.Image, "", Path.Combine(folder, VolumeName(v.Offset)), v.Label, v.Offset)).ToArray();
    }

    IReadOnlyList<Mounted> PrepareCore(string image)
    {
        CheckPath(image);
        using var input = File.OpenRead(image); // deny writes and replacement while reading the image
        if (input.Length > 32 * GiB) throw new IOException("Images larger than 32 GiB cannot be mirrored.");
        var volumes = AmigaVolume.Open(image);
        if (volumes.Count == 0) return [];
        if (volumes.Count > Letters.Length || volumes.Select(v => v.Offset).Distinct().Count() != volumes.Count)
            throw new InvalidDataException("Too many or duplicate Amiga partitions.");
        string digest = Convert.ToHexString(SHA256.HashData(input));
        CheckPath(storage, allowMissing: true);
        Directory.CreateDirectory(storage);
        string folder = Path.Combine(storage, Identity(image, digest));
        if (Directory.Exists(folder))
        {
            var cached = Mirrors(folder);
            int seen = 0;
            foreach (var volume in cached) CheckTree(volume.Folder, 0, ref seen);
            return cached;
        }

        string staging = Path.Combine(storage, "new-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var budget = new Budget(Math.Min(8 * GiB, new DriveInfo(storage).AvailableFreeSpace - GiB / 4));
            foreach (var volume in volumes)
            {
                string destination = Path.Combine(staging, VolumeName(volume.Offset));
                CopyDirectory(volume, null, destination, 0, budget);
            }
            var metadata = new Manifest(image, digest, volumes.Select(v => new VolumeInfo(v.Offset, v.Name)).ToArray());
            using (var file = new FileStream(Path.Combine(staging, Metadata), FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(file, metadata);
                file.Flush(true);
            }
            Directory.Move(staging, folder); // metadata and all partitions appear together
        }
        catch
        {
            // Only our unpublished, uniquely named staging directory is disposable.
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            throw;
        }
        return Mirrors(folder);
    }

    internal static void CheckPath(string path, bool allowMissing = false)
    {
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.AsSpan(3).Contains(':'))
            throw new IOException("Amiga disk mirrors require local drive paths.");
        string current = path[..3];
        foreach (string part in path[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try { CheckAttributes(current); }
            catch (FileNotFoundException) when (allowMissing) { return; }
            catch (DirectoryNotFoundException) when (allowMissing) { return; }
        }
    }

    internal static FileAttributes CheckAttributes(string path)
    {
        var flags = File.GetAttributes(path);
        if ((flags & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Refusing to follow a link in an Amiga mount: {path}");
        return flags;
    }

    internal static void CheckTree(string dir, int depth, ref int seen)
    {
        if (depth > MaxDepth) throw new IOException("Amiga mirror is nested too deeply.");
        CheckAttributes(dir);
        foreach (string path in Directory.EnumerateFileSystemEntries(dir))
        {
            if (++seen > MaxEntries) throw new IOException("Amiga mirror contains too many entries.");
            if ((CheckAttributes(path) & FileAttributes.Directory) != 0) CheckTree(path, depth + 1, ref seen);
        }
    }

    sealed class Budget(long bytes)
    {
        public long Remaining = bytes;
        public int Count;
    }

    static void CopyDirectory(AmigaVolume volume, uint? directory, string target, int depth, Budget budget)
    {
        if (depth > MaxDepth) throw new InvalidDataException("Amiga directory nesting exceeds 64 levels.");
        Directory.CreateDirectory(target);
        CheckAttributes(target);
        HashSet<string> names = new(Same);
        foreach (var entry in volume.List(directory))
        {
            if (++budget.Count > MaxEntries || (budget.Remaining -= entry.Size) < 0)
                throw new IOException("Not enough disk space or Amiga mirror exceeds 8 GiB or 250,000 entries.");
            using var input = entry.IsDirectory ? null : volume.OpenRead(entry);
            string name = WindowsName(entry.Name, input);
            string file = Path.Combine(target, name);
            // NTFS short names can alias an earlier long name even when the strings differ.
            if (!names.Add(name) || Path.Exists(file))
            {
                file = Path.Combine(target, $"{name}~{entry.Block:X}");
                if (!names.Add(Path.GetFileName(file)) || Path.Exists(file))
                    throw new InvalidDataException("Ambiguous names in Amiga image.");
            }
            if (entry.IsDirectory)
                CopyDirectory(volume, entry.Block, file, depth + 1, budget);
            else
            {
                using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write)) input!.CopyTo(output);
                File.SetLastWriteTime(file, entry.Modified);
            }
        }
    }

    static readonly HashSet<string> UnsafeExtensions = new(
        (".lnk .url .scf .website .library-ms .search-ms .searchconnector-ms .settingcontent-ms .appref-ms " +
         ".appinstaller .application .com .bat .cmd .scr .pif .msi .msp .mst .msix .appx .hta .cpl .dll " +
         ".ocx .sys .vbs .vbe .js .jse .wsf .wsh .ws .ps1 .psm1 .psd1 .reg .msc .inf .chm .hlp " +
         ".jar .gadget .shb .shs .rdp .diagcab .sct .xsl .asx .msu .msixbundle .appxbundle .ins .isp")
            .Split(' '), Same);

    // Never let an image supply shell shortcuts, folder customizations or
    // executable Windows payloads under their original Windows associations.
    internal static string WindowsName(string original, Stream? input)
    {
        char[] chars = original.ToCharArray();
        for (int i = 0; i < chars.Length; ++i)
            if (char.IsControl(chars[i]) || "<>:\"/\\|?*".Contains(chars[i])) chars[i] = '_';
        string name = new string(chars).Replace(".{", "_{").TrimEnd(' ', '.');
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (name.Length == 0 || stem is "CON" or "PRN" or "NUL" or "AUX" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem[..3] is "COM" or "LPT") && "0123456789¹²³".Contains(stem[3])))
            name = "_" + name;
        if (input == null) return name;
        Span<byte> prefix = stackalloc byte[4];
        int n = input.Read(prefix);
        input.Position = 0;
        string ext = Path.GetExtension(name);
        bool hunk = n == 4 && System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(prefix) == 0x3f3;
        if (Same.Equals(name, "desktop.ini") || UnsafeExtensions.Contains(ext) ||
            (Same.Equals(ext, ".exe") && !hunk) || (n >= 2 && prefix[..2].SequenceEqual("MZ"u8)))
            name += ".amiga-data";
        return name;
    }
}
