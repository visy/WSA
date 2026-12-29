// Win32 system menu controls for each WSA host. Keep commands separate
// from the guest's own Intuition bar and apply them on the frame thread.
#pragma once
#include <string>
#include "scale.hpp"

extern bool wsa_gamepad(int index);
extern void wsa_drive_sound(bool enabled);

namespace wsa_controls {
namespace prefs = wsa_preferences;
constexpr UINT windowsMouse = 0xb000, keyboardMouse = 0xb010, rawMouse = 0xb020;
constexpr UINT keypad = 0xb030, fullView = 0xb040, functionKeys = 0xb050, floppyTurbo = 0xb060;
constexpr UINT scaleDpi = 0xb070, scaleFit = 0xb080, toggleDisplay = 0xb090;
constexpr UINT nextScale = 0xb0a0, lockCursor = 0xb0b0, driveLeds = 0xb0c0;
constexpr UINT hideFullscreen = 0xb0d0, driveSounds = 0xb0e0;
constexpr UINT scaleBase = 0xb100, padBase = 0xb200;
constexpr const wchar_t* fullProperty = L"WSA.FullScreenView";

struct State {
    HWND owner = nullptr;
    HMENU menu = nullptr;
    UINT pending = 0;
    WINDOWPLACEMENT placement{};
    LONG_PTR style = 0;
    HMENU detached = nullptr;
    std::wstring pads[MAX_INPUT_DEVICES];
    bool confined = false, released = false;
    RECT clip{};
    ULONGLONG checkClip = 0;
};
static State state;
static bool full = false, functionMode = false;
// Session choices survive render window recreation and device reordering.
static bool padsChanged = true, keypadChosen = false;
static std::wstring chosenPad;

static int scale() { return wsa_scale::current(); }

static bool hideHost() {
    return state.owner && prefs::enabled(prefs::hideFullscreen) && wsa_scale::borderless(state.owner);
}

// ClipCursor is shared by the desktop. Never undo another application's
// clipping rectangle or change the selected Amiga input device.
static void unclip() {
    RECT current{};
    if (state.confined && GetClipCursor(&current) && EqualRect(&current,&state.clip))
        ClipCursor(nullptr);
    state.confined = false;
    state.checkClip = 0;
}

static void release() {
    if (!prefs::enabled(prefs::lock) || !state.owner || GetForegroundWindow()!=state.owner) return;
    state.released=true;
    unclip();
    if (mouseactive) setmouseactive(0,0);
}

static void confine(AmigaMonitor* mon) {
    HWND h=state.owner;
    if (!prefs::enabled(prefs::lock) || state.released || !h || GetForegroundWindow()!=h ||
        quit_program || mon->in_sizemove || wsa_menu::state.tracking || !IsWindowVisible(h) ||
        !IsWindowEnabled(h) || IsIconic(h)) {
        unclip();
        return;
    }
    // Raw scan codes also handle short chords and physical right Alt.
    // Do not mistake Windows' synthesized Ctrl+AltGr for the shortcut.
    if ((GetAsyncKeyState(VK_CONTROL)&0x8000) && (GetAsyncKeyState(VK_LMENU)&0x8000)) {
        release();
        return;
    }
    // Let WinUAE own the clip while a raw mouse has native capture.
    // Its integrated mouse can be active without a clip.
    if (mon_cursorclipped) {
        state.confined=false;
        return;
    }
    auto now=GetTickCount64();
    if (now<state.checkClip) return;
    RECT area{}, current{};
    if (!wsa_frame::visible(mon,area) || area.right-area.left<8 || area.bottom-area.top<8) {
        unclip();
        return;
    }
    state.checkClip=now+32;
    if (state.confined && EqualRect(&area,&state.clip) && GetClipCursor(&current) &&
        EqualRect(&current,&area)) return;
    if (ClipCursor(&area)) {
        state.clip=area;
        state.confined=true;
    } else {
        unclip();
        state.checkClip=now+500;
    }
}

static int windowsMouseIndex() {
    const int count = inputdevice_get_device_total(IDTYPE_MOUSE);
    for (int i = 0; i < count; ++i) {
        auto id = inputdevice_get_device_unique_name(IDTYPE_MOUSE, i);
        if (id && !wcscmp(id, L"WINMOUSE1")) return i;
    }
    return count ? 0 : -1;
}

static int padCount() {
    int count = inputdevice_get_device_total(IDTYPE_JOYSTICK);
    return count > MAX_INPUT_DEVICES ? MAX_INPUT_DEVICES : count;
}

static void populate() {
    const HMENU menu = state.menu;
    while (GetMenuItemCount(menu) > 0) {
        if (!DeleteMenu(menu, 0, MF_BYPOSITION)) return;
    }
    auto item = [menu](UINT id, const wchar_t* text, bool check = false) {
        AppendMenuW(menu, (id ? MF_ENABLED : MF_GRAYED) | (check ? MF_CHECKED : 0), id, text);
    };
    auto separator = [menu]() { AppendMenuW(menu, MF_SEPARATOR, 0, nullptr); };
    const int mouse = windowsMouseIndex();
    const int port0 = changed_prefs.jports[0].jd[0].id;
    const int port1 = changed_prefs.jports[1].jd[0].id;
    item(0, L"Mouse  \u00b7  Amiga port 1");
    item(mouse < 0 ? 0 : windowsMouse, L"&Windows mouse", mouse >= 0 && port0 == JSEM_MICE + mouse);
    if (mouse > 0)
        item(rawMouse, L"&Raw mouse (capture)", port0 == JSEM_MICE);
    item(keyboardMouse, L"&Keyboard mouse  \u00b7  arrows, R Ctrl / R Shift", port0 == JSEM_KBDLAYOUT + 1);
    item(lockCursor, L"&Lock cursor in window  \u00b7  Ctrl+Alt to release", prefs::enabled(prefs::lock));
    item(hideFullscreen, L"&Hide Windows pointer in fullscreen", prefs::enabled(prefs::hideFullscreen));
    separator();
    item(0, L"Joystick  \u00b7  Amiga port 2");
    item(keypad, L"&Numpad joystick  \u00b7  4 6 8 2, fire 0 or 5", port1 == JSEM_KBDLAYOUT);
    int count = padCount();
    if (!count) item(0, L"No gamepad detected");
    for (int i = 0; i < count; ++i) {
        auto name = inputdevice_get_device_name(IDTYPE_JOYSTICK, i);
        auto id = inputdevice_get_device_unique_name(IDTYPE_JOYSTICK, i);
        state.pads[i] = id ? id : L"";
        std::wstring label = L"Gamepad " + std::to_wstring(i+1) + L"  \u00b7  ";
        if (name) for (; *name && label.size() < 100; ++name) {
            if (*name == L'&') label += L'&';
            if (*name >= L' ') label += *name;
        }
        item(id && name ? padBase + 16*i : 0, label.c_str(), port1 == JSEM_JOYS + i);
    }
    separator();
    item(0, L"Window scale  \u00b7  remembered for this program");
    auto automatic = [&](UINT id, const wchar_t* name, int preference) {
        std::wstring label=name;
        if (wsa_scale::mode==preference && wsa_scale::current()>0)
            label+=L"  (" + std::to_wstring(wsa_scale::current()) + L"\u00d7)";
        item(id,label.c_str(),wsa_scale::mode==preference);
    };
    automatic(scaleDpi,L"Use Windows &display scale",wsa_scale::dpiMode);
    automatic(scaleFit,L"&Integer scale fit to screen",wsa_scale::fitMode);
    auto nextLabel=L"&Next integer scale  (" + std::to_wstring(scale()) + L"\u00d7)";
    item(nextScale,nextLabel.c_str());
    for (int i = 1; i <= 5; ++i) {
        auto label = L"&" + std::to_wstring(i) + L"\u00d7";
        item(scaleBase + i*16, label.c_str(), wsa_scale::mode == i);
    }
    separator();
    item(toggleDisplay,L"&Fullscreen\tAlt+Enter", wsa_scale::borderless(state.owner));
    item(fullView, L"Show &full Amiga screen", GetPropW(state.owner, fullProperty) != nullptr);
    separator();
    item(floppyTurbo, L"&Turbo floppy reads", changed_prefs.floppy_speed == 0);
    item(driveLeds, L"Show drive L&EDs", prefs::enabled(prefs::leds));
    item(driveSounds, L"Floppy drive &sounds", prefs::enabled(prefs::sounds));
    separator();
    item(0, L"Insert / Home  \u00b7  Left / Right Amiga");
    item(0, L"Page Down  \u00b7  Help");
    item(functionKeys, L"Use F&9 / F10 as Left / Right Amiga", functionMode);
}

static bool accelerator(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    if (!state.owner || hwnd!=state.owner || wp!=VK_RETURN || isfullscreen()!=0 ||
        !(lp & (1u<<29)) || (msg!=WM_SYSKEYDOWN && msg!=WM_SYSKEYUP && msg!=WM_SYSCHAR))
        return false;
    if (msg==WM_SYSKEYDOWN && !(lp & (1u<<30))) state.pending=toggleDisplay;
    return true;
}

static bool message(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    if (!state.owner || hwnd != state.owner) return false;
    if (msg==WM_KILLFOCUS || msg==WM_ENTERMENULOOP || msg==WM_ENTERSIZEMOVE ||
        msg==WM_DESTROY || msg==WM_NCDESTROY || (msg==WM_ACTIVATE && LOWORD(wp)==WA_INACTIVE) ||
        (msg==WM_ACTIVATEAPP && !wp) || (msg==WM_ENABLE && !wp) ||
        (msg==WM_SIZE && wp==SIZE_MINIMIZED)) unclip();
    if (accelerator(hwnd,msg,wp,lp)) return true;
    if (msg == WM_NCDESTROY) {
        RemovePropW(hwnd, fullProperty);
        RemovePropW(hwnd, wsa_scale::screenProp);
        if (state.detached) DestroyMenu(state.detached);
        state = {}; // Windows owns the attached popup.
    } else if (msg == WM_INITMENUPOPUP && reinterpret_cast<HMENU>(wp) == state.menu) {
        populate();
    } else if (msg == WM_SYSCOMMAND || (msg == WM_COMMAND && !lp && !HIWORD(wp))) {
        const UINT id = LOWORD(wp) & 0xfff0;
        if (msg == WM_SYSCOMMAND && id == SC_KEYMENU && lp == VK_SPACE) {
            // The upstream handler suppresses Alt+Space while captured.
            if (mouseactive) setmouseactive(0, 0);
            DefWindowProcW(hwnd, msg, wp, lp);
            return true;
        }
        if ((id >= windowsMouse && id <= driveSounds) ||
            (id > scaleBase && id <= scaleBase + 5*16) ||
            (id >= padBase && id < padBase + 16*MAX_INPUT_DEVICES)) {
            state.pending = id;
            return true;
        }
    }
    return false;
}

// Keep the emulated display windowed. Switching WinUAE to exclusive mode
// would replace the presentation target and lose the Intuition crop.
static void toggleScreen(AmigaMonitor* mon) {
    HWND h=state.owner;
    if (!h || IsIconic(h) || mon->in_sizemove) return;
    MONITORINFO display{};
    display.cbSize=sizeof(display);
    if (!GetMonitorInfoW(MonitorFromWindow(h,MONITOR_DEFAULTTONEAREST),&display)) return;
    const UINT flags=SWP_NOACTIVATE | SWP_NOZORDER | SWP_FRAMECHANGED | SWP_NOSENDCHANGING;
    ++mon->in_sizemove;
    if (wsa_scale::borderless(h)) {
        RemovePropW(h,wsa_scale::screenProp);
        SetWindowLongPtrW(h,GWL_STYLE,state.style);
        if (state.detached && SetMenu(h,state.detached)) state.detached=nullptr;
        SetWindowPos(h,nullptr,0,0,0,0,flags | SWP_NOSIZE | SWP_NOMOVE);
        SetWindowPlacement(h,&state.placement);
    } else {
        state.placement.length=sizeof(state.placement);
        if (!GetWindowPlacement(h,&state.placement) ||
            !SetPropW(h,wsa_scale::screenProp,reinterpret_cast<HANDLE>(1))) {
            --mon->in_sizemove;
            return;
        }
        if (IsZoomed(h)) ShowWindow(h,SW_RESTORE);
        state.style=GetWindowLongPtrW(h,GWL_STYLE);
        HMENU bar=GetMenu(h);
        if (bar && SetMenu(h,nullptr)) state.detached=bar;
        SetWindowLongPtrW(h,GWL_STYLE,(state.style & ~LONG_PTR(WS_OVERLAPPEDWINDOW)) | WS_POPUP);
        const auto& r=display.rcMonitor;
        SetWindowPos(h,nullptr,r.left,r.top,r.right-r.left,r.bottom-r.top,flags);
    }
    --mon->in_sizemove;
    wsa_scale::settling=0;
    wsa_scale::reposition=true;
    InvalidateRect(h,nullptr,TRUE);
}

static void apply(UINT id, bool automatic = false) {
    if (id==nextScale) {
        wsa_scale::cycle(state.owner);
        return;
    }
    if (id == floppyTurbo) {
        changed_prefs.floppy_speed = changed_prefs.floppy_speed == 0 ? 100 : 0;
        set_config_changed();
        prefs::set(prefs::turbo, changed_prefs.floppy_speed == 0);
        return;
    }
    if (id == lockCursor || id == driveLeds || id == hideFullscreen || id == driveSounds) {
        auto key = id==lockCursor ? prefs::lock : id==driveLeds ? prefs::leds :
                   id==hideFullscreen ? prefs::hideFullscreen : prefs::sounds;
        prefs::set(key,!prefs::enabled(key));
        if (key==prefs::lock) state.released=false;
        if (key==prefs::sounds) wsa_drive_sound(prefs::enabled(key));
        return;
    }
    if (id == functionKeys) {
        functionMode = !functionMode;
        return;
    }
    if (id == fullView) {
        full = !GetPropW(state.owner, fullProperty);
        if (full) SetPropW(state.owner, fullProperty, reinterpret_cast<HANDLE>(1));
        else RemovePropW(state.owner, fullProperty);
        return;
    }
    if (id==scaleDpi || id==scaleFit || (id > scaleBase && id <= scaleBase + 5*16)) {
        wsa_scale::choose(state.owner, id==scaleFit ? wsa_scale::fitMode :
            id==scaleDpi ? wsa_scale::dpiMode : int(id-scaleBase)/16);
        return;
    }
    int port = 0;
    std::wstring device;
    if (id == windowsMouse || id == rawMouse) {
        int mouse = id == windowsMouse ? windowsMouseIndex() : 0;
        if (mouse < 0 || mouse >= inputdevice_get_device_total(IDTYPE_MOUSE)) return;
        device = L"mouse" + std::to_wstring(mouse);
    } else if (id == keyboardMouse) {
        device = L"kbd2";
    } else if (id == keypad) {
        device = L"kbd1";
        port = 1;
    } else if (id >= padBase) {
        const int index = (id - padBase) / 16;
        if (index >= padCount()) return;
        auto unique = inputdevice_get_device_unique_name(IDTYPE_JOYSTICK, index);
        if (!unique || !*unique || (!automatic && state.pads[index] != unique)) return; // Stale popup.
        device = L"joy" + std::to_wstring(index);
        port = 1;
    } else return;
    if (!inputdevice_joyport_config(&changed_prefs, device.c_str(), nullptr, port,
            port ? JSEM_MODE_JOYSTICK : JSEM_MODE_MOUSE, 0, 0, 0, false)) return;
    if (!port) {
        // Keep relative input for games. Mousehack competes with arrow input.
        changed_prefs.input_tablet = (id == windowsMouse &&
            (changed_prefs.input_mouse_untrap & MOUSEUNTRAP_MAGIC)) ? TABLET_MOUSEHACK : TABLET_OFF;
    } else if (!automatic) {
        keypadChosen = id == keypad;
        chosenPad = keypadChosen ? L"" : state.pads[(id - padBase) / 16];
    }
    inputdevice_validate_jports(&changed_prefs, port, nullptr);
    // Let WinUAE synchronize input_tablet at vsync. Rebuild port bindings
    // and reacquire just the devices selected by the focused instance.
    inputdevice_updateconfig(&changed_prefs, &currprefs);
    if (focus) inputdevice_acquire(mouseactive ? TRUE : FALSE);
}

// Run after WinUAE has enumerated and remapped the devices. Rebuilding
// bindings clears held input, so leave a working selection alone.
static void selectPad() {
    const int current = changed_prefs.jports[1].jd[0].id;
    int target = -1;
    if (!keypadChosen) {
        const int count = padCount();
        for (int i = 0; i < count; ++i) {
            auto unique = inputdevice_get_device_unique_name(IDTYPE_JOYSTICK, i);
            auto name = inputdevice_get_device_name(IDTYPE_JOYSTICK, i);
            if (!unique || !*unique || !name || !*name) continue;
            if (chosenPad.empty() ? !wsa_gamepad(i) : chosenPad != unique) continue;
            if (current == JSEM_JOYS + i) return;
            if (target < 0) target = i;
        }
    }
    if (target >= 0) apply(padBase + 16 * target, true);
    else if (current != JSEM_KBDLAYOUT) apply(keypad, true);
}

static void poll(AmigaMonitor* mon) {
    static const bool enabled = wsa_portable();
    if (!enabled || !mon->hMainWnd || isfullscreen() != 0) {
        if (state.confined) unclip();
        return;
    }
    if (padsChanged) {
        padsChanged = false;
        selectPad();
    }
    if (state.owner != mon->hMainWnd) {
        unclip();
        HMENU system = GetSystemMenu(mon->hMainWnd, FALSE);
        if (!system) return;
        HMENU menu = CreatePopupMenu();
        if (!menu) return;
        if (!InsertMenuW(system, 0, MF_BYPOSITION | MF_POPUP, reinterpret_cast<UINT_PTR>(menu),
                         L"&Amiga (WSA)")) {
            DestroyMenu(menu);
            return;
        }
        InsertMenuW(system, 1, MF_BYPOSITION | MF_SEPARATOR, 0, nullptr);
        state.owner = mon->hMainWnd;
        state.menu = menu;
        if (prefs::enabled(prefs::sounds)) wsa_drive_sound(true);
        if (full) SetPropW(state.owner, fullProperty, reinterpret_cast<HANDLE>(1));
        populate();
    }
    const UINT command = state.pending;
    if (command) {
        state.pending = 0;
        if (command==toggleDisplay) toggleScreen(mon);
        else apply(command);
    }
    confine(mon);
}
}

void wsa_unlock_cursor() {
    wsa_controls::release();
}

// Input backends also report the physical Return key to the guest. Keep
// both halves of an Alt+Enter stroke on the host even if Alt is released first.
bool wsa_return_key(bool down, bool alt) {
    static bool held=false;
    if (!down) {
        bool consumed=held;
        held=false;
        return consumed;
    }
    if (alt && wsa_controls::state.owner && !isfullscreen()) held=true;
    return held;
}

// The upstream integer filter measures in hires, doubled scanlines. Its
// 1.0, 2.0, ... steps miss odd multiples of the original low-res raster.
int wsa_native_scale() {
    return wsa_controls::state.owner ? wsa_controls::scale() : 0;
}

// Remember the choice on key-down so a menu change cannot leave a
// modifier held in the guest. The caller only supplies F9 and F10.
int wsa_amiga_key(int code, int down) {
    static bool held[2] = {};
    const int index = code - 0x58;
    if (down) held[index] = wsa_controls::state.owner && wsa_controls::functionMode;
    if (!held[index]) return code;
    if (!down) held[index] = false;
    return 0x66 + index;
}
