using AmigaSubsystem;
using System.Diagnostics;
using System.Text;
using System.ComponentModel;

static void Require(bool ok, string detail)
{
    if (!ok) throw new Exception("Test failed: "+detail);
}
static void Reject(Action action)
{
    try { action(); }
    catch (Exception e) when (e is IOException or InvalidDataException) { return; }
    throw new Exception("Expected rejection");
}

string repo = Directory.GetCurrentDirectory();
string root = Path.Combine(repo, "work","check-"+Guid.NewGuid().ToString("N")[..8], "AmigaSubsystem");
if (args.Contains("--window") && args.Contains("--reuse")) root=Path.Combine(repo,"work","check-"+Guid.Parse(args[Array.IndexOf(args,"--reuse")+1]).ToString("N"), "AmigaSubsystem");
string firmware = Path.Combine(repo, "work","firmware");
string sample = Path.Combine(repo,"work","demo","FirstLight.adf");
string guest = Path.Combine(firmware,"WSAProbe");
Directory.CreateDirectory(root);
var settings = new Settings { Engine = Path.Combine(repo,"work","engine","bin","winuae64.exe"),
    Exchange = Path.Combine(root,"Work, Ä") };
if (args.Contains("--window")) return WindowRun.Run(root,settings,firmware,args);
if (args.Contains("--live"))
{
    string engine = Path.GetFullPath(args[Array.IndexOf(args,"--live")+1]);
    Require(File.Exists(engine) && File.Exists(guest),"Missing engine or firmware");
    int failures = 0;
    async Task Test(Model model, bool resume=false)
    {
        string phase = resume ? "Restored" : "First";
        string share = Directory.CreateDirectory(Path.Combine(root,phase,"ReadOnly",model.ToString())).FullName;
        File.Copy(guest,Path.Combine(share,phase));
        var opt = settings with { Engine = engine, ReadOnlyShare = share, Exchange=Path.Combine(settings.Exchange,phase) };
        var s = new Session(root,opt,guest,false,model,[],firmware);
        if (resume) Require(s.Checkpoint?.Restoring==true,"expected compatible checkpoint");
        if (args.Contains("--checkpoint")) s.Start.ArgumentList.Add("-logfile");
        string proof = Path.Combine(opt.Exchange,model+".txt");
        // Run the HUNK from a read-only host volume. Collect the result via
        // the actual Work: mount and prove the other volume rejects writes.
        File.WriteAllText(s.Startup,$"FailAt 21\nAPP:WSAProbe >Windows:denied.txt\nWindows:{phase} >Work:{model}.txt\n",Encoding.ASCII);
        Console.WriteLine($"{model} guest test at {s.Root}");
        if (!args.Contains("--parallel") && !args.Contains("--checkpoint")) s.Start.ArgumentList.Add("-logfile");
        s.Start.ArgumentList.Add("-logflush");
        s.Start.ArgumentList.Add("-nocrashdump");
        s.Start.RedirectStandardOutput = true;
        s.Start.RedirectStandardError = true;
        s.Start.CreateNoWindow = true;
        s.Start.Environment["WSA_TEST_UNGATED"]="1";
        using var child = Process.Start(s.Start)!;
        var stdout = child.StandardOutput.ReadToEndAsync();
        var stderr = child.StandardError.ReadToEndAsync();
        var clock = Stopwatch.StartNew();
        bool passed = false;
        while (!child.HasExited && clock.Elapsed.TotalSeconds < 125)
        {
            await Task.Delay(150);
            try { if (File.Exists(proof) && new FileInfo(proof).Length > 0) { passed=File.ReadAllText(proof).Contains("wsa.host 1.0 present"); break; } }
            catch (IOException) { }
        }
        if (!child.HasExited)
        {
            child.CloseMainWindow();
            if (!child.WaitForExit(1500)) child.Kill();
        }
        child.WaitForExit();
        string log = await stdout + await stderr;
        File.WriteAllText(Path.Combine(s.Root,"host.log"),log);
        passed &= child.ExitCode==0 && !File.Exists(Path.Combine(share,"denied.txt"));
        if (args.Contains("--checkpoint") && model!=Model.Accelerated)
        {
            string logPath=Path.Combine(s.Root,"winuaelog.txt");
            passed &= File.Exists(logPath) && File.ReadLines(logPath).Any(l=>l.Contains(resume ? "WSA boot resume" : "WSA boot capture: 1"));
            if (resume && passed)
                passed &= File.ReadLines(logPath).Any(l=>l.Contains("WSA CPU restored")) &&
                          !File.ReadLines(logPath).Any(l=>l.Contains("WSA boot watchdog"));
            s.Checkpoint?.Complete(passed);
        }
        Console.WriteLine($"{model} {phase} {clock.Elapsed.TotalSeconds:0.0}s, exit {child.ExitCode}, guest probe + RO/RW shares {(passed?"PASS":"FAIL")}");
        if (!passed) { Interlocked.Increment(ref failures); Console.WriteLine(log[^Math.Min(log.Length,750)..]); }
    }
    var profilesToTest = Enum.GetValues<Model>();
    if (args.Contains("--parallel")) await Task.WhenAll(profilesToTest.Select(model=>Test(model)));
    else foreach (var m in profilesToTest) await Test(m);
    if (args.Contains("--checkpoint") && failures==0)
    {
        await Task.WhenAll(Test(Model.Ocs,true),Test(Model.Aga,true));
        // A modified cached record must never enter the emulator.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root,"BootCache"),"*.boot"))
        {
            byte[] data=File.ReadAllBytes(file);
            data[^2] ^= 1;
            File.WriteAllBytes(file,data);
        }
        var invalid=new Session(root,settings with {Engine=engine},guest,false,Model.Ocs,[],firmware);
        Require(invalid.Checkpoint?.Restoring==false && !File.ReadAllText(invalid.Config).Contains("statefile="),"corrupt cache cold fallback");
        invalid.Discard();
    }
    return failures;
}
if (args.Contains("--scan")) Survey.Run(args[Array.IndexOf(args,"--scan")+1]);
if (args.Contains("--drives")) Console.WriteLine(MountTests.Smoke(root));

