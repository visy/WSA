"""Apply the DirectComposition adapter to a pinned, unpacked WinUAE tree."""
from hashlib import sha256
from pathlib import Path
import sys

if len(sys.argv) != 2:
    raise SystemExit("usage: python graphics/patch.py <unpacked WinUAE root>")
win = Path(sys.argv[1]) / "od-win32"
file = win / "direct3d11.cpp"
source = file.read_bytes()
newline = b"\r\n" if b"\r\n" in source else b"\n"
text = source.replace(b"\r\n", b"\n").decode("utf-8")
stock = "ca3b27d071f9273c183b09d062d4fa6f7666db6c68859c6a517ecfdabcdf0290"
if sha256(text.encode()).hexdigest() != stock:
    raise SystemExit("Expected unmodified WinUAE 3e182d8e direct3d11.cpp. Re-extract the original source.")


def change(old, new):
    global text
    if text.count(old) != 1:
        raise SystemExit(f"Unexpected WinUAE source near {old!r}")
    text = text.replace(old, new)


change('#include <D3Dcompiler.h>', '#include <D3Dcompiler.h>\n#include "wsa_dcomp.h"')
change('\tIDXGISwapChain1 *m_swapChain;', '\tIDXGISwapChain1 *m_swapChain;\n\tWsaComposition wsa;')

# Check only the main display. Preserve Present's real result before WinUAE
# normalizes DXGI_ERROR_WAS_STILL_DRAWING for turbo mode.
anchor = 'static struct d3d11struct d3d11data[MAX_AMIGAMONITORS];'
change(anchor, anchor + '''
static WsaFrameProbe wsa_frame_probe;
bool wsa_frame_ready()
{
    return wsa_frame_probe.ready.load(std::memory_order_acquire);
}''')
anchor = '\thr = d3d->m_swapChain->Present(syncinterval, presentFlags);'
change(anchor, '''    static const bool wsaProbeEnabled = WsaFrameProbe::requested();
    bool wsaSample = wsaProbeEnabled && !d3d->num && !wsa_frame_probe.stopped &&
        wsa_frame_probe.begin(d3d->m_device, d3d->m_deviceContext, d3d->m_swapChain);
''' + anchor + '''
    if (wsaSample) wsa_frame_probe.pending = hr == S_OK;''')
anchor = 'static void freed3d(struct d3d11struct *d3d)\n{'
change(anchor, anchor + '\n    if (!d3d->num) wsa_frame_probe.release();')

hwnd = next(line for line in text.splitlines() if 'result = factory2->CreateSwapChainForHwnd(' in line)
change(hwnd, r'''	result = E_NOTIMPL;
	if (!ad->picasso_on && !d3d->hdr && isfs(d3d) == 0 && WsaComposition::requested()) {
		result = d3d->wsa.attach(factory2.Get(), d3d->m_device, ahwnd, d3d->swapChainDesc, &d3d->m_swapChain);
		if (FAILED(result))
			write_log(_T("WSA DirectComposition unavailable %08x, using HWND swap chain\n"), result);
		else
			write_log(_T("WSA DirectComposition active %dx%d\n"), w_w, w_h);
	}
	if (FAILED(result))
	''' + hwnd)

# DXGI's GetContainingOutput and SetFullscreenState do not apply to a
# composition chain. Keep the existing HDR and output probing on HWND only.
change('if (SUCCEEDED(d3d->m_swapChain->QueryInterface(&m_swapChain3)))',
       'if (!d3d->wsa.active() && SUCCEEDED(d3d->m_swapChain->QueryInterface(&m_swapChain3)))')
change('\t\td3d->m_swapChain->SetFullscreenState(false, NULL);',
       '''		if (d3d->wsa.active()) d3d->wsa.detach();
		else d3d->m_swapChain->SetFullscreenState(false, NULL);''')
change('\t\td3d->m_swapChain->SetFullscreenState(FALSE, NULL);',
       '\t\tif (!d3d->wsa.active()) d3d->m_swapChain->SetFullscreenState(FALSE, NULL);')
change('hr = d3d->m_swapChain->SetFullscreenState(TRUE, d3d->outputAdapter);',
       'hr = d3d->wsa.active() ? DXGI_ERROR_UNSUPPORTED : d3d->m_swapChain->SetFullscreenState(TRUE, d3d->outputAdapter);')
change('hr = d3d->m_swapChain->SetFullscreenState(FALSE, NULL);',
       'hr = d3d->wsa.active() ? S_OK : d3d->m_swapChain->SetFullscreenState(FALSE, NULL);')
change('if (!D3D_isenabled(monid)) {',
       '''if (!D3D_isenabled(monid) || (d3d->wsa.active() && (ahwnd != d3d->ahwnd ||
		ad->picasso_on || isfs(d3d) != 0 || currprefs.gfx_api >= 3))) {''')

change('\t\tint fs = isfs(d3d);\n\t\tsetswapchainmode(d3d, fs);',
       '''		int fs = isfs(d3d);
		if (d3d->wsa.active()) {
			d3d->m_deviceContext->OMSetRenderTargets(0, NULL, NULL);
			d3d->m_deviceContext->Flush();
		} else {
			setswapchainmode(d3d, fs);
		}''')
change('\td3d->resizeretry = false;\n\tif (!d3d->invalidmode) {',
       '''	d3d->resizeretry = false;
	if (d3d->wsa.active() && (d3d->m_screenWidth <= 0 || d3d->m_screenHeight <= 0))
		return;
	if (!d3d->invalidmode) {''')
change('HRESULT hr = d3d->m_swapChain->ResizeBuffers(',
       '''HRESULT hr = d3d->wsa.active() ?
			d3d->wsa.resize(d3d->m_device, d3d->ahwnd, d3d->m_swapChain, d3d->swapChainDesc, d3d->m_screenWidth, d3d->m_screenHeight) :
			d3d->m_swapChain->ResizeBuffers(''')
change('\t\tif (FAILED(hr)) {\n\t\t\twrite_log(_T("ResizeBuffers',
       '''		if (hr == S_FALSE)
			write_log(_T("WSA DirectComposition resize fell back to HWND\\n"));
		if (FAILED(hr)) {
			write_log(_T("ResizeBuffers''')

header = Path(__file__).with_name("wsa_dcomp.h").read_bytes()
(win / "wsa_dcomp.h").write_bytes(header)
file.write_bytes(text.encode("utf-8").replace(b"\n", newline))
print("Patched WinUAE D3D11 presentation. WSA_COMPOSE=1 enables DirectComposition.")
