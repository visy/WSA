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
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint win,out Rect rect);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint win);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint win,out uint process);
    [DllImport("user32.dll",SetLastError=true)] static extern bool PostMessageW(nint win,uint message,nuint command,nint data);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint win,uint attribute,out Rect rect,int size);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint win);
    [DllImport("user32.dll")] static extern nint GetMenu(nint win);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetMenuString(nint menu,uint index,StringBuilder text,int n,uint mode);

    static void ScaleCommand(Process child,nint hwnd,nuint command)
    {
        const uint WM_SYSCOMMAND=0x0112;
        if (hwnd==0 || GetWindowThreadProcessId(hwnd,out uint owner)==0 || owner!=child.Id)
            throw new InvalidOperationException("The emulator no longer owns its main window.");
        if (!PostMessageW(hwnd,WM_SYSCOMMAND,command,0))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    static string ReadScale(string path)
    {
        try { return File.ReadAllText(path).Trim(); }
        catch (IOException) { return ""; } // Not written yet, or in the middle of replacement.
    }

    static bool WithinWorkArea(nint hwnd)
    {
        // GetWindowRect can include invisible resize borders outside the work area.
        const uint DWMWA_EXTENDED_FRAME_BOUNDS=9;
        if (IsZoomed(hwnd) || (DwmGetWindowAttribute(hwnd,DWMWA_EXTENDED_FRAME_BOUNDS,
            out var bounds,Marshal.SizeOf<Rect>())!=0 && !GetWindowRect(hwnd,out bounds))) return false;
        var area=Screen.FromHandle(hwnd).WorkingArea;
        return bounds.Left>=area.Left-2 && bounds.Top>=area.Top-2 &&
            bounds.Right<=area.Right+2 && bounds.Bottom<=area.Bottom+2;
    }

    public static int Run(string root,Settings settings,string firmware,string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if(args.Contains("--engine")) settings=settings with { Engine=Path.GetFullPath(args[Array.IndexOf(args,"--engine")+1]) };
        var index=Array.IndexOf(args,"--window");
        var plan=Archives.Resolve(Path.GetFullPath(args[index+1]),args[index+2],root);
        if (plan.Browse) throw new Exception("Ambiguous input");
        if (Archives.IsSlave(plan.File)) Loader.Install(Path.Combine("media",Loader.Package),root);
        if (args.Contains("--shared")) settings=settings with { ShareWithDisks=true };
        if (args.Contains("--original")) settings=settings with { TurboFloppy=false };
        if (args.Contains("--cold")) settings=settings with { QuickBoot=false };
        var s = new Session(root,settings,plan.File,plan.Boot,plan.Model,[],firmware,plan.Disks,plan.DiskTool);
        bool testScale=args.Contains("--test-scale");
        if (testScale || args.Contains("--expect-crop") || args.Contains("--expect-disk"))
            s.Start.Environment["WSA_SCALE_MODE"]="2";
        s.Start.Environment.TryGetValue("WSA_SCALE_PATH",out var savedScale);
        string scalePath=savedScale ?? "";
        if (testScale && !Path.IsPathFullyQualified(scalePath))
            throw new InvalidOperationException("Scale test requires an absolute WSA_SCALE_PATH.");
        int scaleStep=0, fitSamples=0, previousFactor=0;
        Console.WriteLine($"{plan.Model} {s.Title}, {plan.Disks.Count} disks, {s.Config}");
        foreach (var a in new[]{"-logfile","-logflush","-nocrashdump"}) s.Start.ArgumentList.Add(a);
        Console.WriteLine("Boot mode " + (s.Checkpoint?.Restoring == true ? "restore" : s.Checkpoint != null ? "capture" : "normal"));
        using var child=Process.Start(s.Start)!;
        var clock=Stopwatch.StartNew();
        string last="";
        bool visible=false,crop=false,bar=false;
        bool expectDisk=args.Contains("--expect-disk"), disk=false;
        try
        {
            while (clock.Elapsed.TotalSeconds<int.Parse(args[index+3]) && !child.WaitForExit(200))
            {
                child.Refresh();
                var hwnd=child.MainWindowHandle;
                if(hwnd==0) continue;
                GetClientRect(hwnd,out var rect);
                string desc=$"{child.MainWindowTitle}, {rect.Right}x{rect.Bottom}";
                bool croppedRender=false;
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
                        croppedRender=inner.Right>rect.Right && inner.Bottom>rect.Bottom && child.MainWindowTitle=="WSA Client";
                        if(inner.Right>rect.Right && inner.Bottom>rect.Bottom && rect.Right==252 && rect.Bottom==194 && child.MainWindowTitle=="WSA Client") crop=true;
                    }
                    if(name.ToString().Contains("statusbar",StringComparison.OrdinalIgnoreCase))bar=true;
                    return true;
                },0);
                if(last!=desc) {Console.WriteLine($"{clock.Elapsed.TotalSeconds:0.0}s {desc}");last=desc;}
                if (testScale)
                {
                    // The fixture's 252 x 194 client at 2x represents 126 x 97 Amiga pixels.
                    bool AtScale(int k) => croppedRender && k>=1 &&
                        Math.Abs(rect.Right-126*k)<=2 && Math.Abs(rect.Bottom-97*k)<=2;
                    if (scaleStep==0 && crop && AtScale(2))
                    {
                        Console.WriteLine("2x crop confirmed, requesting 3x");
                        ScaleCommand(child,hwnd,0xb130);
                        scaleStep=1;
                    }
                    else if (scaleStep==1 && AtScale(3) && ReadScale(scalePath)=="3")
                    {
                        Console.WriteLine("3x crop and persistence confirmed, requesting Fit");
                        ScaleCommand(child,hwnd,0xb080);
                        scaleStep=2;
                    }
                    else if (scaleStep==2)
                    {
                        int k=(rect.Right+63)/126;
                        bool fit=ReadScale(scalePath)=="fit" && AtScale(k) && WithinWorkArea(hwnd);
                        fitSamples=fit ? (previousFactor==k ? fitSamples+1 : 1) : 0;
                        previousFactor=k;
                        if (fitSamples>=3)
                        {
                            Console.WriteLine($"Fit persisted, stable {k}x crop within monitor work area");
                            scaleStep=3;
                            break;
                        }
                    }
                    continue;
                }
                if (expectDisk && visible && rect.Right==640 && rect.Bottom==400 && child.MainWindowTitle==s.Title)
                {
                    disk=true;
                    break;
                }
                if (crop && args.Contains("--expect-crop")) break;
            }
        }
        finally
        {
            if(!child.HasExited){child.CloseMainWindow();if(!child.WaitForExit(2400))child.Kill();}
            child.WaitForExit();
        }
        s.Checkpoint?.Complete(child.ExitCode == 0);
        var log=Path.Combine(s.Root,"winuaelog.txt");
        bool Logged(string text) => File.Exists(log) && File.ReadLines(log).Any(line=>line.Contains(text));
        bool halted=Logged("CPU halted:");
        if (testScale && scaleStep!=3)
        {
            Console.Error.WriteLine($"Scale step {scaleStep} incomplete, saved mode '{ReadScale(scalePath)}', last window {last}");
            return 1;
        }
        if (expectDisk && (!disk || !Logged("WSA reveal: frame") || !Logged("WSA turbo floppy DMA: DF0") ||
            !Logged("WSA boot warp finished on floppy DMA"))) return 1;
        if (args.Contains("--expect-restore") && (!Logged("WSA CPU restored") || Logged("WSA boot watchdog"))) return 1;
        Console.WriteLine($"Exit {child.ExitCode}, display {visible}, status bar {bar}, test crop {crop}, CPU halt {halted}");
        return child.ExitCode==0 && visible && !bar && !halted && (crop || !args.Contains("--expect-crop")) ? 0 : 1;
    }
}
