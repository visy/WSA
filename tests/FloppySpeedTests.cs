using AmigaSubsystem;
using System.Diagnostics;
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

        string Check(Settings defaults, string expected, bool turbo, string file)
        {
            var session = new Session(root, defaults, file, true, Model.Ocs, [], firmware);
            try
            {
                var env = session.Start.Environment;
                var config = File.ReadAllLines(session.Config);
                bool warp = turbo && File.Exists(Path.Combine(firmware,"WSA.rom")) &&
                    File.Exists(Path.Combine(firmware,"WSA.ext.rom"));
                if (env["WSA_OPTIONS"] != expected ||
                    !config.Contains(turbo ? "floppy_speed=0" : "floppy_speed=100") ||
                    !config.Contains(warp ? "warpboot_delay=160" : "warpboot_delay=20") ||
                    env.ContainsKey("WSA_WARP_DISK") != warp)
                    throw new Exception("Saved timing did not reach both the drive and boot profile.");
                return env["WSA_OPTIONS_PATH"] ?? throw new Exception("Missing game preference path.");
            }
            finally { session.Discard(); }
        }

        string path = Check(settings,"-----",true,sample);
        if (File.Exists(path) || Path.GetDirectoryName(path) != Path.Combine(root,"LaunchOptions"))
            throw new Exception("Options should be saved only on explicit menu changes.");
        var normal = settings with { TurboFloppy=false };
        File.WriteAllText(path,"01-01");
        if (Check(settings,"01-01",false,sample.ToUpperInvariant()) != path)
            throw new Exception("The same Windows path should share its options.");
        string copy = Path.Combine(root,Path.GetFileName(sample));
        File.Copy(sample,copy);
        if (Check(settings,"-----",true,copy) == path) throw new Exception("ADF settings leaked across paths.");
        File.WriteAllText(path,"1-100");
        Check(normal,"1-100",true,sample);
        File.WriteAllText(path,"-1111");
        Check(normal,"-1111",false,sample);
        Check(settings,"-1111",true,sample);
        foreach (var bad in new[] {"", "0", "01111\n", "0111x", "0\0---", new string('1',8192)})
        {
            File.WriteAllText(path,bad);
            if (Check(settings,"-----",true,sample) != path)
                throw new Exception("Malformed options should remain replaceable.");
        }
        using (File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            var start = new ProcessStartInfo();
            start.Environment["WSA_OPTIONS_PATH"]="stale";
            start.Environment["WSA_OPTIONS"]="00000";
            var result = LaunchOptions.Configure(root,start,sample,settings);
            if (start.Environment.ContainsKey("WSA_OPTIONS_PATH") || start.Environment["WSA_OPTIONS"]!="-----" ||
                !result.TurboFloppy)
                throw new Exception("Locked options leaked stale values.");
        }
        File.Delete(path);
        Console.WriteLine("PASS  Per-path launch options, inherited defaults and ADF boot timing");
    }
}