TitleTests.Run();
WindowScaleTests.Run(root);
FloppySpeedTests.Run(root, settings, sample, firmware);
DiskTests.Run();
MountTests.Run(root);
LhaTests.Run(root);
ShareTests.Run(root);
ArchiveTests.Run(root);
Console.WriteLine("PASS  OFS/FFS, RDB partitions, corrupt media, mirror and simulated device lifecycle");
var mount = new Mounts(root);
var demo = mount.Prepare(sample).Single();
string hello = Path.Combine(demo.Folder, "Hello");
Require(demo.Label == "FirstLight" && Media.IsProgram(hello), "demo disk");
Require(!Media.IsProgram(Path.Combine(demo.Folder,"ReadMe.txt")), "normal text");
Reject(()=>Media.PathToCommand("SYS:Bad\u0060command\u0060"));
Reject(()=>Media.PathToCommand("APP:bad\nEndCLI"));
var profiles = Enum.GetValues<Model>().Select(m=>new Session(root,settings,hello,false,m,[demo],firmware)).ToArray();
Require(profiles.Select(s=>s.Root).Distinct().Count()==3,"private sessions");
foreach(var s in profiles)
{
    string cfg = File.ReadAllText(s.Config);
    Require(cfg.Contains("win32.inactive_pause=false") && cfg.Contains("win32.iconified_nosound=false"),"background");
    Require(cfg.Contains("filesystem2.utf8=rw,DH2:Work:\"") && cfg.Contains("DH3:FirstLight:"),"shared Work drawer and mounted volume");
    Require(cfg.Contains("DH1:App:") && cfg.Contains("win32.map_drives=false"),"scope");
    Require(File.ReadAllText(s.Startup).Contains("\"APP:Hello\""),"CLI boot");
    Require(!s.Start.UseShellExecute && s.Start.Environment["WSA_INTUITION"]=="1","process and menu flags");
    Require(s.Start.ArgumentList.Contains(s.Config) && s.Start.ArgumentList.Contains("-G"),"no launcher UI");
    if (File.Exists(guest)) Require(cfg.Contains("kickstart_ext_rom_file="),"extended firmware");
}
Require(File.ReadAllText(profiles[0].Config).Contains("chipset=ocs"),"OCS");
Require(File.ReadAllText(profiles[1].Config).Contains("cpu_model=68020"),"A1200");
Require(File.ReadAllText(profiles[2].Config).Contains("fpu_model=68060"),"accelerator");
var df0 = new Session(root,settings,sample,true,Model.Ocs,[demo],firmware);
var floppyCfg = File.ReadAllText(df0.Config);
Require(floppyCfg.Contains("floppy0="+sample) && !floppyCfg.Contains("filesystem2") && floppyCfg.Contains("floppy_write_protect=true"),"floppy isolation");
Require(df0.Start.Environment["WSA_INTUITION"]=="1" && floppyCfg.Contains("win32.statusbar=none"),"Intuition detection and no statusbar");
var shared = new Session(root, settings with { ReadOnlyShare=demo.Folder, ShareWithDisks=true },sample,true,Model.Ocs,[],firmware);
var sharedCfg = File.ReadAllText(shared.Config);
Require(sharedCfg.Contains("ro,DH3:Windows:") && !sharedCfg.Contains("rw,DH3:Windows:") &&
    sharedCfg.Contains("rw,DH2:Work:") && sharedCfg.Contains("native_code=false") &&
    sharedCfg.Contains("clipboard_sharing=false"),"opt-in boot shares and limited access");
