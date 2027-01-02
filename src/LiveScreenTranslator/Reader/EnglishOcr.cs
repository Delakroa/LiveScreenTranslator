using System.Buffers;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace LiveScreenTranslator.Reader;

internal sealed record OcrLine(string Text, Int32Rect Bounds, int InkHeight = 0, int ColumnRight = 0);

internal sealed class EnglishOcr
{
    private readonly OcrEngine _engine;

    internal EnglishOcr()
    {
        var language = OcrEngine.AvailableRecognizerLanguages
            .FirstOrDefault(l => l.LanguageTag.StartsWith("en-", StringComparison.OrdinalIgnoreCase));
        _engine = OcrEngine.TryCreateFromLanguage(language ?? new Language("en-US"))
            ?? throw new InvalidOperationException("Установите компонент распознавания текста для английского языка в настройках Windows.");
    }

    internal async Task<IReadOnlyList<OcrLine>> ReadAsync(
        byte[] bgra, int width, int height, CancellationToken token, bool quiet = false)
    {
        token.ThrowIfCancellationRequested();
        if (width <= 0 || height <= 0 || bgra.Length < checked(width * height * 4))
            throw new ArgumentException("Некорректный размер кадра BGRA.", nameof(bgra));

        using var bitmap = Prepare(bgra, width, height, quiet);
        token.ThrowIfCancellationRequested();
        var result = await _engine.RecognizeAsync(bitmap).AsTask(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        // Windows возвращает прямоугольники слов в масштабе переданного изображения.
        double sx = (double)width / bitmap.PixelWidth, sy = (double)height / bitmap.PixelHeight;
        var lines = new List<OcrLine>();
        foreach (var line in result.Lines)
        {
            var text = new StringBuilder();
            var heights = new List<int>();
            Rect bounds = Rect.Empty;
            foreach (var word in line.Words)
            {
                var r = word.BoundingRect;
                var box = new Rect(r.X * sx, r.Y * sy, r.Width * sx, r.Height * sy);
                if (box.Width <= 0 || box.Height <= 0 || word.Text.Length == 0)
                    continue;

                // Соседние столбцы меню могут попасть в одну строку OCR.
                if (!bounds.IsEmpty && box.Left - bounds.Right > 3 * Math.Max(bounds.Height, box.Height))
                    Finish();
                if (text.Length > 0 && !".,;:?!%)]}".Contains(word.Text[0]) && !"([{".Contains(text[^1]))
                    text.Append(' ');
                text.Append(word.Text);
                bounds.Union(box);
                if (word.Text.Any(char.IsAsciiLetterOrDigit))
                    heights.Add(Math.Max(1, (int)Math.Round(box.Height)));
            }
            Finish();

            void Finish()
            {
                string value = text.ToString().Trim();
                // Отдельные клавиши и кнопки окон сохраняем как есть.
                if (value.Count(char.IsAsciiLetter) >= 2)
                {
                    int x = Math.Max(0, (int)Math.Floor(bounds.Left));
                    int y = Math.Max(0, (int)Math.Floor(bounds.Top));
                    int right = Math.Min(width, (int)Math.Ceiling(bounds.Right));
                    int bottom = Math.Min(height, (int)Math.Ceiling(bounds.Bottom));
                    if (right > x && bottom > y)
                    {
                        // Наклон строки увеличивает её общую рамку, но не высоту отдельных слов.
                        heights.Sort();
                        int ink = heights.Count == 0 ? bottom - y : heights[heights.Count * 2 / 3];
                        var area = new Int32Rect(x, y, right - x, bottom - y);
                        lines.Add(MeasureInk(bgra, width, height, new OcrLine(value, area, ink)));
                    }
                }
                bounds = Rect.Empty;
                text.Clear();
                heights.Clear();
            }
        }
        return lines;
    }

    // У прямой контрастной строки уточняем видимые границы по кадру.
    // При наклоне, сложном фоне или нескольких строках оставляем оценку по словам.
    private static OcrLine MeasureInk(byte[] bgra, int width, int height, OcrLine line)
    {
        var box = line.Bounds;
        int ink = line.InkHeight;
        if (ink < 7 || box.Height > ink * 1.2) return line;
        int margin = Math.Clamp(ink / 5, 3, 10);
        int top = box.Y - margin, bottom = box.Y + box.Height + margin;
        if (top < 1 || bottom >= height || bottom - top > 256) return line;

        Span<int> rows = stackalloc int[bottom - top];
        rows.Clear();
        int step = Math.Max(1, box.Width / 160), samples = 0, usable = 0;
        for (int x = box.X; x < box.X + box.Width; x += step)
        {
            samples++;
            int above = Brightness(x, top - 1), below = Brightness(x, bottom);
            if (Math.Abs(above - below) > 40) continue;
            usable++;
            int background = (above + below) / 2;
            for (int y = top; y < bottom; y++)
                if (Math.Abs(Brightness(x, y) - background) >= 80)
                    rows[y - top]++;
        }
        if (usable < samples * .75) return line;
        int minimum = Math.Max(2, usable / 70);
        int first = 0, last = rows.Length - 1;
        while (first <= last && rows[first] < minimum) first++;
        while (last >= first && rows[last] < minimum) last--;
        int measured = last - first + 1;
        if (first == 0 || last == rows.Length - 1 || Math.Abs(measured - ink) > Math.Max(2, ink / 5))
            return line;
        box.Y = top + first;
        box.Height = measured;
        return line with { Bounds = box, InkHeight = measured };

        int Brightness(int x, int y)
        {
            int i = 4 * (y * width + x);
            return (bgra[i] + 2 * bgra[i + 1] + bgra[i + 2]) >> 2;
        }
    }

    private static SoftwareBitmap Prepare(byte[] bgra, int width, int height, bool quiet)
    {
        // Увеличиваем мелкий текст в небольших окнах, не раздувая кадры целого монитора.
        double limit = (double)OcrEngine.MaxImageDimension / Math.Max(width, height);
        double scale = Math.Min(limit, width <= 1280 && height <= 800 ? 2 : 1);
        if (scale == 1)
        {
            bool lightText = HasLightParagraph(bgra, width, height);
            if (quiet || lightText)
                return Grayscale(bgra, width, height, lightText);
            return SoftwareBitmap.CreateCopyFromBuffer(bgra.AsBuffer(0, width * height * 4),
                BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
        }

        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
        var scaled = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        var gray = new FormatConvertedBitmap(scaled, PixelFormats.Gray8, null, 0);
        int size = checked(gray.PixelWidth * gray.PixelHeight);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            gray.CopyPixels(buffer, gray.PixelWidth, 0);
            return SoftwareBitmap.CreateCopyFromBuffer(buffer.AsBuffer(0, size),
                BitmapPixelFormat.Gray8, gray.PixelWidth, gray.PixelHeight, BitmapAlphaMode.Ignore);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    // На тёмных страницах цветная анимация под текстом может скрыть от OCR
    // целые строки. Ищем несколько полос из светлых штрихов с тёмными зазорами.
    internal static bool HasLightParagraph(byte[] pixels, int width, int height)
    {
        int step = Math.Clamp(width / 480, 2, 6);
        int samples = width / step;
        int bands = 0, streak = 0, gap = 0, brightRows = 0;
        int minimum = Math.Max(3, height / (140 * step));
        for (int y = height / 24; y < height - height / 24; y += step)
        {
            int bright = 0, edges = 0, dark = 0;
            bool last = false;
            for (int x = 0; x < width; x += step)
            {
                int p = (y * width + x) * 4;
                bool white = pixels[p] > 170 && pixels[p + 1] > 170 && pixels[p + 2] > 170;
                if (white) bright++;
                if (!last && white) edges++;
                if (pixels[p] + 2 * pixels[p + 1] + pixels[p + 2] < 4 * 100) dark++;
                last = white;
            }
            if (bright > samples / 4 && ++brightRows >= minimum) return false;
            if (edges >= 8 && bright >= samples / 50 && bright < samples / 5 && dark > samples * .6)
            {
                if (gap >= 2) streak = 0;
                gap = 0;
                if (++streak == minimum) bands++;
            }
            else gap++;
        }
        return bands >= 3;
    }

    private static SoftwareBitmap Grayscale(byte[] pixels, int width, int height, bool lightText)
    {
        int size = checked(width * height);
        var buffer = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            for (int j = 0; j < size; j++)
            {
                int i = j * 4;
                // У светлых букв яркие все три канала. Отсеиваем насыщенные цвета
                // и оставляем плавные края букв. Исходный кадр для подложки не меняем.
                buffer[j] = lightText
                    ? (byte)Math.Clamp(128 + 4 * (Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2])) - 148), 0, 255)
                    : (byte)((pixels[i] + 2 * pixels[i + 1] + pixels[i + 2]) >> 2);
            }
            return SoftwareBitmap.CreateCopyFromBuffer(buffer.AsBuffer(0, size),
                BitmapPixelFormat.Gray8, width, height, BitmapAlphaMode.Ignore);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
}
