// DWM owns the system caption. Painting into its non-client DC is transient.
// Keep the standard caption and snap layouts; position one non-activating
// owned button immediately to the left of the real minimize button.
#pragma once
#pragma comment(lib, "dwmapi.lib")

namespace wsa_button {
static HWND button;
static int displayed;
static bool hover, pressed;
static constexpr wchar_t name[]=L"WSA.ScaleButton";

static LRESULT CALLBACK proc(HWND h,UINT message,WPARAM wp,LPARAM lp) {
    switch (message) {
    case WM_MOUSEACTIVATE:
        return MA_NOACTIVATE;
    case WM_MOUSEMOVE:
        if (!hover) {
            TRACKMOUSEEVENT tracking{sizeof(tracking),TME_LEAVE,h,0};
            TrackMouseEvent(&tracking);
            hover=true;
            InvalidateRect(h,nullptr,FALSE);
        }
        return 0;
    case WM_MOUSELEAVE:
        hover=false;
        InvalidateRect(h,nullptr,FALSE);
        return 0;
    case WM_LBUTTONDOWN:
        SetCapture(h);
        pressed=true;
        InvalidateRect(h,nullptr,FALSE);
        return 0;
    case WM_CAPTURECHANGED:
        pressed=false;
        InvalidateRect(h,nullptr,FALSE);
        return 0;
    case WM_LBUTTONUP: {
        if (!pressed || GetCapture()!=h) return 0;
        ReleaseCapture();
        RECT r{};
        GetClientRect(h,&r);
        if (!PtInRect(&r,POINT{short(LOWORD(lp)),short(HIWORD(lp))})) return 0;
        [[fallthrough]];
    }
    case BM_CLICK: {
        HWND owner=GetWindow(h,GW_OWNER);
        if (owner && IsWindowVisible(h) && IsWindowEnabled(owner))
            PostMessageW(owner,WM_SYSCOMMAND,wsa_controls::nextScale,0);
        return 0;
    }
    case WM_PAINT: {
        PAINTSTRUCT ps{};
        HDC dc=BeginPaint(h,&ps);
        RECT r{};
        GetClientRect(h,&r);
        HIGHCONTRASTW hc{sizeof(hc)};
        bool contrast=SystemParametersInfoW(SPI_GETHIGHCONTRAST,sizeof(hc),&hc,0) &&
            (hc.dwFlags & HCF_HIGHCONTRASTON);
        int level=g_darkModeEnabled ? (pressed ? 75 : hover ? 61 : 32) :
                                     (pressed ? 211 : hover ? 229 : 249);
        SetDCBrushColor(dc,contrast ? GetSysColor(hover ? COLOR_HIGHLIGHT : COLOR_BTNFACE) :
            RGB(level,level,level));
        FillRect(dc,&r,(HBRUSH)GetStockObject(DC_BRUSH));
        SetBkMode(dc,TRANSPARENT);
        SetTextColor(dc,contrast ? GetSysColor(hover ? COLOR_HIGHLIGHTTEXT : COLOR_BTNTEXT) :
            g_darkModeEnabled ? RGB(245,245,245) : RGB(30,30,30));
        int size=MulDiv(13,getdpiforwindow(GetWindow(h,GW_OWNER)),96);
        if (size>r.bottom-2) size=r.bottom-2;
        if (size>r.right*2/3) size=r.right*2/3;
        HFONT font=CreateFontW(-size,0,0,0,FW_SEMIBOLD,FALSE,FALSE,FALSE,DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS,CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,DEFAULT_PITCH,L"Segoe UI");
        auto old=SelectObject(dc,font);
        wchar_t label[8]{};
        GetWindowTextW(h,label,8);
        DrawTextW(dc,label,-1,&r,DT_SINGLELINE|DT_CENTER|DT_VCENTER|DT_NOPREFIX);
        SelectObject(dc,old);
        DeleteObject(font);
        EndPaint(h,&ps);
        return 0;
    }
    case WM_NCDESTROY:
        button=nullptr;
        displayed=0;
        hover=pressed=false;
        break;
    }
    return DefWindowProcW(h,message,wp,lp);
}

static bool bounds(HWND owner,RECT& r) {
    RECT frame{},group{};
    if (!IsWindowVisible(owner) || IsIconic(owner) || isfullscreen()!=0 ||
        wsa_scale::borderless(owner) || !(GetWindowLongPtrW(owner,GWL_STYLE)&WS_CAPTION) ||
        !GetWindowRect(owner,&frame)) return false;
    int dpi=getdpiforwindow(owner);
    if (FAILED(DwmGetWindowAttribute(owner,DWMWA_CAPTION_BUTTON_BOUNDS,&group,sizeof(group))) ||
        group.right<=group.left || group.bottom<=group.top) {
        TITLEBARINFOEX info{};
        info.cbSize=sizeof(info);
        SendMessageW(owner,WM_GETTITLEBARINFOEX,0,reinterpret_cast<LPARAM>(&info));
        r=info.rgrect[2]; // minimize, screen coordinates
    } else {
        r={frame.left+group.left,frame.top+group.top,
           frame.left+group.left+(group.right-group.left)/3,frame.top+group.bottom};
    }
    int w=r.right-r.left;
    if (w<1 || r.bottom-r.top<8 || r.left<=frame.left || r.right>frame.right) return false;
    r.right=r.left;
    r.left-=w;
    int first=frame.left+MulDiv(8,dpi,96);
    if (r.left<first) r.left=first;
    if (!IsZoomed(owner)) r.top+=MulDiv(5,dpi,96);
    // Very small 1x windows may only have room for the system buttons.
    // The same command is always present in Alt+Space > Amiga.
    return r.right-r.left>=20 && r.bottom-r.top>=12;
}

static void sync(HWND owner) {
    if (!owner || owner!=wsa_controls::state.owner) return;
    RECT rect{};
    int factor=wsa_scale::current();
    if (!factor || !bounds(owner,rect)) {
        if (button && IsWindowVisible(button)) ShowWindow(button,SW_HIDE);
        return;
    }
    if (!button) {
        WNDCLASSW wc{};
        wc.lpfnWndProc=proc;
        wc.hInstance=GetModuleHandleW(nullptr);
        wc.hCursor=LoadCursorW(nullptr,IDC_ARROW);
        wc.lpszClassName=name;
        if (!RegisterClassW(&wc) && GetLastError()!=ERROR_CLASS_ALREADY_EXISTS) return;
        button=CreateWindowExW(WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW,name,L"",WS_POPUP,
            rect.left,rect.top,rect.right-rect.left,rect.bottom-rect.top,owner,nullptr,wc.hInstance,nullptr);
        if (!button) return;
    }
    if (displayed!=factor) {
        displayed=factor;
        auto text=L"\u00d7"+std::to_wstring(factor);
        SetWindowTextW(button,text.c_str());
        InvalidateRect(button,nullptr,FALSE);
    }
    RECT old{};
    GetWindowRect(button,&old);
    if (!IsWindowVisible(button) || !EqualRect(&rect,&old))
        SetWindowPos(button,nullptr,rect.left,rect.top,rect.right-rect.left,rect.bottom-rect.top,
            SWP_NOZORDER|SWP_NOACTIVATE|SWP_SHOWWINDOW|SWP_NOOWNERZORDER);
}

static void poll(HWND owner) {
    static ULONGLONG next;
    auto now=GetTickCount64();
    if (now<next) return;
    next=now+120;
    sync(owner);
}
}
