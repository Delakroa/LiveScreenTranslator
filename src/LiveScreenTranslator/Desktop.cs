using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace LiveScreenTranslator;

internal static class Desktop
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Bounds
    {
        internal int Left, Top, Right, Bottom;
        internal readonly int Width => Right - Left;
        internal readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal Bounds Monitor, Work;
        internal uint Flags;
    }

    internal static nint Handle(Window window) => new WindowInteropHelper(window).Handle;
    internal static nint Monitor(nint hwnd) => MonitorFromWindow(hwnd, 2);

    internal static Bounds MonitorBounds(nint monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(monitor, ref info) ? info.Monitor : default;
    }

    internal static Bounds WindowBounds(nint hwnd)
    {
        const int ExtendedFrameBounds = 9;
        if (DwmGetWindowAttribute(hwnd, ExtendedFrameBounds, out var rect, Marshal.SizeOf<Bounds>()) != 0)
            GetWindowRect(hwnd, out rect);
        return rect;
    }

    internal static Int32Rect OnScreen(FrameworkElement element)
    {
        var start = element.PointToScreen(new Point(0, 0));
        var end = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
        return new((int)Math.Round(start.X), (int)Math.Round(start.Y),
            (int)Math.Round(end.X - start.X), (int)Math.Round(end.Y - start.Y));
    }

    internal static bool ConfigureOverlay(nint handle)
    {
        const int Style = -20, Transparent = 0x20, NoActivate = 0x08000000, ToolWindow = 0x80;
        const uint ExcludeFromCapture = 0x11;
        nint flags = GetWindowLongPtr(handle, Style) | Transparent | NoActivate | ToolWindow;
        SetWindowLongPtr(handle, Style, flags);
        if ((GetWindowLongPtr(handle, Style) & Transparent) == 0)
            throw new InvalidOperationException("Слой не пропускает ввод.");
        return SetWindowDisplayAffinity(handle, ExcludeFromCapture);
    }

    internal static void Position(nint hwnd, Int32Rect rect)
    {
        const int NoActivate = 0x10, NoZOrder = 0x04, NoOwnerZOrder = 0x200;
        SetWindowPos(hwnd, 0, rect.X, rect.Y, rect.Width, rect.Height,
            NoActivate | NoZOrder | NoOwnerZOrder);
    }

    internal static void PlaceOverlay(nint hwnd, Int32Rect area)
    {
        const int NoActivate = 0x10, NoOwnerZOrder = 0x200;
        if (!SetWindowPos(hwnd, -1, area.X, area.Y, area.Width, area.Height, NoActivate | NoOwnerZOrder))
            throw new InvalidOperationException("Не удалось расположить слой поверх окна.");
    }

    internal static bool IsAbove(nint candidate, nint layer)
    {
        // Перемещаем слой только если целевое окно действительно оказалось выше.
        const int Previous = 3;
        if (candidate == 0)
            return false;
        for (int i = 0; i < 128 && (layer = GetWindow(layer, Previous)) != 0; ++i)
            if (layer == candidate)
                return true;
        return false;
    }

    internal static Int32Rect VirtualScreen() =>
        new(GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    internal static bool ExclusiveFullscreen() =>
        SHQueryUserNotificationState(out int mode) == 0 && mode == 3;

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, int command);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out Bounds value, int size);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out Bounds rect);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, int flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);

    [DllImport("user32.dll")]
    internal static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, int flags);
}
