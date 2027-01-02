using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace LiveScreenTranslator.Reader;

internal sealed record TranslatedLine(string Original, string Translation, Int32Rect Bounds,
    CaptionBackdrop Backdrop, int InkHeight = 0, bool MaskOnly = false, int ColumnRight = 0);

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
        _window.DpiChanged += (_, _) => _area = default;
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

    // Границы окна и кадра Windows могут быть округлены по-разному.
    // Допуск задан в физических пикселях. Координаты надписей не растягиваем.
    internal static bool FitsFrame(Int32Rect area, int width, int height) =>
        area.Width > 0 && area.Height > 0 && width > 0 && height > 0 &&
        Math.Abs(area.Width - width) <= 2 && Math.Abs(area.Height - height) <= 2;

    internal static Int32Rect Clip(Int32Rect area, Int32Rect desktop)
    {
        int x = Math.Max(area.X, desktop.X), y = Math.Max(area.Y, desktop.Y);
        int right = Math.Min(area.X + area.Width, desktop.X + desktop.Width);
        int bottom = Math.Min(area.Y + area.Height, desktop.Y + desktop.Height);
        return right > x && bottom > y ? new Int32Rect(x, y, right - x, bottom - y) : default;
    }

    internal void Present(Int32Rect area, IReadOnlyList<TranslatedLine> lines, nint target, int textSize = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var viewport = Clip(area, Desktop.VirtualScreen());
        if (viewport.IsEmpty || lines.Count == 0)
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
        if (_area != viewport || Desktop.IsAbove(target, _handle))
        {
            // При переносе на другой монитор WPF может изменить размер прямо
            // внутри SetWindowPos. В этом случае DpiChanged сбросит сохранённую область.
            _area = viewport;
            Desktop.PlaceOverlay(_handle, viewport);
        }
        _surface.Update(lines, area.X - viewport.X, area.Y - viewport.Y, textSize);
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

    internal sealed class Surface : FrameworkElement
    {
        private static readonly Typeface Typeface = new("Segoe UI Semibold");
        private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(19, 21, 25));
        private static readonly Brush LightEdge = new SolidColorBrush(Color.FromArgb(110, 255, 255, 255));
        private static readonly Brush DarkEdge = new SolidColorBrush(Color.FromArgb(145, 0, 0, 0));
        private TranslatedLine[] _source = [], _lines = [];
        private int _dx, _dy, _textSize;

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            InvalidateVisual();
        }

        internal void Update(IReadOnlyList<TranslatedLine> lines, int dx = 0, int dy = 0, int textSize = 0)
        {
            if (_dx == dx && _dy == dy && _textSize == textSize && _source.SequenceEqual(lines))
                return;
            _textSize = textSize;
            _dx = dx;
            _dy = dy;
            _source = lines.ToArray();
            _lines = DialogueBounds.Align(_source, _lines);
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
                var box = new Rect((b.X + _dx) / dpi.DpiScaleX, (b.Y + _dy) / dpi.DpiScaleY,
                    b.Width / dpi.DpiScaleX, b.Height / dpi.DpiScaleY);
                return Rect.Intersect(box, screen);
            }).ToArray();

            for (int i = 0; i < boxes.Length; i++)
            {
                var box = boxes[i];
                string text = _lines[i].Translation.Trim();
                if (box.IsEmpty || box.Width <= 0 || box.Height <= 0)
                    continue;
                var backdrop = _lines[i].Backdrop;
                if (_lines[i].MaskOnly)
                {
                    dc.DrawRectangle(backdrop.Background, null, box);
                    continue;
                }
                if (text.Length == 0) continue;

                // Соседние строки делят зазор пополам. Плашка всегда покрывает оригинал.
                double left = 0, right = screen.Right;
                bool fixedSize = _textSize > 0;
                bool paragraph = _lines[i].ColumnRight > 0;
                double inkHeight = Math.Max(1, (_lines[i].InkHeight > 0 ?
                    _lines[i].InkHeight : _lines[i].Bounds.Height) / dpi.DpiScaleY);
                double extra = Math.Max(3, ((fixedSize ? _textSize : inkHeight) - box.Height) / 2 + 2);
                double top = Math.Max(0, box.Top - extra), bottom = Math.Min(screen.Bottom, box.Bottom + extra);
                foreach (var other in boxes)
                {
                    if (other.IsEmpty || other.Bottom < box.Top - 2 * extra || other.Top > box.Bottom + 2 * extra)
                        continue;
                    if (other.Bottom <= box.Top)
                        top = Math.Max(top, (other.Bottom + box.Top) / 2);
                    else if (other.Top >= box.Bottom)
                        bottom = Math.Min(bottom, (other.Top + box.Bottom) / 2);
                    else if (other.Right <= box.Left)
                        left = Math.Max(left, (other.Right + box.Left) / 2);
                    else if (other.Left >= box.Right)
                        right = Math.Min(right, (other.Left + box.Right) / 2);
                }

                if (paragraph)
                {
                    left = Math.Max(left, box.Left - 3);
                    right = Math.Min(right, (_lines[i].ColumnRight + _dx) / dpi.DpiScaleX + 3);
                }
                // У абзаца один кегль и одна базовая линия на каждой позиции. Буквы
                // с выносными элементами не должны влиять на масштаб остальных букв.
                double font = fixedSize ? _textSize :
                    Math.Clamp(Math.Round(inkHeight * (paragraph ? 1.18 : 1.3)), 9, 300);
                var caption = new FormattedText(text, CultureInfo.GetCultureInfo("ru-RU"),
                    FlowDirection.LeftToRight, Typeface, font,
                    backdrop.UseDarkText ? LightEdge : DarkEdge, dpi.PixelsPerDip);
                // У FormattedText в Extent есть по пикселю для сглаживания сверху и снизу.
                double sy = fixedSize || paragraph ? 1 : inkHeight / Math.Max(1, caption.Extent - 2 / dpi.PixelsPerDip);
                double room = Math.Max(1, right - left - 6);
                // При нехватке места слегка сужаем текст, сохраняя высоту букв.
                double sx = fixedSize && !paragraph ? 1 :
                    Math.Clamp(room / Math.Max(1, caption.Width), sy * (paragraph ? .60 : .8), sy);
                if (caption.Width * sx > room)
                {
                    caption.MaxTextWidth = room / sx;
                    caption.MaxLineCount = 1;
                    caption.Trimming = TextTrimming.CharacterEllipsis;
                }
                double width = Math.Min(right - left, Math.Max(box.Width + 6, caption.Width * sx + 10));
                double x = paragraph ? left :
                    Math.Clamp(box.Left - (width - box.Width) / 2, left, Math.Max(left, right - width));
                double height = bottom - top;
                double tx = paragraph ? box.Left : x + (width - caption.Width * sx) / 2;
                double ty = paragraph ? box.Top + (inkHeight + font * .7) / 2 - caption.Baseline :
                    box.Top + box.Height / 2 - (caption.Height + caption.OverhangAfter - caption.Extent / 2) * sy;
                dc.DrawRoundedRectangle(backdrop.Background, null, new Rect(x, top, width, height), 3, 3);
                dc.PushTransform(new TranslateTransform(Math.Round(tx), Math.Round(ty)));
                dc.PushTransform(new ScaleTransform(sx, sy));
                dc.DrawText(caption, new Point(0, 1));
                caption.SetForegroundBrush(backdrop.UseDarkText ? Ink : Brushes.White);
                dc.DrawText(caption, new Point());
                dc.Pop();
                dc.Pop();
            }
        }
    }
}
