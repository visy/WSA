using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AmigaSubsystem;

public enum Model { Ocs, Aga, Accelerated }

/// One WinUAE process and one private boot directory per top-level Explorer launch.
internal sealed class Session
{
    internal string Root { get; }
    internal string Config => Path.Combine(Root, "session.uae");
    internal string Boot => Path.Combine(Root, "System");
    internal string Startup => Path.Combine(Boot, "S", "Startup-Sequence");
    internal string Title { get; }
    internal ProcessStartInfo Start { get; }
    internal BootCache? Checkpoint { get; }
    readonly List<string> lines = [];
    readonly Settings settings;
    bool aros;
    string? bootstrap;
    readonly HashSet<string> labels = new(StringComparer.OrdinalIgnoreCase) { "System", "App", "Work", "SYS", "RAM", "C", "T", "S", "LIBS", "ENV" };

    internal Session(string dataRoot, Settings options, string source, bool boot, Model model,
                     IReadOnlyList<Mounted> mounted, string? firmware = null, IReadOnlyList<string>? disks = null,
                     string? diskTool = null, string? launchPath = null)
    {
        string file = Path.GetFullPath(source);
        Mounts.CheckPath(file);
        if (!File.Exists(file) || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Choose a local file, not a link or an offline placeholder.");
        bool icon = !boot && Media.Extension(file) == ".info" && !Media.IsProgram(file);
        if (icon)
        {
            if (!Media.HasToolIcon(file)) throw new InvalidDataException("This is not a Workbench tool icon.");
            file = file[..^5];
        }
        if (!boot && !Media.IsProgram(file)) throw new InvalidDataException("No executable Amiga HUNK_CODE was found.");
        if (boot && (!Media.IsDisk(file) || new FileInfo(file).Length < 1024))
            throw new InvalidDataException("Boot expects an ADF, SCP, HDF or RDB disk image.");
        Title = diskTool == "DPaint" ? "Deluxe Paint III" : Titles.FromPath(file);
        Root = Directory.CreateDirectory(Path.Combine(dataRoot, "Sessions", Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            Start = new ProcessStartInfo(options.Engine) { UseShellExecute = false, WorkingDirectory = Root };
            // Select the effective floppy timing before configuring the
            // machine, warp delay and hardware-specific boot checkpoint.
            settings = LaunchOptions.Configure(dataRoot, Start, launchPath ?? source, options);
            firmware ??= Path.Combine(Settings.InstallDir, "firmware");
            Hardware(model, boot, file, firmware, diskTool!=null);
            if (boot)
            {
                BootDisk(file, disks);
                if (diskTool!=null) StartDiskTool(diskTool);
                if (settings.ShareWithDisks || diskTool!=null) SharedDrives(mounted);
            }
            else ProgramDisk(file, icon, mounted, dataRoot);
            // reginitializeinit loads before it creates a missing INI. Supplying
            // a real WinUAE root prevents a null ini_data on a clean first start.
            File.WriteAllText(Path.Combine(Root, "session.ini"),
                "[WinUAE]\r\nVersion=WinUAE 6.1.1\r\n", new UTF8Encoding(true));
            foreach (var arg in new[] { "-ini", Path.Combine(Root,"session.ini"), "-nobootlog", "-f", Config, "-G" })
                Start.ArgumentList.Add(arg);
            foreach (string key in new[]{"WSA_BOOT_SAVE","WSA_BOOT_READY","WSA_BOOT_LOAD","WSA_BOOT_FAILED","WSA_WARP_APP","WSA_WARP_DISK","WSA_FLUX_TOOL","WSA_TEST_UNGATED"})
                Start.Environment.Remove(key);
            if (diskTool!=null) Start.Environment["WSA_FLUX_TOOL"]="1";
            if (settings.QuickBoot && !boot && string.IsNullOrWhiteSpace(settings.SystemDrawer))
                Start.Environment["WSA_WARP_APP"]="1";
            if (settings.QuickBoot && boot && TurboBootDisk(file))
                Start.Environment["WSA_WARP_DISK"]="1";
            if (settings.QuickBoot && bootstrap != null && model != Model.Accelerated &&
                !Root.Contains('%') && (!boot || (Media.IsFloppy(file) &&
                new[]{file}.Concat(disks ?? []).All(f=>Media.Extension(f)==".adf" && new FileInfo(f).Length==901120))))
            {
                Checkpoint=BootCache.Prepare(dataRoot,this,firmware,lines);
                if (Checkpoint?.Restoring==true) Add("statefile",Start.Environment["WSA_BOOT_LOAD"]!);
            }
            File.WriteAllLines(Config, lines, new UTF8Encoding(false));
            Start.Environment["WSA_COMPOSE"] = settings.Compose ? "1" : "0";
            Start.Environment["WSA_INTUITION"] = settings.Menus ? "1" : "0";
            Start.Environment["WSA_CURSOR"] = "1";
            Start.Environment["WSA_AROS_POINTER"] = aros ? "1" : "0";
            Start.Environment.Remove("WSA_CURSOR_FILE");
            if (!string.IsNullOrEmpty(settings.CursorFile))
            {
                Mounts.CheckPath(settings.CursorFile);
                if (Media.Extension(settings.CursorFile) is not (".cur" or ".ani"))
                    throw new IOException("Choose a Windows cursor file.");
                Start.Environment["WSA_CURSOR_FILE"] = settings.CursorFile;
            }
            string appId = LaunchOptions.AppId(file);
            Start.Environment["WSA_APP_ID"] = appId;
            WindowScale.Configure(dataRoot,Start,appId,settings.FitByDefault);
        }
        catch
        {
            Discard();
            throw;
        }
    }

    // Only the just-created private session is temporary. Work: and all mirrors live elsewhere.
    internal void Discard()
    {
        try
        {
            if (Directory.Exists(Root) && (File.GetAttributes(Root) & FileAttributes.ReparsePoint) == 0)
                Directory.Delete(Root, recursive:true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    void Add(string key, string value)
    {
        if (value.Length > 800 || value.Any(c => c < 32))
            throw new InvalidDataException("Unsupported length or control character in " + key);
        // WinUAE cfgfile_separate_linea decodes UTF-8 only for keys with this suffix.
        lines.Add(key + (value.Any(c => c > 127) ? ".utf8=" : "=") + value);
    }

    static string MountPath(string path)
    {
        string p = Path.GetFullPath(path);
        if (p.Contains('"') || p.StartsWith(@"\\") || p.Contains('%') || p.Length > 480)
            throw new IOException("Use a local path without percent signs, quotes or network prefixes.");
        return p.Contains(',') ? "\"" + p + "\"" : p;
    }

    bool TurboBootDisk(string file) => settings.TurboFloppy && Media.Extension(file)==".adf" &&
        new FileInfo(file).Length==901120 && bootstrap!=null;

    void Hardware(Model model, bool boot, string file, string firmware, bool diskTool)
    {
        bool aga = model != Model.Ocs, accel = model == Model.Accelerated;
        bool a500 = !aga && boot && !diskTool && Media.IsFloppy(file);
        string rom = aga ? settings.AgaRom : a500 ? settings.GameRom : settings.ProgramRom;
        string main = Path.Combine(firmware, "WSA.rom"), ext = Path.Combine(firmware, "WSA.ext.rom");
        aros = string.IsNullOrWhiteSpace(rom);
        Add("config_description", "WSA " + model);
        Add("config_window_title", Title[..Math.Min(Title.Length,120)]);
        Add("config_version","6.1.1");
        if (aros && File.Exists(main) && File.Exists(ext))
        {
            Add("kickstart_rom_file", main);
            Add("kickstart_ext_rom_file", ext);
            bootstrap = Path.Combine(firmware,"WSABootstrap");
        }
        else if (aros) Add("kickstart_rom_file", ":AROS");
        else if (File.Exists(rom)) Add("kickstart_rom_file", Path.GetFullPath(rom));
        else throw new FileNotFoundException("The selected ROM was not found. Open WSA settings to change it.", rom);

        lines.AddRange([
            "use_gui=no", "win32.start_not_captured=true", "win32.active_capture_automatically=false",
            "win32.active_not_captured_pause=false", "win32.active_not_captured_nosound=false",
            "win32.inactive_pause=false", "win32.inactive_nosound=false", "win32.inactive_input=0",
            "win32.iconified_pause=false", "win32.iconified_nosound=false", "win32.iconified_input=0",
            "win32.notaskbarbutton=false", "win32.borderless=false", "win32.middle_mouse=true", "win32.statusbar=none",
            "win32.map_drives=false", "win32.map_drives_auto=false", "win32.map_cd_drives=false",
            "win32.map_net_drives=false", "win32.map_removable_drives=false", "native_code=false", "bsdsocket_emu=false",
            "sana2=false", "uaeserial=false", "win32.networking=false", "win32.exec_before=", "win32.exec_after=",
            "filesys_no_fsdb=true", "win32.filesystem_mangle_reserved_names=true", "input.keyboard_type=amiga",
            "cpu_reset_pause=false", settings.QuickBoot ? "warpboot=true" : "warpboot=false",
            // WinUAE's zero selects direct DMA for standard ADF tracks.
            // Non-standard images still use the drive's normal bit timing.
            settings.TurboFloppy ? "floppy_speed=0" : "floppy_speed=100",
            diskTool ? "warpboot_delay=2650" : boot ? (TurboBootDisk(file) ? "warpboot_delay=160" : "warpboot_delay=20") :
                string.IsNullOrWhiteSpace(settings.SystemDrawer) ? "warpboot_delay=420" : "warpboot_delay=80",
            "gfx_api=direct3d11", "gfx_fullscreen_amiga=false", "gfx_fullscreen_picasso=false",
            "gfx_width_windowed=752", "gfx_height_windowed=576", "gfx_resolution=hires", "gfx_linemode=double",
            "gfx_filter_bilinear=false", "gfx_filter_autoscale=integer_auto", "gfx_framerate=1", "show_leds=false", "show_leds_rtg=false",
            "sound_output=exact", "sound_frequency=48000", "sound_channels=stereo", "sound_auto=false",
            "joyport0=mouse", "joyportname0=WINMOUSE1", "joyportfriendlyname0=Windows mouse", "joyport1=kbd1",
            "magic_mousecursor=host", "absolute_mouse=mousehack", "magic_mouse=true",
            settings.ShareClipboard && !boot ? "clipboard_sharing=true" : "clipboard_sharing=false",
            settings.Ntsc ? "ntsc=true" : "ntsc=false", "cachesize=0",
            aga ? "chipset=aga" : "chipset=ocs", aga ? "chipset_compatible=A1200" : "chipset_compatible=A500",
            accel ? "cpu_model=68060" : aga ? "cpu_model=68020" : "cpu_model=68000",
            accel ? "cpu_24bit_addressing=false" : "cpu_24bit_addressing=true",
            accel ? "cpu_speed=max" : "cpu_speed=real", accel ? "cpu_compatible=false" : "cpu_compatible=true",
            accel ? "cycle_exact=false" : "cycle_exact=true",
            a500 ? "chipmem_size=1" : aga ? "chipmem_size=4" : "chipmem_size=2",
            a500 ? "bogomem_size=2" : "bogomem_size=0",
            "fastmem_size=" + (a500 ? (aros ? "2" : "0") : aga ? "8" : "4"),
            "z3mem_size=" + (accel ? "64" : "0")
        ]);
        if (!boot || !Media.IsFloppy(file)) lines.AddRange(["nr_floppies=1","floppy0type=0","floppy1type=-1"]);
        if (accel) Add("fpu_model","68060");
    }

    void BootDisk(string file, IReadOnlyList<string>? disks)
    {
        if (Media.IsFloppy(file))
        {
            string[] set = new[] { file }.Concat(disks ?? []).Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToArray();
            Add("nr_floppies", set.Length.ToString());
            for (int i = 0; i < 4; i++)
            {
                Add($"floppy{i}type", i < set.Length ? "0" : "-1");
                if (i >= set.Length) continue;
                string path = set[i];
                Mounts.CheckPath(path);
                if (!Media.IsFloppy(path) || new FileInfo(path).Length < 1024 || path.Contains('%'))
                    throw new InvalidDataException("Invalid floppy image or filename.");
                Add($"floppy{i}", path);
                Add($"floppy{i}wp", "true");
            }
            Add("floppy_write_protect", "true");
            return;
        }
        // Zero geometry asks UAE to use the disk's own RDB partition table.
        bool rdb = Media.IsRdb(file);
        string geometry;
        if (rdb) geometry = "0,0,0,512";
        else
        {
            var volume = AmigaVolume.Open(file).FirstOrDefault();
            if (volume is null) throw new InvalidDataException("This hardfile has no supported filesystem or RDB header.");
            long blocks = volume.Length / volume.BlockSize;
            int sectors = new[]{32,16,8,4,2,1}.First(x => blocks % x == 0);
            geometry = $"{sectors},1,2,{volume.BlockSize}";
        }
        Add("hardfile2", $"ro,DH0:{MountPath(file)},{geometry},0,,uae0");
    }

    void Mount(int number, string label, string folder, bool writable, int priority = -128) =>
        Add("filesystem2", $"{(writable ? "rw":"ro")},DH{number}:{label}:{MountPath(folder)},{priority}");

    void InstallStarter()
    {
        Directory.CreateDirectory(Path.Combine(Boot,"C"));
        using var code = File.Exists(bootstrap) ? File.OpenRead(bootstrap) : typeof(Session).Assembly.GetManifestResourceStream("WSAStart")
            ?? throw new InvalidOperationException("The 68000 Workbench bridge is missing. Run build.ps1.");
        using var output = File.Create(Path.Combine(Boot,"C","WSAStart"));
        code.CopyTo(output);
    }

    // WSAStart must stay alive until the Workbench tool replies. AROS has
    // resident Run and EndCLI commands, so give the helper its own process
    // and close the boot shell without leaving a console behind the tool.
    string LaunchCommand(string command, bool standaloneTool) =>
        aros && standaloneTool ? $"Run >NIL: <NIL: {command}\nEndCLI >NIL:\n" : $"{command}\nCD SYS:\n";

    void StartDiskTool(string name)
    {
        InstallStarter();
        Directory.CreateDirectory(Path.GetDirectoryName(Startup)!);
        Mount(0,"System",Boot,true,100);
        string command = "SYS:C/WSAStart " + Media.PathToCommand("DF0:"+name);
        File.WriteAllText(Startup,"CD DF0:\nStack 65536\n" +
            LaunchCommand(command, standaloneTool: true),Encoding.Latin1);
    }

    void SharedDrives(IReadOnlyList<Mounted> mounted)
    {
        string exchange = Shares.Check(settings.Exchange, true, create:true);
        Mount(2, "Work", exchange, true);
        int i = 3;
        if (!string.IsNullOrWhiteSpace(settings.ReadOnlyShare))
        {
            string readOnly = Shares.Check(settings.ReadOnlyShare, false);
            if ((readOnly+"\\").StartsWith(exchange+"\\",StringComparison.OrdinalIgnoreCase) ||
                (exchange+"\\").StartsWith(readOnly+"\\",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose separate Windows and Work folders without nesting.");
            labels.Add("Windows");
            Mount(i++, "Windows", readOnly, false);
        }
        foreach (var volume in mounted)
        {
            string label = new string(volume.Label.Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or ' ').Take(27).ToArray()).Trim();
            if (label.Length == 0 || !labels.Add(label))
            {
                label = "Disk" + i;
                while (!labels.Add(label)) label += "_";
            }
            Mount(i++, label, Shares.Check(volume.Folder,false), false);
        }
    }

    // HippoPlayer 2.45 looks in S: and LIBS: even when launched from its own drawer.
    // Only copy the known reqtools binary from outside APP:, never a random sibling.
    void HippoSupport(string app)
    {
        foreach (var name in new[]{"HippoPlayer.group","HippoPlayer.PS3M"})
        {
            string from = Path.Combine(app,name), to = Path.Combine(Boot,"S",name);
            if (File.Exists(from) && !File.Exists(to)) File.Copy(from,to);
        }
        var library = Path.Combine(Path.GetDirectoryName(app)!,"HippoSupport","Libs","reqtools.library");
        var target = Path.Combine(Boot,"Libs","reqtools.library");
        if (!File.Exists(library) || File.Exists(target)) return;
        Mounts.CheckPath(library);
        using var source = File.OpenRead(library);
        if (source.Length != 39000 || Convert.ToHexString(SHA256.HashData(source)) !=
            "54559D33921417BC75EF67DA25EC0419B8193AA4AA5E35490E3CEA91C479859A") return;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        source.Position = 0;
        using var output = File.Create(target);
        source.CopyTo(output);
    }

    void ProgramDisk(string file, bool icon, IReadOnlyList<Mounted> mounted, string dataRoot)
    {
        string drawer = Path.GetDirectoryName(file)!;
        var origin = mounted.FirstOrDefault(m => m.Letter.Length == 2 &&
            file.StartsWith(m.Letter + "\\", StringComparison.OrdinalIgnoreCase));
        if (origin != null)
            drawer = Path.GetDirectoryName(Path.Combine(origin.Folder, file[3..]))!;
        if (Path.GetPathRoot(drawer) == drawer)
            throw new IOException("Place this program in its own drawer so that it does not expose an entire Windows drive.");
        bool wb = !string.IsNullOrWhiteSpace(settings.SystemDrawer);
        if (wb) CopySystem(Shares.Check(settings.SystemDrawer, false));
        Directory.CreateDirectory(Path.GetDirectoryName(Startup)!);
        Directory.CreateDirectory(Path.Combine(Boot, "C"));
        Mount(0, "System", Boot, true, 10);
        Mount(1, "App", Shares.Check(drawer, false), false);
        SharedDrives(mounted);
        if (Path.GetFileName(file).Equals("HiP",StringComparison.OrdinalIgnoreCase))
            HippoSupport(drawer);

        string name = Media.PathToCommand("APP:" + Path.GetFileName(file));
        var slave = Archives.SlaveHeader(file);
        bool tool = slave == null && (icon || settings.UseIcons && Media.HasToolIcon(file+".info"));
        if (tool) InstallStarter();

        string script = wb ? Encoding.Latin1.GetString(File.ReadAllBytes(Startup)).Replace("\r", "") : "";
        // Keep all user initialization and LoadWB in their original order.
        var end = Regex.Matches(script, @"(?im)^[ \t]*(?:(?:SYS:)?C[:/])?EndCLI\b").LastOrDefault();
        string command = (tool ? "SYS:C/WSAStart " : "") + name;
        if (slave != null)
        {
            string loader = Path.Combine(Boot,"C","WHDLoad");
            if (!File.Exists(loader))
            {
                string source = Path.Combine(dataRoot,"Guest","C","WHDLoad");
                if (!File.Exists(source) && dataRoot == Settings.Home && Loader.KnownArchive() is string package)
                    Loader.Install(package,dataRoot);
                if (!File.Exists(source) || !Media.IsProgram(source))
                    throw new FileNotFoundException("This game needs WHDLoad. Use Install WHDLoad in WSA settings, or supply a Workbench drawer with C\\WHDLoad.");
                Mounts.CheckPath(source);
                File.Copy(source, loader);
            }
            if (!Media.IsProgram(loader)) throw new InvalidDataException("C\\WHDLoad is not an Amiga program.");
            Kickstarts.Prepare(slave, dataRoot, Boot, settings);
            command = "SYS:C/WHDLoad " + name + " PRELOAD" + (Directory.Exists(Path.Combine(drawer,"data")) ? " DATA=data" : "");
        }
        string block = "\n; Explorer launch\nCD \"APP:\"\nStack 65536\n" + LaunchCommand(command, tool && !wb);
        string result = script.Insert(end?.Index ?? script.Length, block);
        File.WriteAllBytes(Startup, Encoding.Latin1.GetBytes(result.EndsWith('\n') ? result : result + "\n"));
    }

    void CopySystem(string original)
    {
        string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(original));
        if (Root.StartsWith(source + "\\", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(source, "S","Startup-Sequence")))
            throw new IOException("Select a dedicated Amiga system drawer containing S\\Startup-Sequence.");
        long total = 0;
        int count = 0;
        void Copy(string from, string to, int depth)
        {
            if (depth > 48 || (File.GetAttributes(from) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked or excessively nested Workbench drawer.");
            Directory.CreateDirectory(to);
            foreach (var f in new DirectoryInfo(from).EnumerateFileSystemInfos())
            {
                if (++count > 50000 || (f.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Keep Workbench under 50,000 entries and remove directory links.");
                string dest = Path.Combine(to,f.Name);
                if (f is DirectoryInfo) Copy(f.FullName,dest,depth+1);
                else
                {
                    if ((total += ((FileInfo)f).Length) > 512L*1024*1024) throw new IOException("Keep the Workbench template below 512 MiB.");
                    File.Copy(f.FullName,dest);
                    File.SetAttributes(dest, FileAttributes.Normal);
                }
            }
        }
        Copy(source,Boot,0);
    }
}