Reject(()=>new Session(root,settings with { ReadOnlyShare=settings.Exchange },hello,false,Model.Ocs,[],firmware));
shared.Discard();
var sys = Directory.CreateDirectory(Path.Combine(root,"wb","S")).FullName;
var original = Path.Combine(sys,"Startup-Sequence");
File.WriteAllText(original,"C:LoadWB\nC:EndCLI >NIL:\n");
var toolIcon = new byte[78];
toolIcon[0] = 0xe3; toolIcon[1]=0x10; toolIcon[48]=3;
File.WriteAllBytes(hello+".info",toolIcon);
var standalone = new Session(root,settings,hello,false,Model.Ocs,[],firmware);
Require(standalone.Start.Environment["WSA_AROS_POINTER"]=="1","AROS screen-coordinate pointer mode");
Require(File.ReadAllText(standalone.Startup).EndsWith(
    "Run >NIL: <NIL: SYS:C/WSAStart \"APP:Hello\"\nEndCLI >NIL:\n"),"standalone AROS tool closes its startup console");
standalone.Discard();
var cli = new Session(root,settings with {UseIcons=false},hello,false,Model.Ocs,[],firmware);
Require(File.ReadAllText(cli.Startup).EndsWith("\n\"APP:Hello\"\nCD SYS:\n"),"CLI launch stays in the foreground");
cli.Discard();
// An explicitly supplied ROM may have no resident Run or EndCLI.
var externalRom = new Session(root,settings with {ProgramRom=sample},hello+".info",false,Model.Ocs,[],firmware);
Require(externalRom.Start.Environment["WSA_AROS_POINTER"]=="0","external ROM keeps native mousehack coordinates");
Require(File.ReadAllText(externalRom.Startup).EndsWith("\nSYS:C/WSAStart \"APP:Hello\"\nCD SYS:\n"),
    "external ROM tool retains the synchronous helper");
