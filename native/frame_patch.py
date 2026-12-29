"""Defer WSA's first reveal, then clip to an Intuition client or active raster."""
from pathlib import Path
import sys
from patch import insert

src = Path(sys.argv[1])
win = src/'od-win32'
host = win/'win32.cpp'
text = host.read_text(encoding="utf-8")
text = insert(text, '#include "wsa_menu.hpp"', '#include "wsa_menu.hpp"\n#include "wsa_frame.hpp"')
anchor = '#include "wsa_controls.hpp"'
text = insert(text, anchor, anchor + '\n#include "wsa_scale_button.hpp"\n#include "wsa_drive_leds.hpp"')
anchor = 'wsa_menu::poll(&AMonitors[0]);'
text = insert(text, anchor, anchor + '''
    wsa_frame::poll(&AMonitors[0]);
    wsa_button::poll(AMonitors[0].hMainWnd);
    wsa_leds::poll(&AMonitors[0], wsa_portable() && wsa_preferences::enabled(wsa_preferences::leds));''')
anchor = 'if (wsa_controls::message(hWnd, message, wParam, lParam)) return 0;'
text = insert(text, anchor, anchor + '\n\tif (message == WM_WINDOWPOSCHANGED) wsa_button::sync(hWnd);')
# Don't reconfigure the swap chain to the cropped parent size on a title-bar drag.
text = insert(text, 'if (canstretch(mon)) {\n\t\t\t\t\tint w = mon->mainwin_rect',
                    'if (canstretch(mon) && !wsa_portable() && !GetPropW(hWnd, wsa_frame::prop)) {\n\t\t\t\t\tint w = mon->mainwin_rect')
anchor = 'if (canstretch(mon)) {\n\t\t\t\t\tSetForegroundWindow(hWnd);'
text = insert(text, anchor, anchor.replace('canstretch(mon)', 'canstretch(mon) && !(wsa_portable() && IsZoomed(hWnd))'))
anchor = 'if (!ClipCursor(&mon->amigawinclip_rect))'
text = insert(text, anchor, 'wsa_frame::clipmouse(mon);\n\t\t\t' + anchor)
# The parent receives clicks in the margins, where there are no guest pixels.
# Preserve release messages. Wheel coordinates are already screen-relative.
anchor = 'if (inresizing && message == WM_MOUSEMOVE) {'
text = insert(text, anchor, '''if (message >= WM_MOUSEFIRST && message <= WM_MOUSELAST &&
        wsa_scale::borderless(hWnd) && hWnd == mon->hMainWnd && wsa_frame::child == mon->hAmigaWnd) {
        switch (message) {
            case WM_MOUSEMOVE:
            case WM_LBUTTONDOWN: case WM_LBUTTONDBLCLK:
            case WM_RBUTTONDOWN: case WM_RBUTTONDBLCLK:
            case WM_MBUTTONDOWN: case WM_MBUTTONDBLCLK:
                return 0;
            case WM_MOUSEWHEEL: case WM_MOUSEHWHEEL: {
                POINT pt{GET_X_LPARAM(lParam), GET_Y_LPARAM(lParam)};
                if (WindowFromPoint(pt) != mon->hAmigaWnd) return 0;
                break;
            }
        }
    }
    ''' + anchor)
anchor = 'case WM_SYSKEYDOWN:\n\t\tif (currprefs.win32_ctrl_F11_is_quit'
text = insert(text, anchor, anchor.replace('if (currprefs', '''if (wsa_controls::accelerator(mon->hMainWnd, message, wParam, lParam)) return 0;
        if (currprefs'''))
anchor = 'DrawEdge (hDC, &rc, EDGE_SUNKEN, BF_RECT);'
text = insert(text, anchor, '''if (wsa_scale::borderless(hWnd))
            FillRect(hDC, &rc, (HBRUSH)GetStockObject(BLACK_BRUSH));
        else ''' + anchor)
host.write_bytes(text.encode('utf-8'))
(win/'wsa_frame.hpp').write_bytes(Path(__file__).with_name('frame.hpp').read_bytes())
(win/'wsa_scale_button.hpp').write_bytes(Path(__file__).with_name('scale_button.hpp').read_bytes())

gfx = win/'win32gfx.cpp'
code = gfx.read_text(encoding="utf-8")
anchor = 'ShowWindow(mon->hMainWnd, firstwindow ? (currprefs.win32_start_minimized ? SW_SHOWMINIMIZED : SW_SHOWDEFAULT) : SW_SHOWNORMAL);'
code = insert(code, anchor, '''{
                    extern void wsa_show_main(HWND, int);
                    ''' + anchor.replace('ShowWindow(', 'wsa_show_main(') + '''
                }''')
# The renderer can be considerably larger than the monitor when fitting
# an Intuition client. Keep its clipped parent intact across swap-chain changes.
anchor = "xSetWindowPos(mon->hMainWnd, HWND_TOP, x, y, w + mon->window_extra_width, h + mon->window_extra_height,"
code = insert(code, anchor, 'if (!GetPropW(mon->hMainWnd,L"WSA.ClientClip") && !(wsa_portable() && IsZoomed(mon->hMainWnd)))\n                    ' + anchor)
gfx.write_bytes(code.encode("utf-8"))

# Reading these cached bounds avoids a second call to get_custom_limits,
# whose field detection updates on each call.
drawing = src/'drawing.cpp'
code = drawing.read_text(encoding="utf-8")
anchor = 'static int gclow, gcloh, gclox, gcloy, gclorealh;'
drawing.write_bytes(insert(code, anchor, anchor + '''
void wsa_raster_bounds(int& w, int& h, int& x, int& y)
{
    w = gclow; h = gcloh; x = gclox; y = gcloy;
}''').encode("utf-8"))
keys=src/'inputdevice.cpp'
code=keys.read_text(encoding="utf-8")
anchor='get_mouse_position(&x, &y, lastmx, lastmy);'
keys.write_bytes(insert(code,anchor,r'''extern bool wsa_aros_pointer(int, int, int&, int&);
    if (mousehack_address && wsa_aros_pointer(lastmx,lastmy,x,y)) {
        // Cancel the stock beam hotspot correction in inputdevice_mh_abs.
        x += mouseoffset_x + 1;
        y += mouseoffset_y + 2;
    } else {
        get_mouse_position(&x, &y, lastmx, lastmy);
    }
''').encode('utf-8'))
