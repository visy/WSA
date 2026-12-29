using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AmigaSubsystem;

internal static class Program
{
    const string Name = "Windows Subsystem for Amiga";
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            string verb = args.FirstOrDefault()?.ToLowerInvariant() ?? "settings";
            var drives = new Mounts(Settings.Home);
            if (verb is "settings" or "install") { Setup.Edit(Settings.Read()); return 0; }
            if (verb == "remove") { Shell.Remove(); return 0; }
            if (verb == "eject-all") { drives.EjectAll(); return 0; }
            if (args.Length != 2) throw new ArgumentException("Expected a file after " + verb);
            string file = args[1];
            if (verb == "eject") { drives.Eject(file); return 0; }
            if (verb == "mount")
            {
                if (!Media.IsDisk(file) || Media.Extension(file) == ".scp")
                    throw new ArgumentException("Choose an ADF, HDF or RDB image. Use Autoboot for SCP flux images.");
                IReadOnlyList<Mounted> volumes;
                try { volumes = drives.Mount(file); }
                catch (Win32Exception error) when (error.NativeErrorCode == 5)
                {
                    volumes = drives.Prepare(file);
                    if (volumes.Count != 0)
                        MessageBox.Show("Windows denied drive-letter mapping. Opening the local volume folders instead.", Name);
                }
                if (volumes.Count == 0)
                    throw new InvalidDataException("This image has no readable AmigaDOS volume. For a game or trackloader, try right-click → Autoboot on Amiga.");
                foreach (var m in volumes) Explore(m.Letter == "" ? m.Folder : m.Letter + "\\");
                return 0;
            }

            var plan = Archives.Resolve(file, verb, Settings.Home);
            if (plan.Browse) { Explore(plan.File); return 0; }
            var options = Settings.Read();
            if (!File.Exists(options.Engine))
            {
                if (!Setup.Edit(options)) return 1;
                options = Settings.Read();
                if (!File.Exists(options.Engine)) throw new IOException("Choose a WinUAE executable in settings.");
            }
            IReadOnlyList<Mounted> active = [];
            if (!plan.Boot || plan.DiskTool != null || options.ShareWithDisks)
            {
                try { active = drives.Active(); }
                catch (Win32Exception e) when (e.NativeErrorCode == 5) { }
            }
            var session = new Session(Settings.Home, options, plan.File, plan.Boot, plan.Model, active, disks: plan.Disks, diskTool:plan.DiskTool);
            using var child = Process.Start(session.Start) ?? throw new IOException("Could not start WinUAE.");
            child.WaitForExit();
            session.Checkpoint?.Complete(child.ExitCode == 0);
            if (child.ExitCode != 0)
                throw new IOException($"WinUAE exited with code {child.ExitCode}. The launch files are in {session.Root}");
            session.Discard();
            return 0;
        }
        catch (Exception e)
        {
            MessageBox.Show(e.Message, Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    internal static void Explore(string path) =>
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            { UseShellExecute = false, ArgumentList = { path } })?.Dispose();
}

internal static class Shell
{
    const string Id = "{61C580F8-88B3-4EA7-A498-61461DCE9DF8}";
    const string Base = @"Software\Classes\";
    const string Class = Base + @"CLSID\" + Id;
    const string Server = Class + @"\InProcServer32";
    static string Dll => Path.Combine(Settings.InstallDir, "AmigaShell.dll");
    static readonly string[] Handlers = [Base + @"*\shellex\ContextMenuHandlers\AmigaSubsystem",
                                            Base + @"Drive\shellex\ContextMenuHandlers\AmigaSubsystem"];
    [DllImport("shell32.dll")] static extern void SHChangeNotify(int what, uint flags, nint first, nint second);
    internal static bool IsRegistered()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Server);
        return string.Equals(key?.GetValue(null) as string, Dll, StringComparison.OrdinalIgnoreCase);
    }
    internal static void Register()
    {
        if (!File.Exists(Dll) || !File.Exists(Path.Combine(Settings.InstallDir,"AmigaSubsystem.exe")))
            throw new IOException("Extract the entire Windows package before enabling Explorer integration.");
        using var key = Registry.CurrentUser.CreateSubKey(Server);
        key.SetValue("", Dll);
        key.SetValue("ThreadingModel", "Apartment");
        Registry.CurrentUser.CreateSubKey(Class + @"\shellex\MayChangeDefaultMenu").Dispose();
        foreach (var path in Handlers)
        {
            using var h = Registry.CurrentUser.CreateSubKey(path);
            h.SetValue("", Id);
        }
        SHChangeNotify(0x08000000, 0, 0, 0);
    }
    internal static void Remove()
    {
        if (!IsRegistered()) return;
        foreach (var path in Handlers)
        {
            using var h = Registry.CurrentUser.OpenSubKey(path);
            if ((h?.GetValue(null) as string) == Id) Registry.CurrentUser.DeleteSubKeyTree(path, false);
        }
        Registry.CurrentUser.DeleteSubKeyTree(Class, false);
        SHChangeNotify(0x08000000,0,0,0);
    }
}
