"""Install after native/patch.py in the private WinUAE build tree."""
from pathlib import Path
import sys
from patch import insert

here = Path(__file__).resolve().parent


def cursor_reader(reader):
    anchor = '    explicit Reader(const Memory& m) : memory(m) {}'
    access = insert(reader.read_text(encoding='utf-8'), anchor, anchor + '''
    Address activeWindow() const {
        try { return active(); } catch (const Invalid&) { return 0; }
    }''')
    return access.encode('utf-8')


def test():
    """Run the actual Windows cursor code against MenuTests' guarded RAM."""
    import os
    import shutil
    import subprocess
    import tempfile
    compiler = Path(r'C:\msys64\ucrt64\bin\g++.exe')
    if not compiler.is_file():
        compiler = Path(shutil.which('g++.exe') or '')
    if not compiler.is_file():
        raise SystemExit('Install MinGW-w64 g++ and put its bin directory on PATH.')
    env = os.environ.copy()
    env['PATH'] = str(compiler.parent) + os.pathsep + env['PATH']
    with tempfile.TemporaryDirectory(prefix='wsa-cursor-') as name:
        work = Path(name)
        for path in ('MenuTests.cpp', 'CursorTests.cpp', 'controls.hpp', 'scale.hpp', 'preferences.hpp', 'menu.hpp', 'cursor.hpp'):
            shutil.copyfile(here / path, work / path)
        (work / 'intuition.hpp').write_bytes(cursor_reader(here / 'intuition.hpp'))
        subprocess.run([compiler, '-std=c++20', '-static', '-Wall', '-Wextra', 'CursorTests.cpp',
                        '-o', 'CursorTests.exe', '-lgdi32', '-luser32'], env=env, cwd=work, check=True)
        subprocess.run([work / 'CursorTests.exe'], env=env, cwd=work, check=True)


if sys.argv[1:] == ['--test']:
    test()
    sys.exit(0)

src = Path(sys.argv[1])
win = src / 'od-win32'
host = win / 'win32.cpp'
code = host.read_text(encoding='utf-8')
anchor = 'static void setcursor(struct AmigaMonitor *mon, int oldx, int oldy)'
code = insert(code, anchor, 'namespace wsa_cursor { static bool integrated(int); }\n' + anchor)
condition = '(currprefs.input_mouse_untrap & MOUSEUNTRAP_MAGIC) && currprefs.input_tablet > 0 && mousehack_alive () && isfullscreen () <= 0'
code = insert(code, 'if (' + condition + ') {', 'if (wsa_cursor::integrated(mon->monitor_id) || (' + condition + ')) {')
anchor = '#include "wsa_controls.hpp"'
code = insert(code, anchor, anchor + '\n#include "wsa_cursor.hpp"')
anchor = 'wsa_menu::poll(&AMonitors[0]);'
code = insert(code, anchor, anchor + '\n\twsa_cursor::poll(&AMonitors[0]);')
anchor = 'if (mousehack_alive()) {\n\t\t\t\treleasecapture(mon);'
code = insert(code, anchor, anchor.replace('mousehack_alive()', 'wsa_cursor::integrated(mon->monitor_id) || mousehack_alive()'))
anchor = 'if (!mouseactive && !gui_active && (!mousehack_alive()'
code = insert(code, anchor, anchor.replace('!mouseactive', '!mouseactive && !wsa_cursor::integrated(mon->monitor_id)'))
anchor = 'case WM_LBUTTONDBLCLK:\n\t\tif (!rp_mouseevent(-32768, -32768, 1, 1)) {'
code = insert(code, anchor, anchor + '''
            if (hWnd == mon->hAmigaWnd && mon->hMainWnd == wsa_controls::state.owner)
                wsa_controls::state.released = false;''')
anchor = 'if (wm < 0 && (istablet || currprefs.input_tablet >= TABLET_MOUSEHACK)) {'
code = insert(code, anchor, '''if (!istablet && wsa_cursor::move(mon, wm, mx, my)) return 0;
            ''' + anchor)
