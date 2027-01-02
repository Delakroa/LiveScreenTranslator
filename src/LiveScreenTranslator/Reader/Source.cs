using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace LiveScreenTranslator.Reader;

internal sealed record Source(nint Handle, bool IsMonitor, string Caption, uint ProcessId)
{
    public override string ToString() => Caption;

    internal static Source Window(nint hwnd, string title)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        return new(hwnd, false, title, pid);
    }

    internal bool IsAlive
    {
        get
        {
            if (IsMonitor)
                return Desktop.MonitorBounds(Handle).Width > 0;
            return GetWindowThreadProcessId(Handle, out uint pid) != 0 && pid == ProcessId;
        }
    }

    internal bool CanDisplay => IsMonitor ||
        (IsWindowVisible(Handle) && !IsIconic(Handle) && GetForegroundWindow() == Handle);

    internal bool HasSameCaption()
    {
        // Список хранит до 511 символов. Лишний символ не даст принять обрезанный заголовок.
        var title = new StringBuilder(513);
        return !IsMonitor && IsAlive && GetWindowText(Handle, title, title.Capacity) > 0 && title.ToString() == Caption;
    }

    internal Int32Rect Area()
    {
        var box = IsMonitor ? Desktop.MonitorBounds(Handle) : Desktop.WindowBounds(Handle);
        return new Int32Rect(box.Left, box.Top, Math.Max(0, box.Width), Math.Max(0, box.Height));
    }

    internal static List<Source> List()
    {
        var sources = new List<Source>();
        var title = new StringBuilder(512);
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != Environment.ProcessId && IsWindowVisible(hwnd) &&
                GetWindowText(hwnd, title, title.Capacity) > 0 &&
                GetWindow(hwnd, 4) == 0 && hwnd != GetShellWindow() &&
                DwmGetWindowAttribute(hwnd, 14, out int cloaked, sizeof(int)) == 0 && cloaked == 0)
                sources.Add(new(hwnd, false, title.ToString(), pid));
            return true;
        }, 0);

        int n = 0;
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var r = Desktop.MonitorBounds(monitor);
            sources.Add(new(monitor, true, $"Весь монитор {++n}  ·  {r.Width} × {r.Height}", 0));
            return true;
        }, 0);
        return sources;
    }

    private delegate bool EnumWindow(nint hwnd, nint data);
    private delegate bool EnumMonitor(nint monitor, nint hdc, nint rect, nint data);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint hdc, nint clip, EnumMonitor callback, nint data);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder title, int size);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, int cmd);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int code, out int value, int size);
}
