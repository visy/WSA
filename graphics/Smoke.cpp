// Standalone x64 test. Uses an invisible HWND, real DXGI device and DWM target.
// Build from a VS x64 tools prompt with
// cl /nologo /EHsc /std:c++17 graphics\Smoke.cpp user32.lib d3d11.lib dxgi.lib
#include "wsa_dcomp.h"
#include <wrl/client.h>
#include <cstdio>
#include <initializer_list>
#include <vector>

using Microsoft::WRL::ComPtr;
#define CHECK(call) do { HRESULT r = (call); if (FAILED(r)) { \
    printf("Failed %s (%08lx)\n", #call, (unsigned long)r); return 1; } } while (0)

static HRESULT paint(ID3D11Device* gpu, ID3D11DeviceContext* ctx,
                     IDXGISwapChain1* chain, UINT width, UINT height) {
    ComPtr<ID3D11Texture2D> back, staging;
    ComPtr<ID3D11RenderTargetView> view;
    HRESULT hr = chain->GetBuffer(0, IID_PPV_ARGS(&back));
    if (FAILED(hr)) return hr;
    D3D11_TEXTURE2D_DESC desc{};
    back->GetDesc(&desc);
    if (desc.Width != width || desc.Height != height) return E_UNEXPECTED;
    hr = gpu->CreateRenderTargetView(back.Get(), nullptr, &view);
    if (FAILED(hr)) return hr;
    const FLOAT rgb[] = {1, 0, 0, 1};
    ctx->ClearRenderTargetView(view.Get(), rgb);
    desc.Usage = D3D11_USAGE_STAGING;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    desc.BindFlags = desc.MiscFlags = 0;
    hr = gpu->CreateTexture2D(&desc, nullptr, &staging);
    if (FAILED(hr)) return hr;
    ctx->CopyResource(staging.Get(), back.Get());
    D3D11_MAPPED_SUBRESOURCE mapped{};
    hr = ctx->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &mapped);
    if (FAILED(hr)) return hr;
    const DWORD pixel = *static_cast<const DWORD*>(mapped.pData);
    ctx->Unmap(staging.Get(), 0);
    return pixel == 0xffff0000 ? chain->Present(0, 0) : E_UNEXPECTED;
}

static HRESULT checkProbe(ID3D11Device* gpu, ID3D11DeviceContext* ctx,
                          IDXGISwapChain1* chain, UINT w, UINT h) {
    std::vector<DWORD> pixels(w*h);
    D3D11_MAPPED_SUBRESOURCE sample{pixels.data(), w*4, 0};
    for (DWORD flat : {0xff000000u, 0xffffffffu, 0xff0000ffu, 0xff888888u}) {
        for (UINT y = 0; y < WsaFrameProbe::rows; ++y)
            for (UINT x = 0; x < w; ++x)
                pixels[w*y+x] = x < w/6 || x >= 5*w/6 ? 0 : flat ^ ((x%2) << 24);
        if (WsaFrameProbe::content(sample, w)) return E_FAIL;
    }
    // A small isolated cursor amid bars must not count as a usable window.
    for (UINT x = 300; x < 315; ++x) pixels[x] = x%2 ? 0 : 0xffffffff;
    if (WsaFrameProbe::content(sample, w)) return E_FAIL;
    for (UINT x = 120; x < 300; ++x) pixels[x] = x%12 < 6 ? 0 : 0xffffffff;
    if (!WsaFrameProbe::content(sample, w)) return E_FAIL;

    WsaFrameProbe probe;
    for (int i = 0; i < 80 && !probe.ready; ++i) {
        ComPtr<ID3D11Texture2D> back;
        HRESULT hr = chain->GetBuffer(0, IID_PPV_ARGS(&back));
        if (FAILED(hr)) return hr;
        // A narrow monochrome title must be found even between sample rows.
        for (UINT y = 0; y < h; ++y)
            for (UINT x = 0; x < w; ++x)
                pixels[y*w+x] = y >= 78 && y < 92 && x > 110 && x < 300 &&
                    x%12 < 6 ? 0 : 0xffbbbbbb;
        ctx->UpdateSubresource(back.Get(), 0, nullptr, pixels.data(), w*4, 0);
        back.Reset();
        bool copy = probe.begin(gpu, ctx, chain);
        hr = chain->Present(0, 0);
        if (FAILED(hr)) return hr;
        // Simulate occlusion of the first few Presents.
        if (copy) probe.pending = (i <= 6 ? DXGI_STATUS_OCCLUDED : hr) == S_OK;
        if (i <= 7 && probe.ready) return E_UNEXPECTED;
        Sleep(12);
    }
    if (!probe.ready || !probe.stopped || probe.staging || probe.begin(gpu, ctx, chain))
        return E_FAIL;
    WsaFrameProbe timeout;
    timeout.deadline = 1;
    if (timeout.begin(gpu, ctx, chain) || !timeout.stopped || timeout.ready) return E_FAIL;
    puts("PASS: blank fields, side bars, pointer, nonblocking staging, occlusion, title and timeout");
    return S_OK;
}

