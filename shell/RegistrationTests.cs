// Exercise the real registration plan against memory only. Do not call the
// methods that access the current user's registry or broadcast shell changes.
using AmigaSubsystem;

const string location = @"C:\Amiga test & demo";
const string other = @"C:\Amiga version 2";
var registry = new MemoryStore();
var values = Shell.Entries(location).ToArray();
void Check(bool ok, string detail)
{
    if (!ok) throw new Exception("Explorer registration test failed at " + detail);
}
Check(values.All(e => e.Path.StartsWith(@"Software\Classes\") &&
    !e.Path.Contains("UserChoice") && !e.Path.Contains(@"\.exe\") &&
    !(e.Path.StartsWith(@"Software\Classes\.") && string.IsNullOrEmpty(e.Name))), "per-user scope");
Check(values.Count(e => e.Path.Contains(@"\OpenWithProgids")) == 6, "Open With");
Check(values.Count(e => e.Name == "NeverDefault") == 6, "non-default fallback");
Check(values.Where(e => e.Path.EndsWith(@"\command"))
    .All(e => e.Value == "\"C:\\Amiga test & demo\\AmigaSubsystem.exe\" open \"%1\""), "quoted activation");
var unrelated = new Shell.Entry(@"Software\Classes\.adf\OpenWithProgids","Other.App","");
registry.Write(unrelated);
Shell.Apply(registry, location, false);
Check(Shell.Matches(registry,location), "install");
var handler = values.Single(e => e.Path.Contains(@"*\shellex"));
registry.Remove(handler);
Check(!Shell.Matches(registry,location), "missing handler detection");
Shell.Apply(registry, location, false);
Check(Shell.Matches(registry,location), "repair");
Shell.Apply(registry, other, false);
Shell.Apply(registry, location, true);
Check(Shell.Matches(registry,other), "new installation protected");
Shell.Apply(registry, other, true);
Check(registry.Count == 1 && registry.Read(unrelated) == "", "uninstall");
registry.Block = values[values.Length / 2].Path;
try { Shell.Apply(registry,location,false); throw new Exception("Write should have failed."); }
catch (UnauthorizedAccessException) { }
Check(registry.Count == 1 && registry.Read(unrelated) == "", "partial install rollback");
registry.Block = null;
registry.Write(handler with { Value = "another handler" });
try { Shell.Apply(registry,location,false); throw new Exception("Conflict expected."); }
catch (IOException) { }
Check(registry.Count == 2 && registry.Read(handler) == "another handler", "conflict protection");
Console.WriteLine("Explorer registration, repair, relocation and rollback passed with an in-memory registry.");

sealed class MemoryStore : Shell.Store
{
    readonly Dictionary<(string,string?),string> entries = [];
    public string? Block;
    public int Count => entries.Count;
    public string? Read(Shell.Entry e) => entries.GetValueOrDefault((e.Path,e.Name));
    public void Write(Shell.Entry e)
    {
        if (e.Path == Block) throw new UnauthorizedAccessException();
        entries[(e.Path,e.Name)] = e.Value;
    }
    public void Remove(Shell.Entry e) => entries.Remove((e.Path,e.Name));
}
