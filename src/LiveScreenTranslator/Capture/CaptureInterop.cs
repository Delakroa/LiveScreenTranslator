using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace LiveScreenTranslator.Capture;

internal static class CaptureInterop
{
    private static readonly Guid ItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid DxgiDevice = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");

    internal static unsafe GraphicsCaptureItem CreateItem(nint target, bool isMonitor)
    {
        using var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem", ItemInterop);
        // windows.graphics.capture.interop.h: после IUnknown идут CreateForWindow и CreateForMonitor.
        var vtable = *(nint**)factory.ThisPtr;
        var create = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)vtable[isMonitor ? 4 : 3];
        Guid itemId = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        nint item = 0;
        Marshal.ThrowExceptionForHR(create(factory.ThisPtr, target, &itemId, &item));
        try
        {
            return GraphicsCaptureItem.FromAbi(item);
        }
        finally
        {
            Marshal.Release(item);
        }
    }

    internal static IDirect3DDevice CreateDevice()
    {
        const uint hardware = 1, warp = 5, bgraSupport = 0x20, sdkVersion = 7;
        int hr = D3D11CreateDevice(0, hardware, 0, bgraSupport, 0, 0, sdkVersion, out var d3d, 0, 0);
        if (hr < 0)
        {
            // Программное устройство на ПК без доступного аппаратного D3D11.
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, warp, 0, bgraSupport, 0, 0,
                sdkVersion, out d3d, 0, 0));
        }

        nint dxgi = 0, device = 0;
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d, in DxgiDevice, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out device));
            return MarshalInterface<IDirect3DDevice>.FromAbi(device);
        }
        finally
        {
            if (device != 0)
                Marshal.Release(device);
            if (dxgi != 0)
                Marshal.Release(dxgi);
            Marshal.Release(d3d);
        }
    }

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(nint adapter, uint driverType, nint software,
        uint flags, nint featureLevels, uint levelCount, uint sdkVersion, out nint device,
        nint featureLevel, nint immediateContext);

    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint device);
}
