// Reuse the guarded emulated address space and real Intuition reader.
#ifndef _WIN32_WINNT
#define _WIN32_WINNT 0x0601
#endif
#pragma GCC diagnostic push
#pragma GCC diagnostic ignored "-Wreturn-type" // The included main() uses implicit return 0.
#define AmigaMonitor MenuMonitor
#define main menuTestMain
#include "MenuTests.cpp"
#undef main
#undef AmigaMonitor
#pragma GCC diagnostic pop
struct AmigaMonitor : MenuMonitor {
    HWND hAmigaWnd = nullptr;
    int monitor_id = 0;
};
using uae_u32=std::uint32_t;
int sprite_0_width=16, sprite_0_height=16;
uae_u32 sprite_0_colors[4]={0,0x443322,0x556677,0x901234};
struct {bool picasso_on;} adisplays[1]{};
int alive=100;
int mousehack_alive() { return alive; }
bool inside=false;
int isfocus() { return inside ? 2 : focus; }
uae_u32 timeframes=12, wsa_sprite_frame=0;
int wsa_sprite_x=128, wsa_sprite_y=44;
void getfilteroffset(int,float* dx,float* dy,float* mx,float* my) {
    *dx=-31; *dy=50;
    *mx=*my=wsa_controls::scale()/2.0f;
}
int coord_native_to_amiga_x(int x) { return x+184; }
int coord_native_to_amiga_y(int y) { return y/2+25; }
int movement[2]{};
void wsa_mouse_delta(int device, int axis, int delta) {
    CHECK(device==1 && axis>=0 && axis<2 && delta>=-64 && delta<=64);
    movement[axis]+=delta;
}
#include "cursor.hpp"
int main() {
    using namespace wsa_cursor;
    SetEnvironmentVariableW(L"WSA_CURSOR",L"1");
    SetEnvironmentVariableW(L"WSA_CURSOR_FILE",nullptr);
    fixture();
    HWND h=CreateWindowExW(0,L"STATIC",L"CursorTest",WS_OVERLAPPEDWINDOW,0,0,720,480,nullptr,nullptr,GetModuleHandle(nullptr),nullptr);
    CHECK(h);
    AmigaMonitor monitor{{h}};
    monitor.hAmigaWnd=h;
    wsa_controls::state.owner=h;
    wsa_preferences::options="-----";
    auto pump=[&](){++timeframes; next = 1; poll(&monitor);};
    CHECK(integrated(0));
    CHECK(!integrated(1));
    CHECK(!move(&monitor,1,100,150)); // Live guest driver still takes absolute input.
    alive=0;
    changed_prefs.gfx_monitor[0].gfx_size_win={2256,1728};
    CHECK(move(&monitor,1,120,180));
    CHECK(!movement[0] && !movement[1]);
    for (int i=1;i<=12;++i) CHECK(move(&monitor,1,120+i,180-i));
    pump();
    CHECK(movement[0]==2 && movement[1]==-2);
    CHECK(move(&monitor,1,120,180));
    pump();
    CHECK(!movement[0] && !movement[1]);
    changed_prefs.gfx_monitor[0].gfx_size_win={752,576};
    CHECK(move(&monitor,1,40,60));
    focus=0;
    CHECK(move(&monitor,-1,90,120));
    focus=1;
    CHECK(move(&monitor,1,160,50));
    alive=100;
    CHECK(!move(&monitor,1,100,150) && !motion.child);
    currprefs.input_tablet=TABLET_OFF;
    alive=0;
    CHECK(!move(&monitor,1,50,60));
    CHECK(!movement[0] && !movement[1]);
    currprefs.input_tablet=TABLET_MOUSEHACK;
    alive=100;
    pump();
    CHECK(wsa_hide_pointer && !custom);
    wsa_preferences::options[wsa_preferences::hideFullscreen]='1';
    CHECK(SetPropW(h,wsa_scale::screenProp,reinterpret_cast<HANDLE>(1)));
    pump(); show();
    CHECK(!GetCursor() && !wsa_hide_pointer && !hardware());
    RemovePropW(h,wsa_scale::screenProp);
    pump(); show();
    CHECK(GetCursor() && wsa_hide_pointer);
    // A heartbeat without an active Intuition window is a hardware game.
    put(lib+52,0); pump();
    CHECK(!wsa_hide_pointer && hardware());
    focus=0; inside=true;
    show(); CHECK(!GetCursor());
    wsa_sprite_frame=timeframes;
    CHECK(move(&monitor,1,45+2*143,88+2*72));
    CHECK(movement[0]==64 && movement[1]==64);
    pump(); pump();
    CHECK(movement[0]==143 && movement[1]==72);
    leave(); CHECK(GetCursor()==LoadCursorW(nullptr,IDC_ARROW) && !motion.child);
    inside=false; focus=1;
    show(); CHECK(!GetCursor());
    auto resize=LoadCursorW(nullptr,IDC_SIZEWE);
    SetCursor(resize); leave(); CHECK(GetCursor()==resize);
    CHECK(move(&monitor,1,40,60));
    CHECK(move(&monitor,1,40,68));
    CHECK(movement[0]==143 && movement[1]==76);
    put(lib+52,win); pump(); show();
    CHECK(wsa_hide_pointer && !hardware() && GetCursor()==LoadCursorW(nullptr,IDC_ARROW));
    CHECK(!move(&monitor,1,150,180));
    constexpr U image=0x2000;
    put(win+74,image);
    mem[win+78]=8; mem[win+79]=16; mem[win+80]=0xfd; mem[win+81]=0xfe;
    put(image,0xabcd1234);
    pump(); CHECK(!custom);
    put(image+4,0xa0006000);
    pump(); CHECK(custom);
    CHECK(last.x==3 && last.y==2 && last.width==16 && last.height==8);
    HCURSOR firstCursor = custom;
    pump(); CHECK(custom==firstCursor);
    ICONINFO info{};
    CHECK(GetIconInfo(custom,&info));
    CHECK(!info.fIcon && info.xHotspot==6 && info.yHotspot==4);
    BITMAP bm{};
    CHECK(GetObject(info.hbmColor,sizeof bm,&bm)==sizeof bm);
    CHECK(bm.bmWidth==32 && bm.bmHeight==16);
    BITMAPINFO b{}; auto& bi=b.bmiHeader;
    bi.biSize=sizeof bi; bi.biWidth=32; bi.biHeight=-16; bi.biPlanes=1; bi.biBitCount=32;
    U output[32*16]{};
    HDC dc=GetDC(nullptr);
    CHECK(GetDIBits(dc,info.hbmColor,0,16,output,&b,DIB_RGB_COLORS)==16);
    CHECK(output[0]==0xff443322u && output[1]==output[0] && output[2]==0xff556677u && output[4]==0xff901234u && !output[6]);
    ReleaseDC(nullptr,dc); DeleteObject(info.hbmMask); DeleteObject(info.hbmColor);
    mem[win+79]=17; pump(); CHECK(!custom);
    mem[win+79]=16; mem[win+78]=65; pump(); CHECK(!custom);
    mem[win+78]=64;
    changed_prefs.gfx_monitor[0].gfx_size_win={1880,1440};
    pump(); CHECK(custom && last.scale==5);
    changed_prefs.gfx_monitor[0].gfx_size_win={3760,2880};
    pump(); CHECK(custom && last.scale==10);
    put(win+74,0x30000); pump(); CHECK(!custom);
    put(win+74,0xfffffffc); pump(); CHECK(!custom);
    put(win+74,image+1); pump(); CHECK(!custom);
    put(win+74,image); pump(); CHECK(custom);
    put(lib+60,0xb00); pump(); CHECK(!custom && !wsa_hide_pointer);
    put(lib+60,0xa00); alive=0; pump(); CHECK(!wsa_hide_pointer);
    alive=100; currprefs.cpu_thread=true; pump(); CHECK(!wsa_hide_pointer);
    currprefs.cpu_thread=false; sprite_0_height=100; pump(); CHECK(!wsa_hide_pointer);
    sprite_0_height=8; pump(); CHECK(custom && wsa_hide_pointer);
    adisplays[0].picasso_on=true; pump(); CHECK(!wsa_hide_pointer && !custom);
    adisplays[0].picasso_on=false; currprefs.input_tablet=0; pump(); CHECK(!wsa_hide_pointer);
    currprefs.input_tablet=1;
    DWORD start=GetGuiResources(GetCurrentProcess(),GR_GDIOBJECTS);
    for(int i=1;i<=128;++i) {mem[image+4]=i; pump(); CHECK(custom);}
    reset(); CHECK(!wsa_hide_pointer && !custom);
    CHECK(GetGuiResources(GetCurrentProcess(),GR_GDIOBJECTS)<=start+1);
    DestroyWindow(h);
    std::puts("PASS: real Win32 custom cursor, palette and transparent pixels, scaling/hotspot, active window, raw/RTG/DMA guards, invalid memory, 128 refreshes and teardown.");
}
