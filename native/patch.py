"""Install the opt-in Intuition bridge in a private WinUAE source tree."""
from pathlib import Path
import sys


def insert(text, old, new):
    if text.count(old) != 1:
        raise SystemExit(f'Expected one WinUAE anchor: {old!r}')
    return text.replace(old, new)


def gamepads(path):
    code = path.read_text(encoding='utf-8')
    # WinUAE adds a synthetic button to axis-only devices. Don't mistake
    # that compatibility button for a joystick's fire button.
    anchor = 'PHIDP_PREPARSED_DATA hidpreparseddata;'
    code = insert(code, anchor, anchor + '\n\tbool wsaSyntheticButton;')
    anchor = 'did->buttonmappings[0] = DIJOFS_BUTTON (0);'
    code = insert(code, anchor, 'did->wsaSyntheticButton = true;\n\t' + anchor)
    anchor = 'static int get_joystick_num (void)'
    code = insert(code, anchor, '''bool wsa_gamepad(int index)
{
    const auto& d = di_joystick[index];
    return (d.connection == DIDC_RAW || d.connection == DIDC_DX) &&
        !d.superdevice && d.axles >= 2 && d.buttons_real > 0 && !d.wsaSyntheticButton;
}

''' + anchor)
    # A gamepad may supply WM_INPUT reports even when Windows won't
    # open its HID path. Get the descriptor from the same Raw Input handle.
    anchor = 'static bool initialize_rawinput (void)'
    code = insert(code, anchor, '''static bool wsa_joystick_descriptor(struct didata *did)
{
    if (did->rawhidhandle != INVALID_HANDLE_VALUE)
        return HidD_GetPreparsedData(did->rawhidhandle, &did->hidpreparseddata) != FALSE;
    extern bool wsa_portable();
    UINT bytes = 0;
    if (!wsa_portable() || GetRawInputDeviceInfo(did->rawinput, RIDI_PREPARSEDDATA, nullptr, &bytes) != 0 ||
        !bytes || bytes > 1024 * 1024) return false;
    UINT size = bytes;
    auto data = xmalloc(uae_u8, bytes);
    if (!data || GetRawInputDeviceInfo(did->rawinput, RIDI_PREPARSEDDATA, data, &size) != bytes) {
        xfree(data);
        return false;
    }
    did->hidpreparseddata = reinterpret_cast<PHIDP_PREPARSED_DATA>(data);
    return true;
}

static void wsa_free_descriptor(struct didata *did)
{
    if (did->rawhidhandle == INVALID_HANDLE_VALUE)
        xfree(did->hidpreparseddata);
    else
        HidD_FreePreparsedData(did->hidpreparseddata);
}

''' + anchor)
    code = insert(code, 'hhid != INVALID_HANDLE_VALUE && HidD_GetPreparsedData (hhid, &did->hidpreparseddata)',
                  'wsa_joystick_descriptor(did)')
    anchor = 'HidD_FreePreparsedData (did->hidpreparseddata);'
    if code.count(anchor) != 2:
        raise SystemExit('WinUAE HID descriptor lifetime changed')
    path.write_bytes(code.replace(anchor, 'wsa_free_descriptor(did);').encode('utf-8'))


if __name__ == '__main__':
    dest = Path(sys.argv[1]) / 'od-win32'
    here = Path(__file__).resolve().parent
    target = dest / 'win32.cpp'
    code = target.read_text(encoding='utf-8')
    anchor = 'static void setmaintitle(int monid)'
    code = insert(code, anchor, '#include "wsa_menu.hpp"\n#include "wsa_drive_sound.hpp"\n#include "wsa_controls.hpp"\n\n' + anchor)
    anchor = 'HWND hwnd = AMonitors[monid].hMainWnd;'
    code = insert(code, anchor, anchor + '\n\tif (!monid && wsa_menu::title(hwnd, currprefs.config_window_title)) return;')
    anchor = 'static LRESULT CALLBACK MainWindowProc (HWND hWnd, UINT message, WPARAM wParam, LPARAM lParam)\n{'
    code = insert(code, anchor, anchor +
                  '\n\tif (wsa_controls::message(hWnd, message, wParam, lParam)) return 0;'
                  '\n\tif (wsa_menu::message(hWnd, message, wParam, lParam)) return 0;')
    anchor = 'bool handle_events (void)\n{\n\tgdb_server_poll();'
    code = insert(code, anchor, anchor + '\n\twsa_controls::poll(&AMonitors[0]);\n\twsa_menu::poll(&AMonitors[0]);')
    anchor = 'inputdevice_devicechange(&changed_prefs);'
    code = insert(code, anchor, anchor + '\n\t\t\twsa_controls::padsChanged = true;')
    dinput = dest / 'dinput.cpp'
    gamepads(dinput)
    anchor = '//check ALT-F4'
    keys = insert(dinput.read_text(encoding='utf-8'), anchor, '''// Physical modifiers catch either order even between frame polls.
    // Continue dispatching both releases so no guest keys get stuck.
    if (pressed && (((scancode == DIK_LALT || scancode == DIK_RALT) &&
        ((di_keycodes[num][DIK_LCONTROL] | di_keycodes[num][DIK_RCONTROL]) & 1)) ||
        ((scancode == DIK_LCONTROL || scancode == DIK_RCONTROL) &&
        ((di_keycodes[num][DIK_LALT] | di_keycodes[num][DIK_RALT]) & 1)))) {
        extern void wsa_unlock_cursor();
        wsa_unlock_cursor();
    }
    ''' + anchor)
    dinput.write_bytes(keys.encode('utf-8'))
    for name in ('intuition.hpp', 'menu.hpp', 'controls.hpp', 'scale.hpp', 'preferences.hpp', 'drive_sound.hpp', 'drive_leds.hpp'):
        path = dest / (name if name in ('intuition.hpp','scale.hpp','preferences.hpp') else 'wsa_' + name)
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
