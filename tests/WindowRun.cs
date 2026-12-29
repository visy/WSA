using AmigaSubsystem;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

internal static class WindowRun
{
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left,Top,Right,Bottom; }
    delegate bool Each(nint win, nint arg);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint win,Each callback,nint arg);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(nint win,StringBuilder name,int len);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint win,out Rect rect);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint win);
    [DllImport("user32.dll")] static extern nint GetMenu(nint win);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetMenuString(nint menu,uint index,StringBuilder text,int n,uint mode);

    public static int Run(string root,Settings settings,string firmware,string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if(args.Contains("--engine")) settings=settings with { Engine=Path.GetFullPath(args[Array.IndexOf(args,"--engine")+1]) };
        var index=Array.IndexOf(args,"--window");
        var plan=Archives.Resolve(Path.GetFullPath(args[index+1]),args[index+2],root);
        if (plan.Browse) throw new Exception("Ambiguous input");
        if (Archives.IsSlave(plan.File)) Loader.Install(Path.Combine("media",Loader.Package),root);
        if (args.Contains("--shared")) settings=settings with { ShareWithDisks=true };
        var s = new Session(root,settings,plan.File,plan.Boot,plan.Model,[],firmware,plan.Disks,plan.DiskTool);
        Console.WriteLine($"{plan.Model} {s.Title}, {plan.Disks.Count} disks, {s.Config}");
        foreach (var a in new[]{"-logfile","-logflush","-nocrashdump"}) s.Start.ArgumentList.Add(a);
        using var child=Process.Start(s.Start)!;
        var clock=Stopwatch.StartNew();
        string last="";
        bool visible=false,crop=false,bar=false;
        try
        {
            while (clock.Elapsed.TotalSeconds<int.Parse(args[index+3]) && !child.WaitForExit(200))
            {
                child.Refresh();
                var hwnd=child.MainWindowHandle;
                if(hwnd==0) continue;
                GetClientRect(hwnd,out var rect);
                string desc=$"{child.MainWindowTitle}, {rect.Right}x{rect.Bottom}";
                nint barHandle=GetMenu(hwnd);
                for(uint i=0;i<Math.Min(31,GetMenuItemCount(barHandle));++i)
                {
                    var label=new StringBuilder(160);
                    GetMenuString(barHandle,i,label,160,0x400);
                    desc += " | "+label;
                }
                EnumChildWindows(hwnd,(win,_)=>{
                    if(!IsWindowVisible(win))return true;
                    var name=new StringBuilder(160);GetClassName(win,name,160);
                    GetClientRect(win,out var inner);
                    desc+=$" / {name} {inner.Right}x{inner.Bottom}";
                    if(name.ToString()=="AmigaPowah"){
                        visible=true;
                        if(inner.Right>rect.Right && inner.Bottom>rect.Bottom && child.MainWindowTitle.Contains("WSA Client")) crop=true;
                    }
                    if(name.ToString().Contains("statusbar",StringComparison.OrdinalIgnoreCase))bar=true;
                    return true;
                },0);
                if(last!=desc) {Console.WriteLine($"{clock.Elapsed.TotalSeconds:0.0}s {desc}");last=desc;}
                if (crop && args.Contains("--expect-crop")) break;
            }
        }
        finally
        {
            if(!child.HasExited){child.CloseMainWindow();if(!child.WaitForExit(2400))child.Kill();}
            child.WaitForExit();
        }
        var log=Path.Combine(s.Root,"winuaelog.txt");
        bool halted=File.Exists(log) && File.ReadLines(log).Any(line=>line.Contains("CPU halted:"));
        Console.WriteLine($"Exit {child.ExitCode}, display {visible}, status bar {bar}, test crop {crop}, CPU halt {halted}");
        return child.ExitCode==0 && visible && !bar && !halted && (crop || !args.Contains("--expect-crop")) ? 0 : 1;
    }
}
