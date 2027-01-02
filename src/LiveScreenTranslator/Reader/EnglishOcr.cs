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

internal sealed record OcrLine(string Text, Int32Rect Bounds);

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
        byte[] bgra, int width, int height, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (width <= 0 || height <= 0 || bgra.Length < checked(width * height * 4))
            throw new ArgumentException("Некорректный размер кадра BGRA.", nameof(bgra));

        using var bitmap = Prepare(bgra, width, height);
        token.ThrowIfCancellationRequested();
        var result = await _engine.RecognizeAsync(bitmap).AsTask(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        // Windows возвращает прямоугольники слов в масштабе переданного изображения.
        double sx = (double)width / bitmap.PixelWidth, sy = (double)height / bitmap.PixelHeight;
        var lines = new List<OcrLine>();
        foreach (var line in result.Lines)
        {
            var text = new StringBuilder();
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
                        lines.Add(new OcrLine(value, new Int32Rect(x, y, right - x, bottom - y)));
                }
                bounds = Rect.Empty;
                text.Clear();
            }
        }
        return lines;
    }

    private static SoftwareBitmap Prepare(byte[] bgra, int width, int height)
    {
        // Увеличиваем мелкий текст в небольших окнах, не раздувая кадры целого монитора.
        double limit = (double)OcrEngine.MaxImageDimension / Math.Max(width, height);
        double scale = Math.Min(limit, width <= 1280 && height <= 800 ? 2 : 1);
        if (scale == 1)
            return SoftwareBitmap.CreateCopyFromBuffer(bgra.AsBuffer(0, width * height * 4),
                BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);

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
}
