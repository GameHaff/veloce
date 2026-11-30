#include <windows.h>
#include <d3d11.h>
#include <dxgi.h>
#include <wrl/client.h>
#include <cstdio>

using Microsoft::WRL::ComPtr;

int WINAPI WinMain(HINSTANCE instance, HINSTANCE, LPSTR, int)
{
    WNDCLASSW windowClass{};
    windowClass.lpfnWndProc = DefWindowProcW;
    windowClass.hInstance = instance;
    windowClass.lpszClassName = L"VeloceFramePresenter";
    if (!RegisterClassW(&windowClass)) return 1;

    HWND window = CreateWindowW(windowClass.lpszClassName, L"Veloce frame verification",
        WS_OVERLAPPEDWINDOW | WS_VISIBLE, 50, 50, 640, 480, nullptr, nullptr, instance, nullptr);
    if (!window) return 2;
    ShowWindow(window, SW_SHOWNORMAL);
    UpdateWindow(window);
    SetForegroundWindow(window);

    DXGI_SWAP_CHAIN_DESC swap{};
    swap.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    swap.SampleDesc.Count = 1;
    swap.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    swap.BufferCount = 2;
    swap.OutputWindow = window;
    swap.Windowed = TRUE;
    swap.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;

    ComPtr<IDXGISwapChain> chain;
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    auto create = [&](D3D_DRIVER_TYPE driver)
    {
        return D3D11CreateDeviceAndSwapChain(nullptr, driver, nullptr, 0, nullptr, 0,
            D3D11_SDK_VERSION, &swap, &chain, &device, nullptr, &context);
    };
    bool hardware = SUCCEEDED(create(D3D_DRIVER_TYPE_HARDWARE));
    if (!hardware && FAILED(create(D3D_DRIVER_TYPE_WARP))) return 3;
    ComPtr<ID3D11Texture2D> texture;
    if (FAILED(chain->GetBuffer(0, IID_PPV_ARGS(&texture)))) return 4;
    ComPtr<ID3D11RenderTargetView> target;
    if (FAILED(device->CreateRenderTargetView(texture.Get(), nullptr, &target))) return 5;
    DWORD session = 0;
    ProcessIdToSessionId(GetCurrentProcessId(), &session);
    DWORD started = GetTickCount();
    unsigned submitted = 0, occluded = 0, other = 0;
    for (unsigned i = 0; GetTickCount() - started < 60000; ++i)
    {
        MSG message;
        while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE))
        {
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
        const float rgba[] = { (i % 120) / 120.0f, 0.15f, 0.35f, 1.0f };
        context->ClearRenderTargetView(target.Get(), rgba);
        HRESULT result = chain->Present(1, 0);
        if (FAILED(result)) return 6;
        if (result == S_OK) ++submitted;
        else if (result == DXGI_STATUS_OCCLUDED) ++occluded;
        else ++other;
        if (i % 120 == 0)
        {
            std::printf("Session=%lu hardware=%d foreground=%d visible=%d display=%dx%d submitted=%u occluded=%u other=%u\n",
                session, hardware, GetForegroundWindow() == window, IsWindowVisible(window),
                GetSystemMetrics(SM_CXSCREEN), GetSystemMetrics(SM_CYSCREEN), submitted, occluded, other);
            std::fflush(stdout);
        }
        Sleep(8);
    }
    return 0;
}
