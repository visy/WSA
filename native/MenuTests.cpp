// Exercise the real parser and Win32 adapter without an emulator or ROM.
#define UNICODE
#define _UNICODE
#define WSA_MENU_TEST
#include <windows.h>
#include <tchar.h>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <vector>
#include <utility>
#include <cstdint>
#include <string>

#define CHECK(test) do { if (!(test)) { std::fprintf(stderr, "Line %d: %s\n", __LINE__, #test); std::exit(1); } } while(false)

using U = std::uint32_t;
constexpr int MEMORY_BANKS = 4;
constexpr int ABFLAG_RAM = 1, ABFLAG_ROM = 2, ABFLAG_IO = 8, ABFLAG_RTG = 16;
struct Bank { int flags; } chip{1}, kick{2}, io{8};
Bank* mem_banks[] = {&chip, &chip, &kick, &io};
struct Prefs {
    bool address_space_24 = true, cpu_thread = false;
    wchar_t config_window_title[16] = L"TestApp";
    struct { struct { int width = 752, height = 576; } gfx_size_win; } gfx_monitor[1];
    struct { struct { int id = 0, mode = 0; } jd[1]; } jports[2];
    int floppy_speed = 0;
    int input_mouse_untrap = 1, input_tablet = 1;
} currprefs, changed_prefs;
constexpr int MAX_INPUT_DEVICES = 20, IDTYPE_JOYSTICK = 0, IDTYPE_MOUSE = 1;
constexpr int JSEM_MICE = 200, JSEM_JOYS = 100, JSEM_KBDLAYOUT = 0;
constexpr int JSEM_MODE_MOUSE = 2, JSEM_MODE_JOYSTICK = 3;
constexpr int MOUSEUNTRAP_MAGIC = 1, TABLET_MOUSEHACK = 1, TABLET_OFF = 0;
int focus = 1, mouseactive, mon_cursorclipped, updates, acquired, validated = -1;
bool wsa_portable() { return true; }
int getdpiforwindow(HWND) { return 96; }
void setmouseactive(int, int active) { mouseactive = active; }
void set_config_changed() { ++updates; }
std::vector<std::wstring> pads;
bool wsa_gamepad(int index) { return pads.at(index) != L"Axis-only"; }
int inputdevice_get_device_total(int type) {
    return type == IDTYPE_MOUSE ? 2 : static_cast<int>(pads.size());
}
const wchar_t* inputdevice_get_device_unique_name(int type, int i) {
    if (type == IDTYPE_MOUSE) return i ? L"WINMOUSE1" : L"RAW";
    return pads.at(i).c_str();
}
const wchar_t* inputdevice_get_device_name(int type, int i) {
    return inputdevice_get_device_unique_name(type,i);
}
int inputdevice_joyport_config(Prefs* p, const wchar_t* name, const wchar_t*, int port,
        int mode, int, int, int, bool) {
    CHECK(mode == (port ? JSEM_MODE_JOYSTICK : JSEM_MODE_MOUSE));
    std::wstring id = name;
    auto& d = p->jports[port].jd[0];
    d.mode = mode;
    d.id = id.starts_with(L"kbd") ? std::stoi(id.substr(3))-1 :
        id.starts_with(L"joy") ? JSEM_JOYS+std::stoi(id.substr(3)) : JSEM_MICE+std::stoi(id.substr(5));
    return 1;
}
void inputdevice_validate_jports(Prefs*, int port, void*) { validated = port; }
void inputdevice_updateconfig(Prefs* a, Prefs* b) { *b = *a; }
void inputdevice_acquire(int) { ++acquired; }
struct AmigaMonitor { HWND hMainWnd; int in_sizemove = 0, window_extra_height = 0; };
bool pause_emulation, quit_program;
int isfullscreen() { return 0; }
unsigned bankindex(U p) { return p >> 16; }
unsigned char mem[0x40000];
unsigned reads;
bool valid_address(U p, U n) { return p < sizeof mem && n <= sizeof mem - p; }
unsigned get_byte(U p) {
    CHECK(p < 0x30000 && mem_banks[bankindex(p)] != &io);
    ++reads;
    return mem[p];
}
std::vector<std::pair<int,int>> keys;
bool wsa_menu_key(int, int, bool);
bool controlHeld;
void inputdevice_do_keyboard(int k, int v) {
    if (wsa_menu_key(k,v,controlHeld)) return;
    if (k == 0x63) controlHeld = v != 0;
    keys.emplace_back(k,v);
}

