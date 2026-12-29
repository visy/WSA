using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace AmigaSubsystem;

// A one-time pre-DOS checkpoint, never an application's "last session".
// Every reader gets a private copy. A racing writer publishes a whole file
// with one same-volume rename, after WinUAE has closed the guest successfully.
internal sealed class BootCache
{
    const int MaxSize = 16 * 1024 * 1024;
    readonly string folder, cache, ready;
    readonly byte[] key;
    internal bool Restoring { get; private set; }

    internal static BootCache? Prepare(string dataRoot, Session session, string firmware, IEnumerable<string> lines)
    {
        try
        {
            var result = new BootCache(dataRoot,session,firmware,lines);
            result.Configure(session);
            return result;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidDataException)
        {
            // Missing firmware, an inaccessible cache or a locked engine must
            // never turn a normal cold boot into a launch error.
            Debug.WriteLine(e);
            return null;
        }
    }

    BootCache(string dataRoot, Session session, string firmware, IEnumerable<string> lines)
    {
        static string Hash(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        // Only the two tested ROMs have the required init order. External
        // Kickstarts and the accelerated profile keep their normal warp boot.
        if (Hash(Path.Combine(firmware,"WSA.rom")) != "15B4BE0B3FEE4916FD259DD60E9C37F13BEADEFA19799CB13574C6AE3408B134" ||
            Hash(Path.Combine(firmware,"WSA.ext.rom")) != "7D7B84E806908733453C454F96EE00A1E9F3975FDB68FCB4A8051B67B8BCC7EB")
            throw new InvalidDataException("This firmware has no checkpoint profile.");

        // Media names, folder names and titles are intentionally absent.
        // Keep the machine, drive geometry/count, WP and video timing.
        var hardware = lines.Where(line => {
            string name = line.Split('=',2)[0].Split('.',2)[0];
            return name is not ("config_window_title" or "filesystem2" or "floppy0" or "floppy1" or "floppy2" or "floppy3");
        });
        string profile = "WSA-boot-v1\n" + Hash(session.Start.FileName) + "\n" + string.Join('\n',hardware);
        key = SHA256.HashData(Encoding.UTF8.GetBytes(profile));
        folder = Path.Combine(dataRoot,"BootCache");
        cache = Path.Combine(folder,Convert.ToHexString(key)+".boot");
        ready = Path.Combine(session.Root,"initial.uss");
        Mounts.CheckPath(cache,allowMissing:true);
    }

    static bool Valid(ReadOnlySpan<byte> data)
    {
        if (data.Length is < 128 or > MaxSize || !data.StartsWith("ASF "u8) ||
            data[..64].IndexOf("WSA AROS pre-DOS"u8)<0) return false;
        bool cpu=false,ram=false,chip=false,trace=false;
        while (data.Length>=12)
        {
            if (data.StartsWith("END "u8))
                return cpu && ram && chip && trace && data.SequenceEqual("END \0\0\0\bEND \0\0\0\b"u8);
            int size=BinaryPrimitives.ReadInt32BigEndian(data[4..]);
            if (size<12 || size>data.Length-1) return false;
            if (data.StartsWith("FSY"u8) || data.StartsWith("DSD"u8) || data.StartsWith("CONF"u8) ||
                data.StartsWith("LOG "u8) || data.StartsWith("PIC"u8)) return false;
            cpu |= data.StartsWith("CPU "u8);
            trace |= data.StartsWith("CPUT"u8);
            ram |= data.StartsWith("CRAM"u8);
            chip |= data.StartsWith("CHIP"u8);
            // UAE pads even an already aligned chunk with four bytes.
            int next=size+4-size%4;
            if (next>data.Length) return false;
            data=data[next..];
        }
        return false;
    }

    void Configure(Session session)
    {
        var env=session.Start.Environment;
        if (File.Exists(cache) && new FileInfo(cache).Length is > 64 and <= MaxSize+64)
        {
            byte[] record=File.ReadAllBytes(cache);
            if (record.Length>64 && record.AsSpan(0,32).SequenceEqual(key) &&
                SHA256.HashData(record.AsSpan(64)).AsSpan().SequenceEqual(record.AsSpan(32,32)) &&
                Valid(record.AsSpan(64)))
            {
                using (var file = new FileStream(ready,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    file.Write(record.AsSpan(64));
                env["WSA_BOOT_LOAD"]=ready;
                env["WSA_BOOT_FAILED"]=Path.ChangeExtension(ready,"failed");
                Restoring=true;
                return;
            }
        }
        env["WSA_BOOT_SAVE"]=Path.Combine(session.Root,"capturing.uss");
        env["WSA_BOOT_READY"]=ready;
    }

    internal void Complete(bool success)
    {
        try
        {
            Mounts.CheckPath(cache,allowMissing:true);
            if (Restoring)
            {
                if (!success || File.Exists(Path.ChangeExtension(ready,"failed"))) File.Delete(cache);
                return;
            }
            if (!success || !File.Exists(ready) || new FileInfo(ready).Length > MaxSize) return;
            Mounts.CheckPath(ready);
            byte[] data=File.ReadAllBytes(ready);
            if (!Valid(data)) return;
            Directory.CreateDirectory(folder);
            string temp=Path.ChangeExtension(ready,"pending");
            using (var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                file.Write(key);
                file.Write(SHA256.HashData(data));
                file.Write(data);
                file.Flush(true);
            }
            File.Move(temp,cache,true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Debug.WriteLine(e); }
    }
}
