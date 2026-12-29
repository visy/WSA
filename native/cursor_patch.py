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
        for path in ('MenuTests.cpp', 'CursorTests.cpp', 'controls.hpp', 'scale.hpp', 'menu.hpp', 'cursor.hpp'):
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
anchor = 'case WM_SETCURSOR:\n\t{\n\t\tif ((HWND)wParam == mon->hAmigaWnd && currprefs.input_tablet > 0'
code = insert(code, anchor, anchor.replace('\n\t\tif', '''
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
