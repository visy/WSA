using System.Diagnostics;
using System.Globalization;

namespace AmigaSubsystem;

internal static class WindowScale
{
    const int MaxScale = 8192 / 376; // WinUAE's widest render target and the nominal raster width.

    internal static void Configure(string dataRoot, ProcessStartInfo start, string appId, bool fitByDefault)
    {
        start.Environment["WSA_SCALE_MODE"] = fitByDefault ? "fit" : "dpi";
        string? value = LaunchOptions.Read(dataRoot, start, appId, scale:true);
        // Require canonical, unpadded ASCII, including for the caption button.
        if (value is "dpi" or "fit" ||
            (int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int factor) &&
             factor is >= 1 and <= MaxScale && value == factor.ToString(CultureInfo.InvariantCulture)))
            start.Environment["WSA_SCALE_MODE"] = value;
    }
}