externalRom.Discard();
var wb = new Session(root,settings with {SystemDrawer=Path.GetDirectoryName(sys)!},hello+".info",false,Model.Ocs,[],firmware);
var startup = File.ReadAllText(wb.Startup);
Require(startup.IndexOf("LoadWB") < startup.IndexOf("WSAStart") && startup.IndexOf("WSAStart") < startup.IndexOf("EndCLI"),"Workbench injection");
Require(!startup.Contains("Run >NIL:") && startup.EndsWith("C:EndCLI >NIL:\n"), "preserve custom Workbench shell lifecycle");
Require(!File.ReadAllText(original).Contains("WSAStart"),"template unchanged");
Require(Media.IsProgram(Path.Combine(wb.Boot,"C","WSAStart")),"helper");
File.Copy(sample,Path.Combine(root,"test.hdf"));
var hdf = new Session(root,settings,Path.Combine(root,"test.hdf"),true,Model.Aga,[],firmware);
Require(File.ReadAllText(hdf.Config).Contains("hardfile2=ro,DH0:"),"flat HDF boot");
Console.WriteLine("PASS  Explorer commands, guest boot scripts, Workbench tool startup, A500 / A1200 / 68060 configurations");
if (args.Contains("--media"))
{
    string package=Path.Combine(repo,"media",Loader.Package);
    if(File.Exists(package)) Loader.Install(package,root);
    string staged = Path.Combine(repo,"media","staged");
    string paint=Path.Combine(staged,"dpaint3","Deluxe Paint III 1989 (Program).scp");
    if(File.Exists(paint))
    {
        var tool=Archives.Resolve(paint,"open",root);
        Require(tool.DiskTool=="DPaint" && tool.Disks.Count==3,"recognized Deluxe Paint set");
        Require(Archives.Resolve(paint,"boot",root).DiskTool==null,"explicit boot respects original disk");
        var d=new Session(root,settings,tool.File,tool.Boot,tool.Model,[],firmware,tool.Disks,tool.DiskTool);
        Require(File.ReadAllText(d.Startup).EndsWith("Run >NIL: <NIL: SYS:C/WSAStart \"DF0:DPaint\"\nEndCLI >NIL:\n") &&
            File.ReadAllText(d.Config).Contains("floppy2wp=true"),"floppy Workbench startup");
        d.Discard();
        Console.WriteLine("PASS  Deluxe Paint III direct launch plan and original boot option");
    }
    string tracker=Path.Combine(staged,"pt23d","PROTRACKER_23D","PT2.3D");
    Require(Archives.Resolve(tracker,"open",root).Model==Model.Aga &&
            Archives.Resolve(tracker,"ocs",root).Model==Model.Ocs,"tracker compatibility and manual override");
    foreach (var relative in new[]{"hippoplayer/HippoPlayer/HiP","pt23d/PROTRACKER_23D/PT2.3D","BPaint/BPaint/Belle's Paint",
        "deminer/DeMiner/DeMiner","Gridder/CRB-GridderGame.exe","Fizzleboot/Fizzleboot/Fizzleboot.adf","Fizzleboot/Fizzleboot/Fizzleboot.exe",
        "Copperophilia/SpbCphilia.adf","Useless/Useless.exe","Boing/3d-boing/3D-Boing.exe","Battle/3DSpaceBattle","Sweeper/A_SweepDir_1.05/A_Sweeper"})
    {
        string target = Path.Combine(staged,relative);
        Model model = relative.Split('/')[0] switch { "Battle" or "Sweeper" or "Useless" or "Boing" or "pt23d" => Model.Aga, _ => Model.Ocs };
        var spec = new Session(root,settings,target,Media.IsDisk(target),model,[],firmware);
        Console.WriteLine($"PASS  plan {model} {relative}");
        spec.Discard();
    }
}
foreach(var s in profiles.Concat([df0, wb, hdf])) s.Discard();
Require(File.Exists(hello) && File.Exists(original),"user data survived");
Directory.Delete(root,true);
return 0;
