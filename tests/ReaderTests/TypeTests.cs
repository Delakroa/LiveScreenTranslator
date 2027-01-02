using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveScreenTranslator.Reader;

internal static class TypeTests
{
    private const int Width = 1040, Height = 200;

    internal static async Task VerifyAsync()
    {
        var ocr = new EnglishOcr();
        var surface = new ReaderOverlay.Surface();
        foreach (var (family, size, dark) in new[] { ("Segoe UI", 26, false), ("Georgia", 44, false),
            ("Arial Black", 68, false), ("Times New Roman", 36, true), ("Consolas", 54, true) })
        {
            var source = new DrawingVisual();
            using (var context = source.RenderOpen())
            {
                context.DrawRectangle(dark ? Brushes.MidnightBlue : Brushes.White, null, new Rect(0, 0, Width, Height));
                var text = new FormattedText("Cross the bridge", CultureInfo.GetCultureInfo("en-US"),
                    FlowDirection.LeftToRight, new Typeface(family), size, dark ? Brushes.White : Brushes.Black, 1);
                context.DrawText(text, new Point(95, 45));
            }
            var pixels = Render(source);
            var original = Measure(pixels, dark);
            var lines = await ocr.ReadAsync(pixels, Width, Height, CancellationToken.None, quiet: true);
            if (lines.Count != 1) throw new InvalidOperationException("Type sample OCR");
            var line = lines[0];
            var backdrop = CaptionBackdrop.Sample(pixels, Width, Height, line.Bounds);
            var sample = new TranslatedLine(line.Text, "Перейдите по мосту", line.Bounds, backdrop, line.InkHeight);
            int measured = 0;
            foreach (int padding in new[] { 0, 16, 29, 0 })
            {
                var box = line.Bounds;
                box.Y -= padding;
                box.Height += 2 * padding;
                surface.Update([sample with { Bounds = box }]);
                surface.Measure(new Size(Width, Height));
                surface.Arrange(new Rect(0, 0, Width, Height));
                surface.UpdateLayout();
                var translated = Measure(Render(surface), dark);
                if (measured == 0)
                    Console.WriteLine($"{family} {size}: source {original}, OCR {line.InkHeight}, translation {translated}");
                if (Math.Abs(original.Height - translated.Height) > Math.Max(3, original.Height * .1)
                    || Math.Abs(original.Center - translated.Center) > 3
                    || measured != 0 && measured != translated.Height)
                    throw new InvalidOperationException("Translation height or position");
                measured = translated.Height;
            }
        }
        Console.WriteLine("OK visible letter height and stability");
    }

    private static byte[] Render(Visual visual)
    {
        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[Width * Height * 4];
        bitmap.CopyPixels(pixels, Width * 4, 0);
        return pixels;
    }

    private static (int Height, double Center) Measure(byte[] pixels, bool dark)
    {
        int top = Height, bottom = -1;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] < 200 || (pixels[i + 1] > 128) != dark) continue;
            int y = i / (4 * Width);
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);
        }
        if (bottom < 0) throw new InvalidOperationException("No visible letters");
        return (bottom - top + 1, (bottom + top) / 2.0);
    }
}
