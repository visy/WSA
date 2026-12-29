// Included from WinUAE's od-win32/win32.cpp. Only the frame callback may
// inspect guest state or send input. The window procedure just queues IDs.
#pragma once
#include "intuition.hpp"
#ifndef WSA_MENU_TEST
#include "inputdevice.h"
#endif

namespace wsa_menu {
inline bool enabled() {
    static const bool on = [] {
        TCHAR b[2];
        return GetEnvironmentVariable(_T("WSA_INTUITION"), b, 2) == 1 && b[0] == _T('1');
    }();
    return on;
}

struct Banks {
    bool valid(Address p, unsigned n, bool text) const {
        if (!n || p > UINT32_MAX - (n-1)) return false;
        while (n) {
            unsigned index = bankindex(p);
            if (index >= MEMORY_BANKS || (currprefs.address_space_24 && index >= 256)) return false;
            const auto* bank = mem_banks[index];
            // Kickstart library names and immutable text can reside in ROM.
            // No custom, CIA, RTG, unmapped, or emulator control registers.
            if (!bank || (bank->flags & (ABFLAG_IO | ABFLAG_RTG)) ||
                !(bank->flags & (text ? ABFLAG_RAM | ABFLAG_ROM : ABFLAG_RAM))) return false;
            unsigned chunk = 0x10000 - (p & 0xffff);
            if (chunk > n) chunk = n;
            if (!valid_address(p, chunk)) return false;
            p += chunk;
            n -= chunk;
        }
        return true;
    }
    unsigned byte(Address p) const { return get_byte(p); }
};

struct State {
    HWND owner = nullptr;
    HMENU bar = nullptr;
    Snapshot displayed;
    ULONGLONG next = 0;
    unsigned pending = 0;
    bool tracking = false, updating = false, refresh = false;
    bool consumed[128] = {};
};
static State state;

static std::wstring caption(const std::wstring& guest, const wchar_t* base) {
    if (!guest.empty()) return guest;
    return base && base[0] ? base : L"Amiga";
}

static bool title(HWND hwnd, const wchar_t* base) {
    if (!enabled() || state.owner != hwnd || state.displayed.title.empty()) return false;
    SetWindowTextW(hwnd, caption(state.displayed.title, base).c_str());
    return true;
}

static bool message(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    if (hwnd != state.owner) return false;
    if (msg == WM_NCDESTROY) {
        // Windows destroys the attached bar and its children with the HWND.
        state = {};
    } else if (msg == WM_ENTERMENULOOP) {
        state.tracking = true;
    } else if (msg == WM_EXITMENULOOP) {
        state.tracking = false;
    } else if (msg == WM_COMMAND && !lp && !HIWORD(wp) && state.bar &&
               LOWORD(wp) > commandBase && LOWORD(wp) <= commandBase + itemLimit) {
        if (!state.updating && GetMenu(hwnd) == state.bar) state.pending = LOWORD(wp);
        return true;
    }
    return false;
}

static HMENU build(const std::vector<Entry>& entries, bool top) {
    HMENU menu = top ? CreateMenu() : CreatePopupMenu();
    if (!menu) return nullptr;
    for (const auto& entry : entries) {
        UINT flags = entry.enabled ? MF_ENABLED : MF_GRAYED;
        if (entry.checked) flags |= MF_CHECKED;
        if (entry.separator) flags |= MF_SEPARATOR;
        std::wstring escaped;
        for (auto c : entry.name) {
            if (c == L'&') escaped += L'&';
            escaped += c;
        }
        if (entry.enabled && entry.command && !escaped.empty() &&
            escaped.back() >= L'A' && escaped.back() <= L'Z') {
            const auto shortcut = escaped.rfind(L"\tRight Amiga+");
            if (shortcut != std::wstring::npos)
                escaped.replace(shortcut, escaped.size() - shortcut - 1, L"\tCtrl+");
        }
        HMENU sub = nullptr;
        UINT_PTR id = entry.command;
        if (!entry.separator && (top || !entry.children.empty())) {
            sub = build(entry.children, false);
            if (!sub) { DestroyMenu(menu); return nullptr; }
            id = reinterpret_cast<UINT_PTR>(sub);
            flags |= MF_POPUP;
        }
        if (!AppendMenuW(menu, flags, id, escaped.c_str())) {
            if (sub) DestroyMenu(sub);
            DestroyMenu(menu);
            return nullptr;
        }
    }
    return menu;
}

static bool replace(AmigaMonitor* mon, const std::vector<Entry>& entries) {
    HWND hwnd = state.owner;
    if (GetMenu(hwnd) != state.bar) return false; // never replace another owner's menu
    HMENU bar = entries.empty() ? nullptr : build(entries, true);
    if (!entries.empty() && !bar) return false;
    RECT before{}, after{}, outer{};
    GetClientRect(hwnd, &before);
    GetWindowRect(hwnd, &outer);
    ++mon->in_sizemove;
    if (!SetMenu(hwnd, bar)) {
        --mon->in_sizemove;
        if (bar) DestroyMenu(bar);
        return false;
    }
    if (state.bar) DestroyMenu(state.bar); // detached by successful SetMenu
    state.bar = bar;
    DrawMenuBar(hwnd);
    GetClientRect(hwnd, &after);
    // Keep the child render surface intact, including a wrapping menu row.
    int delta = before.bottom - after.bottom;
    if (delta && !IsIconic(hwnd)) {
        mon->window_extra_height += delta;
        if (!IsZoomed(hwnd))
            SetWindowPos(hwnd, nullptr, 0, 0, outer.right-outer.left, outer.bottom-outer.top+delta,
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSENDCHANGING);
    }
    --mon->in_sizemove;
    return true;
}

static void poll(AmigaMonitor* mon) {
    if (!enabled() || state.tracking || state.updating || mon->in_sizemove) return;
    HWND hwnd = mon->hMainWnd;
    if (!hwnd || GetWindowThreadProcessId(hwnd, nullptr) != GetCurrentThreadId()) return;
    if (IsIconic(hwnd) || isfullscreen() != 0 || pause_emulation || quit_program) {
        state.pending = 0;
        return;
    }
    ULONGLONG tick = GetTickCount64();
    if (tick < state.next) return;
    state.next = tick + 200;
    if (state.owner && state.owner != hwnd) return; // wait for old HWND's WM_NCDESTROY
    state.owner = hwnd;
    state.updating = true;
    Banks banks;
    // The launcher uses the single-threaded CPU. If the user changes that
    // in the emulator UI, stop sampling before the CPU can mutate a list.
    auto now = currprefs.cpu_thread ? Snapshot{} : Reader<Banks>(banks).read();
    unsigned request = state.pending;
    state.pending = 0;
    bool hidden=GetPropW(hwnd,L"WSA.Borderless")!=nullptr;
    if (!hidden && request && GetForegroundWindow() == hwnd &&
        !((GetKeyState(VK_CONTROL) | GetKeyState(VK_LWIN) | GetKeyState(VK_RWIN) |
           GetKeyState(VK_SHIFT) | GetKeyState(VK_MENU)) & 0x8000)) {
        dispatch(state.displayed, now, request, inputdevice_do_keyboard);
    }
    if (!hidden && (state.refresh || state.displayed.menus != now.menus) && !replace(mon, now.menus)) {
        state.updating = false;
        return;
    }
    state.refresh=hidden;
    bool changed = state.displayed.title != now.title;
    state.displayed = std::move(now);
    if (changed) SetWindowTextW(hwnd, caption(state.displayed.title, currprefs.config_window_title).c_str());
    state.updating = false;
}
} // namespace wsa_menu

