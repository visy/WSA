// Win32 system menu controls for each WSA host. Keep commands separate
// from the guest's own Intuition bar and apply them on the frame thread.
#pragma once
#include <string>

namespace wsa_controls {
constexpr UINT windowsMouse = 0xb000, keyboardMouse = 0xb010, rawMouse = 0xb020;
constexpr UINT keypad = 0xb030, fullView = 0xb040, functionKeys = 0xb050;
constexpr UINT scaleBase = 0xb100, padBase = 0xb200;
constexpr int width = 376, height = 288;
constexpr const wchar_t* fullProperty = L"WSA.FullScreenView";

struct State {
    HWND owner = nullptr;
    HMENU menu = nullptr;
    UINT pending = 0;
    std::wstring pads[MAX_INPUT_DEVICES];
};
static State state;
static bool full = false, functionMode = false;

static int scale() {
    auto& size = changed_prefs.gfx_monitor[0].gfx_size_win;
    const int factor = size.width / width;
    return factor >= 1 && factor <= 5 && size.width == factor * width &&
        size.height == factor * height ? factor : 0;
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
    item(0, L"Window scale");
    for (int i = 1; i <= 5; ++i) {
        auto label = L"&" + std::to_wstring(i) + L"\u00d7  \u00b7  " +
            std::to_wstring(i*width) + L" \u00d7 " + std::to_wstring(i*height);
        item(scaleBase + i*16, label.c_str(), scale() == i);
    }
    separator();
    item(fullView, L"Show &full Amiga screen", GetPropW(state.owner, fullProperty) != nullptr);
    separator();
    item(0, L"Insert / Home  \u00b7  Left / Right Amiga");
    item(0, L"Page Down  \u00b7  Help");
    item(functionKeys, L"Use F&9 / F10 as Left / Right Amiga", functionMode);
}

static bool message(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    if (!state.owner || hwnd != state.owner) return false;
    if (msg == WM_NCDESTROY) {
        RemovePropW(hwnd, fullProperty);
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
        if ((id >= windowsMouse && id <= functionKeys) ||
            (id > scaleBase && id <= scaleBase + 5*16) ||
            (id >= padBase && id < padBase + 16*MAX_INPUT_DEVICES)) {
            state.pending = id;
            return true;
        }
    }
    return false;
}

static void apply(UINT id) {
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
    if (id > scaleBase && id <= scaleBase + 5*16) {
        const int factor = (id - scaleBase) / 16;
        if (IsZoomed(state.owner)) ShowWindow(state.owner, SW_RESTORE);
        auto& size = changed_prefs.gfx_monitor[0].gfx_size_win;
        size.width = factor * width;
        size.height = factor * height;
        set_config_changed();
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
        if (index >= padCount() || state.pads[index].empty()) return;
        auto unique = inputdevice_get_device_unique_name(IDTYPE_JOYSTICK, index);
        if (!unique || state.pads[index] != unique) return; // Changed while tracking.
        device = L"joy" + std::to_wstring(index);
        port = 1;
    } else return;
    if (!inputdevice_joyport_config(&changed_prefs, device.c_str(), nullptr, port,
            port ? JSEM_MODE_JOYSTICK : JSEM_MODE_MOUSE, 0, 0, 0, false)) return;
    if (!port) {
        // Keep relative input for games. Mousehack competes with arrow input.
        changed_prefs.input_tablet = (id == windowsMouse &&
            (changed_prefs.input_mouse_untrap & MOUSEUNTRAP_MAGIC)) ? TABLET_MOUSEHACK : TABLET_OFF;
    }
    inputdevice_validate_jports(&changed_prefs, port, nullptr);
    // Let WinUAE synchronize input_tablet at vsync. Rebuild port bindings
    // and reacquire just the devices selected by the focused instance.
    inputdevice_updateconfig(&changed_prefs, &currprefs);
    if (focus) inputdevice_acquire(mouseactive ? TRUE : FALSE);
}

static void poll(AmigaMonitor* mon) {
    static const bool enabled = wsa_portable();
    if (!enabled || !mon->hMainWnd || isfullscreen() != 0) return;
    if (state.owner != mon->hMainWnd) {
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
        if (full) SetPropW(state.owner, fullProperty, reinterpret_cast<HANDLE>(1));
        populate();
    }
    const UINT command = state.pending;
    if (command) {
        state.pending = 0;
        apply(command);
    }
}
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
