using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiveScreenTranslator.Scene;

internal enum Cue { None, Goal, Open, Close }

// Рисуем эталоны на том же масштабе, что и текст тестового окна.
// Распознаватель получает только пиксели свежего кадра и две области поиска.
internal sealed class Captions
{
    internal const int Width = 180, Height = 44;
    internal readonly record struct Label(BitmapSource English, BitmapSource Russian, GlyphMask Mask);

    private readonly Dictionary<Cue, Label> _labels = new();

    internal Captions(double scale)
    {
        Add(Cue.Goal, "Find the key", "Найти ключ");
        Add(Cue.Open, "Open door", "Открыть дверь");
        Add(Cue.Close, "Close door", "Закрыть дверь");

        void Add(Cue key, string en, string ru)
        {
            var original = Render(en, scale, false);
            _labels.Add(key, new Label(original, Render(ru, scale, true), new GlyphMask(original)));
        }
    }

    internal Label this[Cue key] => _labels[key];

    internal const double MaxDifference = 0.075;

    internal Cue DetectCommand(byte[] frame, int width, int height, int stride, int left, int top)
    {
        // У фраз одинаковое окончание. Сравниваем обе оценки, прежде чем выбрать перевод.
        double open = this[Cue.Open].Mask.Difference(frame, width, height, stride, left, top);
        double close = this[Cue.Close].Mask.Difference(frame, width, height, stride, left, top);
        if (Math.Min(open, close) >= MaxDifference || Math.Abs(open - close) < 0.02)
            return Cue.None;
        return open < close ? Cue.Open : Cue.Close;
    }

    private static BitmapSource Render(string text, double scale, bool translated)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Round(Width * scale),
            (int)Math.Round(Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        var caption = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI Semibold"), 18, Brushes.White, scale);
        using (var ctx = visual.RenderOpen())
        {
            ctx.DrawRectangle(new SolidColorBrush(Color.FromRgb(18, 33, 43)), null,
                new Rect(0, 0, Width, Height));
            ctx.DrawText(caption, new Point((Width - caption.Width) / 2, (Height - caption.Height) / 2));
            if (translated)
                ctx.DrawRectangle(new SolidColorBrush(Color.FromRgb(134, 227, 204)), null,
                    new Rect(Width - 6, Height / 2 - 3, 2, 6));
        }
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}

internal sealed class GlyphMask
{
    private readonly record struct Sample(int X, int Y, bool Ink);
    private readonly Sample[] _points;
    private readonly int _width, _height;

    internal GlyphMask(BitmapSource image)
    {
        _width = image.PixelWidth;
        _height = image.PixelHeight;
        byte[] pixels = new byte[_width * _height * 4];
        image.CopyPixels(pixels, _width * 4, 0);
        var samples = new List<Sample>();
        for (int y = 0; y < _height; y++)
        for (int x = 0; x < _width; x++)
        {
            byte green = pixels[4 * (y * _width + x) + 1];
            // Проверяем светлые штрихи и часть тёмного фона, исключая сглаженные края.
            if (green > 190 || green < 65 && (x + 3 * y) % 17 == 0)
                samples.Add(new(x, y, green > 190));
        }
        _points = samples.ToArray();
    }

    internal double Difference(byte[] pixels, int width, int height, int stride, int left, int top)
    {
        int best = _points.Length;
        // При дробном DPI край контрола может округлиться на физический пиксель.
        for (int dy = -1; dy <= 1; dy++)
        for (int dx = -1; dx <= 1; dx++)
        {
            int x = left + dx, y = top + dy;
            if (x < 0 || y < 0 || x + _width > width || y + _height > height)
                continue;
            int errors = 0;
            int offset = y * stride + 4 * x + 1;
            foreach (var point in _points)
            {
                bool ink = pixels[offset + point.Y * stride + 4 * point.X] >= 128;
                if (ink != point.Ink && ++errors >= best)
                    break;
            }
            best = Math.Min(best, errors);
            if (best == 0)
                return 0;
        }
        return (double)best / _points.Length;
    }
}
