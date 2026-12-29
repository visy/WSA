using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace AmigaSubsystem;

// All registrations are per user. Do not assign an extension default, write
// UserChoice, or change Windows' handling of executables or extensionless files.
internal static class Shell
{
    const string Id = "{61C580F8-88B3-4EA7-A498-61461DCE9DF8}";
    const string Base = @"Software\Classes\";
    const string Class = Base + @"CLSID\" + Id;
    const string Server = Class + @"\InProcServer32";
    const string ProgId = "WSA.AmigaFile.1";
    const string Application = Base + @"Applications\AmigaSubsystem.exe";
    const string Product = "Windows Subsystem for Amiga";
    static readonly string[] Extensions = [".adf", ".hdf", ".rdb", ".scp", ".lha", ".slave"];
    static readonly Store User = new CurrentUserStore();
    static string Dll => Path.Combine(Settings.InstallDir, "AmigaShell.dll");
    static string Launcher => Path.Combine(Settings.InstallDir, "AmigaSubsystem.exe");

    [DllImport("shell32.dll")] static extern void SHChangeNotify(int what, uint flags, nint first, nint second);

    // A null name denotes the presence of a key; an empty name is its default value.
    internal readonly record struct Entry(string Path, string? Name, string Value);
    internal interface Store
    {
        string? Read(Entry item);
        void Write(Entry item);
        void Remove(Entry item);
    }

    sealed class CurrentUserStore : Store
    {
        public string? Read(Entry item)
        {
            using var key = Registry.CurrentUser.OpenSubKey(item.Path);
            if (key == null) return null;
            if (item.Name == null) return "";
            object? value = key.GetValue(item.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return value == null ? null : value as string ?? throw new IOException("Unexpected Explorer registry value.");
        }

        public void Write(Entry item)
        {
            using var key = Registry.CurrentUser.CreateSubKey(item.Path);
            if (item.Name != null) key.SetValue(item.Name, item.Value, RegistryValueKind.String);
        }

        public void Remove(Entry item)
        {
            if (item.Name != null)
            {
                using var key = Registry.CurrentUser.OpenSubKey(item.Path, writable:true);
                key?.DeleteValue(item.Name, false);
            }
            // Only prune empty keys. A different application may now have
            // registered another verb or OpenWithProgids entry alongside us.
            string path = item.Path;
            while (path.Length > Base.Length)
            {
                using (var key = Registry.CurrentUser.OpenSubKey(path))
                    if (key == null || key.SubKeyCount != 0 || key.ValueCount != 0) break;
                if (path == Base + "CLSID" || path == Base + "Applications" ||
                    path == Base + "SystemFileAssociations" || path == Base + "*" ||
                    path == Base + "Drive" || path.StartsWith(Base + ".") && !path[Base.Length..].Contains('\\'))
                    break;
                Registry.CurrentUser.DeleteSubKey(path, false);
                path = path[..path.LastIndexOf('\\')];
            }
        }
    }

    internal static IEnumerable<Entry> Entries(string install)
    {
        string exe = Path.Combine(install, "AmigaSubsystem.exe");
        string command = $"\"{exe}\" open \"%1\"";
        yield return new(Server, "", Path.Combine(install, "AmigaShell.dll"));
        yield return new(Server, "ThreadingModel", "Apartment");
        yield return new(Class + @"\shellex\MayChangeDefaultMenu", null, "");
        foreach (var type in new[] {"*", "Drive"})
            yield return new(Base + type + @"\shellex\ContextMenuHandlers\AmigaSubsystem", "", Id);

        // A named Open With application also works when in-process Shell
        // extensions are disabled. Keep these verbs explicit (NeverDefault).
        yield return new(Base + ProgId, "", "Amiga software");
        yield return new(Base + ProgId + @"\shell\open\command", "", command);
        yield return new(Application, "FriendlyAppName", Product);
        yield return new(Application + @"\shell\open\command", "", command);
        foreach (var ext in Extensions)
        {
            yield return new(Application + @"\SupportedTypes", ext, "");
            yield return new(Base + ext + @"\OpenWithProgids", ProgId, "");
            string verb = Base + @"SystemFileAssociations\" + ext + @"\shell\WSA.Open";
            yield return new(verb, "", "Open with Windows Subsystem for Amiga");
            yield return new(verb, "NeverDefault", "");
            yield return new(verb, "MultiSelectModel", "Single");
            yield return new(verb + @"\command", "", command);
        }
    }

    static bool Equal(string? value, string expected) => string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
    internal static bool Matches(Store store, string install) =>
        Entries(install).All(item => Equal(store.Read(item), item.Value));

    internal static void Apply(Store store, string install, bool remove)
    {
        var entries = Entries(install).ToArray();
        string? previous = store.Read(entries[0]);
        bool mine = Equal(previous, entries[0].Value);
        if (remove && previous != null && !mine) return; // A newer copy owns this CLSID.
        if (remove && previous == null && !entries.Any(e => e.Path.EndsWith(@"\command") && Equal(store.Read(e), e.Value)))
            return;

        var undo = new Stack<(Entry item, string? old)>();
        try
        {
            foreach (var item in remove ? entries.Reverse() : entries)
            {
                string? old = store.Read(item);
                if (remove != Equal(old, item.Value)) continue;
                if (!remove && old != null)
                {
                    // Relocating our package may change the server and command
                    // paths. Leave any unrelated registration untouched.
                    if (previous == null || !Path.GetFileName(previous).Equals("AmigaShell.dll", StringComparison.OrdinalIgnoreCase) ||
                        !Entries(Path.GetDirectoryName(previous) ?? "").Any(p =>
                            p.Path == item.Path && p.Name == item.Name && Equal(old,p.Value)))
                        throw new IOException("A different program owns the Explorer entry at " + item.Path);
                }
                undo.Push((item, old));
                if (remove) store.Remove(item); else store.Write(item);
            }
            if (!remove && !Matches(store, install))
                throw new IOException("Windows did not retain the Explorer registration.");
        }
        catch
        {
            // Recover from partial writes, including locked association keys.
            while (undo.TryPop(out var change))
                try
                {
                    if (change.old == null) store.Remove(change.item);
                    else store.Write(change.item with { Value = change.old });
                }
                catch (Exception e) when (AccessError(e)) { }
            throw;
        }
    }

    static bool AccessError(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    internal static bool EnabledForSetup()
    {
        try { return !File.Exists(Settings.Preferences) || Equal(User.Read(new(Server, "", "")), Dll); }
        catch (Exception e) when (AccessError(e)) { return false; }
    }

    internal static bool IsRegistered() => File.Exists(Dll) && File.Exists(Launcher) && Matches(User, Settings.InstallDir);

    internal static void Register()
    {
        if (!File.Exists(Dll) || !File.Exists(Launcher))
            throw new IOException("Extract the entire Windows package before enabling Explorer integration.");
        Apply(User, Settings.InstallDir, false);
        SHChangeNotify(0x08000000, 0, 0, 0);
    }

    internal static void Remove()
    {
        Apply(User, Settings.InstallDir, true);
        SHChangeNotify(0x08000000, 0, 0, 0);
    }
}