HWND active;
bool sounds, clipAllowed=true, ctrlAlt;
void wsa_drive_sound(bool enabled) { sounds=enabled; }
namespace wsa_frame {
RECT area{40,60,680,460};
bool visible(AmigaMonitor*,RECT& out) { out=area; return true; }
}
// A hidden test window must never trap the real desktop cursor.
RECT clipped{};
bool testClip(const RECT* r) {
    if (!clipAllowed) return false;
    clipped=r ? *r : RECT{};
    return true;
}
#define GetForegroundWindow() active
#include "menu.hpp"
#define ClipCursor(r) testClip(r)
#define GetClipCursor(r) ((*(r)=clipped),true)
#define GetAsyncKeyState(key) (ctrlAlt ? 0x8000 : 0)
#define IsWindowVisible(h) ((h)==active)
#include "controls.hpp"
#undef IsWindowVisible
#undef GetAsyncKeyState
#undef GetClipCursor
#undef ClipCursor
#undef GetForegroundWindow

void word(U p, U n) { mem[p] = n >> 8; mem[p+1] = n; }
void put(U p, U n) { word(p,n >> 16); word(p+2,n); }
void str(U p, const char* s) { std::memcpy(mem+p,s,std::strlen(s)+1); }
constexpr U exec = 0x400, lib = 0x700, win = 0x800, menu = 0x900;
constexpr U first = 0x1000, second = 0x1100, child = 0x1200, grey = 0x1300, plain = 0x1400;

void item(U p, const char* label, U flags, char command, U next = 0) {
    put(p,next);
    word(p+12,flags);
    put(p+18,p+40);
    put(p+52,p+80);
    str(p+80,label);
    mem[p+26] = command;
}
void fixture() {
    std::memset(mem,0,sizeof mem);
    put(4,exec);
    put(exec+378,0x600);
    put(0x600,lib);
    mem[0x608] = 9;
    put(0x60a,0x20000);
    str(0x20000,"exec.library");
    put(lib,exec+382);
    mem[lib+8] = 9;
    put(lib+10,0x20105);
    str(0x20105,"intuition.library");
    word(lib+20,39);
    put(lib+52,win);
    put(lib+56,0xa00);
    put(lib+60,0xa00);
    word(win+8,320);
    word(win+10,200);
    put(win+28,menu);
    put(win+32,0xffff);
    str(0xffff,"Hello");
    put(win+46,0xa00);
    put(win+82,0x100);
    word(menu+12,1);
    put(menu+14,0xb00);
    str(0xb00,"File & Edit");
    put(menu+18,first);
    item(first,"  Save  ",0x117,'s',second);
    item(second,"Tools",0x12,0,grey);
    put(second+28,child);
    item(child,"Go",0x16,'G');
    item(grey,"Disabled",6,'X',plain);
    item(plain,"No key",0x12,0);
}

