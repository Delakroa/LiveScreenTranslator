using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace LiveScreenTranslator.Reader;

internal sealed record TranslatedLine(string Original, string Translation, Int32Rect Bounds);

internal sealed class ReaderOverlay : IDisposable
{
    private readonly Surface _surface = new();
    private readonly Window _window;
    private readonly nint _handle;
    private Int32Rect _area;
    private bool _disposed;

    internal ReaderOverlay()
    {
        _window = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            Focusable = false,
            IsHitTestVisible = false,
            Topmost = true,
            Width = 1,
            Height = 1,
            Content = _surface
        };
        try
        {
            _handle = new WindowInteropHelper(_window).EnsureHandle();
            Configure();
        }
        catch
        {
            _window.Close();
            throw;
        }
    }

    private void Configure()
    {
        if (!Desktop.ConfigureOverlay(_handle))
            throw new InvalidOperationException("Windows не смогла исключить слой перевода из захвата.");
    }

    internal void Present(Int32Rect area, IReadOnlyList<TranslatedLine> lines)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (area.Width <= 0 || area.Height <= 0 || lines.Count == 0)
        {
            Hide();
            return;
        }

        if (!_window.IsVisible)
        {
            _window.Show();
            try
            {
                Configure();
            }
            catch
            {
                Hide();
                throw;
            }
        }
        if (_area != area)
        {
            Desktop.Position(_handle, area);
            _area = area;
        }
        _surface.Update(lines);
    }

    internal void Hide()
    {
        if (_disposed)
            return;
        if (_window.IsVisible)
            _window.Hide();
        _surface.Update([]);
        _area = default;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _surface.Update([]);
        _window.Close();
    }

    private sealed class Surface : FrameworkElement
    {
        private static readonly Typeface Typeface = new("Segoe UI Semibold");
        private static readonly Brush Panel = new SolidColorBrush(Color.FromRgb(18, 33, 43));
        private TranslatedLine[] _lines = [];

        internal void Update(IReadOnlyList<TranslatedLine> lines)
        {
            if (_lines.SequenceEqual(lines))
                return;
            _lines = lines.ToArray();
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var screen = new Rect(RenderSize);
            // Координаты распознавания даны в пикселях кадра. WPF рисует в логических единицах.
            var boxes = _lines.Select(line =>
            {
                var b = line.Bounds;
                var box = new Rect(b.X / dpi.DpiScaleX, b.Y / dpi.DpiScaleY,
                    b.Width / dpi.DpiScaleX, b.Height / dpi.DpiScaleY);
                return Rect.Intersect(box, screen);
            }).ToArray();

            for (int i = 0; i < boxes.Length; i++)
            {
                var box = boxes[i];
                string text = _lines[i].Translation.Trim();
                if (box.IsEmpty || box.Width <= 0 || box.Height <= 0 || text.Length == 0)
                    continue;

                // Соседние строки делят зазор пополам. Плашка всегда покрывает оригинал.
                double left = 0, right = screen.Right;
                double top = Math.Max(0, box.Top - 3), bottom = Math.Min(screen.Bottom, box.Bottom + 3);
                foreach (var other in boxes)
                {
                    if (other.IsEmpty || other.Bottom < box.Top - 6 || other.Top > box.Bottom + 6)
                        continue;
                    if (other.Right <= box.Left)
                        left = Math.Max(left, (other.Right + box.Left) / 2);
                    else if (other.Left >= box.Right)
                        right = Math.Min(right, (other.Left + box.Right) / 2);
                    else if (other.Bottom <= box.Top)
                        top = Math.Max(top, (other.Bottom + box.Top) / 2);
                    else if (other.Top >= box.Bottom)
                        bottom = Math.Min(bottom, (other.Top + box.Bottom) / 2);
                }

                var caption = new FormattedText(text, CultureInfo.GetCultureInfo("ru-RU"),
                    FlowDirection.LeftToRight, Typeface, Math.Clamp(box.Height * 1.08, 12, 72),
                    Brushes.White, dpi.PixelsPerDip);
                double width = Math.Min(right - left, Math.Max(box.Width + 6, caption.Width + 10));
                double x = Math.Clamp(box.Left - (width - box.Width) / 2, left, Math.Max(left, right - width));
                double height = bottom - top;
                double scale = Math.Min(1, Math.Min(Math.Max(1, width - 6) / Math.Max(1, caption.Width),
                    height / caption.Height));
                dc.DrawRectangle(Panel, null, new Rect(x, top, width, height));
                dc.PushTransform(new TranslateTransform(x + (width - caption.Width * scale) / 2,
                    top + (height - caption.Height * scale) / 2));
                dc.PushTransform(new ScaleTransform(scale, scale));
                dc.DrawText(caption, new Point());
                dc.Pop();
                dc.Pop();
            }
        }
    }
}
