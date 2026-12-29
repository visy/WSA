using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace AmigaSubsystem;

internal static class LaunchOptions
{
    const string Prefix = "WSA.Amiga.P";
    const string Defaults = "-----";

    internal static string AppId(string file) => Prefix +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(file).ToUpperInvariant())))[..20];

    internal static Settings Configure(string dataRoot, ProcessStartInfo start, string launchPath, Settings defaults)
    {
        // The extracted archive member can be shared by different LHAs and
        // changes when an archive is replaced. Key options by the selection.
        string? value = Read(dataRoot, start, AppId(launchPath), scale:false);
        if (value is not { Length: 5 } || !value.All(c => c is '-' or '0' or '1')) value = Defaults;
        // Turbo, mouse lock, drive LEDs, fullscreen cursor hiding, drive sounds.
        // A dash keeps the corresponding default until the user changes it.
        start.Environment["WSA_OPTIONS"] = value;
        return value[0] == '-' ? defaults : defaults with { TurboFloppy = value[0] == '1' };
    }

    // Both native menus publish small ASCII files atomically. Expose a
    // writable path only after checking the parent and any existing file.
    internal static string? Read(string dataRoot, ProcessStartInfo start, string appId, bool scale)
    {
        string key = scale ? "WSA_SCALE_PATH" : "WSA_OPTIONS_PATH";
        start.Environment.Remove(key);
        if (string.IsNullOrEmpty(appId) || appId.Length != Prefix.Length + 20 ||
            !appId.StartsWith(Prefix, StringComparison.Ordinal) ||
            !appId[Prefix.Length..].All(char.IsAsciiHexDigitUpper)) return null;
        try
        {
            if (!Path.IsPathFullyQualified(dataRoot)) return null;
            string folder = Path.Combine(Path.GetFullPath(dataRoot), scale ? "WindowScales" : "LaunchOptions");
            string path = Path.Combine(folder, appId + (scale ? ".scale" : ".options"));
            Mounts.CheckPath(folder, allowMissing:true);
            Directory.CreateDirectory(folder);
            Mounts.CheckPath(path, allowMissing:true);
            Shares.CheckHandle(folder, directory:true, canonical:true);
            if (Directory.Exists(path)) return null;
            string? value = null;
            if (File.Exists(path))
            {
                Shares.CheckHandle(path, directory:false, canonical:true);
                // Allow a sibling instance to publish its complete file with
                // MoveFileEx while we finish reading the previous preference.
                using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                long length = input.Length;
                if (length is >= 1 and <= 5)
                {
                    Span<byte> data = stackalloc byte[(int)length];
                    input.ReadExactly(data);
                    value = Encoding.ASCII.GetString(data);
                }
            }
            start.Environment[key] = path;
            return value;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            // Optional preferences must never block a launch.
            Debug.WriteLine(e);
            return null;
        }
    }
}
