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
        VerifyParagraph(surface);
        await VerifyLightParagraphAsync(ocr);
    }

    private static async Task VerifyLightParagraphAsync(EnglishOcr ocr)
    {
        const int width = 1600, height = 900;
        string[] lines = [
            "The road to the harbor was still open.",
            "We had to leave the village before dawn.",
            "A small boat waited near the old pier.",
            "There were no lights on the water.",
            "The wind had changed during the night."
        ];
        foreach (var (count, dark) in new[] { (1, true), (5, false), (5, true) })
        {
            var source = new DrawingVisual();
            using (var context = source.RenderOpen())
            {
                var gradient = new LinearGradientBrush(Colors.Black, Colors.RoyalBlue, 0);
                context.DrawRectangle(dark ? gradient : Brushes.White, null, new Rect(0, 0, width, height));
                for (int i = 0; i < count; i++)
                {
                    var text = new FormattedText(lines[i], CultureInfo.GetCultureInfo("en-US"),
                        FlowDirection.LeftToRight, new Typeface("Georgia"), 36, dark ? Brushes.White : Brushes.Black, 1);
                    context.DrawText(text, new Point(240, 120 + 75 * i));
                }
            }
            var pixels = Render(source, width, height);
            bool enhance = dark && count == lines.Length;
            if (EnglishOcr.HasLightParagraph(pixels, width, height) != enhance)
                throw new InvalidOperationException($"Paragraph detection, rows {count}, dark {dark}");
            if (!enhance) continue;
            var original = pixels.ToArray();
            foreach (bool quiet in new[] { true, false })
            {
                var rows = await ocr.ReadAsync(pixels, width, height, CancellationToken.None, quiet);
                for (int i = 0; i < count; i++)
                    if (!rows.Any(r => Math.Abs(r.Bounds.Y - (120 + 75 * i)) <= 25 && r.Text.Length >= 20))
                        throw new InvalidOperationException($"Missing paragraph row {i}, quiet {quiet}");
                if (!pixels.SequenceEqual(original))
                    throw new InvalidOperationException("OCR changed the source image");
            }
        }
        Console.WriteLine("OK light paragraph detection and all five rows in both OCR modes");
    }

    private static void VerifyParagraph(ReaderOverlay.Surface surface)
    {
        var white = new byte[Width * Height * 4];
        Array.Fill(white, (byte)255);
        var box = new Int32Rect(205, 79, 205, 38);
        var backdrop = CaptionBackdrop.Sample(white, Width, Height, box);
        var row = new TranslatedLine("Sample text", "Мост", box, backdrop, 32, ColumnRight: 840);
        foreach (int size in new[] { 0, 38 })
        {
            byte[]? firstWord = null;
            foreach (string text in new[] { "Мост", "Мост у реки", "Мост над рекой", "Мост у ворот Йорка" })
            {
                var b = box;
                b.Height += text.Length % 9;
                surface.Update([row with { Translation = text, Bounds = b }], textSize: size);
                surface.Measure(new Size(Width, Height));
                surface.Arrange(new Rect(0, 0, Width, Height));
                surface.UpdateLayout();
                var pixels = Render(surface);
                var word = Enumerable.Range(0, Height).SelectMany(y =>
                    pixels.AsSpan((y * Width + box.X) * 4, 78 * 4).ToArray()).ToArray();
                // Сравниваем только буквы, без прозрачных полей и фона под строкой.
                for (int i = 0; i < word.Length; i += 4)
                {
                    if (word[i + 3] < 200 || word[i] > 128) Array.Clear(word, i, 4);
                }
                firstWord ??= word;
                if (!word.Any(p => p > 0) || !word.SequenceEqual(firstWord))
                    throw new InvalidOperationException("Paragraph baseline or font size changed");
            }
            surface.Update([row with { Translation = "Мост на другой стороне широкой реки" }], textSize: size);
            surface.UpdateLayout();
            var drawing = VisualTreeHelper.GetDrawing(surface);
            if (drawing == null || drawing.Bounds.Left < box.X - 4 || drawing.Bounds.Right > 844)
                throw new InvalidOperationException("Paragraph crosses column edges");
        }
        Console.WriteLine("OK paragraph alignment, glyph stability and edges in both size modes");
    }

    private static byte[] Render(Visual visual, int width = Width, int height = Height)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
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
