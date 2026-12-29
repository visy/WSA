using System.Runtime.InteropServices;
using System.Text;

namespace AmigaSubsystem;

public static class ShareTests
{
    static void Reject(string path, bool writable = true, bool create = false)
    {
        try { Shares.Check(path, writable, create); }
        catch (IOException) { return; }
        throw new Exception("Unexpectedly accepted a Windows share at " + path);
    }

    public static void Run(string root)
    {
        string folder = Path.Combine(Path.GetFullPath(root), "shares-" + Guid.NewGuid().ToString("N"));
        string share = Path.Combine(folder, "Work, ä");
        string drive = Path.GetPathRoot(folder)!;
        Reject(drive, writable: false);
        Reject(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Reject(Environment.SystemDirectory, writable: false);
        Reject(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Reject(Settings.InstallDir);
        Reject(Settings.Home);
        Reject(Path.GetDirectoryName(Settings.Home)!);
        Reject(@"\\server\share\folder");
        Reject(@"\\?\" + share);
        Reject("relative");
        Reject(share);
        foreach (var suffix in new[] { ".", " ", ":stream", "%TEMP%", "\"", "\n", @"\..\sibling", @"\test.lnk", @"\NUL" })
            Reject(share + suffix, create: true);
        if (Directory.Exists(folder)) throw new Exception("Created an unsafe share before validating it.");

        try
        {
            if (Shares.Check(share + "\\", true, true) != share || !Directory.Exists(share))
                throw new Exception("Creating a share did not return its full folder name.");
            string nested = Directory.CreateDirectory(Path.Combine(share, "Tracker")).FullName;
            string file = Path.Combine(nested, "Song.mod");
            File.WriteAllText(file, "sample");
            Reject(file);
            Shares.Check(share, true);
            Shares.Check(share, false);
            foreach (var name in new[] { "shortcut.LnK", "link.url", "_uaefsdb.___", "file.UAEFSDB", "__uae___1" })
            {
                string path = Path.Combine(nested, name);
                File.WriteAllText(path, "");
                Reject(share, writable: false);
                Reject(share);
                File.Delete(path);
            }
            if (new DriveInfo(drive).DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            {
                CheckMetadata(share, file);
                string link = Path.Combine(nested, "Alias");
                if (CreateHardLinkW(link, file, 0))
                {
                    Shares.Check(share, writable: false);
                    Reject(share);
                    File.Delete(link);
                    Shares.Check(share, true);
                }
                else
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error is not (1 or 5 or 50 or 1314)) throw new System.ComponentModel.Win32Exception(error);
                    Console.WriteLine($"Skipped share hard link test. CreateHardLinkW returned {error}.");
                }
            }
            string target = Directory.CreateDirectory(Path.Combine(folder, "Outside")).FullName;
            string redirect = Path.Combine(nested, "Redirect");
            try { Directory.CreateSymbolicLink(redirect, target); }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException
                && (ex.HResult & 0xFFFF) is 1 or 5 or 50 or 1314)
            {
                Console.WriteLine("Skipped share symlink test. Creating symbolic links is unavailable.");
                return;
            }
            try
            {
                Reject(share);
                Reject(share, writable: false);
                Reject(redirect);
                Reject(Path.Combine(redirect, "new"), create: true);
                if (Directory.Exists(Path.Combine(target, "new")))
                    throw new Exception("Share creation traversed a link.");
            }
            finally { Directory.Delete(redirect); }
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    static void CheckMetadata(string share, string file)
    {
        string directoryStream = share + ":_UAEFSDB.___";
        File.WriteAllBytes(directoryStream, new byte[1636]);
        Reject(share);
        File.Delete(directoryStream);
        File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3");
        Shares.Check(share, true);
        string stream = file + ":_UAEFSDB.___";
        File.WriteAllText(stream, "junk");
        Reject(share);
        Reject(share, writable: false);
        string name = Path.GetFileName(file);
        byte[] record = new byte[1636];
        record[0] = 1;
        Encoding.Latin1.GetBytes(name).CopyTo(record, 5);
        Encoding.Latin1.GetBytes(name).CopyTo(record, 262);
        Encoding.Latin1.GetBytes("Amiga file comment").CopyTo(record, 519);
        Encoding.Unicode.GetBytes(name).CopyTo(record, 604);
        Encoding.Unicode.GetBytes(name).CopyTo(record, 1118);
        foreach (int size in new[] { 604, 1632, 1636 })
        {
            File.WriteAllBytes(stream, record[..size]);
            Shares.Check(share, true);
        }
        record[1118] = (byte)'X';
        File.WriteAllBytes(stream, record);
        Reject(share);
        File.Delete(stream);
        if (File.ReadAllText(file) != "sample") throw new Exception("Changed Windows file during validation.");
    }

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateHardLinkW(string newName, string file, nint security);
}
