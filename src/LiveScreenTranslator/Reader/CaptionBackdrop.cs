using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiveScreenTranslator.Reader;

internal sealed class CaptionBackdrop
{
    // Только цвета двух полос. Буфер захвата возвращается в пул сразу после OCR.
    private readonly Color[] _edges;
    private readonly Lazy<Brush> _background;

    internal Color SampleColor { get; }
    internal bool UseDarkText { get; }
    internal Brush Background => _background.Value;

    private CaptionBackdrop(Color[] edges)
    {
        _edges = edges;
        int r = 0, g = 0, b = 0;
        foreach (var color in edges)
        {
            r += color.R;
            g += color.G;
            b += color.B;
        }
        SampleColor = Color.FromRgb((byte)(r / edges.Length), (byte)(g / edges.Length), (byte)(b / edges.Length));
        UseDarkText = Brightness(SampleColor.R, SampleColor.G, SampleColor.B) >= 125;
        // Для неизменившихся и непереведённых строк объекты WPF не нужны.
        _background = new Lazy<Brush>(CreateBrush);
    }

    internal static CaptionBackdrop Sample(byte[] bgra, int width, int height, Int32Rect bounds)
    {
        if (width <= 0 || height <= 0 || (long)width * height > bgra.Length / 4)
            throw new ArgumentException("Некорректный размер кадра BGRA.", nameof(bgra));

        int left = Math.Clamp(bounds.X, 0, width - 1);
        int top = Math.Clamp(bounds.Y, 0, height - 1);
        int right = (int)Math.Clamp((long)bounds.X + bounds.Width, left + 1, width);
        int bottom = (int)Math.Clamp((long)bounds.Y + bounds.Height, top + 1, height);
        int columns = Math.Clamp((right - left + 7) / 8, 1, 64);
        var edges = new Color[columns * 2];
        int step = Math.Max(1, (right - left) / (3 * columns));
        // Засечки и обводка иногда выходят за прямоугольник OCR на несколько пикселей.
        int inset = Math.Clamp((bottom - top) / 8, 2, 7);

        for (int i = 0; i < columns; i++)
        {
            int x = left + (int)((2L * i + 1) * (right - left) / (2 * columns));
            // У края кадра повторяем доступную полосу вместо пикселей самих букв.
            if (top > 0) edges[i] = ReadBand(x, top - 1 - inset, -1);
            if (bottom < height) edges[i + columns] = ReadBand(x, bottom + inset, 1);
            if (top == 0 && bottom == height)
            {
                // Если текст занимает всю высоту, пробуем ближайшие боковые поля.
                int side = left > 0 && (right == width || i * 2 < columns) ? left - 1 : Math.Min(right, width - 1);
                edges[i] = edges[i + columns] = ReadBand(side, height / 2, 1, true);
            }
            else if (top == 0) edges[i] = edges[i + columns];
            else if (bottom == height) edges[i + columns] = edges[i];
        }
        return new CaptionBackdrop(edges);

        Color ReadBand(int x, int y, int direction, bool side = false)
        {
            // Медиана подавляет контуры букв и одиночные блики на неоднородном фоне.
            Span<byte> red = stackalloc byte[9], green = stackalloc byte[9], blue = stackalloc byte[9];
            int n = 0;
            for (int row = 0; row < 3; row++)
            {
                int sy = Math.Clamp(y + row * direction, 0, height - 1);
                for (int col = -1; col <= 1; col++)
                {
                    int sx = side ? x : Math.Clamp(x + col * step, left, right - 1);
                    int offset = (sy * width + sx) * 4;
                    blue[n] = bgra[offset];
                    green[n] = bgra[offset + 1];
                    red[n++] = bgra[offset + 2];
                }
            }
            red.Sort();
            green.Sort();
            blue.Sort();
            return Color.FromRgb(red[4], green[4], blue[4]);
        }
    }

    internal bool SimilarTo(CaptionBackdrop other)
    {
        if (UseDarkText != other.UseDarkText || _edges.Length != other._edges.Length)
            return false;
        int total = 0;
        for (int i = 0; i < _edges.Length; i++)
        {
            var a = _edges[i];
            var b = other._edges[i];
            int difference = Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
            if (difference > 72)
                return false;
            total += difference;
        }
        return total <= 18 * _edges.Length;
    }

    private static double Brightness(double r, double g, double b) =>
        Math.Sqrt(.2126 * r * r + .7152 * g * g + .0722 * b * b);

    private Brush CreateBrush()
    {
        const int rows = 8;
        int columns = _edges.Length / 2;
        byte[] pixels = new byte[columns * rows * 4];
        for (int y = 0; y < rows; y++)
        {
            double t = (double)y / (rows - 1);
            for (int x = 0; x < columns; x++)
            {
                var a = _edges[x];
                var b = _edges[x + columns];
                double r = a.R + (b.R - a.R) * t;
                double g = a.G + (b.G - a.G) * t;
                double blue = a.B + (b.B - a.B) * t;
                // По краям сохраняем исходный цвет. Под буквами корректируем только
                // участки, где выбранный цвет текста слился бы с фоном.
                double light = Brightness(r, g, blue);
                double mix = 0;
                if (y > 0 && y < rows - 1)
                {
                    if (UseDarkText && light < 140) mix = (140 - light) / (255 - light);
                    if (!UseDarkText && light > 110) mix = (light - 110) / light;
                }
                double tint = UseDarkText ? 255 * mix : 0;
                int offset = (y * columns + x) * 4;
                pixels[offset] = (byte)Math.Round(blue * (1 - mix) + tint);
                pixels[offset + 1] = (byte)Math.Round(g * (1 - mix) + tint);
                pixels[offset + 2] = (byte)Math.Round(r * (1 - mix) + tint);
                pixels[offset + 3] = 255;
            }
        }
        var image = BitmapSource.Create(columns, rows, 96, 96, PixelFormats.Bgra32, null, pixels, columns * 4);
        image.Freeze();
        var brush = new ImageBrush(image) { Stretch = Stretch.Fill };
        brush.Freeze();
        return brush;
    }
}