wsa_menu::Snapshot readGuest() {
    reads = 0;
    wsa_menu::Banks banks;
    auto s = wsa_menu::Reader<wsa_menu::Banks>(banks).read();
    CHECK(reads < 64000);
    return s;
}
LRESULT CALLBACK proc(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (wsa_controls::message(h,m,w,l)) return 0;
    if (wsa_menu::message(h,m,w,l)) return 0;
    return DefWindowProc(h,m,w,l);
}
int main() {
    using namespace wsa_menu;
    fixture();
    auto s = readGuest();
    CHECK(s.window == win && s.title == L"Hello");
    CHECK(s.menus.size() == 1 && s.menus[0].name == L"File & Edit");
    auto& a = s.menus[0].children;
    CHECK(a.size() == 4 && a[0].enabled && a[0].checked);
    CHECK(a[0].name == L"Save\tRight Amiga+S" && a[0].rawKey == 0x21);
    CHECK(a[1].children.size() == 1 && a[1].children[0].rawKey == 0x24);
    CHECK(!a[2].enabled && !a[3].enabled);
    CHECK(dispatch(s,readGuest(),a[0].command,inputdevice_do_keyboard));
    const std::vector<std::pair<int,int>> expected{{0x67,1},{0x21,1},{0x21,0},{0x67,0}};
    CHECK(keys == expected);
    word(first+12,7);
    CHECK(!dispatch(s,readGuest(),a[0].command,inputdevice_do_keyboard));
    CHECK(keys == expected);
    fixture(); word(menu+12,0); CHECK(!readGuest().menus[0].children[0].enabled);
    fixture(); mem[child+26] = 'S'; CHECK(!readGuest().menus[0].children[0].enabled);
    fixture(); put(first,first); CHECK(readGuest().menus.empty());
    fixture(); put(menu,menu); CHECK(readGuest().menus.empty());
    fixture(); put(child+28,first); CHECK(readGuest().menus.empty());
    fixture(); put(0x600,0x600); CHECK(!readGuest().window);
    fixture(); put(win+46,0xaaa); CHECK(!readGuest().window);
    fixture(); put(win+24,0x10000); CHECK(readGuest().menus.empty());
    fixture(); word(win+44,1); CHECK(readGuest().menus.empty());
    fixture(); put(lib+52,0xfffffff8); CHECK(!readGuest().window);
    fixture(); put(lib+52,0x20000); CHECK(!readGuest().window);
    fixture(); put(lib+52,0x803); CHECK(!readGuest().window);
    fixture(); put(menu+14,0x30000); CHECK(readGuest().menus.empty());
    fixture(); std::memset(mem+0xffff,'A',161); CHECK(readGuest().title.empty());
    fixture(); put(0xa00+22,0x20201); str(0x20201,"  Paint Studio  ");
    CHECK(readGuest().title == L"Hello"); // Window wins over screen.
    put(win+32,0); CHECK(readGuest().title == L"Paint Studio");
    put(win+32,0x30000); CHECK(readGuest().title == L"Paint Studio");
    put(win+32,0xffff);
    for (auto shell : {" ARoS ", "Workbench", "WorkBook", "AROS Workbench", "Workbench 3.1",
                       "Workbench Screen", "Workbench - 123456 bytes free"}) {
        str(0xffff,shell); CHECK(readGuest().title == L"Paint Studio");
    }
    str(0xffff,"AROSPaint"); CHECK(readGuest().title == L"AROSPaint");
    str(0xffff,"   "); str(0x20201,"AROS Desktop"); CHECK(readGuest().title.empty());
    put(0xa00+22,0xfffffff0); CHECK(readGuest().title.empty() && !readGuest().menus.empty());
    put(0xa00+22,0x30000); CHECK(readGuest().title.empty());
    put(0xa00+22,0x20201); std::memset(mem+0x20201,'Z',161); CHECK(readGuest().title.empty());
    CHECK(caption(L"",L"TestApp") == L"TestApp" && caption(L"",L"") == L"Amiga");
    fixture(); put(menu+18,0x1fff0); CHECK(readGuest().menus.empty());

    fixture();
    SetEnvironmentVariableW(L"WSA_INTUITION",L"1");
    WNDCLASSW cls{};
    cls.hInstance = GetModuleHandle(nullptr);
    cls.lpfnWndProc = proc;
    cls.lpszClassName = L"WSAMenuTest";
    CHECK(RegisterClassW(&cls));
    HWND h = CreateWindowExW(0, cls.lpszClassName, L"TestApp", WS_OVERLAPPEDWINDOW,
                             0,0,720,480,nullptr,nullptr,cls.hInstance,nullptr);
    CHECK(h);
    AmigaMonitor monitor{h};
    RECT initial{}, withMenu{};
    GetClientRect(h,&initial);
    poll(&monitor);
    CHECK(GetMenu(h) && GetMenuItemCount(GetMenu(h)) == 1);
    GetClientRect(h,&withMenu);
    CHECK(initial.bottom == withMenu.bottom);
    wchar_t text[128]{};
    GetWindowTextW(h,text,128);
    CHECK(std::wstring(text) == L"Hello");
    put(win+32,0); put(0xa00+22,0x20201); str(0x20201,"Canvas");
    state.next = 0; poll(&monitor);
    GetWindowTextW(h,text,128); CHECK(std::wstring(text) == L"Canvas");
    str(0x20201,"Workbook");
    state.next = 0; poll(&monitor);
    GetWindowTextW(h,text,128); CHECK(std::wstring(text) == L"TestApp");
    fixture(); state.next = 0; poll(&monitor);
    HMENU bar = GetMenu(h), file = GetSubMenu(bar,0);
    GetMenuStringW(bar,0,text,128,MF_BYPOSITION);
    CHECK(std::wstring(text) == L"File && Edit");
    CHECK(GetMenuState(file,0,MF_BYPOSITION) & MF_CHECKED);
    CHECK(GetMenuState(file,2,MF_BYPOSITION) & MF_GRAYED);
    CHECK(GetMenuState(file,3,MF_BYPOSITION) & MF_GRAYED);
    CHECK(GetMenuItemID(GetSubMenu(file,1),0) == a[1].children[0].command);
    GetMenuStringW(file,0,text,128,MF_BYPOSITION);
    CHECK(std::wstring(text) == L"Save\tCtrl+S");
    keys.clear();
    CHECK(!wsa_menu_key(0x21,1,true)); // Background window.
    active = h;
    CHECK(!wsa_menu_key(0x21,1,false));
    CHECK(!wsa_menu_key(0x35,1,true));
    controlHeld = true;
    state.next = GetTickCount64() + 200;
    CHECK(wsa_menu_key(0x21,1,true));
    CHECK(wsa_menu_key(0x21,0,false));
    CHECK(controlHeld);
    const std::vector<std::pair<int,int>> translated{
        {0x63,0},{0x67,1},{0x21,1},{0x21,0},{0x67,0},{0x63,1}};
    CHECK(keys == translated);
    controlHeld = false;
    active = nullptr;

    namespace controls = wsa_controls;
    using wsa_scale::factor;
    CHECK(factor(0,96,1920,1032,640,512,2)==2);
    CHECK(factor(0,120,1920,1032,640,512,2)==3);
    CHECK(factor(0,144,1920,1032,640,512,2)==3);
    CHECK(factor(0,192,3840,2050,640,512,2)==4);
    CHECK(factor(0,192,1366,700,640,512,2)==2);
    CHECK(factor(-1,192,1920,1000,640,512,2)==3);
    CHECK(factor(-1,144,1920,1000,252,194,2)==10);
    CHECK(factor(-1,96,1920,1000,378,291,3)==10);
    CHECK(factor(5,96,800,600,640,512,2)==5);
    SetEnvironmentVariableW(L"WSA_SCALE_PATH",nullptr);
    SetEnvironmentVariableW(L"WSA_OPTIONS_PATH",nullptr);
    SetEnvironmentVariableW(L"WSA_OPTIONS",L"-1010");
    CHECK(wsa_preferences::read()=="-1010");
    SetEnvironmentVariableW(L"WSA_OPTIONS",L"1012-");
    wsa_preferences::options=wsa_preferences::read();
    CHECK(wsa_preferences::options=="-----");
    wsa_scale::mode = 2;
    pads = {L"USB joystick"};
    controls::poll(&monitor);
    HMENU system = GetSystemMenu(h,FALSE);
    HMENU options = GetSubMenu(system,0);
    CHECK(options && GetMenu(h) == bar && wsa_native_scale() == 2);
    CHECK(acquired == 1 && currprefs.jports[1].jd[0].id == JSEM_JOYS);
    CHECK(GetMenuState(options,controls::padBase,MF_BYCOMMAND) & MF_CHECKED);
    auto reopen = [&]() {
        SendMessage(h,WM_INITMENUPOPUP,reinterpret_cast<WPARAM>(options),0);
    };
    auto select = [&](UINT cmd) {
        SendMessage(h,WM_SYSCOMMAND,cmd,0);
        CHECK(controls::state.pending == cmd);
        controls::poll(&monitor);
        CHECK(controls::state.pending == 0);
        reopen();
        CHECK(GetMenuState(options,cmd,MF_BYCOMMAND) != static_cast<UINT>(-1));
    };
    auto devicesChanged = [&] {
        controls::padsChanged = true;
        controls::poll(&monitor);
    };
    pads.clear();
    devicesChanged();
    reopen();
    CHECK(acquired == 2 && currprefs.jports[1].jd[0].id == JSEM_KBDLAYOUT);
    CHECK(GetMenuState(options,controls::padBase,MF_BYCOMMAND) == static_cast<UINT>(-1));
    acquired = 0;
    CHECK(GetMenuState(options,controls::scaleBase+32,MF_BYCOMMAND) & MF_CHECKED);
    for (int i = 1; i <= 5; ++i) {
        select(controls::scaleBase + i*16);
        CHECK(wsa_native_scale() == i && updates == i);
        CHECK(GetMenuState(options,controls::scaleBase+i*16,MF_BYCOMMAND) & MF_CHECKED);
    }
    select(controls::scaleFit);
    CHECK(GetMenuState(options,controls::scaleFit,MF_BYCOMMAND) & MF_CHECKED);
    select(controls::scaleDpi);
    CHECK(GetMenuState(options,controls::scaleDpi,MF_BYCOMMAND) & MF_CHECKED);
    wchar_t folder[MAX_PATH]{}, optionPath[MAX_PATH]{};
    CHECK(GetTempPathW(MAX_PATH,folder) && GetTempFileNameW(folder,L"wsa",0,optionPath));
    SetEnvironmentVariableW(L"WSA_OPTIONS_PATH",optionPath);
    auto saved=[&]() {
        HANDLE f=CreateFileW(optionPath,GENERIC_READ,FILE_SHARE_READ,nullptr,OPEN_EXISTING,0,nullptr);
        char text[6]{};
        DWORD n=0;
        CHECK(f!=INVALID_HANDLE_VALUE && ReadFile(f,text,6,&n,nullptr) && n==5);
        CloseHandle(f);
        return std::string(text);
    };
    select(controls::driveLeds);
    CHECK(saved()=="--1--" && (GetMenuState(options,controls::driveLeds,MF_BYCOMMAND)&MF_CHECKED));
    select(controls::driveSounds);
    CHECK(sounds && saved()=="--1-1");
    select(controls::hideFullscreen);
    CHECK(!controls::hideHost() && saved()=="--111");
    CHECK(SetPropW(h,wsa_scale::screenProp,reinterpret_cast<HANDLE>(1)));
    CHECK(controls::hideHost());
    RemovePropW(h,wsa_scale::screenProp);
    select(controls::lockCursor);
    CHECK(saved()=="-1111" && !controls::state.confined); // Background
    active=h;
    controls::poll(&monitor);
    CHECK(controls::state.confined && EqualRect(&clipped,&wsa_frame::area));
    wsa_frame::area={-600,120,-80,320};
    controls::state.checkClip=0;
    controls::poll(&monitor);
    CHECK(EqualRect(&clipped,&wsa_frame::area));
    ctrlAlt=true;
    controls::poll(&monitor);
    ctrlAlt=false;
    controls::poll(&monitor);
    CHECK(IsRectEmpty(&clipped) && controls::state.released && saved()=="-1111");
    controls::state.released=false;
    controls::poll(&monitor);
    CHECK(controls::state.confined);
    wsa_unlock_cursor();
    CHECK(IsRectEmpty(&clipped) && controls::state.released);
    controls::state.released=false;
    clipAllowed=false;
    controls::poll(&monitor);
    CHECK(!controls::state.confined);
    clipAllowed=true;
    controls::state.checkClip=0;
    controls::poll(&monitor);
    SendMessage(h,WM_ENTERMENULOOP,0,0);
    CHECK(IsRectEmpty(&clipped));
    SendMessage(h,WM_EXITMENULOOP,0,0);
    controls::poll(&monitor);
    CHECK(controls::state.confined);
    clipped={1,2,100,200}; // Another app took over.
    active=nullptr;
    controls::poll(&monitor);
    CHECK(!controls::state.confined && clipped.left==1);
    select(controls::lockCursor);
    select(controls::driveSounds);
    CHECK(!sounds && saved()=="-0110");
    select(controls::floppyTurbo);
    CHECK(saved()=="00110");
    CHECK(changed_prefs.floppy_speed == 100 && !(GetMenuState(options,controls::floppyTurbo,MF_BYCOMMAND) & MF_CHECKED));
    select(controls::floppyTurbo);
    CHECK(saved()=="10110");
    SetEnvironmentVariableW(L"WSA_OPTIONS_PATH",nullptr);
    CHECK(DeleteFileW(optionPath));
    CHECK(changed_prefs.floppy_speed == 0 && (GetMenuState(options,controls::floppyTurbo,MF_BYCOMMAND) & MF_CHECKED));
    select(controls::windowsMouse);
    CHECK(validated == 0 && acquired == 1 && currprefs.jports[0].jd[0].id == JSEM_MICE+1);
    CHECK(currprefs.input_tablet == TABLET_MOUSEHACK);
    select(controls::rawMouse);
    CHECK(currprefs.jports[0].jd[0].id == JSEM_MICE && !currprefs.input_tablet);
    select(controls::keyboardMouse);
    CHECK(currprefs.jports[0].jd[0].id == 1 && !currprefs.input_tablet);
    // Skip incomplete and synthetic devices, bind one pad, and keep it
    // when another arrives.
    pads = {L"", L"Axis-only", L"USB joystick"};
    devicesChanged();
    CHECK(validated == 1 && acquired == 4 && currprefs.jports[1].jd[0].id == JSEM_JOYS+2);
    CHECK(currprefs.jports[0].jd[0].id == 1 && !currprefs.input_tablet);
    pads[0] = L"New controller";
    devicesChanged();
    CHECK(acquired == 4 && currprefs.jports[1].jd[0].id == JSEM_JOYS+2);
    pads.clear();
    devicesChanged();
    CHECK(acquired == 5 && currprefs.jports[1].jd[0].id == JSEM_KBDLAYOUT);
    pads = {L"Pad & 1", L"Pad 2"};
    devicesChanged();
    reopen();
    CHECK(acquired == 6 && currprefs.jports[1].jd[0].id == JSEM_JOYS);
    CHECK(GetMenuState(options,controls::padBase,MF_BYCOMMAND) & MF_CHECKED);
    GetMenuStringW(options,controls::padBase,text,128,MF_BYCOMMAND);
    CHECK(std::wstring(text).find(L"&&") != std::wstring::npos);
    pads[1] = L"Hot swap";
    select(controls::padBase+16); // Stale popup after device replacement.
    CHECK(acquired == 6);
    select(controls::padBase+16);
    CHECK(validated == 1 && acquired == 7 && currprefs.jports[1].jd[0].id == JSEM_JOYS+1);
    pads.pop_back();
    devicesChanged();
    CHECK(currprefs.jports[1].jd[0].id == JSEM_KBDLAYOUT);
    pads.insert(pads.begin(),L"Hot swap");
    devicesChanged();
    CHECK(currprefs.jports[1].jd[0].id == JSEM_JOYS);
    select(controls::keypad);
    pads.push_back(L"Other pad");
    devicesChanged();
    CHECK(currprefs.jports[1].jd[0].id == JSEM_KBDLAYOUT);
    // WinUAE can restore a previously unplugged pad during re-enumeration.
    changed_prefs.jports[1].jd[0].id = JSEM_JOYS;
    devicesChanged();
    CHECK(currprefs.jports[1].jd[0].id == JSEM_KBDLAYOUT &&
          changed_prefs.jports[1].jd[0].id == JSEM_KBDLAYOUT);
    select(controls::fullView);
    CHECK(GetPropW(h,L"WSA.FullScreenView"));
    select(controls::fullView);
    CHECK(!GetPropW(h,L"WSA.FullScreenView"));
    CHECK(wsa_amiga_key(0x58,1) == 0x58 && wsa_amiga_key(0x58,0) == 0x58);
    select(controls::functionKeys);
    CHECK(wsa_amiga_key(0x58,1) == 0x66 && wsa_amiga_key(0x59,1) == 0x67);
    select(controls::functionKeys);
    CHECK(wsa_amiga_key(0x58,0) == 0x66 && wsa_amiga_key(0x59,0) == 0x67);
    CHECK(GetMenu(h) == bar);
    reads = 0;
    state.next = GetTickCount64() + 200;
    poll(&monitor);
    CHECK(!reads);
    SendMessage(h,WM_COMMAND,a[0].command,0);
    CHECK(state.pending == a[0].command);
    CHECK(title(h,L"TestApp"));
    put(win+28,0);
    SendMessage(h,WM_ENTERMENULOOP,0,0);
    state.next = 0;
    poll(&monitor);
    CHECK(GetMenu(h) == bar);
    SendMessage(h,WM_EXITMENULOOP,0,0);
    poll(&monitor);
    CHECK(state.pending == 0 && !GetMenu(h) && !IsMenu(bar));
    CHECK(GetSubMenu(system,0) == options);
    CHECK(!wsa_menu_key(0x21,1,true));
    CHECK(!monitor.window_extra_height && !monitor.in_sizemove);
    put(lib+52,0);
    state.next = 0;
    poll(&monitor);
    GetWindowTextW(h,text,128);
    CHECK(std::wstring(text) == L"TestApp");
    fixture();
    state.next = 0;
    poll(&monitor);
    bar = GetMenu(h);
    CHECK(bar);
    currprefs.cpu_thread = true;
    state.next = 0;
    reads = 0;
    poll(&monitor);
    CHECK(!reads && !GetMenu(h) && !IsMenu(bar));
    currprefs.cpu_thread = false;
    state.next = 0;
    poll(&monitor);
    bar = GetMenu(h);
    CHECK(bar);
    DestroyWindow(h);
    CHECK(!state.owner && !state.bar && !IsMenu(bar));
    CHECK(!controls::state.owner && !IsMenu(options));
    std::puts("Intuition, native menus, accelerators, mouse, joystick, scale and lifetime passed.");
}
