using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AmigaSubsystem;

/// Checks a directory at launch. A live WinUAE filesystem is still a direct host
/// mount, so only share trusted folders whose contents can safely be changed.
public static class Shares
{
    const StringComparison Same = StringComparison.OrdinalIgnoreCase;
    const int MaxEntries = 100_000, MaxDepth = 64;

    public static string Check(string path, bool writable, bool create = false)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 480 || !Path.IsPathFullyQualified(path) ||
            !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/') ||
            path.AsSpan(2).Contains(':') || path.Any(c => char.IsControl(c) || "%\"<>|?*".Contains(c)))
            throw new IOException("Please choose a local folder using its full drive path.");
        foreach (string part in path[3..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
            CheckName(part);
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string drive = Path.GetPathRoot(path)!;
        if (new DriveInfo(drive).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Only local fixed and removable drives can be shared.");
        CheckScope(path, drive, writable);
        if (!GetVolumeInformationW(drive, 0, 0, 0, 0, out uint flags, 0, 0)) throw Failure(drive);
        Mounts.CheckPath(path, allowMissing: create);
        if (create && !Directory.Exists(path))
        {
            string ancestor = path;
            while (!Directory.Exists(ancestor))
                ancestor = Path.GetDirectoryName(ancestor) ?? throw new IOException("Cannot locate the selected drive.");
            CheckHandle(ancestor, directory: true, canonical: true);
            Directory.CreateDirectory(path);
            Mounts.CheckPath(path);
        }
        int remaining = MaxEntries;
        const uint FileNamedStreams = 0x40000;
        Visit(path, writable, (flags & FileNamedStreams) != 0, 0, ref remaining);
        return path;
    }

    static bool Within(string path, string folder) => folder.Length != 0 &&
        (path.Equals(folder, Same) || path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + "\\", Same));

    static void CheckScope(string path, string drive, bool writable)
    {
        static string Folder(Environment.SpecialFolder folder) =>
            Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        string install = Path.TrimEndingDirectorySeparator(Settings.InstallDir);
        string profile = Folder(Environment.SpecialFolder.UserProfile);
        bool blocked = path == drive || Within(Settings.Home, path) || Within(install, path) ||
            Within(path,Path.Combine(Settings.Home,"BootCache")) || Within(path,Path.Combine(Settings.Home,"Sessions")) ||
            Within(path,Path.Combine(Settings.Home,"WindowScales")) || Within(path,Path.Combine(Settings.Home,"LaunchOptions")) ||
            Within(profile, path) || (writable && Within(path, install)) ||
            path.Equals(Path.Combine(profile, "Downloads"), Same) ||
            Within(path, Path.Combine(drive, "System Volume Information")) ||
            Within(path, Path.Combine(drive, "$Recycle.Bin"));
        foreach (var id in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.System,
            Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.StartMenu,
            Environment.SpecialFolder.Startup })
        {
            string sensitive = Folder(id);
            blocked |= Within(path, sensitive) || Within(sensitive, path);
        }
        foreach (var id in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
            blocked |= Within(Folder(id), path);
        if (blocked)
            throw new IOException("Select a dedicated subfolder outside Windows and application directories.");
    }

    static void CheckName(string name)
    {
        if (Mounts.WindowsName(name, null) != name || name.EndsWith(".lnk", Same) ||
            name.EndsWith(".url", Same) || name.EndsWith(".scf", Same) || name.EndsWith(".website", Same) ||
            name.EndsWith(".uaefsdb", Same) || name.Equals("_UAEFSDB.___", Same) ||
            name.StartsWith("__uae___", Same))
            throw new IOException($"Choose a share without shortcuts, ambiguous names or WinUAE filename mappings. Found {name}.");
    }

    static void Visit(string path, bool writable, bool streams, int depth, ref int remaining)
    {
        if (--remaining < 0 || depth > MaxDepth || path.Length > 900)
            throw new IOException("This share is too large or deeply nested. Choose a smaller folder.");
        bool directory = (Mounts.CheckAttributes(path) & FileAttributes.Directory) != 0;
        if (!directory && depth == 0) throw new IOException("Please choose a folder to share.");
        if (writable || depth == 0) CheckHandle(path, directory, canonical: depth == 0);
        if (streams) CheckStreams(path);
        if (!directory) return;
        foreach (string child in Directory.EnumerateFileSystemEntries(path))
        {
            CheckName(Path.GetFileName(child));
            Visit(child, writable, streams, depth + 1, ref remaining);
        }
    }

    static IOException Failure(string path) =>
        new($"Cannot verify Windows share at {path}.", new Win32Exception(Marshal.GetLastWin32Error()));

    internal static void CheckHandle(string path, bool directory, bool canonical)
    {
        // BACKUP_SEMANTICS permits opening directories. OPEN_REPARSE_POINT avoids
        // following a replacement link at the final path component.
        using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, 0,
            FileMode.Open, 0x02000000 | 0x00200000, 0);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) throw Failure(path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0 ||
            directory != ((info.Attributes & FileAttributes.Directory) != 0))
            throw new IOException($"Unexpected link or changed path in share at {path}.");
        if (!directory && info.NumberOfLinks != 1)
            throw new IOException($"Writable shares cannot contain hard-linked files. Found {path}.");
        if (!canonical) return;
        var buffer = new StringBuilder(1024);
        uint n = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (n == 0 || n >= buffer.Capacity) throw Failure(path);
        if (!buffer.ToString().Equals(@"\\?\" + path, Same))
            throw new IOException("Use the original folder path instead of a drive alias or short filename.");
    }

    // filesys_no_fsdb does not disable WinUAE's NTFS alternate stream handling.
    // Allow ordinary protection bits/comments only if both filenames still
    // identify this very file. Unrelated streams (e.g. Zone.Identifier) are fine.
    static void CheckStreams(string path)
    {
        nint search = FindFirstStreamW(path, 0, out var stream, 0);
        if (search == -1)
        {
            if (Marshal.GetLastWin32Error() == 38) return; // ERROR_HANDLE_EOF
            throw Failure(path);
        }
        try
        {
            int count = 0;
            do
            {
                if (++count > 256) throw new IOException($"Too many alternate streams on {path}.");
                if (!stream.Name.Equals(":_UAEFSDB.___:$DATA", Same)) continue;
                if (stream.Size is not (604 or 1632 or 1636))
                    throw new IOException($"Unknown WinUAE file metadata in {path}.");
                byte[] data = new byte[stream.Size];
                using var input = File.OpenRead(path + ":_UAEFSDB.___");
                input.ReadExactly(data);
                string name = Path.GetFileName(path);
                bool Match(int offset) => data.AsSpan(offset, 257).IndexOf((byte)0) == name.Length &&
                    Encoding.Latin1.GetString(data, offset, name.Length).Equals(name, Same);
                bool WideMatch(int offset) => data.Length == 604 ||
                    Encoding.Unicode.GetString(data, offset, 514).Split('\0')[0].Equals(name, Same);
                if (input.ReadByte() != -1 || data[0] != 1 || !Match(5) || !Match(262) ||
                    !WideMatch(604) || !WideMatch(1118) || !data.AsSpan(519, 81).Contains((byte)0))
                    throw new IOException($"Unsafe WinUAE file mapping in {path}.");
            } while (FindNextStreamW(search, out stream));
            if (Marshal.GetLastWin32Error() != 38) throw Failure(path);
        }
        finally { FindClose(search); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HandleInfo
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint Volume, SizeHigh, SizeLow, NumberOfLinks, IdHigh, IdLow;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StreamInfo
    {
        public long Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string Name;
    }

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool GetVolumeInformationW(string drive, nint volume, uint capacity, nint serial,
        nint maxComponent, out uint flags, nint format, uint length);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file, out HandleInfo info);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder name, uint size, uint flags);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern nint FindFirstStreamW(string path, int level, out StreamInfo data, uint flags);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool FindNextStreamW(nint search, out StreamInfo data);
    [DllImport("kernel32")]
    static extern bool FindClose(nint search);
}
