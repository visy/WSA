// Read-only snapshot of classic, 2-byte-aligned, big-endian Intuition data.
// Public layouts: exec/{execbase,libraries}.i, intuition/{intuitionbase,intuition,screens}.i
// https://d0.se/include/intuition/intuition.i
#pragma once
#include <cstdint>
#include <string>
#include <vector>

namespace wsa_menu {
using Address = std::uint32_t;
constexpr unsigned itemLimit = 384;
constexpr unsigned commandBase = 0xd000;

struct Entry {
    Address guest = 0;
    std::wstring name;
    bool enabled = false, checked = false, separator = false;
    int rawKey = -1;
    unsigned command = 0;
    std::vector<Entry> children;
    bool operator==(const Entry&) const = default;
};

struct Snapshot {
    Address window = 0;
    std::wstring title;
    std::vector<Entry> menus;
    bool sameActions(const Snapshot& other) const {
        return window && window == other.window && menus == other.menus;
    }
};

// Physical Amiga key numbers for the standard US keymap. Do not guess
// shifted, national or dead keys. They remain selectable inside the guest.
inline int keyFor(unsigned c) {
    constexpr int letters[] = {
        0x20,0x35,0x33,0x22,0x12,0x23,0x24,0x25,0x17,0x26,0x27,0x28,0x37,
        0x36,0x18,0x19,0x10,0x13,0x21,0x14,0x16,0x34,0x11,0x32,0x15,0x31
    };
    if (c >= 'a' && c <= 'z') c -= 32;
    if (c >= 'A' && c <= 'Z') return letters[c-'A'];
    if (c >= '1' && c <= '9') return int(c-'0');
    switch (c) {
        case '0': return 0x0a;
        case '-': return 0x0b;
        case '=': return 0x0c;
        case '[': return 0x1a;
        case ']': return 0x1b;
        case ',': return 0x38;
        case '.': return 0x39;
        case '/': return 0x3a;
        default: return -1;
    }
}

inline int lookup(const std::vector<Entry>& rows, unsigned id) {
    for (const auto& row : rows) {
        if (!row.enabled) continue;
        if (row.children.empty()) {
            if (id && row.command == id) return row.rawKey;
        } else {
            int k = lookup(row.children, id);
            if (k >= 0) return k;
        }
    }
    return -1;
}

inline unsigned shortcut(const std::vector<Entry>& rows, int key) {
    for (const auto& row : rows) {
        if (!row.enabled) continue;
        if (row.children.empty()) {
            if (row.rawKey == key) return row.command;
        } else if (auto id = shortcut(row.children, key)) {
            return id;
        }
    }
    return 0;
}

template<class Send>
inline bool dispatch(const Snapshot& displayed, const Snapshot& now, unsigned id, Send send) {
    if (!displayed.sameActions(now)) return false;
    int key = lookup(now.menus, id);
    if (key < 0) return false;
    constexpr int rightAmiga = 0x67;
    send(rightAmiga, 1);
    send(key, 1);
    send(key, 0);
    send(rightAmiga, 0);
    return true;
}

struct Invalid {};

inline bool genericTitle(const std::wstring& title) {
    std::wstring lower = title;
    for (auto& c : lower) if (c >= L'A' && c <= L'Z') c += L'a' - L'A';
    // Keep application names such as AROSPaint. Workbench often appends
    // version and memory counters, which can change continuously.
    for (const auto* shell : {L"aros", L"workbench", L"workbook", L"amiga workbench"}) {
        std::wstring prefix = shell;
        if (lower == prefix) return true;
        if (!lower.starts_with(prefix)) continue;
        auto rest = lower.substr(prefix.size());
        if (rest.starts_with(L" -") || rest.starts_with(L":") || rest.starts_with(L" (") ||
            rest.starts_with(L" [") || rest.starts_with(L" screen") || rest.starts_with(L" desktop") ||
            rest.starts_with(L" workbench") || rest.starts_with(L" workbook") ||
            rest.starts_with(L" public screen") ||
            (rest.size() > 1 && rest[0] == L' ' && rest[1] >= L'0' && rest[1] <= L'9'))
            return true;
    }
    return false;
}

template<class Memory>
class Reader {
    const Memory& memory;
    unsigned count = 0;
    unsigned keyCount[128]{};

