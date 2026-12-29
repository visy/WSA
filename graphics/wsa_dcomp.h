// WinUAE D3D11 presentation adapter. Same emulation framebuffer, shaders,
// sprites and input HWND. The swap chain is the content of a DWM visual.
// SPDX-License-Identifier: GPL-2.0-or-later
#pragma once
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <dcomp.h>
#include <atomic>

struct WsaComposition {
    HMODULE library;
    IDCompositionDevice* device;
    IDCompositionTarget* target;
    IDCompositionVisual* visual;
    DXGI_SWAP_CHAIN_DESC1 original;

    static bool requested() {
        wchar_t value[2];
        return GetEnvironmentVariableW(L"WSA_COMPOSE", value, 2) == 1 && value[0] == L'1';
    }

    bool active() const { return visual != nullptr; }

    // Called before releasing the swap chain and D3D device. The device is
    // loaded dynamically so an older Windows installation can use stock DXGI.
    void detach() {
        if (target) target->SetRoot(nullptr);
        if (visual) visual->SetContent(nullptr);
        if (device) device->Commit();
        if (visual) { visual->Release(); visual = nullptr; }
        if (target) { target->Release(); target = nullptr; }
        if (device) { device->Release(); device = nullptr; }
        if (library) { FreeLibrary(library); library = nullptr; }
    }

    HRESULT attach(IDXGIFactory2* factory, ID3D11Device* gpu, HWND window,
                   DXGI_SWAP_CHAIN_DESC1& desc, IDXGISwapChain1** out) {
        if (!factory || !gpu || !window || !out || *out || library ||
            !desc.Width || !desc.Height || desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM)
            return E_INVALIDARG;
        library = LoadLibraryExW(L"dcomp.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!library) return HRESULT_FROM_WIN32(GetLastError());
        typedef HRESULT (WINAPI *CreateDevice)(IDXGIDevice*, REFIID, void**);
        auto create = reinterpret_cast<CreateDevice>(GetProcAddress(library, "DCompositionCreateDevice"));
        IDXGIDevice* dxgi = nullptr;
        HRESULT hr = create ? gpu->QueryInterface(IID_PPV_ARGS(&dxgi)) : E_NOTIMPL;
        if (SUCCEEDED(hr)) {
            hr = create(dxgi, IID_PPV_ARGS(&device));
            dxgi->Release();
        }
        // Behind separate HWND children, e.g. WinUAE's own status bar.
        if (SUCCEEDED(hr)) hr = device->CreateTargetForHwnd(window, FALSE, &target);
        if (SUCCEEDED(hr)) hr = device->CreateVisual(&visual);
        DXGI_SWAP_CHAIN_DESC1 d = desc;
        d.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
        d.Scaling = DXGI_SCALING_STRETCH;
        d.AlphaMode = DXGI_ALPHA_MODE_IGNORE; // legacy pixel alpha is undefined
        d.Flags = 0;
        if (d.BufferCount < 2) d.BufferCount = 2;
        IDXGISwapChain1* chain = nullptr;
        if (SUCCEEDED(hr)) hr = factory->CreateSwapChainForComposition(gpu, &d, nullptr, &chain);
        if (SUCCEEDED(hr)) hr = visual->SetContent(chain);
        if (SUCCEEDED(hr)) hr = target->SetRoot(visual);
        if (SUCCEEDED(hr)) hr = device->Commit();
        if (FAILED(hr)) {
            detach();
            if (chain) chain->Release();
            return hr; // Keep descriptor and output untouched for HWND fallback.
        }
        original = desc;
        desc = d;
        *out = chain;
        return S_OK;
    }

    // DWM follows the new buffer dimensions without replacing the visual.
    // If resizing the composition chain fails, try a conventional HWND chain
    // before relinquishing our current presentation target.
    HRESULT resize(ID3D11Device* gpu, HWND window, IDXGISwapChain1*& chain,
                   DXGI_SWAP_CHAIN_DESC1& desc, UINT width, UINT height) {
        HRESULT hr = chain->ResizeBuffers(desc.BufferCount, width, height, desc.Format, 0);
        if (SUCCEEDED(hr)) {
            desc.Width = width;
            desc.Height = height;
            return hr;
        }
        IDXGIFactory2* factory = nullptr;
        if (FAILED(chain->GetParent(IID_PPV_ARGS(&factory)))) return hr;
        IDXGISwapChain1* replacement = nullptr;
        original.Width = width;
        original.Height = height;
        HRESULT replaced = factory->CreateSwapChainForHwnd(gpu, window, &original,
                                                           nullptr, nullptr, &replacement);
        factory->Release();
        if (FAILED(replaced)) return hr;
        detach();
        chain->Release();
        chain = replacement;
        desc = original;
        return S_FALSE; // Indicates successful migration to ordinary DXGI.
    }
};

// Main display only. All GPU work stays on WinUAE's presentation thread.
// The UI thread reads the one-way latch. Never read a write-mapped texture.
struct WsaFrameProbe {
    static constexpr UINT rows = 16;
    std::atomic_bool ready{false};
    ID3D11Texture2D* staging = nullptr;
    ULONGLONG deadline = 0, next = 0;
    UINT width = 0, phase = 0;
    bool pending = false, stopped = false;

