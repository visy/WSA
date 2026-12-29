// Intuition client clipping on the original WinUAE render child. Parent clipping
// preserves guest coordinates, D3D, palette changes, sprites and native input.
#pragma once
#include "gfxfilter.h"
#include "scale.hpp"
extern void wsa_raster_bounds(int&, int&, int&, int&);
extern bool wsa_frame_ready();
extern bool wsa_portable();

namespace wsa_frame {
// Keep the actual top-level HWND hidden. Its visible child and swap chain
// keep rendering. A window timer can release the gate even during a modal loop.
static HWND waiting;
static ULONGLONG deadline, readyAt, geometryChanged;
static int showMode;
static bool revealed;

static void CALLBACK timer(HWND hwnd, UINT, UINT_PTR id, DWORD) {
    if (hwnd != waiting) { KillTimer(hwnd,id); return; }
    const auto now = GetTickCount64();
    if (!readyAt && wsa_frame_ready()) readyAt = now;
    // A guest console may take the screen briefly while a Workbench tool
    // starts. Give its real title and borders time to settle on that path.
    static const bool program = GetEnvironmentVariableW(L"WSA_WARP_APP",nullptr,0)>0;
    bool shell = program && wsa_menu::state.displayed.window &&
                 wsa_menu::state.displayed.title.empty() &&
                 (wsa_menu::state.displayed.menus.empty() ||
                  wsa_menu::state.displayed.menus.front().name==L"Console");
    if (now < deadline && (now < wsa_scale::settling || !readyAt || now-readyAt < (program ? 300u : 160u) ||
        (now-geometryChanged < 120 && now-readyAt < 750) ||
        (shell && now-readyAt < 1800))) return;
    KillTimer(hwnd,id);
    waiting = nullptr;
    revealed = true;
    if (quit_program) return;
    ShowWindow(hwnd,showMode);
    UpdateWindow(hwnd);
    write_log(_T("WSA reveal: %s\n"), readyAt ? _T("frame") : _T("timeout"));
}

static void show(HWND hwnd, int mode) {
    wchar_t value[2];
    if (!revealed && hwnd && wsa_portable() && mode != SW_SHOWMINIMIZED &&
        !(GetEnvironmentVariableW(L"WSA_TEST_UNGATED",value,2)==1 && value[0]==L'1')) {
        if (!deadline) deadline = GetTickCount64() +
            (GetEnvironmentVariableW(L"WSA_FLUX_TOOL",nullptr,0) ? 25000 : 12000);
        waiting = hwnd;
        showMode = mode;
        if (SetTimer(hwnd,reinterpret_cast<UINT_PTR>(&waiting),32,timer)) return;
        waiting = nullptr;
    }
    revealed = true;
    ShowWindow(hwnd,mode);
}

struct Region {
    int x, y, w, h;
    bool operator==(const Region&) const = default;
};
static HWND child;
static bool clipped;
static ULONGLONG next;
static Region candidate{};
static constexpr const wchar_t* prop = L"WSA.ClientClip";

// Map cached active raster edges into the full render child using exactly
// the same scale and offsets as WinUAE's native absolute mouse mapping.
static Region viewport(int width, int height) {
    int rw,rh,ox,oy;
    wsa_raster_bounds(rw,rh,ox,oy);
    float dx,dy,mx,my;
    getfilteroffset(0,&dx,&dy,&mx,&my);
    if (rw<128 || rh<96 || rw>4096 || rh>3072 || ox< -1024 || oy< -1024 ||
        ox>2048 || oy>2048 || !(mx>0 && my>0 && mx<=12 && my<=12 &&
        dx>=-4096 && dx<=4096 && dy>=-4096 && dy<=4096)) return {};
    int left=int((ox+dx)*mx+0.5f), top=int((oy+dy)*my+0.5f);
    int right=int((ox+rw+dx)*mx+0.5f), bottom=int((oy+rh+dy)*my+0.5f);
    if (left<2) left=0;
    if (top<2) top=0;
    if (right>width-2) right=width;
    if (bottom>height-2) bottom=height;
    if (right-left<width/2 || bottom-top<height/2 || right-left<128 || bottom-top<96 ||
        (!left && !top && right==width && bottom==height)) return {};
    return {left,top,right-left,bottom-top};
}

static Region read(HWND parent, int width, int height) {
    using namespace wsa_menu;
    Address window = state.displayed.window;
    if (!window || currprefs.cpu_thread || adisplays[0].picasso_on ||
        GetPropW(parent,L"WSA.FullScreenView") || (GetAsyncKeyState(VK_RBUTTON) & 0x8000))
        return {};
    Banks b;
    auto word = [&](Address p) { return int(b.byte(p) << 8 | b.byte(p+1)); };
    auto ptr = [&](Address p) { return (Address(word(p)) << 16) | Address(word(p+2)); };
    if (!b.valid(window,58,false) || word(window+44)) return {};
    Address screen = ptr(window+46);
    if (!screen || !b.valid(screen,22,false)) return {};
    int sw=word(screen+12), sh=word(screen+14);
    if (sw<160 || sh<100 || sw>2048 || sh>1536 || word(screen+8) || word(screen+10))
        return {};
    // 2-byte packed struct Window. Ignore borderless/custom displays and
    // windows without any standard frame gadgets (including the backdrop).
    unsigned flags=ptr(window+24);
    if ((flags & (0x800|0x100)) || !(flags & 15)) return {};
    int x=short(word(window+4)), y=short(word(window+6)), w=word(window+8), h=word(window+10);
    int l=b.byte(window+54), t=b.byte(window+55), r=b.byte(window+56), bottom=b.byte(window+57);
    if (x<0 || y<0 || w+x>sw || h+y>sh || !t || t>64 || l>64 || r>64 || bottom>64 ||
        w-l-r<48 || h-t-bottom<12) return {};

    int rw,rh,ox,oy;
    wsa_raster_bounds(rw,rh,ox,oy);
    float dx,dy,mx,my;
    getfilteroffset(0,&dx,&dy,&mx,&my);
    if (rw<128 || rh<96 || rw>4096 || rh>3072 || ox< -1024 || oy< -1024 ||
        ox>2048 || oy>2048 || !(mx>0 && my>0 && mx<=12 && my<=12)) return {};
    // Invert the same affine transform used for WinUAE absolute input.
    auto X=[&](int u){return int((ox+dx+double(rw)*u/sw)*mx+0.5);};
    auto Y=[&](int v){return int((oy+dy+double(rh)*v/sh)*my+0.5);};
    int left=X(x+l), top=Y(y+t), right=X(x+w-r), end=Y(y+h-bottom);
    if (left<0 || top<0 || right>width || end>height || right-left<100 || end-top<12)
        return {};
    return {left,top,right-left,end-top};
}

static void poll(AmigaMonitor* mon) {
    static const bool enabled = wsa_portable() || wsa_menu::enabled();
    if (!enabled || wsa_menu::state.tracking || mon->in_sizemove || quit_program) return;
    auto parent=mon->hMainWnd;
    HWND render=mon->hAmigaWnd;
    if (!parent || !render || render==parent || GetParent(render)!=parent ||
        IsIconic(parent) || IsZoomed(parent) ||
        isfullscreen()!=0 || GetWindowThreadProcessId(parent,nullptr)!=GetCurrentThreadId()) return;
    if (child!=render) {child=render; clipped=false; candidate={};}
    auto tick=GetTickCount64();
    if (tick<next) return;
    next=tick+70;
    RECT view{},outer{},surface{};
    GetClientRect(render,&surface);
    GetClientRect(parent,&view);
    GetWindowRect(parent,&outer);
    if (surface.right<128 || surface.bottom<96) return;
    Region area{};
    bool full = GetPropW(parent,L"WSA.FullScreenView") || adisplays[0].picasso_on;
    if (!full) {
        if (parent==wsa_menu::state.owner) area=read(parent,surface.right,surface.bottom);
        if (!area.w) area=viewport(surface.right,surface.bottom);
    }
    // Wait for the same geometry twice, avoiding transient window construction.
    if (!(candidate==area)) {candidate=area; geometryChanged=tick; if (!full) return;}
    bool use=area.w>0;
    if (!use) area={0,0,int(surface.right),int(surface.bottom)};
    // Use the stable, cropped client to choose an integer, even if the
    // renderer behind it is wider than the desktop. Skip transient resets.
    if (!adisplays[0].picasso_on && (revealed || (wsa_frame_ready() &&
        (wsa_scale::mode!=wsa_scale::fitMode || (readyAt && tick>=readyAt+120)))) &&
        wsa_scale::adjust(parent,surface,outer,view,area.w,area.h)) return;
    if (!use && !clipped && !wsa_scale::reposition) return;
    POINT pos{};
    MapWindowPoints(render,parent,&pos,1);
    if (pos.x==-area.x && pos.y==-area.y && view.right==area.w && view.bottom==area.h && use==clipped && !wsa_scale::reposition)
        return;
    ++mon->in_sizemove;
    if (use) SetPropW(parent,prop,reinterpret_cast<HANDLE>(1));
    else RemovePropW(parent,prop);
    int frameW=outer.right-outer.left+area.w-view.right;
    int frameH=outer.bottom-outer.top+area.h-view.bottom;
    auto placement=wsa_scale::place(parent,outer,frameW,frameH);
    SetWindowPos(parent,nullptr,placement.x,placement.y,frameW,frameH,
        SWP_NOZORDER|SWP_NOACTIVATE|SWP_NOSENDCHANGING);
    SetWindowPos(render,nullptr,-area.x,-area.y,0,0,SWP_NOZORDER|SWP_NOACTIVATE|SWP_NOSIZE);
    GetWindowRect(parent,&mon->mainwin_rect);
    GetWindowRect(render,&mon->amigawin_rect);
    mon->amigawinclip_rect=mon->amigawin_rect;
    --mon->in_sizemove;
    clipped=use;
    write_log(_T("WSA client: x=%d y=%d width=%d height=%d\n"),area.x,area.y,area.w,area.h);
}
}

void wsa_show_main(HWND hwnd, int mode) {
    wsa_frame::show(hwnd,mode);
}
