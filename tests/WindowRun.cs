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
    [DllImport("user32.dll")] static extern int MapWindowPoints(nint from,nint to,ref Rect rect,uint count);
    [DllImport("user32.dll")] static extern int GetWindowRgn(nint win,nint region);
    [DllImport("gdi32.dll")] static extern nint CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("gdi32.dll")] static extern int GetRgnBox(nint region,out Rect rect);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint handle);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint win);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint win);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint win,out uint process);
    [DllImport("user32.dll",SetLastError=true)] static extern bool PostMessageW(nint win,uint message,nuint command,nint data);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint win,uint attribute,out Rect rect,int size);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint win);
    [DllImport("user32.dll")] static extern nint GetMenu(nint win);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetMenuString(nint menu,uint index,StringBuilder text,int n,uint mode);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern nint FindWindowExW(nint parent,nint after,string className,string? title);
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd,uint command);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetWindowTextW(nint hwnd,StringBuilder text,int length);
    [DllImport("user32.dll",SetLastError=true,ExactSpelling=true)]
    static extern nint SendMessageTimeoutW(nint hwnd,uint message,nuint w,nint l,uint flags,uint timeout,out nuint result);

    static bool OwnedPopup(Process child,nint hwnd,nint button)
    {
        const uint GW_OWNER=4;
        return button!=0 && IsWindowVisible(button) && GetWindow(button,GW_OWNER)==hwnd &&
            GetWindowThreadProcessId(button,out uint pid)!=0 && pid==child.Id &&
            GetWindowThreadProcessId(hwnd,out uint owner)!=0 && owner==pid;
    }

    static nint CaptionButton(Process child,nint hwnd,Rect outer,int scale,out string report)
    {
        const uint DWMWA_CAPTION_BUTTON_BOUNDS=5;
        report="no visible owned scale button";
        nint button=0;
        // The button is an owned top-level popup, outside the render subtree.
        for (int i=0;i<128;i++)
        {
            button=FindWindowExW(0,button,"WSA.ScaleButton",null);
            if (button==0) break;
            if (!OwnedPopup(child,hwnd,button) || !GetWindowRect(button,out var box)) continue;
            var label=new StringBuilder(32);
            GetWindowTextW(button,label,label.Capacity);
            report=$"button '{label}' at ({box.Left},{box.Top}) {box.Right-box.Left}x{box.Bottom-box.Top}";
            if (DwmGetWindowAttribute(hwnd,DWMWA_CAPTION_BUTTON_BOUNDS,out var buttons,Marshal.SizeOf<Rect>())!=0)
                return 0;
            // DWM reports caption buttons in window coordinates. Compare in
            // screen pixels, excluding the client, menu and native buttons.
            var origin=new Rect();
            MapWindowPoints(hwnd,0,ref origin,1);
            int height=buttons.Bottom-buttons.Top;
            int gap=outer.Left+buttons.Left-box.Right;
            int center=outer.Top+(buttons.Top+buttons.Bottom)/2;
            report+=$", caption gap {gap}, center {center}";
            if (label.ToString()=="\u00d7"+scale.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
                buttons.Right>buttons.Left && height>0 && box.Right>box.Left && box.Bottom>box.Top &&
                box.Left>=outer.Left && box.Top>=outer.Top && box.Bottom<=origin.Top &&
                gap>=0 && gap<=height/2 && Math.Abs((box.Top+box.Bottom)/2-center)<=height/3)
                return button;
            return 0;
        }
        return 0;
    }

    static void ClickScaleButton(Process child,nint hwnd,nint button)
    {
        const uint BM_CLICK=0x00f5, SMTO_ABORTIFHUNG=2;
        if (!OwnedPopup(child,hwnd,button))
            throw new InvalidOperationException("The emulator no longer owns its scale button.");
        if (SendMessageTimeoutW(button,BM_CLICK,0,0,SMTO_ABORTIFHUNG,2000,out _)==0)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    static bool DrivePanel(Process child,nint hwnd,nint render,out string status)
    {
        status="";
        nint panel=0;
        for (int i=0;i<128;i++)
        {
            panel=FindWindowExW(0,panel,"WSA.DriveLEDs",null);
            if (panel==0) break;
            if (!OwnedPopup(child,hwnd,panel) || !GetWindowRect(panel,out var box)) continue;
            var title=new StringBuilder(128);
            GetWindowTextW(panel,title,title.Capacity);
            status=title.ToString();
            GetClientRect(hwnd,out var area);
            MapWindowPoints(hwnd,0,ref area,2);
            if (ClipRegion(render,out var mask)>1)
            {
                MapWindowPoints(render,0,ref mask,2);
                area=mask;
            }
            return (status.Contains("DF0") || status.Contains("HD")) &&
                box.Left>=area.Left && box.Top>=area.Top && box.Right<=area.Right &&
                box.Bottom<=area.Bottom && box.Bottom>box.Top && box.Right>box.Left;
        }
        return false;
    }

    static void SystemCommand(Process child,nint hwnd,nuint command)
    {
        const uint WM_SYSCOMMAND=0x0112;
        if (hwnd==0 || GetWindowThreadProcessId(hwnd,out uint owner)==0 || owner!=child.Id)
            throw new InvalidOperationException("The emulator no longer owns its main window.");
        if (!PostMessageW(hwnd,WM_SYSCOMMAND,command,0))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    static void Mouse(Process child,nint parent,nint render,int x,int y,uint message,bool quiet=false)
    {
        if (render==0 || GetWindowThreadProcessId(render,out uint owner)==0 || owner!=child.Id)
            throw new InvalidOperationException("The emulator no longer owns its display.");
        var p=new Rect{Left=x,Top=y};
        MapWindowPoints(parent,render,ref p,1);
        if (!quiet) Console.WriteLine($"Mouse {message:X} at {p.Left},{p.Top}");
        if (!PostMessageW(render,message,message==0x201 ? 1u : 0u,(p.Top<<16)|(p.Left&65535)))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    static string ReadPreference(string path)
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

    static int ClipRegion(nint render,out Rect clip)
    {
        clip=default;
        nint region=CreateRectRgn(0,0,0,0);
        if (region==0) throw new InvalidOperationException("Cannot allocate a clip region.");
        try
        {
            int kind=GetWindowRgn(render,region);
            return kind==0 ? 0 : GetRgnBox(region,out clip);
        }
        finally { DeleteObject(region); }
    }

    static bool Near(int actual,int expected) => Math.Abs(actual-expected)<=2;
    static bool SameBounds(Rect a,Rect b) => a.Left==b.Left && a.Top==b.Top &&
        a.Right==b.Right && a.Bottom==b.Bottom;

    static void AltEnter(Process child,nint hwnd,bool repeated=false)
    {
        const uint WM_SYSKEYDOWN=0x104, WM_SYSKEYUP=0x105;
        const int enter=1 | (0x1c<<16) | (1<<29); // One Return with Alt held
        if (hwnd==0 || GetWindowThreadProcessId(hwnd,out uint owner)==0 || owner!=child.Id)
            throw new InvalidOperationException("The emulator no longer owns its main window.");
        if (!PostMessageW(hwnd,WM_SYSKEYDOWN,13,enter | (repeated ? 1<<30 : 0)) ||
            !PostMessageW(hwnd,WM_SYSKEYUP,13,enter | (1<<30) | (1<<31)))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    static bool MaximizedCrop(nint hwnd,Rect client,Rect outer,Rect surface,
        int width,int height,out string report)
    {
        // The visible menu, caption and borders consume part of the work area.
        // The client must be exactly the scaled image, without letterboxing.
        var work=Screen.FromHandle(hwnd).WorkingArea;
        int fw=outer.Right-outer.Left, fh=outer.Bottom-outer.Top;
        int availableW=work.Width-(fw-client.Right), availableH=work.Height-(fh-client.Bottom);
        int k=Math.Min(21,Math.Min(availableW/width,availableH/height));
        report=$"maximize target {k}x, frame {fw}x{fh}, available {availableW}x{availableH}";
        return IsZoomed(hwnd) && k>=1 && client.Right==width*k && client.Bottom==height*k &&
            outer.Left>=work.Left && outer.Top>=work.Top && outer.Right<=work.Right && outer.Bottom<=work.Bottom &&
            Near(outer.Left,work.Left+(work.Width-fw)/2) && Near(outer.Top,work.Top+(work.Height-fh)/2) &&
            surface.Right-surface.Left==376*k && surface.Bottom-surface.Top==288*k &&
            surface.Left<=0 && surface.Top<=0 && surface.Right>=client.Right && surface.Bottom>=client.Bottom;
    }

    static bool FullscreenCrop(nint hwnd,Rect client,Rect outer,Rect surface,Rect clip,
        int width,int height,out string report)
    {
        // GetWindowRgn returns coordinates relative to the render window, which
        // may be substantially larger than its parent and have a negative origin.
        int k=Math.Min(21,Math.Min(client.Right/width,client.Bottom/height));
        int w=clip.Right-clip.Left,h=clip.Bottom-clip.Top;
        int x=surface.Left+clip.Left,y=surface.Top+clip.Top;
        report=$"target {k}x, region {w}x{h} at ({x},{y})";
        var screen=Screen.FromHandle(hwnd).Bounds;
        return !IsZoomed(hwnd) && GetMenu(hwnd)==0 && k>=1 &&
            outer.Left==screen.Left && outer.Top==screen.Top && outer.Right==screen.Right && outer.Bottom==screen.Bottom &&
            client.Right==screen.Width && client.Bottom==screen.Height &&
            surface.Right-surface.Left==376*k && surface.Bottom-surface.Top==288*k &&
            clip.Left>=0 && clip.Top>=0 && clip.Right<=surface.Right-surface.Left &&
            clip.Bottom<=surface.Bottom-surface.Top && w==width*k && h==height*k &&
            x>=0 && y>=0 && x+w<=client.Right && y+h<=client.Bottom &&
            Near(x,(client.Right-w)/2) && Near(y,(client.Bottom-h)/2);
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
        var s = new Session(root,settings,plan.File,plan.Boot,plan.Model,[],firmware,plan.Disks,plan.DiskTool,
            launchPath:args[index+1]);
        bool testScale=args.Contains("--test-scale"), testMax=args.Contains("--test-maximize");
        bool testButton=args.Contains("--test-button"), wrapped=false;
        int targetScale=2, buttonLimit=0, buttonSamples=0;
        bool hip=args.Contains("--test-hip");
        int hipStep=0;
        bool requester=false;
        if (hip) s.Start.Environment["WSA_SCALE_MODE"]="5";
        bool northSouth=args.Contains("--test-north-south"), trainer=args.Contains("--test-wonderboy");
        bool testMouse=northSouth || trainer;
        bool testOptions=args.Contains("--test-options");
        int optionStep=0;
        s.Start.Environment.TryGetValue("WSA_OPTIONS_PATH",out var savedOptions);
        string optionPath=savedOptions ?? "";
        bool optionsPassed=false;
        bool restored=s.Start.Environment["WSA_OPTIONS"]=="0-111";
        if (testOptions && (!Path.IsPathFullyQualified(optionPath) ||
            (!restored && s.Start.Environment["WSA_OPTIONS"]!="-----") ||
            !File.ReadAllLines(s.Config).Contains(restored ? "floppy_speed=100" : "floppy_speed=0")))
            throw new InvalidOperationException("Run the options test twice with a fresh --reuse ID and default timing.");
        GameMouse? mouse=null;
        int mouseScale=2, scaleArg=Array.IndexOf(args,"--mouse-scale");
        if (scaleArg>=0 && (!testMouse || scaleArg+1>=args.Length ||
            !int.TryParse(args[scaleArg+1],out mouseScale) || mouseScale is <1 or >21))
            throw new ArgumentException("Use --mouse-scale 1 through 21 with --test-north-south or --test-wonderboy.");
        if ((testMax && testScale) || (testButton && (testScale || testMax || hip)) ||
            (testMouse && (testScale || testMax || testButton || hip)) || (northSouth && trainer) ||
            (testOptions && (testMouse || testScale || testMax || testButton || hip)))
            throw new ArgumentException("Run each window interaction test separately.");
        if (testMouse)
        {
            s.Start.ArgumentList.Add("-winmouselog");
            s.Start.Environment["WSA_SCALE_MODE"]=mouseScale.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else if (testScale || testMax || testButton || args.Contains("--expect-crop") || args.Contains("--expect-disk"))
            s.Start.Environment["WSA_SCALE_MODE"]="2";
        s.Start.Environment.TryGetValue("WSA_SCALE_PATH",out var savedScale);
        string scalePath=savedScale ?? "";
        if ((testScale || testMax || testButton) && !Path.IsPathFullyQualified(scalePath))
            throw new InvalidOperationException("Scale test requires an absolute WSA_SCALE_PATH.");
        int scaleStep=0, fitSamples=0, previousFactor=0;
        int maxStep=0, stable=0, originalMenuCount=0;
        Rect original=default, originalSurface=default;
        (bool,DateTime,string) Persistence() =>
            (File.Exists(scalePath),File.GetLastWriteTimeUtc(scalePath),ReadPreference(scalePath));
        var initialPreference=testMax ? Persistence() : default;
        bool untouched=true;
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
                nint render=0;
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
                        render=win;
                        visible=true;
                        croppedRender=inner.Right>rect.Right && inner.Bottom>rect.Bottom && child.MainWindowTitle=="WSA Client";
                        if(inner.Right>rect.Right && inner.Bottom>rect.Bottom && rect.Right==252 && rect.Bottom==194 && child.MainWindowTitle=="WSA Client") crop=true;
                    }
                    if(name.ToString().Contains("statusbar",StringComparison.OrdinalIgnoreCase))bar=true;
                    return true;
                },0);
                if (testOptions)
                {
                    if (render==0) continue;
                    bool leds=DrivePanel(child,hwnd,render,out var status);
                    string saved=ReadPreference(optionPath);
                    desc+=$" / options {saved} / LEDs {status}";
                    if (last!=desc) { Console.WriteLine(desc); last=desc; }
                    if (!restored)
                    {
                        if (optionStep==0 && !leds) SystemCommand(child,hwnd,0xb060);
                        else if (optionStep==1 && saved=="0----") SystemCommand(child,hwnd,0xb0e0);
                        else if (optionStep==2 && saved=="0---1") SystemCommand(child,hwnd,0xb0d0);
                        else if (optionStep==3 && saved=="0--11") SystemCommand(child,hwnd,0xb0c0);
                        else if (optionStep==4 && saved=="0-111" && leds) {optionsPassed=true; break;}
                        else continue;
                    }
                    else
                    {
                        if (optionStep==0 && leds) AltEnter(child,hwnd);
                        else if (optionStep==1 && ClipRegion(render,out _)>1 && leds) AltEnter(child,hwnd);
                        else if (optionStep==2 && ClipRegion(render,out _)==0 && leds) SystemCommand(child,hwnd,0xb0e0);
                        else if (optionStep==3 && saved=="0-110") SystemCommand(child,hwnd,0xb0c0);
                        else if (optionStep==4 && saved=="0-010" && !leds && status=="") {optionsPassed=true; break;}
                        else continue;
                    }
                    ++optionStep;
                    continue;
                }
                if (testButton)
                {
                    if (render==0 || !GetWindowRect(hwnd,out var frame) || !GetClientRect(render,out var raster))
                    { buttonSamples=0; continue; }
                    var work=Screen.FromHandle(hwnd).WorkingArea;
                    int availableW=work.Width-(frame.Right-frame.Left-rect.Right);
                    int availableH=work.Height-(frame.Bottom-frame.Top-rect.Bottom);
                    int limit=Math.Min(21,Math.Min(availableW/320,availableH/200));
                    var button=CaptionButton(child,hwnd,frame,targetScale,out var report);
                    string saved=ReadPreference(scalePath);
                    desc+=$" / {report}, expected {targetScale}x, maximum {limit}x, saved '{saved}'";
                    if (last!=desc) { Console.WriteLine($"{clock.Elapsed.TotalSeconds:0.0}s {desc}");last=desc; }
                    // At very high DPI the Windows buttons alone can fill a
                    // 320-pixel caption. The 1x wrap still has to persist.
                    bool compact=targetScale==1 && button==0 &&
                        DwmGetWindowAttribute(hwnd,5,out var controls,Marshal.SizeOf<Rect>())==0 &&
                        controls.Left-Math.Round(GetDpiForWindow(hwnd)/12.0)<20;
                    bool match=(button!=0 || compact) && limit>=2 && child.MainWindowTitle==s.Title &&
                        rect.Right==320*targetScale && rect.Bottom==200*targetScale &&
                        raster.Right==376*targetScale && raster.Bottom==288*targetScale && WithinWorkArea(hwnd) &&
                        (buttonLimit==0 || (buttonLimit==limit &&
                            saved==targetScale.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    buttonSamples=match ? buttonSamples+1 : 0;
                    if (buttonSamples<2) continue;
                    buttonSamples=0;
                    if (buttonLimit==0) { buttonLimit=limit; disk=true; }
                    if (targetScale==1) { wrapped=true; break; }
                    ClickScaleButton(child,hwnd,button);
                    targetScale=targetScale==buttonLimit ? 1 : targetScale+1;
                    continue;
                }
                if (testMax)
                {
                    untouched &= initialPreference==Persistence();
                    if (render==0 || GetWindowThreadProcessId(render,out uint owner)==0 ||
                        owner!=child.Id || !GetWindowRect(hwnd,out var outer) || !GetWindowRect(render,out var surface))
                    { stable=0; continue; }
                    MapWindowPoints(0,hwnd,ref surface,2);
                    int kind=ClipRegion(render,out var clip);
                    int w=plan.Boot ? 320 : 126, h=plan.Boot ? 200 : 97;
                    bool normal=!IsZoomed(hwnd) && kind==0 && rect.Right==w*2 && rect.Bottom==h*2 &&
                        surface.Right-surface.Left==752 && surface.Bottom-surface.Top==576 &&
                        surface.Left<=0 && surface.Top<=0 && surface.Right>=rect.Right && surface.Bottom>=rect.Bottom &&
                        child.MainWindowTitle==(plan.Boot ? s.Title : "WSA Client");
                    bool zoom=MaximizedCrop(hwnd,rect,outer,surface,w,h,out var zoomReport);
                    bool fullscreen=FullscreenCrop(hwnd,rect,outer,surface,clip,w,h,out var fullReport);
                    int menuCount=barHandle==0 ? 0 : GetMenuItemCount(barHandle);
                    string report=maxStep is 3 or 4 ? fullReport : zoomReport;
                    desc+=$" / zoom {IsZoomed(hwnd)}, clip {kind}, {report}, frame ({outer.Left},{outer.Top})";
                    if (last!=desc) { Console.WriteLine($"{clock.Elapsed.TotalSeconds:0.0}s {desc}");last=desc; }
                    bool matches=maxStep switch
                    {
                        0 => normal,
                        1 => kind==0 && zoom && menuCount==originalMenuCount,
                        3 or 4 => kind==2 && fullscreen, // SIMPLEREGION only for borderless Alt+Enter
                        _ => normal && menuCount==originalMenuCount &&
                            SameBounds(original,outer) && SameBounds(originalSurface,surface)
                    };
                    stable=matches ? stable+1 : 0;
                    if (stable<3) continue;
                    stable=0;
                    if (maxStep==0)
                    {
                        original=outer;
                        originalSurface=surface;
                        originalMenuCount=menuCount;
                        disk=plan.Boot;
                        Console.WriteLine("2x crop confirmed, requesting maximize");
                        SystemCommand(child,hwnd,0xf030); // SC_MAXIMIZE
                    }
                    else if (maxStep==1)
                    {
                        Console.WriteLine("Centered maximum integer frame confirmed, requesting restore");
                        SystemCommand(child,hwnd,0xf120); // SC_RESTORE
                    }
                    else if (maxStep==2)
                    {
                        Console.WriteLine("Original window restored, requesting borderless Alt+Enter");
                        AltEnter(child,hwnd);
                    }
                    else if (maxStep==3)
                    {
                        Console.WriteLine("Centered fullscreen region confirmed, checking ignored key repeat");
                        AltEnter(child,hwnd,repeated:true);
                    }
                    else if (maxStep==4)
                    {
                        Console.WriteLine("Fullscreen unchanged after repeat, requesting Alt+Enter restore");
                        AltEnter(child,hwnd);
                    }
                    if (++maxStep==6) break;
                    continue;
                }
                if(last!=desc) {Console.WriteLine($"{clock.Elapsed.TotalSeconds:0.0}s {desc}");last=desc;}
                if (testMouse)
                {
                    if (render==0 || rect.Bottom!=(trainer ? 250 : 200)*mouseScale) continue;
                    mouse??=new GameMouse(child,s.Root,trainer);
                    var origin=new Rect();
                    MapWindowPoints(hwnd,render,ref origin,1);
                    if (mouse.Tick(origin.Left,origin.Top,mouseScale,
                        (x,y)=>Mouse(child,hwnd,render,x,y,0x200,quiet:true))) break;
                    continue;
                }
                if (hip)
                {
                    // HiP 2.45 at 5x. Eject should leave the player active.
                    // The launcher used to send the click to the console behind it.
                    bool player=rect.Right==640 && rect.Bottom==635 && child.MainWindowTitle=="00:00";
                    if (hipStep==0 && !player) continue;
                    if (hipStep is >=8 and <14 && !player) break;
                    switch (++hipStep)
                    {
                        case 4: Mouse(child,hwnd,render,563,172,0x200);break;
                        case 6: Mouse(child,hwnd,render,563,172,0x201);break;
                        case 7: Mouse(child,hwnd,render,563,172,0x202);break;
                        case 12: Mouse(child,hwnd,render,285,243,0x200);break;
                        case 14: Mouse(child,hwnd,render,285,243,0x201);break;
                        case 15: Mouse(child,hwnd,render,285,243,0x202);break;
                    }
                    if (hipStep>15 && child.MainWindowTitle=="Select files & dirs to add" &&
                        rect.Right>640 && rect.Bottom>635 && rect.Right<1600 && rect.Bottom<1280)
                    {
                        requester=true;
                        break;
                    }
                }
                if (testScale)
                {
                    // The fixture's 252 x 194 client at 2x represents 126 x 97 Amiga pixels.
                    bool AtScale(int k) => croppedRender && k>=1 &&
                        Math.Abs(rect.Right-126*k)<=2 && Math.Abs(rect.Bottom-97*k)<=2;
                    if (scaleStep==0 && crop && AtScale(2))
                    {
                        Console.WriteLine("2x crop confirmed, requesting 3x");
                        SystemCommand(child,hwnd,0xb130);
                        scaleStep=1;
                    }
                    else if (scaleStep==1 && AtScale(3) && ReadPreference(scalePath)=="3")
                    {
                        Console.WriteLine("3x crop and persistence confirmed, requesting Fit");
                        SystemCommand(child,hwnd,0xb080);
                        scaleStep=2;
                    }
                    else if (scaleStep==2)
                    {
                        int k=(rect.Right+63)/126;
                        bool fit=ReadPreference(scalePath)=="fit" && AtScale(k) && WithinWorkArea(hwnd);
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
            mouse?.Dispose();
            if(!child.HasExited){child.CloseMainWindow();if(!child.WaitForExit(2400))child.Kill();}
            child.WaitForExit();
        }
        s.Checkpoint?.Complete(child.ExitCode == 0);
        var log=Path.Combine(s.Root,"winuaelog.txt");
        bool Logged(string text) => File.Exists(log) && File.ReadLines(log).Any(line=>line.Contains(text));
        bool halted=Logged("CPU halted:");
        if (testOptions && (!optionsPassed || !Logged("WSA drive sounds: A500 samples ready") ||
            (restored && !Logged("WSA drive sounds: off"))))
        {
            Console.Error.WriteLine($"Drive options check failed at step {optionStep}. See {log}");
            return 1;
        }
        if (testMouse && mouse?.Passed!=true)
        {
            Console.Error.WriteLine($"Guest mouse motion not verified for {s.Title}, last window {last}");
            return 1;
        }
        if (testButton)
        {
            if (!wrapped || ReadPreference(scalePath)!="1")
            {
                Console.Error.WriteLine($"Scale button failed at {targetScale}x, last window {last}");
                return 1;
            }
            Console.WriteLine($"Scale button cycled from 2x through {buttonLimit}x and persisted the wrap to 1x.");
        }
        if (hip && !requester)
        {
            Console.Error.WriteLine($"HippoPlayer click test stopped at step {hipStep}, last window {last}");
            return 1;
        }
        if (testMax)
        {
            untouched &= initialPreference==Persistence();
            if (maxStep!=6 || !untouched)
            {
                Console.Error.WriteLine($"Maximize step {maxStep}, scale untouched {untouched}, last window {last}");
                return 1;
            }
            Console.WriteLine("Original crop, window size and screen position restored, scale preference unchanged");
        }
        if (testScale && scaleStep!=3)
        {
            Console.Error.WriteLine($"Scale step {scaleStep} incomplete, saved mode '{ReadPreference(scalePath)}', last window {last}");
            return 1;
        }
        if (expectDisk && (!disk || !Logged("WSA reveal: frame") || !Logged("WSA turbo floppy DMA: DF0") ||
            !Logged("WSA boot warp finished on floppy DMA"))) return 1;
        if (args.Contains("--expect-restore") && (!Logged("WSA CPU restored") || Logged("WSA boot watchdog"))) return 1;
        Console.WriteLine($"Exit {child.ExitCode}, display {visible}, status bar {bar}, test crop {crop}, CPU halt {halted}");
        return child.ExitCode==0 && visible && !bar && !halted && (crop || !args.Contains("--expect-crop")) ? 0 : 1;
    }
}
