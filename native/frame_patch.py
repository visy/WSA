"""Clip only the active standard Intuition window on WSA sessions."""
from pathlib import Path
import sys
from patch import insert

src = Path(sys.argv[1])
win = src/'od-win32'
host = win/'win32.cpp'
text = host.read_text(encoding="utf-8")
text = insert(text, '#include "wsa_menu.hpp"', '#include "wsa_menu.hpp"\n#include "wsa_frame.hpp"')
text = insert(text, 'wsa_menu::poll(&AMonitors[0]);', 'wsa_menu::poll(&AMonitors[0]);\n\twsa_frame::poll(&AMonitors[0]);')
# Don't reconfigure the swap chain to the cropped parent size on a title-bar drag.
text = insert(text, 'if (canstretch(mon)) {\n\t\t\t\t\tint w = mon->mainwin_rect',
                    'if (canstretch(mon) && !GetPropW(hWnd, wsa_frame::prop)) {\n\t\t\t\t\tint w = mon->mainwin_rect')
host.write_bytes(text.encode('utf-8'))
(win/'wsa_frame.hpp').write_bytes(Path(__file__).with_name('frame.hpp').read_bytes())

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
