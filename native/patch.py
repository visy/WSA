"""Install the opt-in Intuition bridge in a private WinUAE source tree."""
from pathlib import Path
import sys


def insert(text, old, new):
    if text.count(old) != 1:
        raise SystemExit(f'Expected one WinUAE anchor: {old!r}')
    return text.replace(old, new)


if __name__ == '__main__':
    dest = Path(sys.argv[1]) / 'od-win32'
    here = Path(__file__).resolve().parent
    target = dest / 'win32.cpp'
    code = target.read_text(encoding='utf-8')
    anchor = 'static void setmaintitle(int monid)'
    code = insert(code, anchor, '#include "wsa_menu.hpp"\n#include "wsa_controls.hpp"\n\n' + anchor)
    anchor = 'HWND hwnd = AMonitors[monid].hMainWnd;'
    code = insert(code, anchor, anchor + '\n\tif (!monid && wsa_menu::title(hwnd, currprefs.config_window_title)) return;')
    anchor = 'static LRESULT CALLBACK MainWindowProc (HWND hWnd, UINT message, WPARAM wParam, LPARAM lParam)\n{'
    code = insert(code, anchor, anchor +
                  '\n\tif (wsa_controls::message(hWnd, message, wParam, lParam)) return 0;'
                  '\n\tif (wsa_menu::message(hWnd, message, wParam, lParam)) return 0;')
    anchor = 'bool handle_events (void)\n{\n\tgdb_server_poll();'
    code = insert(code, anchor, anchor + '\n\twsa_controls::poll(&AMonitors[0]);\n\twsa_menu::poll(&AMonitors[0]);')
    for name in ('intuition.hpp', 'menu.hpp', 'controls.hpp', 'scale.hpp'):
        path = dest / (name if name in ('intuition.hpp','scale.hpp') else 'wsa_' + name)
        data = (here / name).read_bytes()
        if not path.exists() or path.read_bytes() != data:
            path.write_bytes(data)
    target.write_bytes(code.encode('utf-8'))
    scaler = dest.parent / 'od-generic' / 'scaler.cpp'
    anchor = 'if (cw2 > 0 && ch2 > 0) {'
    text = insert(scaler.read_text(encoding='utf-8'), anchor, '''extern int wsa_native_scale();
                int wsaFactor = monid == 0 ? wsa_native_scale() : 0;
                if (wsaFactor && maxw == 376 * wsaFactor && maxh == 288 * wsaFactor &&
                    currprefs.gfx_resolution == 1 && currprefs.gfx_vresolution == 1 &&
                    xmult == 1.0f && ymult == 1.0f) {
                    maxw = 752;
                    maxh = 576;
                } else ''' + anchor)
    scaler.write_bytes(text.encode('utf-8'))
    keys = dest.parent / 'inputdevice.cpp'
    anchor = 'void inputdevice_do_keyboard(int code, int state)\n{'
    text = insert(keys.read_text(encoding='utf-8'), anchor, anchor + '''
    extern int wsa_amiga_key(int, int);
    extern bool wsa_return_key(bool, bool);
    if (code == AK_RET && wsa_return_key(state!=0,keybuf[AK_LALT] || keybuf[AK_RALT])) return;
    extern bool wsa_menu_key(int, int, bool);
    if (code == AK_F9 || code == AK_F10)
        code = wsa_amiga_key(code, state);
    if (wsa_menu_key(code, state, keybuf[AK_CTRL] && !keybuf[AK_RCTRL] &&
        !keybuf[AK_LSH] && !keybuf[AK_RSH] && !keybuf[AK_LALT] && !keybuf[AK_RALT] &&
        !keybuf[AK_LAMI] && !keybuf[AK_RAMI])) return;
''')
    keys.write_bytes(text.encode('utf-8'))
