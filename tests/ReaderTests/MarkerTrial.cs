using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveScreenTranslator.Reader;

// Сравниваем видимые строки до и после мигания. Кадры вымышленные, без захвата рабочего стола.
internal static class MarkerTrial
{
    internal static async Task RunAsync(bool measure)
    {
        int cases = 0, flips = 0, unstable = 0, textChanges = 0, missing = 0, skipped = 0;
        var engine = new EnglishOcr();
        foreach (var (w, h) in new[] { (1600, 900), (1100, 600) })
        foreach (string face in new[] { "Georgia", "Segoe UI" })
        foreach (bool dark in new[] { true, false })
        foreach (bool paragraph in new[] { true, false })
        {
            var clean = Render(w, h, face, dark, paragraph, "We must leave before the storm.");
            var reader = new FrameOcr(engine);
            var tracker = new TextHeightTracker();
            await reader.UpdateAsync(null, clean, w, h, default, quiet: true);
            var original = tracker.Track(reader.Lines, true);
            var current = original;
            if (original.Count != (paragraph ? 3 : 1) || !original[^1].Text.EndsWith("storm."))
                throw new InvalidOperationException($"Missing clean text {w} {face} {dark} {paragraph}: " +
                    string.Join("/", original.Select(l => l.Text)));

            var box = original[^1].Bounds;
            int ink = original[^1].InkHeight;
            foreach (int overlap in new[] { -2, 2, 5 })
            {
                cases++;
                var marked = clean.ToArray();
                int left = box.X + box.Width - overlap, top = box.Y + box.Height / 4;
                int half = Math.Max(5, (int)Math.Round(ink * .4));
                for (int dy = 0; dy < half; dy++)
                for (int dx = dy; dx < 2 * half - dy; dx++)
                    marked.AsSpan(4 * ((top + dy) * w + left + dx), 3).Fill(dark ? (byte)255 : (byte)0);

                // Обновление в других углах вызывает полный OCR, пока значок остаётся на месте.
                var moving = marked.ToArray();
                moving[0] ^= 32;
                moving[^4] ^= 32;
                if (dark && paragraph && EnglishOcr.HasLightParagraph(clean, w, h))
                {
                    for (int y = box.Y; y < box.Y + box.Height; y++)
                    for (int x = box.X; x < box.X + box.Width; x++)
                    {
                        int p = 4 * (y * w + x);
                        if (moving[p + 1] < 60) moving[p + 1] += 18;
                    }
                }
                var previous = clean;
                foreach (var frame in new[] { marked, moving, clean, marked, clean })
                {
                    bool changed = await reader.UpdateAsync(previous, frame, w, h, default, quiet: true);
                    if (!changed) skipped++;
                    if (changed || tracker.NeedsConfirmation)
                        current = tracker.Track(LineStabilizer.Stabilize(current, reader.Lines), false);
                    flips++;
                    if (!original.SequenceEqual(current))
                    {
                        if (current.Count < original.Count) missing++;
                        if (!original.Select(l => l.Text).SequenceEqual(current.Select(l => l.Text))) textChanges++;
                        if (unstable++ < 6)
                            Console.WriteLine($"Changed {w} {face} dark={dark} paragraph={paragraph} overlap={overlap} " +
                                $"before {original[^1].Text} {box}, after {current.LastOrDefault()?.Text} {current.LastOrDefault()?.Bounds}");
                    }
                    previous = frame;
                }
            }

            var replacement = Render(w, h, face, dark, paragraph, "We must leave before the night.");
            await reader.UpdateAsync(clean, replacement, w, h, default, quiet: true);
            if (!reader.Lines.Any(l => l.Text.Contains("night")) || reader.Lines.Any(l => l.Text.Contains("storm")))
                throw new InvalidOperationException("Stale text after replacement");
            await reader.UpdateAsync(replacement, new byte[replacement.Length], w, h, default, quiet: true);
            if (reader.Lines.Count != 0) throw new InvalidOperationException("Stale text after clearing");
        }

        Console.WriteLine($"Marker: {cases} cases, {flips} frames, {unstable} changed text or bounds, " +
            $"{textChanges} changed text, {missing} missing, {skipped} skipped OCR");
        if (!measure && unstable != 0) throw new InvalidOperationException("Unstable dialogue by the marker");
    }

    private static byte[] Render(int w, int h, string face, bool dark, bool paragraph, string last)
    {
        var source = new DrawingVisual();
        using (var dc = source.RenderOpen())
        {
            dc.DrawRectangle(dark ? Brushes.MidnightBlue : Brushes.WhiteSmoke, null, new Rect(0, 0, w, h));
            if (paragraph)
            {
                Draw("The gate is still open.", 95);
                Draw("The path is clear ahead.", 147);
            }
            Draw(last, 199);
            void Draw(string value, double top)
            {
                var text = new FormattedText(value, CultureInfo.GetCultureInfo("en-US"),
                    FlowDirection.LeftToRight, new Typeface(face), 36, dark ? Brushes.White : Brushes.Black, 1);
                dc.DrawText(text, new Point(90, top));
            }
        }
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(source);
        byte[] pixels = new byte[w * h * 4];
        bitmap.CopyPixels(pixels, w * 4, 0);
        return pixels;
    }
}