    void structure(Address p, unsigned n) const {
        if (p < 0x100 || (p & 1) || p > UINT32_MAX - n || !memory.valid(p, n, false))
            throw Invalid{};
    }
    // Read only within a structure already validated above. Byte access
    // also works when a longword crosses a WinUAE 64 KiB bank boundary.
    unsigned word(Address p) const {
        return (unsigned(memory.byte(p)) << 8) | memory.byte(p+1);
    }
    Address ptr(Address p) const {
        return (Address(word(p)) << 16) | word(p+2);
    }
    std::wstring text(Address p, unsigned limit) const {
        std::wstring result;
        if (!p) return result;
        for (unsigned i = 0; i <= limit; ++i, ++p) {
            if (p < 0x100 || !memory.valid(p, 1, true)) throw Invalid{};
            unsigned c = memory.byte(p);
            if (!c) {
                while (!result.empty() && result.back() == L' ') result.pop_back();
                return result;
            }
            if (c == 9) c = ' ';
            if (c < 32 || (c >= 127 && c < 160)) throw Invalid{};
            if (c != ' ' || !result.empty()) result += wchar_t(c);
        }
        throw Invalid{};
    }
    std::wstring captionText(Address p) const {
        try {
            auto value = text(p, 160);
            if (!genericTitle(value)) return value;
        } catch (const Invalid&) {
            // A stale title pointer must not hide a valid menu.
        }
        return {};
    }
    Address intuition() const {
        if (!memory.valid(4, 4, false)) return 0;
        Address exec = ptr(4);
        structure(exec, 382);
        Address lib = ptr(exec+378); // ExecBase.LibList.lh_Head
        for (unsigned i = 0; i < 128 && lib && lib != exec+382; ++i) {
            structure(lib, 22);
            if (memory.byte(lib+8) == 9 && text(ptr(lib+10), 80) == L"intuition.library") {
                structure(lib, 64);
                return word(lib+20) >= 30 ? lib : 0;
            }
            lib = ptr(lib);
        }
        return 0;
    }
    Address active() const {
        Address lib = intuition();
        if (!lib) return 0;
        Address w = ptr(lib+52), screen = ptr(lib+56);
        if (!w || !screen) return 0;
        structure(screen, 8);
        structure(w, 86);
        if (ptr(w+46) != screen || !word(w+8) || !word(w+10)) return 0;
        // Don't reflect an obscured screen's controls over a custom screen.
        if (ptr(lib+60) && ptr(lib+60) != screen) return 0;
        return w;
    }
    std::vector<Entry> items(Address p, bool sub, bool parentEnabled) {
        std::vector<Entry> rows;
        for (; p; p = ptr(p)) {
            if (rows.size() >= (sub ? 31u : 63u) || ++count > itemLimit) throw Invalid{};
            structure(p, 34);
            Entry row;
            row.guest = p;
            unsigned f = word(p+12);
            row.enabled = parentEnabled && (f & 0x10);
            row.checked = (f & 0x101) == 0x101;
            Address fill = ptr(p+18);
            if ((f & 2) && fill) {
                structure(fill, 20);
                row.name = text(ptr(fill+12), 96);
            }
            if (row.name.empty()) {
                row.separator = !(f & 0x10) || word(p+10) <= 3;
                row.enabled = false;
                if (!row.separator) row.name = L"(Image)";
            }
            if (Address child = ptr(p+28)) {
                if (sub) throw Invalid{}; // classic Intuition has just one sublevel
                row.children = items(child, true, row.enabled);
            } else {
                unsigned c = memory.byte(p+26);
                row.rawKey = (f & 4) ? keyFor(c) : -1;
                if (row.rawKey < 0) row.enabled = false;
                if (row.enabled) {
                    ++keyCount[row.rawKey];
                    row.command = commandBase + count;
                    row.name += L"\tRight Amiga+";
                    row.name += wchar_t(c >= 'a' && c <= 'z' ? c-32 : c);
                }
            }
            rows.push_back(std::move(row));
        }
        return rows;
    }
    void disableDuplicates(std::vector<Entry>& rows) {
        for (auto& row : rows) {
            if (row.rawKey >= 0 && keyCount[row.rawKey] != 1) row.enabled = false;
            disableDuplicates(row.children);
        }
    }

public:
    bool screenSize(int& width, int& height) const {
        try {
            Address lib = intuition();
            if (!lib) return false;
            Address screen = ptr(lib+60);
            structure(screen, 16);
            if (word(screen+8) || word(screen+10)) return false;
            width=word(screen+12);
            height=word(screen+14);
            return width>=160 && height>=100 && width<=2048 && height<=1536;
        } catch (const Invalid&) { return false; }
    }
    explicit Reader(const Memory& m) : memory(m) {}
    Snapshot read() {
        Snapshot result;
        try {
            Address w = active();
            if (!w) return result;
            result.window = w;
            result.title = captionText(ptr(w+32));
            if (result.title.empty()) {
                // active() has already matched WScreen to the front screen.
                // The public Screen.Title APTR follows sc_Flags at byte 22.
                Address screen = ptr(w+46);
                if (screen <= UINT32_MAX-26 && memory.valid(screen, 26, false))
                    result.title = captionText(ptr(screen+22));
            }
            // A requester blocks interaction. RMBTRAP windows own the right
            // button and frequently implement a private command protocol.
            if (word(w+44) || (ptr(w+24) & 0x10000)) return result;
            for (Address m = ptr(w+28); m; m = ptr(m)) {
                if (result.menus.size() == 31) throw Invalid{};
                structure(m, 30);
                Entry menu;
                menu.guest = m;
                menu.name = text(ptr(m+14), 64);
                if (menu.name.empty()) throw Invalid{};
                menu.enabled = (word(m+12) & 1) != 0;
                menu.children = items(ptr(m+18), false, menu.enabled);
                if (menu.children.empty()) menu.enabled = false;
                result.menus.push_back(std::move(menu));
            }
            disableDuplicates(result.menus);
        } catch (const Invalid&) {
            // A guest may be replacing a menu or closing its window mid-frame.
            // Never dispatch from a partially read list.
            result.menus.clear();
        }
        return result;
    }
};
} // namespace wsa_menu
