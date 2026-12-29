using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace AmigaSubsystem;

internal static class WindowScale
{
    const string Prefix = "WSA.Amiga.P";
    const int MaxScale = 8192 / 376; // WinUAE's widest render target and the nominal raster width.

    internal static void Configure(string dataRoot, ProcessStartInfo start, string appId, bool fitByDefault)
    {
        // Never inherit a different session's output path. The default stays
        // in memory until a menu choice creates an explicit per-program file.
        start.Environment.Remove("WSA_SCALE_PATH");
        start.Environment["WSA_SCALE_MODE"] = fitByDefault ? "fit" : "dpi";
        if (string.IsNullOrEmpty(appId) || appId.Length != Prefix.Length + 20 ||
            !appId.StartsWith(Prefix, StringComparison.Ordinal) ||
            !appId[Prefix.Length..].All(char.IsAsciiHexDigitUpper)) return;
        try
        {
            if (!Path.IsPathFullyQualified(dataRoot)) return;
            string folder = Path.Combine(Path.GetFullPath(dataRoot), "WindowScales");
            string path = Path.Combine(folder, appId + ".scale");
            Mounts.CheckPath(folder, allowMissing:true);
            Directory.CreateDirectory(folder);
            Mounts.CheckPath(path, allowMissing:true);
            Shares.CheckHandle(folder, directory:true, canonical:true);
            if (Directory.Exists(path)) return;
            if (File.Exists(path))
            {
                Shares.CheckHandle(path, directory:false, canonical:true);
                // Allow a sibling instance to publish its complete file with
                // MoveFileEx while we finish reading the previous preference.
                using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                long length = input.Length;
                if (length is >= 1 and <= 3)
                {
                    Span<byte> data = stackalloc byte[(int)length];
                    input.ReadExactly(data);
                    string value = Encoding.ASCII.GetString(data);
                    // Require canonical, unpadded ASCII, including for the caption button.
                    if (value is "dpi" or "fit" ||
                        (int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int factor) &&
                         factor is >= 1 and <= MaxScale && value == factor.ToString(CultureInfo.InvariantCulture)))
                        start.Environment["WSA_SCALE_MODE"] = value;
                }
            }
            start.Environment["WSA_SCALE_PATH"] = path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            // Scaling is optional. A locked file must not block a launch.
            Debug.WriteLine(e);
        }
    }
}
