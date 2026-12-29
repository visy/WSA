using System.Text.Json;

namespace AmigaSubsystem;

public sealed record Settings
{
    public string Engine { get; init; } = "";
    public string ProgramRom { get; init; } = "";
    public string GameRom { get; init; } = "";
    public string AgaRom { get; init; } = "";
    public string SystemDrawer { get; init; } = "";
    public string Exchange { get; init; } = "";
    public string ReadOnlyShare { get; init; } = "";
    public string CursorFile { get; init; } = "";
    public bool ShareWithDisks { get; init; }
    public bool QuickBoot { get; init; } = true;
    public bool TurboFloppy { get; init; } = true;
    public bool Compose { get; init; } = true;
    public bool Menus { get; init; } = true;
    public bool UseIcons { get; init; } = true;
    public bool ShareClipboard { get; init; }
    public bool FitByDefault { get; init; }
    public bool Ntsc { get; init; }

    internal static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AmigaSubsystem");
    internal static string InstallDir => AppContext.BaseDirectory;
    internal static string Preferences => Path.Combine(Home, "settings.json");
    internal static Settings Read()
    {
        Settings s = File.Exists(Preferences) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(Preferences)) ?? new() : new();
        string[] candidates = [s.Engine, Path.Combine(InstallDir, "engine", "winuae64.exe"),
            Path.Combine(InstallDir, "winuae64.exe"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WinUAE","winuae64.exe")];
        return s with { Engine = candidates.FirstOrDefault(File.Exists) ?? "",
            Exchange = s.Exchange.Length == 0 ? Path.Combine(Home, "Work") : s.Exchange };
    }
    internal void Save()
    {
        Directory.CreateDirectory(Home);
        string temp = Preferences + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, Preferences, true);
    }
}
