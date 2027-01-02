using System.Runtime.InteropServices;
using System.Windows;
using LiveScreenTranslator;
using LiveScreenTranslator.Reader;

internal static class WindowFitTest
{
    internal static void Verify()
    {
        const int style = 0x04CA0000; // Окно с заголовком и фиксированной рамкой.
        const int noSize = 1, noActivate = 0x10, showWindow = 0x40, noSendChanging = 0x400;
        const int bottom = 1;
        var screen = Desktop.MonitorBounds(Desktop.Monitor(0));
        var hwnd = CreateWindowEx(0, "STATIC", "Fit test", style,
            screen.Left, screen.Top, 320, 240, 0, 0, 0, 0);
        if (hwnd == 0) throw new InvalidOperationException("create fit test window");
        try
        {
            // Скрытое окно уже получило DPI монитора. Учитываем реальную толщину его рамки.
            if (!GetWindowRect(hwnd, out var outer) || !GetClientRect(hwnd, out var client))
                throw new InvalidOperationException("measure fit test frame");
            int width = screen.Width + outer.Width - client.Width;
            int height = screen.Height + outer.Height - client.Height;
            // Без SWP_NOSENDCHANGING Windows может ограничить высоту вместе с заголовком.
            if (!SetWindowPos(hwnd, bottom, screen.Left, screen.Top, width, height,
                noActivate | showWindow | noSendChanging))
                throw new InvalidOperationException("size fit test window");

            var source = Source.Window(hwnd, "Fit test");
            var initial = ClientArea(hwnd);
            if (!WindowFit.CanFit(source)) throw new InvalidOperationException("fit not offered");
            using (var fit = WindowFit.TryFit(source))
            {
                var expected = new Int32Rect(screen.Left, screen.Top, screen.Width, screen.Height);
                if (fit?.StillApplied != true || ClientArea(hwnd) != expected || WindowFit.CanFit(source))
                    throw new InvalidOperationException("client did not fill monitor");
            }
            if (ClientArea(hwnd) != initial) throw new InvalidOperationException("restore original position");

            Int32Rect moved;
            using (var fit = WindowFit.TryFit(source))
            {
                if (fit == null || !SetWindowPos(hwnd, bottom, screen.Left + 12, screen.Top + 10,
                    0, 0, noActivate | noSize))
                    throw new InvalidOperationException("move fitted window");
                moved = ClientArea(hwnd);
                if (moved == initial || fit.StillApplied) throw new InvalidOperationException("manual move ignored");
            }
            if (ClientArea(hwnd) != moved) throw new InvalidOperationException("manual move undone");
            Console.WriteLine("OK fit, restore, preserve manual move");
        }
        finally { DestroyWindow(hwnd); }
    }

    private static Int32Rect ClientArea(nint hwnd)
    {
        if (!GetClientRect(hwnd, out var rect)) throw new InvalidOperationException("measure test client");
        MapWindowPoints(hwnd, 0, ref rect, 2);
        return new Int32Rect(rect.Left, rect.Top, rect.Width, rect.Height);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(int ex, string cls, string title, int style, int x, int y,
        int width, int height, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Desktop.Bounds rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out Desktop.Bounds rect);
    [DllImport("user32.dll")] private static extern int MapWindowPoints(nint from, nint to, ref Desktop.Bounds rect, int count);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, int flags);
}
