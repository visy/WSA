using AmigaSubsystem;
using System.Text.Json;

internal static class FloppySpeedTests
{
    internal static void Run(string root, Settings settings, string sample, string firmware)
    {
        var legacy = JsonSerializer.Deserialize<Settings>("""{"QuickBoot":false}""")!;
        if (!legacy.TurboFloppy || legacy.QuickBoot || !settings.TurboFloppy)
            throw new Exception("Existing settings and fresh installs should default to fast floppy reads.");
        foreach (var model in Enum.GetValues<Model>())
        foreach (var turbo in new[] { true, false })
        {
            var options = settings with { TurboFloppy = turbo, QuickBoot = !turbo };
            var saved = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(options))!;
            var session = new Session(root, saved, sample, true, model, [], firmware);
            try
            {
                var lines = File.ReadAllLines(session.Config);
                var speed = lines.Single(line => line.StartsWith("floppy_speed=", StringComparison.Ordinal));
                if (speed != (turbo ? "floppy_speed=0" : "floppy_speed=100") ||
                    !lines.Contains(turbo ? "warpboot=false" : "warpboot=true") ||
                    !lines.Contains("floppy_write_protect=true"))
                    throw new Exception($"Floppy timing, fast boot or write protection failed for {model}.");
            }
            finally { session.Discard(); }
        }
    }
}
