using System.Runtime.InteropServices;
using System.Windows;

namespace LiveScreenTranslator.Reader;

// Сдвигаем только окно с клиентской областью ровно в размер монитора.
// Рамка останется за его краями и может попасть на соседний монитор.
internal sealed class WindowFit : IDisposable
{
    private readonly record struct Geometry(
        Int32Rect Window, Int32Rect Client, Int32Rect Screen, nint Monitor, nint Frame);

    private readonly Source _target;
    private readonly Int32Rect _original;
    private readonly Geometry _applied;
    private bool _canRestore = true;

    private WindowFit(Source target, Int32Rect original, Geometry applied)
    {
        _target = target;
        _original = original;
        _applied = applied;
    }

    internal static bool CanFit(Source target) => Plan(target, out _, out _);

    // У обычного окна Windows в кадр захвата попадает и системная строка заголовка.
    internal static int ClientTop(Source source, int width, int height)
    {
        if (source.IsMonitor || !source.IsAlive) return 0;
        var area = source.Area();
        var origin = new PointXY();
        if (!ReaderOverlay.FitsFrame(area, width, height) || !ClientToScreen(source.Handle, ref origin))
            return 0;
        int top = origin.Y - area.Y;
        return top > 0 && top < height / 3 ? top : 0;
    }

    internal static WindowFit? TryFit(Source target)
    {
        if (!Plan(target, out var before, out var expected) ||
            !Read(target, out var unchanged) || unchanged != before)
            return null;

        if (Move(target, expected.Window) && Read(target, out var actual) && actual == expected)
            return new WindowFit(target, before.Window, actual);

        // Игра может скорректировать предложенные ей координаты.
        if (IsNormal(target) && GetWindowRect(target.Handle, out var current) &&
            (current.Left != before.Window.X || current.Top != before.Window.Y))
            Move(target, before.Window);
        return null;
    }

    internal bool StillApplied
    {
        get
        {
            // После замеченного перемещения больше не управляем этим окном.
            if (_canRestore && (!Read(_target, out var current) || current != _applied))
                _canRestore = false;
            return _canRestore;
        }
    }

    public void Dispose()
    {
        if (!StillApplied)
            return;
        _canRestore = false;
        Move(_target, _original);
    }

    private static bool Plan(Source target, out Geometry before, out Geometry expected)
    {
        expected = default;
        if (!Read(target, out before) || before.Window == before.Client ||
            before.Client.Width != before.Screen.Width || before.Client.Height != before.Screen.Height ||
            before.Client == before.Screen)
            return false;

        var window = before.Window;
        window.X += before.Screen.X - before.Client.X;
        window.Y += before.Screen.Y - before.Client.Y;
        expected = before with { Window = window, Client = before.Screen };
        return true;
    }

    private static bool IsNormal(Source target) => !target.IsMonitor && target.IsAlive &&
        IsWindowVisible(target.Handle) && !IsIconic(target.Handle) && !IsZoomed(target.Handle);

    private static bool Read(Source target, out Geometry geometry)
    {
        geometry = default;
        if (!IsNormal(target))
            return false;

        const int Style = -16, Child = 0x40000000, Caption = 0x00C00000, ThickFrame = 0x00040000;
        var hwnd = target.Handle;
        nint style = GetWindowLongPtr(hwnd, Style);
        nint frame = style & (Caption | ThickFrame);
        if (frame == 0 || (style & Child) != 0 ||
            !GetWindowRect(hwnd, out var window) || !GetClientRect(hwnd, out var client))
            return false;

        // SetWindowPos использует полный прямоугольник окна, включая невидимые края DWM.
        var origin = new PointXY { X = client.Left, Y = client.Top };
        var monitor = Desktop.Monitor(hwnd);
        var screen = Desktop.MonitorBounds(monitor);
        if (!ClientToScreen(hwnd, ref origin) || screen.Width <= 0 || screen.Height <= 0 ||
            window.Width <= 0 || window.Height <= 0 || client.Width <= 0 || client.Height <= 0)
            return false;

        geometry = new Geometry(
            new Int32Rect(window.Left, window.Top, window.Width, window.Height),
            new Int32Rect(origin.X, origin.Y, client.Width, client.Height),
            new Int32Rect(screen.Left, screen.Top, screen.Width, screen.Height), monitor, frame);
        return true;
    }

    private static bool Move(Source target, Int32Rect position)
    {
        const int NoSize = 0x01, NoZOrder = 0x04, NoActivate = 0x10, NoOwnerZOrder = 0x200;
        return IsNormal(target) && SetWindowPos(target.Handle, 0, position.X, position.Y, 0, 0,
            NoSize | NoZOrder | NoActivate | NoOwnerZOrder);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointXY { internal int X, Y; }

    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Desktop.Bounds rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out Desktop.Bounds rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref PointXY point);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, int flags);
}
