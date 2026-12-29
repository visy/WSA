using System.Security.Cryptography;

namespace AmigaSubsystem;

internal static class Loader
{
    internal const string Package = "WHDLoad_usr_small.lha";
    internal const string Uri = "https://www.whdload.de/whdload/" + Package;
    const string Digest = "98F746AF008E49E2ACC1FEFD4A037585D262A8AE0332D9B75BCB35F6CB042AF2";
    const string Binary = "36B04D7A90A5A5AC7D8E7A487E48A07429CEAFE4AB66895F2566E99864627242";
    static string Hash(string path)
    {
        Mounts.CheckPath(path);
        using var s = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(s));
    }
    internal static string? KnownArchive()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads",Package);
        if (!File.Exists(path) || new FileInfo(path).Length != 777945) return null;
        return Hash(path)==Digest ? path : null;
    }
    // Store only the loader in the per-user guest tree. The full official
    // package (including its documentation) remains in the archive cache.
    internal static void Install(string package, string root)
    {
        package=Path.GetFullPath(package);
        if (Hash(package)!=Digest)
            throw new InvalidDataException("This is not the tested WHDLoad 21.0 user-small archive. You can also supply WHDLoad in your Workbench C drawer.");
        var file = Path.Combine(Lha.Extract(package,root),"WHDLoad","C","WHDLoad");
        if (Hash(file)!=Binary || !Media.IsProgram(file))
            throw new InvalidDataException("WHDLoad verification failed.");
        string dest = Path.Combine(root,"Guest","C","WHDLoad");
        Mounts.CheckPath(dest,true);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (File.Exists(dest))
        {
            if (Hash(dest)==Binary) return;
            throw new IOException("Preserving the existing loader in " + dest);
        }
        File.Copy(file,dest);
    }

    internal static async Task InstallOfficial()
    {
        string? existing=KnownArchive();
        if (existing!=null) { Install(existing,Settings.Home); return; }
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect=false }) {
            MaxResponseContentBufferSize = 1024*1024, Timeout=TimeSpan.FromSeconds(30)
        };
        var bytes=await http.GetByteArrayAsync(Uri);
        if (Convert.ToHexString(SHA256.HashData(bytes))!=Digest)
            throw new IOException("The official download changed. Use a Workbench C drawer or update WSA.");
        Directory.CreateDirectory(Settings.Home);
        string temporary=Path.Combine(Settings.Home,Guid.NewGuid().ToString("N")+".lha");
        try { File.WriteAllBytes(temporary,bytes); Install(temporary,Settings.Home); }
        finally { File.Delete(temporary); }
    }
}
