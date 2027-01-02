using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveScreenTranslator.Reader;

internal static class DialogueBoundsChecks
{
    private const int Width = 1600, Height = 320;
    private static readonly Int32Rect First = new(350, 60, 890, 38);

    internal static void Verify()
    {
        var white = new byte[Width * Height * 4];
        Array.Fill(white, (byte)255);
        var backdrop = CaptionBackdrop.Sample(white, Width, Height, First);
        var head = new TranslatedLine("The bridge across the valley is still intact,",
            "Мост через долину ещё цел.", First, backdrop, 30, ColumnRight: 0);

        foreach (int size in new[] { 0, 36 })
        {
            var surface = new ReaderOverlay.Surface();
            (int Top, int Height)? first = null, last = null;
            foreach (int ink in new[] { 32, 37, 32 })
            {
                var box = new Int32Rect(306, 124, ink == 37 ? 486 : 460, 38);
                var tail = new TranslatedLine("but it is closed until dawn.",
                    "Мост останется закрытым для путников до самого рассвета.",
                    box, backdrop, ink, ColumnRight: 0);
                surface.Update([head, tail], textSize: size);
                surface.Measure(new Size(Width, Height));
                surface.Arrange(new Rect(0, 0, Width, Height));
                surface.UpdateLayout();

                var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(surface);
                var pixels = new byte[Width * Height * 4];
                bitmap.CopyPixels(pixels, Width * 4, 0);
                var upper = Measure(pixels, First, 0, 111);
                var lower = Measure(pixels, box, 111, Height);
                first ??= upper;
                last ??= lower;
                if (Math.Abs(upper.Height - lower.Height) > 1 || upper != first || lower != last)
                    throw new InvalidOperationException(
                        $"Dialogue moved or resized at size {size}, ink {ink}: {first}/{last} -> {upper}/{lower}");
            }
        }
        // Масштаб системы влияет на отступы WPF, координаты OCR остаются физическими.
        foreach (double scale in new[] { 1, 1.25, 1.5, 2 })
        {
            var surface = new ReaderOverlay.Surface();
            VisualTreeHelper.SetRootDpi(surface, new DpiScale(scale, scale));
            var longTail = new TranslatedLine("but it is closed until dawn.",
                string.Concat(Enumerable.Repeat("Мост закрыт до рассвета. ", 8)),
                new Int32Rect(306, 124, 460, 38), backdrop, 37);
            surface.Update([head, longTail]);
            surface.Measure(new Size(Width / scale, Height / scale));
            surface.Arrange(new Rect(0, 0, Width / scale, Height / scale));
            surface.UpdateLayout();
            var drawing = VisualTreeHelper.GetDrawing(surface);
            if (drawing == null || drawing.Bounds.IsEmpty ||
                drawing.Bounds.Left * scale < longTail.Bounds.X - 3 * scale - 1 ||
                drawing.Bounds.Right * scale > First.X + First.Width + 3 * scale + 1)
                throw new InvalidOperationException($"Long dialogue outside its column at {scale} DPI scale");
        }
        Console.WriteLine("OK indented dialogue bounds, DPI and steady glyphs in both size modes");
    }

    private static (int Top, int Height) Measure(byte[] pixels, Int32Rect box, int start, int end)
    {
        int left = Width, right = 0, top = Height, bottom = -1, inkRight = 0;
        for (int y = start; y < end; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                int i = (y * Width + x) * 4;
                if (pixels[i + 3] < 128) continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x + 1);
                if (pixels[i] > 128) continue;
                inkRight = Math.Max(inkRight, x + 1);

                // Сравниваем высоту первых букв «Мост», без выносных элементов соседних слов.
                if (x < box.X || x >= box.X + 65) continue;
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
        }

        if (Math.Abs(left - box.X) > 4 || right > First.X + First.Width + 4 ||
            right < box.X + box.Width || bottom < top)
            throw new InvalidOperationException($"Dialogue row {box.Y}: bounds [{left}, {right}), ink {top}..{bottom}");
        if (box.Y != First.Y && inkRight <= box.X + box.Width)
            throw new InvalidOperationException("Long translation did not extend past the short source line");
        return (top, bottom - top + 1);
    }
}
