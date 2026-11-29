#include <windows.h>
#include <d3d11.h>
#include <dxgi.h>
#include <wrl/client.h>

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
    if (FAILED(create(D3D_DRIVER_TYPE_HARDWARE)) && FAILED(create(D3D_DRIVER_TYPE_WARP))) return 3;
    ComPtr<ID3D11Texture2D> texture;
    if (FAILED(chain->GetBuffer(0, IID_PPV_ARGS(&texture)))) return 4;
    ComPtr<ID3D11RenderTargetView> target;
    if (FAILED(device->CreateRenderTargetView(texture.Get(), nullptr, &target))) return 5;
    for (unsigned i = 0; i < 3000; ++i)
    {
        MSG message;
        while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE))
        {
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
        const float rgba[] = { (i % 120) / 120.0f, 0.15f, 0.35f, 1.0f };
        context->ClearRenderTargetView(target.Get(), rgba);
        if (FAILED(chain->Present(1, 0))) return 6;
        Sleep(8);
    }
    return 0;
}