    static bool requested() {
        return WsaComposition::requested() || GetEnvironmentVariableW(L"WSA_APP_ID", nullptr, 0) > 1;
    }

    void release() {
        if (staging) staging->Release();
        staging = nullptr;
        pending = false;
    }

    static bool content(const D3D11_MAPPED_SUBRESOURCE& map, UINT w) {
        if (!map.pData || w < 128 || w > 8192 || map.RowPitch < 4*w) return false;
        // Ignore alpha, dim noise, side bars, and flat fields of any colour.
        // A title or a line of monochrome text is enough. An isolated pointer
        // or the two sides of a plain letterboxed rectangle are insufficient.
        const UINT step = w / 256 + 1;
        for (UINT y = 0; y < rows; ++y) {
            const auto* row = static_cast<const BYTE*>(map.pData) + y*map.RowPitch;
            UINT edges = 0, second = 0, previous = 0;
            for (UINT x = w/12 + step; x < w - w/12; x += step) {
                const BYTE* a = row + 4*(x-step);
                const BYTE* b = row + 4*x;
                bool edge = false;
                for (int c = 0; c < 3; ++c)
                    if (a[c]+20 < b[c] || b[c]+20 < a[c]) edge = true;
                if (!edge) continue;
                ++edges;
                if (edges == 2) second = x;
                // Disregard the outermost two transitions (possible bars).
                if (edges >= 4 && previous-second >= w/12) return true;
                previous = x;
            }
        }
        return false;
    }

    // Called just before Present. Read last time's accepted frame without a
    // GPU wait. Copy only 16 scanlines from the next candidate, at most 25 Hz.
    bool begin(ID3D11Device* gpu, ID3D11DeviceContext* ctx, IDXGISwapChain1* chain) {
        if (stopped) return false;
        const auto now = GetTickCount64();
        if (!deadline) deadline = now +
            (GetEnvironmentVariableW(L"WSA_FLUX_TOOL",nullptr,0) ? 25000 : 12000);
        if (now >= deadline) {
            release();
            stopped = true;
            return false;
        }
        if (pending) {
            D3D11_MAPPED_SUBRESOURCE map{};
            HRESULT hr = ctx->Map(staging, 0, D3D11_MAP_READ, D3D11_MAP_FLAG_DO_NOT_WAIT, &map);
            if (hr == DXGI_ERROR_WAS_STILL_DRAWING) return false;
            pending = false;
            if (SUCCEEDED(hr)) {
                bool active = content(map, width);
                ctx->Unmap(staging, 0);
                if (active) {
                    release();
                    stopped = true;
                    ready.store(true, std::memory_order_release);
                    return false;
                }
            } else {
                release();
            }
        }
        if (now < next) return false;
        next = now + 40;
        ID3D11Texture2D* back = nullptr;
        if (FAILED(chain->GetBuffer(0, IID_PPV_ARGS(&back)))) return false;
        D3D11_TEXTURE2D_DESC d{};
        back->GetDesc(&d);
        if (d.Format != DXGI_FORMAT_B8G8R8A8_UNORM || d.SampleDesc.Count != 1 ||
            d.Width < 128 || d.Width > 8192 || d.Height < 64 || d.Height > 8192) {
            back->Release();
            return false;
        }
        if (width != d.Width) release();
        if (!staging) {
            D3D11_TEXTURE2D_DESC copy{};
            copy.Width = width = d.Width;
            copy.Height = rows;
            copy.MipLevels = copy.ArraySize = copy.SampleDesc.Count = 1;
            copy.Format = d.Format;
            copy.Usage = D3D11_USAGE_STAGING;
            copy.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
            if (FAILED(gpu->CreateTexture2D(&copy, nullptr, &staging))) {
                back->Release();
                return false;
            }
        }
        // Vary the row positions to catch narrow text and controls.
        for (UINT i = 0; i < rows; ++i) {
            UINT y = d.Height * (4*i + phase + 1) / (4*rows + 1);
            D3D11_BOX strip{0, y, 0, width, y+1, 1};
            ctx->CopySubresourceRegion(staging, 0, 0, i, 0, back, 0, &strip);
        }
        phase = (phase+1) % 4;
        back->Release();
        return true;
    }
};
