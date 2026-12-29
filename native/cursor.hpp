// WinUAE's Win32 thread owns every cursor handle. Only poll() reads Amiga
// memory. Denise gets a single render-only flag, never a guest address.
#pragma once
#include <atomic>
#include <cstdint>

std::atomic_bool wsa_hide_pointer{false};
extern int sprite_0_width, sprite_0_height;
extern uae_u32 sprite_0_colors[4];
extern int wsa_sprite_x, wsa_sprite_y;
extern uae_u32 wsa_sprite_frame;
extern void wsa_mouse_delta(int device, int axis, int delta);

namespace wsa_cursor {
struct Shape {
    int width, height, x, y, scale;
    std::uint32_t rgb[4];
    unsigned char data[64*4];
    bool operator==(const Shape&) const = default;
};

// Classic intuition.library SetPointer(). The first long is reserved for
// hardware control. Read this window's bitmap, never arbitrary sprite data.
template<class Memory>
static Shape sample(const Memory& m, std::uint32_t window, int scale, const uae_u32* colors) {
    if (!window || !m.valid(window, 82, false)) return {};
    auto byteAt = [&](unsigned offset) { return m.byte(window + offset); };
    std::uint32_t data = 0;
    for (unsigned i = 74; i < 78; ++i) data = (data << 8) | byteAt(i);
    int h = byteAt(78), w = byteAt(79);
    if (!data || (data & 1) || w < 1 || w > 16 || h < 1 || h > 64 ||
            !m.valid(data, 4 + 4*h, true)) return {};
    Shape s{};
    s.width = w;
    s.height = h;
    s.scale = scale >= 1 && scale <= wsa_scale::limit ? scale : 2;
    int x = -std::int8_t(byteAt(80)), y = -std::int8_t(byteAt(81));
    s.x = x >= 0 && x < w ? x : 0;
    s.y = y >= 0 && y < h ? y : 0;
    for (int i = 1; i < 4; ++i) s.rgb[i] = 0xff000000u | (colors[i] & 0x00ffffffu);
    for (int i = 0; i < 4*h; ++i) s.data[i] = static_cast<unsigned char>(m.byte(data+4+i));
    return s;
}

static HCURSOR create(const Shape& s) {
    if (!s.width || !s.height) return nullptr;
    int w = s.width*s.scale, h = s.height*s.scale;
    BITMAPINFO info{};
    auto& header = info.bmiHeader;
    header.biSize = sizeof header;
    header.biWidth = w;
    header.biHeight = -h;
    header.biPlanes = 1;
    header.biBitCount = 32;
    header.biCompression = BI_RGB;
    void* bits = nullptr;
    HBITMAP image = CreateDIBSection(nullptr, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (!image) return nullptr;
    auto pixels = static_cast<std::uint32_t*>(bits);
    bool visible = false;
    for (int y = 0; y < h; ++y) {
        const auto* row = s.data + (y/s.scale)*4;
        for (int x = 0; x < w; ++x) {
            int sx = x/s.scale;
            unsigned bit = 0x80 >> (sx & 7);
            unsigned index = (row[sx/8] & bit ? 1 : 0) | (row[2+sx/8] & bit ? 2 : 0);
            *pixels++ = s.rgb[index];
            visible |= index != 0;
        }
    }
    HCURSOR result = nullptr;
    if (visible) {
        // A 1-bit mask is still required for a 32-bit alpha cursor.
        std::vector<BYTE> empty(((w+15)/16)*2*h, 0);
        ICONINFO ii{};
        ii.xHotspot = s.x*s.scale;
        ii.yHotspot = s.y*s.scale;
        ii.hbmColor = image;
        ii.hbmMask = CreateBitmap(w, h, 1, 1, empty.data());
        if (ii.hbmMask) {
            result = CreateIconIndirect(&ii);
            DeleteObject(ii.hbmMask);
        }
    }
    DeleteObject(image);
    return result;
}

static bool enabled() {
    static const bool on = [] {
        wchar_t value[2];
        return GetEnvironmentVariableW(L"WSA_CURSOR",value,2) == 1 && value[0] == L'1';
    }();
    return on;
}

static bool integrated(int monid) {
    return !monid && enabled() && currprefs.input_tablet == TABLET_MOUSEHACK &&
        (currprefs.input_mouse_untrap & MOUSEUNTRAP_MAGIC) && isfullscreen() == 0 &&
        !adisplays[0].picasso_on;
}

static HCURSOR custom, preferred;
static Shape last{};
static ULONGLONG next;

// The guest driver can still send heartbeats after a game takes over
// the display and starts reading JOY0DAT directly.
static bool direct, hidden;
static bool hardware() { return direct || !mousehack_alive(); }

struct Motion {
    HWND child{};
    int device{}, scale{}, x{}, y{}, dx{}, dy{};
    uae_u32 sent{};
};
static Motion motion;

// JOY0DAT has wrapping 8-bit counters. Spread large jumps on entry over
// multiple frames, even if the host stops moving immediately.
static void drain() {
    if (!motion.child || motion.sent == timeframes || (!motion.dx && !motion.dy)) return;
    motion.sent = timeframes;
    auto axis = [](int i, int& pending) {
        int step = pending < -64 ? -64 : pending > 64 ? 64 : pending;
        if (step) wsa_mouse_delta(motion.device, i, step);
        pending -= step;
    };
    axis(0, motion.dx);
    axis(1, motion.dy);
}

static bool move(AmigaMonitor* mon, int device, int x, int y) {
    if (!integrated(mon->monitor_id) || !hardware()) {
        motion = {};
        return false;
    }
    int k = wsa_controls::scale();
    // WinUAE includes the hovered render child in isfocus() for an
    // uncaptured mouse. Crossing into it must not require a click.
    if (!isfocus() || device < 0 || !k || mon->in_sizemove || wsa_menu::state.tracking) {
        motion = {};
        return true;
    }
    // Quantize positions so subpixel steps accumulate at any integer scale.
    int px = x/k, py = y/k;
    if (motion.child != mon->hAmigaWnd || motion.device != device || motion.scale != k) {
        motion = {mon->hAmigaWnd, device, k, px, py, 0, 0, timeframes - 1};
        // On entry, line up with a current small hardware pointer. Don't
        // steer a moving sprite on subsequent frames or assume that a
        // trainer with no sprite has an absolute cursor.
        if (!currprefs.cpu_thread && timeframes - wsa_sprite_frame <= 1 &&
            sprite_0_width == 16 && sprite_0_height == 16) {
            float dx,dy,mx,my;
            getfilteroffset(0,&dx,&dy,&mx,&my);
            if (mx >= 0.5f && my >= 0.5f && mx <= 12 && my <= 12 &&
                dx >= -4096 && dx <= 4096 && dy >= -4096 && dy <= 4096) {
                // The render child is uncropped. Convert hires output to
                // low-res sprite beam units, allowing for sprite fetch delay.
                motion.dx = coord_native_to_amiga_x(int(x/mx-dx))/2 - 2 - wsa_sprite_x;
                motion.dy = coord_native_to_amiga_y(int(y/my-dy)) - wsa_sprite_y;
            }
        }
    } else {
        motion.dx += px-motion.x;
        motion.dy += py-motion.y;
        motion.x = px;
        motion.y = py;
    }
    drain();
    return true;
}

static HCURSOR preference() {
    wchar_t file[MAX_PATH];
    DWORD len = GetEnvironmentVariableW(L"WSA_CURSOR_FILE", file, MAX_PATH);
    if (len < 7 || len >= MAX_PATH || file[1] != L':' || file[2] != L'\\' ||
        (_wcsicmp(file+len-4, L".cur") && _wcsicmp(file+len-4, L".ani"))) return nullptr;
    return LoadCursorFromFileW(file);
}

static void hideHostCursor() {
    hidden = true;
    if (GetCursor()) SetCursor(nullptr);
}

static void show() {
    hidden = hardware() || wsa_controls::hideHost();
    HCURSOR cursor = hidden ? nullptr : custom ? custom : preferred ? preferred : LoadCursorW(nullptr, IDC_ARROW);
    if (GetCursor() != cursor) SetCursor(cursor);
}

static void leave() {
    motion = {};
    if (hidden && !GetCursor()) SetCursor(LoadCursorW(nullptr, IDC_ARROW));
    hidden = false;
}

static void discard(HCURSOR& owned) {
    if (!owned) return;
    if (GetCursor() == owned) SetCursor(LoadCursorW(nullptr, IDC_ARROW));
    DestroyCursor(owned);
    owned = nullptr;
}

static void reset() {
    leave();
    direct = false;
    wsa_hide_pointer.store(false, std::memory_order_relaxed);
    discard(custom);
    discard(preferred);
    last = {};
    next = 0;
}

static void poll(AmigaMonitor* mon) {
    if (!enabled()) return;
    HWND child = mon->hAmigaWnd;
    if (!child || GetWindowThreadProcessId(child, nullptr) != GetCurrentThreadId()) return;
    if (!integrated(mon->monitor_id) || quit_program) {
        if (next || motion.child) reset();
        if (!quit_program && wsa_controls::hideHost()) {
            // Keyboard and raw mouse modes still have a Windows pointer
            // when uncaptured. Include the fullscreen letterbox.
            POINT p{};
            if (!wsa_menu::state.tracking && !GetCapture() && GetCursorPos(&p)) {
                HWND under=WindowFromPoint(p);
                if (under==child || under==mon->hMainWnd) hideHostCursor();
            }
        } else if (hidden) leave();
        return;
    }
    if (!isfocus() || mon->in_sizemove || wsa_menu::state.tracking || !hardware() ||
        motion.child != child || motion.scale != wsa_controls::scale()) motion = {};
    drain();
    auto now = GetTickCount64();
    if (now < next) return;
    if (!next) preferred = preference();
    next = now + 24;
    Shape shape{};
    bool hide = false;
    direct = false;
    if (!currprefs.cpu_thread && mousehack_alive()) {
        wsa_menu::Banks banks;
        auto window = wsa_menu::Reader<wsa_menu::Banks>(banks).activeWindow();
        direct = !window;
        // Fullscreen host hiding leaves the Amiga sprite on the raster.
        if (window && !wsa_controls::hideHost() && sprite_0_height > 0 && sprite_0_height <= 64 &&
            (sprite_0_width == 16 || sprite_0_width == 32 || sprite_0_width == 64)) {
            hide = true;
            shape = sample(banks, window, wsa_controls::scale(), sprite_0_colors);
        }
    }
    wsa_hide_pointer.store(hide, std::memory_order_relaxed);
    if (!(last == shape)) {
        discard(custom);
        custom = create(shape);
        last = shape;
    }
    // Refresh a stationary pointer when the application changes tools.
    // Windows owns the non-client area, menu loop and all other windows.
    POINT p{};
    RECT rect{};
    if (!wsa_menu::state.tracking && !mon->in_sizemove && !GetCapture() && GetCursorPos(&p)) {
        HWND under = WindowFromPoint(p);
        if (under == child && ScreenToClient(child, &p) && GetClientRect(child, &rect) &&
            PtInRect(&rect, p)) show();
        else if (under == mon->hMainWnd && wsa_controls::hideHost()) hideHostCursor();
    }
}
}
