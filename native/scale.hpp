// Windowed scale policy. All dimensions below are physical monitor pixels.
#pragma once
#include <string>

namespace wsa_scale {
constexpr int width = 376, height = 288, dpiMode = 0, fitMode = -1;
constexpr int limit = 8192 / width; // WinUAE's maximum render target
static int preference() {
    wchar_t text[8]{};
    DWORD n=GetEnvironmentVariableW(L"WSA_SCALE_MODE",text,8);
    if (n==3 && !wcscmp(text,L"fit")) return fitMode;
    if ((n==1 || n==2) && *text>=L'1' && *text<=L'9') {
        int value=*text-L'0';
        if (n==1) return value;
        if (text[1]>=L'0' && text[1]<=L'9') {
            value=value*10+text[1]-L'0';
            if (value<=limit) return value;
        }
    }
    return dpiMode;
}
static int mode = preference();
static ULONGLONG settling;
static HMONITOR target;
static bool reposition;
constexpr const wchar_t* screenProp=L"WSA.Borderless";
inline bool borderless(HWND window) { return GetPropW(window,screenProp)!=nullptr; }

static void remember() {
    wchar_t path[1024];
    DWORD n=GetEnvironmentVariableW(L"WSA_SCALE_PATH",path,1024);
    if (!n || n>=1024) return;
    std::wstring name(path);
    auto temporary = name + L"." + std::to_wstring(GetCurrentProcessId()) + L".tmp";
    HANDLE f=CreateFileW(temporary.c_str(),GENERIC_WRITE,0,nullptr,CREATE_NEW,
                         FILE_ATTRIBUTE_NORMAL,nullptr);
    if (f==INVALID_HANDLE_VALUE) return;
    std::string text=mode==fitMode ? "fit" : mode==dpiMode ? "dpi" : std::to_string(mode);
    DWORD written=0;
    bool ok=WriteFile(f,text.data(),static_cast<DWORD>(text.size()),&written,nullptr) &&
            written==text.size();
    CloseHandle(f);
    if (!ok || !MoveFileExW(temporary.c_str(),path,MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
        DeleteFileW(temporary.c_str());
    }
}

static int current() {
    auto& size = changed_prefs.gfx_monitor[0].gfx_size_win;
    const int factor = size.width / width;
    return factor >= 1 && factor <= limit && size.width == factor * width &&
        size.height == factor * height ? factor : 0;
}

static int factor(int policy, UINT dpi, int availableW, int availableH, int areaW, int areaH, int rendered) {
    if (policy>0) return policy;
    if (!dpi || dpi>960) dpi=96;
    // 2x at 100%, rounded up at fractional DPI. Fit measures the visible
    // Intuition client or raster, without counting the hidden overscan.
    int result=policy==fitMode ? limit : int((2*dpi+95)/96);
    if (rendered<1 || rendered>limit || areaW<1 || areaH<1) return 1;
    while (result>1 && (areaW*result>availableW*rendered || areaH*result>availableH*rendered))
        --result;
    return result;
}

static void resize(HWND window, int factor) {
    auto& size=changed_prefs.gfx_monitor[0].gfx_size_win;
    target=MonitorFromWindow(window,MONITOR_DEFAULTTONEAREST);
    settling=GetTickCount64()+400;
    reposition=true;
    size.width=factor*width;
    size.height=factor*height;
    set_config_changed();
}

static void choose(HWND window, int selection) {
    if (IsZoomed(window)) ShowWindow(window,SW_RESTORE);
    mode=selection;
    remember();
    settling=0;
    reposition=true;
    if (mode>0) resize(window,mode);
}

static bool monitor(HWND window, RECT& work) {
    MONITORINFO info{};
    info.cbSize=sizeof(info);
    auto display=target && GetTickCount64()<settling ? target :
        MonitorFromWindow(window,MONITOR_DEFAULTTONEAREST);
    if (!GetMonitorInfoW(display,&info)) return false;
    work=info.rcWork;
    return true;
}

inline bool adjust(HWND window, const RECT& surface, const RECT& outer, const RECT& view,
                   int areaW, int areaH) {
    if (GetTickCount64()<settling) return false;
    int actual=surface.right/width;
    if (actual<1 || actual>limit || actual*width!=surface.right || actual*height!=surface.bottom)
        return false;
    RECT work;
    if (!monitor(window,work)) return false;
    int availableW=work.right-work.left-(outer.right-outer.left-view.right);
    int availableH=work.bottom-work.top-(outer.bottom-outer.top-view.bottom);
    // Both temporary modes leave the remembered windowed scale alone.
    // Maximize must fit the frame and menu. Fullscreen uses the whole monitor.
    const bool screen=borderless(window);
    int desired=factor((screen || IsZoomed(window)) ? fitMode : mode,getdpiforwindow(window),
                       screen ? view.right : availableW,screen ? view.bottom : availableH,
                       areaW,areaH,actual);
    if (desired==actual || desired==current()) return false;
    resize(window,desired);
    return true;
}

// Use the last visible crop, not the overscan-sized swap chain. A fixed
// scale chosen on a larger monitor can exceed today's maximum.
inline void cycle(HWND window) {
    RECT view{},outer{},work{};
    int step=current();
    if (!step || !GetClientRect(window,&view) || !GetWindowRect(window,&outer) ||
        !monitor(window,work) || !view.right || !view.bottom || borderless(window)) return;
    int w=work.right-work.left-(outer.right-outer.left-view.right);
    int h=work.bottom-work.top-(outer.bottom-outer.top-view.bottom);
    int largest=factor(fitMode,96,w,h,view.right,view.bottom,step);
    choose(window,step>=largest ? 1 : step+1);
}

// Keep the entire caption and client in the work area on a resize, including
// monitors to the left of the primary and taskbars on the top or side.
inline POINT place(HWND window, const RECT& previous, int w, int h) {
    POINT pt{previous.left,previous.top};
    RECT work;
    if (monitor(window,work)) {
        if (pt.x+w>work.right) pt.x=work.right-w;
        if (pt.y+h>work.bottom) pt.y=work.bottom-h;
        if (pt.x<work.left) pt.x=work.left;
        if (pt.y<work.top) pt.y=work.top;
    }
    reposition=false;
    return pt;
}
}
