// Intuition client clipping on the original WinUAE render child. Parent clipping
// preserves guest coordinates, D3D, palette changes, sprites and native input.
#pragma once
#include "gfxfilter.h"
extern void wsa_raster_bounds(int&, int&, int&, int&);

namespace wsa_frame {
struct Region {
    int x, y, w, h;
    bool operator==(const Region&) const = default;
};
static HWND child;
static bool clipped;
static ULONGLONG next;
static Region candidate{};
static constexpr const wchar_t* prop = L"WSA.ClientClip";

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
        ox>2048 || oy>2048 || !(mx>0 && my>0 && mx<=10 && my<=10)) return {};
    // Invert the same affine transform used for WinUAE absolute input.
    auto X=[&](int u){return int((ox+dx+double(rw)*u/sw)*mx+0.5);};
    auto Y=[&](int v){return int((oy+dy+double(rh)*v/sh)*my+0.5);};
    int left=X(x+l), top=Y(y+t), right=X(x+w-r), end=Y(y+h-bottom);
    if (left<0 || top<0 || right>width || end>height || right-left<100 || end-top<12)
        return {};
    return {left,top,right-left,end-top};
}

static void poll(AmigaMonitor* mon) {
    if (!wsa_menu::enabled() || wsa_menu::state.tracking || mon->in_sizemove || quit_program) return;
    auto parent=mon->hMainWnd;
    HWND render=mon->hAmigaWnd;
    if (!parent || !render || render==parent || GetParent(render)!=parent ||
        parent!=wsa_menu::state.owner || IsIconic(parent) || IsZoomed(parent) ||
        isfullscreen()!=0 || GetWindowThreadProcessId(parent,nullptr)!=GetCurrentThreadId()) return;
    if (child!=render) {child=render; clipped=false; candidate={};}
    auto tick=GetTickCount64();
    if (tick<next) return;
    next=tick+70;
    RECT view{},outer{},surface{};
    GetClientRect(render,&surface);
    GetClientRect(parent,&view);
    GetWindowRect(parent,&outer);
    auto area=read(parent,surface.right,surface.bottom);
    // Wait for the same geometry twice, avoiding transient window construction.
    if (!(candidate==area)) {candidate=area; if (area.w) return;}
    bool use=area.w>0;
    if (!use && !clipped) return;
    if (!use) area={0,0,int(surface.right),int(surface.bottom)};
    POINT pos{};
    MapWindowPoints(render,parent,&pos,1);
    if (pos.x==-area.x && pos.y==-area.y && view.right==area.w && view.bottom==area.h && use==clipped)
        return;
    ++mon->in_sizemove;
    if (use) SetPropW(parent,prop,reinterpret_cast<HANDLE>(1));
    else RemovePropW(parent,prop);
    SetWindowPos(parent,nullptr,0,0,outer.right-outer.left+area.w-view.right,
        outer.bottom-outer.top+area.h-view.bottom,SWP_NOZORDER|SWP_NOACTIVATE|SWP_NOMOVE|SWP_NOSENDCHANGING);
    SetWindowPos(render,nullptr,-area.x,-area.y,0,0,SWP_NOZORDER|SWP_NOACTIVATE|SWP_NOSIZE);
    GetWindowRect(parent,&mon->mainwin_rect);
    GetWindowRect(render,&mon->amigawin_rect);
    mon->amigawinclip_rect=mon->amigawin_rect;
    --mon->in_sizemove;
    clipped=use;
    write_log(_T("WSA client: x=%d y=%d width=%d height=%d\n"),area.x,area.y,area.w,area.h);
}
}
