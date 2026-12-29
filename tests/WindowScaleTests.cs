using AmigaSubsystem;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

internal static class WindowScaleTests
{
    const string First = "WSA.Amiga.P0123456789ABCDEF1234";
    const string Second = "WSA.Amiga.P0123456789ABCDEF1235";

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateHardLinkW(string file, string existing, nint security);

    internal static void Run(string root)
    {
        string folder = Path.Combine(Path.GetFullPath(root), "scale-" + Guid.NewGuid().ToString("N"));
        var start = new ProcessStartInfo();
        string? Check(string app, bool fit, string expected, string? location = null)
        {
            start.Environment["WSA_SCALE_MODE"] = "stale";
            start.Environment["WSA_SCALE_PATH"] = "stale";
            WindowScale.Configure(location ?? folder, start, app, fit);
            start.Environment.TryGetValue("WSA_SCALE_PATH", out string? path);
            if (start.Environment["WSA_SCALE_MODE"] != expected || path == "stale")
                throw new Exception($"Scale environment for {app} did not select {expected}.");
            return path;
        }
        try
        {
            string path = Check(First, false, "dpi") ?? throw new Exception("No scale preference path.");
            if (path != Path.Combine(folder,"WindowScales",First+".scale") || File.Exists(path) ||
                Check(First,true,"fit") != path || File.Exists(path))
                throw new Exception("A fresh scale preference must follow the launcher default.");
            var factors = Enumerable.Range(1,21).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (string value in new[] {"dpi","fit"}.Concat(factors))
            {
                File.WriteAllText(path+".tmp", value, Encoding.ASCII);
                File.Move(path+".tmp", path, true);
                if (Check(First,false,value) != path || Check(First,true,value) != path ||
                    Check(Second,false,"dpi") is not string other || other == path)
                    throw new Exception("A saved scale did not stay with its program.");
            }
            foreach (string invalid in new[] {"", "0", "01", "09", "010", "022", "22", "99", "100", "+1", "-1",
                "1\0", "21\0", "7 ", "\t9", "2\n", "fit\n", "DPI", " 3 ", new string('1',8192)})
            {
                File.WriteAllText(path, invalid, Encoding.ASCII);
                if (Check(First,false,"dpi") != path || Check(First,true,"fit") != path)
                    throw new Exception("Malformed preferences must remain replaceable.");
            }
            foreach (string bad in new[] {"", @"..\other", First+"0", First.ToLowerInvariant(), First[..^1]+"G"})
                if (Check(bad,true,"fit") != null) throw new Exception("Unsafe program identifier accepted.");
            if (Check(First,false,"dpi","relative") != null || Check(First,true,"fit",@"\\server\share") != null)
                throw new Exception("Unexpected non-local scale storage.");
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                if (Check(First,false,"dpi") != null) throw new Exception("Locked scale file was exposed.");
            File.WriteAllText(path, "4", Encoding.ASCII);
            string alias = Path.Combine(folder,"alias");
            if (CreateHardLinkW(alias,path,0))
            {
                if (Check(First,true,"fit") != null) throw new Exception("Hard-linked preference accepted.");
                File.Delete(alias);
            }
            else
            {
                int error = Marshal.GetLastWin32Error();
                if (error is not (1 or 5 or 50 or 1314)) throw new System.ComponentModel.Win32Exception(error);
                Console.WriteLine($"Skipped scale hard link test. CreateHardLinkW returned {error}.");
            }
            File.Delete(path);
            Directory.CreateDirectory(path);
            if (Check(First,true,"fit") != null) throw new Exception("Directory accepted as a scale file.");
            Directory.Delete(path);
            string storage = Path.GetDirectoryName(path)!;
            Directory.Delete(storage);
            File.WriteAllText(storage,"blocked");
            if (Check(First,false,"dpi") != null) throw new Exception("Blocked settings directory accepted.");
            File.Delete(storage);
            string target = Directory.CreateDirectory(Path.Combine(folder, "redirect")).FullName;
            try { Directory.CreateSymbolicLink(storage,target); }
            catch (Exception e) when (e is UnauthorizedAccessException ||
                e is IOException && (e.HResult & 0xFFFF) is 1 or 5 or 50 or 1314)
            {
                Console.WriteLine("Skipped scale symlink test. Creating symbolic links is unavailable.");
                return;
            }
            try
            {
                if (Check(First,true,"fit") != null || Directory.EnumerateFileSystemEntries(target).Any())
                    throw new Exception("Scale storage followed a directory link.");
            }
            finally { Directory.Delete(storage); }
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder,true); }
    }
}
