// WinUAE D3D11 presentation adapter. Same emulation framebuffer, shaders,
// sprites and input HWND. The swap chain is the content of a DWM visual.
// SPDX-License-Identifier: GPL-2.0-or-later
#pragma once
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <dcomp.h>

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
