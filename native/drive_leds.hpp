// An owned layered popup stays above the DirectComposition surface without
// changing the guest raster, input coordinates or window dimensions.
#pragma once

namespace wsa_leds {
static constexpr wchar_t name[]=L"WSA.DriveLEDs";
static constexpr const wchar_t* labels[]={L"DF0",L"DF1",L"DF2",L"DF3",L"HD"};
enum class Lamp { absent, idle, motor, reading, writing };
struct Panel {
    Lamp lamps[5]{};
    int count{};
    bool operator==(const Panel&) const = default;
};
static HWND window;
static Panel displayed;

static Panel sample() {
    Panel result{};
    for (int i=0;i<4;i++) {
        const auto& d=gui_data.drives[i];
        if (d.drive_disabled) continue;
        // The floppy LED follows the physical motor, including spin-up.
        result.lamps[i]=d.drive_writing ? Lamp::writing : d.drive_motor ? Lamp::motor : Lamp::idle;
        ++result.count;
    }
    int hd=gui_data.hd;
    if (hd>=0) {
        result.lamps[4]=hd==2 ? Lamp::writing : hd ? Lamp::reading : Lamp::idle;
        ++result.count;
    }
    return result;
}

static void paint(HWND h,HDC dc) {
    RECT r{};
    if (!GetClientRect(h,&r) || !displayed.count) return;
    int height=r.bottom, cell=r.right/displayed.count;
    HBRUSH brush=(HBRUSH)GetStockObject(DC_BRUSH);
    SetDCBrushColor(dc,RGB(14,19,25));
    FillRect(dc,&r,brush);
    SetDCBrushColor(dc,RGB(82,93,104));
    FrameRect(dc,&r,brush);
    HFONT font=CreateFontW(-MulDiv(height,11,20),0,0,0,FW_SEMIBOLD,FALSE,FALSE,FALSE,
        DEFAULT_CHARSET,OUT_DEFAULT_PRECIS,CLIP_DEFAULT_PRECIS,ANTIALIASED_QUALITY,
        DEFAULT_PITCH,L"Segoe UI");
    auto oldFont=SelectObject(dc,font ? font : GetStockObject(DEFAULT_GUI_FONT));
    auto oldPen=SelectObject(dc,GetStockObject(NULL_PEN));
    auto oldBrush=SelectObject(dc,brush);
    SetBkMode(dc,TRANSPARENT);
    SetTextColor(dc,RGB(237,242,248));
    int x=0;
    for (int i=0;i<5;i++) {
        Lamp lamp=displayed.lamps[i];
        if (lamp==Lamp::absent) continue;
        SetDCBrushColor(dc,lamp==Lamp::writing ? RGB(255,136,68) : lamp==Lamp::reading ?
            RGB(84,193,255) : lamp==Lamp::motor ? RGB(86,239,139) : RGB(96,110,124));
        int size=MulDiv(height,8,20), left=x+height/4, top=(height-size)/2;
        Ellipse(dc,left,top,left+size,top+size);
        RECT label{x+height*4/5,0,x+cell-height/6,height};
        DrawTextW(dc,labels[i],-1,&label,DT_CENTER|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX);
        x+=cell;
    }
    SelectObject(dc,oldBrush);
    SelectObject(dc,oldPen);
    SelectObject(dc,oldFont);
    if (font) DeleteObject(font);
}

static LRESULT CALLBACK proc(HWND h,UINT message,WPARAM wp,LPARAM lp) {
    switch (message) {
    case WM_MOUSEACTIVATE: return MA_NOACTIVATE;
    case WM_NCHITTEST: return HTTRANSPARENT;
    case WM_PAINT: {
        PAINTSTRUCT ps{};
        HDC dc=BeginPaint(h,&ps);
        paint(h,dc);
        EndPaint(h,&ps);
        return 0;
    }
    case WM_NCDESTROY:
        window=nullptr;
        displayed={};
        break;
    }
    return DefWindowProcW(h,message,wp,lp);
}

static void poll(AmigaMonitor* mon,bool enabled) {
    HWND owner=mon->hMainWnd;
    if (window && (!enabled || quit_program || GetWindow(window,GW_OWNER)!=owner))
        DestroyWindow(window);
    if (!enabled || !owner || quit_program) return;
    RECT area{};
    Panel current=sample();
    static ULONGLONG next;
    auto now=GetTickCount64();
    if (window && current==displayed && now<next) return;
    next=now+25;
    if (!current.count || IsIconic(owner) || !IsWindowVisible(owner) || isfullscreen()!=0 ||
        !wsa_frame::visible(mon,area)) {
        if (window && IsWindowVisible(window)) ShowWindow(window,SW_HIDE);
        return;
    }
    // Restrict the panel to the actual picture, even on a small 1x client
    // at high Windows DPI or when the fullscreen picture is letterboxed.
    int size=MulDiv(20,getdpiforwindow(owner),96);
    int limit=(area.right-area.left)*10/(22*current.count+6);
    if (size>limit) size=limit;
    if (size<14 || area.bottom-area.top<size*2) {
        if (window && IsWindowVisible(window)) ShowWindow(window,SW_HIDE);
        return;
    }
    int margin=size/4, width=size*22/10*current.count;
    RECT rect{area.right-margin-width,area.bottom-margin-size,area.right-margin,area.bottom-margin};
    if (!window) {
        WNDCLASSW wc{};
        wc.lpfnWndProc=proc;
        wc.hInstance=GetModuleHandleW(nullptr);
        wc.lpszClassName=name;
        if (!RegisterClassW(&wc) && GetLastError()!=ERROR_CLASS_ALREADY_EXISTS) return;
        window=CreateWindowExW(WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW|WS_EX_TRANSPARENT|WS_EX_LAYERED,
            name,L"",WS_POPUP,rect.left,rect.top,width,size,owner,nullptr,wc.hInstance,nullptr);
        if (!window) return;
        if (!SetLayeredWindowAttributes(window,0,236,LWA_ALPHA)) {
            DestroyWindow(window);
            return;
        }
    }
    bool changed=!(current==displayed);
    if (changed) {
        displayed=current;
        std::wstring title;
        for (int i=0;i<5;i++) {
            Lamp lamp=current.lamps[i];
            if (lamp==Lamp::absent) continue;
            if (!title.empty()) title+=L"  ";
            title+=labels[i];
            title+=lamp==Lamp::writing ? L" write" : lamp==Lamp::reading ? L" read" :
                   lamp==Lamp::motor ? L" motor" : L" idle";
        }
        SetWindowTextW(window,title.c_str());
    }
    RECT old{};
    GetWindowRect(window,&old);
    if (!IsWindowVisible(window) || !EqualRect(&rect,&old)) {
        SetWindowPos(window,nullptr,rect.left,rect.top,width,size,
            SWP_NOZORDER|SWP_NOACTIVATE|SWP_SHOWWINDOW|SWP_NOOWNERZORDER);
        changed=true;
    }
    if (changed) InvalidateRect(window,nullptr,FALSE);
}
}