int main() {
    SetEnvironmentVariableW(L"WSA_APP_ID", nullptr);
    SetEnvironmentVariableW(L"WSA_COMPOSE", L"10");
    if (WsaComposition::requested() || WsaFrameProbe::requested()) return 1;
    SetEnvironmentVariableW(L"WSA_APP_ID", L"WSA.Amiga.Probe");
    if (!WsaFrameProbe::requested()) return 1;
    SetEnvironmentVariableW(L"WSA_APP_ID", nullptr);
    SetEnvironmentVariableW(L"WSA_COMPOSE", L"1");
    if (!WsaComposition::requested() || !WsaFrameProbe::requested()) return 1;
    HWND window = CreateWindowExW(0, L"STATIC", L"WSA graphics check", WS_POPUP,
        0, 0, 640, 512, nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
    if (!window) return 1;
    ComPtr<ID3D11Device> gpu;
    ComPtr<ID3D11DeviceContext> ctx;
    for (auto type : {D3D_DRIVER_TYPE_HARDWARE, D3D_DRIVER_TYPE_WARP}) {
        HRESULT hr = D3D11CreateDevice(nullptr, type, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            nullptr, 0, D3D11_SDK_VERSION, &gpu, nullptr, &ctx);
        if (SUCCEEDED(hr)) {
            printf("D3D11 driver: %s\n", type == D3D_DRIVER_TYPE_HARDWARE ? "hardware" : "WARP");
            break;
        }
        printf("Driver %d unavailable (%08lx)\n", int(type), (unsigned long)hr);
    }
    if (!gpu) return 1;
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    ComPtr<IDXGIFactory2> factory;
    CHECK(gpu.As(&dxgi));
    CHECK(dxgi->GetAdapter(&adapter));
    CHECK(adapter->GetParent(IID_PPV_ARGS(&factory)));
    DXGI_SWAP_CHAIN_DESC1 desc{};
    desc.Width = 640;
    desc.Height = 512;
    desc.BufferCount = 2;
    desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    desc.SampleDesc.Count = 1;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
    desc.Scaling = DXGI_SCALING_NONE;
    WsaComposition composition{};
    IDXGISwapChain1* chain = nullptr;
    for (int pass = 0; pass < 2; ++pass) {
        auto d = desc;
        CHECK(composition.attach(factory.Get(), gpu.Get(), window, d, &chain));
        if (!composition.active() || d.Flags || d.SwapEffect != DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL)
            return 1;
        CHECK(paint(gpu.Get(), ctx.Get(), chain, 640, 512));
        if (!pass) CHECK(checkProbe(gpu.Get(), ctx.Get(), chain, 640, 512));
        WsaComposition conflict{};
        IDXGISwapChain1* duplicate = nullptr;
        auto untouched = desc;
        HRESULT duplicateResult = conflict.attach(factory.Get(), gpu.Get(), window, untouched, &duplicate);
        if (SUCCEEDED(duplicateResult) || duplicate || conflict.library || conflict.active() ||
            untouched.SwapEffect != DXGI_SWAP_EFFECT_FLIP_DISCARD) return 1;
        ctx->OMSetRenderTargets(0, nullptr, nullptr);
        ctx->Flush();
        CHECK(composition.resize(gpu.Get(), window, chain, d, 800, 600));
        if (!composition.active()) return 1;
        CHECK(paint(gpu.Get(), ctx.Get(), chain, 800, 600));
        composition.detach();
        composition.detach();
        if (composition.library || composition.active()) return 1;
        chain->Release();
        chain = nullptr;
        ctx->Flush();
    }
    // Holding a backbuffer deliberately makes ResizeBuffers reject the resize.
    // The adapter must be able to move the running display onto a HWND chain.
    CHECK(composition.attach(factory.Get(), gpu.Get(), window, desc, &chain));
    ComPtr<ID3D11Texture2D> retained;
    CHECK(chain->GetBuffer(0, IID_PPV_ARGS(&retained)));
    HRESULT fallback = composition.resize(gpu.Get(), window, chain, desc, 720, 576);
    if (fallback != S_FALSE || composition.active() || desc.SwapEffect != DXGI_SWAP_EFFECT_FLIP_DISCARD) {
        printf("Failed to migrate to a HWND chain (%08lx)\n", (unsigned long)fallback);
        return 1;
    }
    retained.Reset();
    CHECK(paint(gpu.Get(), ctx.Get(), chain, 720, 576));
    CHECK(checkProbe(gpu.Get(), ctx.Get(), chain, 720, 576));
    chain->Release();
    DestroyWindow(window);
    puts("PASS: DirectComposition, pixel readback, Present, target conflict, resize, reattach and HWND fallback");
    return 0;
}