// Translate only shortcuts in the active, enabled menu. Operating on
// WinUAE's translated key events works for both Raw Input and DirectInput.
// The physical Ctrl is already down; restore it after the Amiga chord.
bool wsa_menu_key(int code, int down, bool ctrlOnly) {
    using namespace wsa_menu;
    if (!state.owner || code < 0 || code >= 0x60) return false;
    if (!down) {
        const bool consumed = state.consumed[code];
        state.consumed[code] = false;
        return consumed;
    }
    if (state.consumed[code]) return true;
    if (!ctrlOnly || !state.bar || state.tracking || state.updating ||
        GetCurrentThreadId() != GetWindowThreadProcessId(state.owner, nullptr) ||
        GetForegroundWindow() != state.owner || GetMenu(state.owner) != state.bar ||
        GetTickCount64() > state.next + 200) return false;
    bool letter = false;
    for (unsigned c = 'A'; c <= 'Z'; ++c) {
        if (keyFor(c) == code) { letter = true; break; }
    }
    if (!letter) return false;
    const unsigned id = shortcut(state.displayed.menus, code);
    if (!id) return false;
    inputdevice_do_keyboard(0x63, 0);
    dispatch(state.displayed, state.displayed, id, inputdevice_do_keyboard);
    inputdevice_do_keyboard(0x63, 1);
    state.consumed[code] = true;
    return true;
}