anchor = 'case WM_MOUSELEAVE:\n\t\tmouseinside = false;'
code = insert(code, anchor, anchor + '\n\t\twsa_cursor::leave();')
for anchor in ('case WM_KILLFOCUS:\n\t\t//write_log(_T("killfocus\\n"));',
               'case WM_WINDOWPOSCHANGED:\n\t{\n\t\tWINDOWPOS *wp = (WINDOWPOS*)lParam;'):
    code = insert(code, anchor, anchor + '\n\t\twsa_cursor::motion = {};')
anchor = 'case WM_SETCURSOR:\n\t{\n\t\tif ((HWND)wParam == mon->hAmigaWnd && currprefs.input_tablet > 0'
code = insert(code, anchor, anchor.replace('\n\t\tif', '''
        if (LOWORD(lParam) == HTCLIENT && wsa_controls::hideHost() &&
            ((HWND)wParam == mon->hAmigaWnd || (HWND)wParam == mon->hMainWnd)) {
            wsa_cursor::hideHostCursor();
            return TRUE;
        }
        if ((HWND)wParam == mon->hAmigaWnd && wsa_cursor::integrated(mon->monitor_id)) {
            if (LOWORD(lParam) != HTCLIENT) break;
            wsa_cursor::show();
            return TRUE;
        }
\t\tif'''))
anchor = 'case WM_DESTROY:\n\t\tif (clipboard_initialized) {'
code = insert(code, anchor, anchor.replace('\n', '\n\t\tif (!mon->monitor_id) wsa_cursor::reset();\n'))

reader = win / 'intuition.hpp'
access = cursor_reader(reader)

# Keep the normal mapping, speed, recording and playback path. Only WSA's
# explicit hardware deltas bypass the mousehack relative-input filter.
input_file = src / 'inputdevice.cpp'
events = input_file.read_text(encoding='utf-8')
signature = 'void setmousestate (int mouse, int axis, int data, int isabs)'
events = insert(events, signature, 'static void mouse_event_impl(int mouse, int axis, int data, int isabs, bool hardware)')
anchor = '// eat relative movements while in mousehack mode\n\t\tif (currprefs.input_tablet == TABLET_MOUSEHACK && mousehack_alive() && axis < 2)'
events = insert(events, anchor, anchor.replace('if (', 'if (!hardware && '))
anchor = 'int getmousestate (int joy)'
events = insert(events, anchor, signature + '''
{
    mouse_event_impl(mouse, axis, data, isabs, false);
}
void wsa_mouse_delta(int device, int axis, int delta)
{
    mouse_event_impl(device, axis, delta, 0, true);
}

''' + anchor)
input_file.write_bytes(events.encode('utf-8'))

custom = src / 'custom.cpp'
chips = custom.read_text(encoding='utf-8')
anchor = 'uae_u32 sprite_0_colors[4];'
chips = insert(chips, anchor, anchor + '\nint wsa_sprite_x, wsa_sprite_y;\nuae_u32 wsa_sprite_frame;')
anchor = 'sprite_0 = s->pt;'
chips = insert(chips, anchor, anchor + '''
    wsa_sprite_x = (s->pos & 255) * 2 + (s->ctl & 1);
    wsa_sprite_y = s->vstart;
    wsa_sprite_frame = timeframes;''')
custom.write_bytes(chips.encode('utf-8'))

# Remove only the two colour bits of the non-attached Intuition pointer.
# Do this at colour lookup, leaving sprite DMA and collision tests intact.
drawing = src / 'drawing.cpp'
raster = drawing.read_text(encoding='utf-8')
anchor = '#include "sysdeps.h"'
raster = insert(raster, anchor, anchor + '\n#include <atomic>\nextern std::atomic_bool wsa_hide_pointer;')
anchor = '\tv &= debug_sprite_mask;'
if raster.count(anchor) != 2:
    raise SystemExit('WinUAE sprite colour lookup changed')
raster = raster.replace(anchor, anchor + '''
    if ((v & 3) && !dspr[0].attached && wsa_hide_pointer.load(std::memory_order_relaxed))
        v &= ~3;''')

(win / 'wsa_cursor.hpp').write_bytes(Path(__file__).with_name('cursor.hpp').read_bytes())
host.write_bytes(code.encode('utf-8'))
reader.write_bytes(access)
drawing.write_bytes(raster.encode('utf-8'))
