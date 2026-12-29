using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using AmigaSubsystem;

internal static class ArchiveTests
{
    static void Check(bool success, string what)
    {
        if (!success) throw new Exception("Archive test failed: " + what);
    }

    static byte[] Words(params uint[] values)
    {
        var buffer = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; ++i)
            BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(i * 4), values[i]);
        return buffer;
    }

    // Independent level-0 writer for tiny, uncompressed test archives.
    static string Write(string root, string name, params (string Path, byte[] Bytes)[] entries)
    {
        string file = Path.Combine(root, name);
        using var output = File.Create(file);
        foreach (var entry in entries)
        {
            var path = Encoding.Latin1.GetBytes(entry.Path);
            var header = new byte[24 + path.Length];
            header[0] = (byte)(header.Length - 2);
            "-lh0-"u8.CopyTo(header.AsSpan(2));
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(7), entry.Bytes.Length);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(11), entry.Bytes.Length);
            header[19] = 0x20;
            header[21] = (byte)path.Length;
            path.CopyTo(header, 22);
            int crc = 0;
            foreach (byte value in entry.Bytes)
            {
                crc ^= value;
                for (int bit = 0; bit < 8; ++bit) crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xa001 : 0);
            }
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(^2), (ushort)crc);
            header[1] = unchecked((byte)header.Skip(2).Sum(b => b));
            output.Write(header);
            output.Write(entry.Bytes);
        }
        output.WriteByte(0);
        return file;
    }

    static void CheckKickstarts(string root, Settings options)
    {
        // A v18 slave with a name relative to the start of HUNK_CODE.
        var code = new byte[96];
        "WHDLOADS"u8.CopyTo(code.AsSpan(4));
        void Word(int p, ushort value) => BinaryPrimitives.WriteUInt16BigEndian(code.AsSpan(p),value);
        Word(12,18);
        Word(42,64);
        BinaryPrimitives.WriteUInt32BigEndian(code.AsSpan(44),262144);
        "34005.a500\0"u8.CopyTo(code.AsSpan(64));
        byte[] file = [..Words(1011,0,1,0,0,24,1001,24), ..code, ..Words(1010)];
        string archive = Write(root, "NeedsKick.lha", ("KS/Game.slave",file));
        var plan = Archives.Resolve(archive,"open",root);
        Check(Archives.SlaveHeader(plan.File)!.SequenceEqual(code), "bounded slave header");
        try
        {
            var unexpected = new Session(root,options,plan.File,false,plan.Model,[]);
            unexpected.Discard();
            throw new Exception("Missing Kickstart did not stop the launch");
        }
        catch (FileNotFoundException e)
        {
            Check(e.Message.Contains("kick34005.A500.RTB"), "missing pair named before launch");
        }
        var boot = Path.Combine(root,"Boot");
        var target = Directory.CreateDirectory(Path.Combine(boot,"Devs","Kickstarts")).FullName;
        var user = Directory.CreateDirectory(Path.Combine(root,"Guest","Devs","Kickstarts")).FullName;
        const string rom = "kick34005.A500", rtb = rom+".RTB";
        File.WriteAllText(Path.Combine(target,rom),"template");
        File.WriteAllText(Path.Combine(user,rtb),"relocation");
        File.WriteAllText(Path.Combine(user,"kick40068.A1200.RTB"),"unrelated");
        Word(48,0xffff);
        Word(42,52);
        Word(52,1);
        Word(54,64);
        Kickstarts.Prepare(code,root,boot,options);
        Check(File.ReadAllText(Path.Combine(target,rom))=="template" &&
            File.ReadAllText(Path.Combine(target,rtb))=="relocation" &&
            Directory.GetFiles(target).Length==2, "table entry and template precedence");
        Word(42,95);
        Kickstarts.Prepare(code,root,boot,options); // truncated table
        Word(48,0);
        Word(42,64);
        "../outside\0"u8.CopyTo(code.AsSpan(64));
        Kickstarts.Prepare(code,root,boot,options);
        var bank = new byte[262144];
        bank[0]=42;
        string digest=Convert.ToHexString(SHA1.HashData(bank));
        byte[] doubled = [..bank, ..bank];
        Check(Kickstarts.Match(doubled,bank.Length,digest)!.SequenceEqual(bank), "mirrored ROM");
        doubled[^1]=1;
        Check(Kickstarts.Match(doubled,bank.Length,digest)==null &&
            Kickstarts.Match(new byte[bank.Length],bank.Length,digest)==null, "wrong ROM rejected");
        Console.WriteLine("PASS  WHDLoad Kickstart preflight, table lookup, template and mirrored ROM");
    }

    internal static void Run(string root)
    {
        string source = Directory.CreateDirectory(Path.Combine(root, "Archive inputs")).FullName;
        var slave = Words(1011, 0, 1, 0, 0, 8, 1001, 8, 0x70ff4e75, 0x5748444c, 0x4f414453,
            0x00110030, 0x80000, 0, 0, 0, 1010);
        var classic = slave.ToArray();
        classic[47] = 0;
        var app = Words(1011, 0, 1, 0, 0, 1, 1001, 1, 0x70004e75, 1010);
        byte[] disk = new byte[1024];
        "DOS"u8.CopyTo(disk);
        string game = Write(source, "Game_OCS.lha", ("Game/Game.Slave", slave), ("Game/Disk.1", disk));
        var a = Archives.Resolve(game, "open", root);
        Check(!a.Browse && !a.Boot && Archives.IsSlave(a.File) && a.Model == Model.Aga,
            "WHDLoad requirement overrides filename");
        Check(Archives.Resolve(a.File, "open", root).Model == Model.Aga, "direct slave");
        Check(Archives.Resolve(game, "fast", root).Model == Model.Accelerated, "explicit acceleration");
        var browse = Archives.Resolve(game, "browse", root);
        Check(browse.Browse && File.Exists(Path.Combine(browse.File, "Game", "Game.Slave")),
            "browse cached files");
        string icon = Path.Combine(Path.GetDirectoryName(a.File)!, "Game.info");
        File.WriteAllBytes(icon, [0xe3, 0x10]);
        Check(Archives.Resolve(icon, "open", root).File.Equals(a.File, StringComparison.OrdinalIgnoreCase),
            "project icon leads to neighboring WHDLoad slave");
        var options = new Settings { Engine = "unused", Exchange = Path.Combine(source, "Work") };
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(a.File)!, "data"));
        string stub = Path.Combine(Directory.CreateDirectory(Path.Combine(source, "Guest", "C")).FullName, "WHDLoad");
        File.WriteAllBytes(stub, app);
        var session = new Session(source, options, a.File, a.Boot, a.Model, [], disks: a.Disks);
        Check(File.ReadAllText(session.Startup).Contains("SYS:C/WHDLoad \"APP:Game.Slave\" PRELOAD DATA=data") &&
            File.Exists(Path.Combine(session.Boot, "C", "WHDLoad")), "WHDLoad startup script and loader copy");
        session.Discard();
        CheckKickstarts(source,options);
        string ordinary = Write(source, "Simple.LHA", ("Basic.slave", classic));
        Check(Archives.Resolve(ordinary, "open", root).Model == Model.Aga, "68020 WHDLoad default");
        Check(Archives.Resolve(ordinary, "ocs", root).Model == Model.Ocs, "explicit OCS override");
        string unclear = Write(source, "Choice.lha", ("A.slave", classic), ("B.slave", slave));
        Check(Archives.Resolve(unclear, "open", root).Browse, "multiple WHDLoad targets");
        string fake = Write(source, "Bad.lha", ("Bad.slave", app));
        Check(Archives.Resolve(fake, "open", root).Browse, "bad slave signature");
        string set = Write(source, "Disks_AGA.lha", ("Disk 10.adf", disk),
            ("Disk 2.ADF", disk), ("Disk 1.adf", disk));
        var multi = Archives.Resolve(set, "open", root);
        Check(multi.Boot && multi.Model == Model.Aga && multi.Disks.Count == 3 &&
            multi.File == multi.Disks[0] && multi.File.EndsWith("Disk 1.adf") &&
            multi.Disks[2].EndsWith("Disk 10.adf"), "multi-disk natural ordering");
        var single = Archives.Resolve(Write(source, "Single.lha", ("Disk.adf", disk)), "open", root);
        Check(single.Boot && single.Model == Model.Ocs && single.Disks.Single() == single.File, "one ADF");
        // The extracted files are shared by content. Preferences follow the
        // selected archive path even when replacing the whole archive.
        string ArchiveOptions(string input, string flags)
        {
            var plan = Archives.Resolve(input,"open",root);
            var s = new Session(source,options,plan.File,plan.Boot,plan.Model,[],disks:plan.Disks,launchPath:input);
            try
            {
                Check(s.Start.Environment["WSA_OPTIONS"] == flags, "LHA options by selected path");
                return s.Start.Environment["WSA_OPTIONS_PATH"]!;
            }
            finally { s.Discard(); }
        }
        string original = Path.Combine(source,"Single.lha"), twin = Path.Combine(source,"Twin.LHA");
        File.Copy(original,twin);
        string path = ArchiveOptions(original,"-----");
        File.WriteAllText(path,"01011");
        Check(Archives.Resolve(twin,"open",root).File == single.File &&
            ArchiveOptions(twin,"-----") != path, "identical LHAs with independent options");
        Write(source,"Single.lha",("NewDisk.adf",disk));
        Check(ArchiveOptions(original,"01011") == path, "updated LHA retains options");
        var prog = Archives.Resolve(Write(source, "App.lha", ("Tools/Test", app)), "open", root);
        Check(!prog.Boot && !prog.Browse && Media.IsProgram(prog.File), "one HUNK");
        var appPath = ArchiveOptions(prog.File,"-----");
        File.WriteAllText(appPath,"-1010");
        Check(ArchiveOptions(prog.File,"-1010")==appPath && ArchiveOptions(Path.Combine(source,"App.lha"),"-----")!=appPath,
            "direct app and archive preferences are independent");
        string enhanced = Write(source, "Enhanced.lha", ("Tools/Test", app), ("Test.ReadMe", "Requirement: AGA, Paula"u8.ToArray()));
        Check(Archives.Resolve(enhanced, "open", root).Model == Model.Aga &&
            Archives.Resolve(enhanced, "ocs", root).Model == Model.Ocs, "ReadMe requirements and explicit override");
        string data = Write(source, "Docs.lha", ("ReadMe", "Sample"u8.ToArray()));
        Check(Archives.Resolve(data, "open", root).Browse, "data-only archive");

        "SCP"u8.CopyTo(disk);
        foreach (string role in new[] { "Program", "Art Disk", "Animation" })
            File.WriteAllBytes(Path.Combine(source, $"Paint ({role}).scp"), disk);
        var flux = Archives.Resolve(Path.Combine(source, "Paint (Program).scp"), "boot", root);
        Check(flux.Boot && flux.Disks.Count == 3 && flux.File == flux.Disks[0] &&
              flux.Disks[1].EndsWith("Art Disk).scp"), "flux companion order");
        foreach (var p in new[] { multi, flux })
        {
            var s = new Session(source, options, p.File, p.Boot, p.Model, [], disks: p.Disks);
            string cfg = File.ReadAllText(s.Config);
            Check(cfg.Contains("nr_floppies=3") && cfg.Contains("floppy2wp=true") &&
                cfg.Contains(p.Disks[2]), "complete floppy set in emulator config");
            s.Discard();
        }
        Console.WriteLine("PASS  LHA dispatch, WHDLoad headers, AGA selection, ADF sets, SCP companions and browse fallback");
    }
}
