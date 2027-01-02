using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveScreenTranslator.Reader;

// Полый шеврон пульсирует над последним словом у правого края.
// Меняем фон до отрисовки букв, чтобы вместе с ним менялось сглаживание.
internal static class MarkerStress
{
    private const int Width = 1366, Height = 640;
    private const string Ending = "before the morning mist covers the harbor";

    internal static async Task RunAsync(bool measure)
    {
        var ocr = new EnglishOcr();
        int scenes = 0, frames = 0, changedText = 0, changedGroups = 0, missing = 0, transitions = 0;
        foreach (string font in new[] { "Segoe UI", "Georgia" })
        foreach (bool period in new[] { true, false })
        foreach (bool animated in new[] { false, true })
        {
            string last = period ? Ending + "." : Ending;
            string scene = $"{font}, period={period}, moving background={animated}";
            double x = Width - 34 - Label(last, font).Width;
            var reader = new FrameOcr(ocr);
            var tracker = new TextHeightTracker();
            IReadOnlyList<OcrLine> lines = [];
            byte[]? previous = null;
            async Task<TextBlockGroup[]> ReadAsync(byte[] pixels)
            {
                bool update = await reader.UpdateAsync(previous, pixels, Width, Height, default, quiet: true);
                if (update || tracker.NeedsConfirmation)
                    lines = tracker.Track(LineStabilizer.Stabilize(lines, reader.Lines), previous == null);
                previous = pixels;
                return DialogueGrouping.Group(lines, recognizeSpeakers: true);
            }

            var clean = Render(font, x, last, 0, animated);
            var initial = await ReadAsync(clean);
            if (lines.Count != 3 || initial.Length != 2 || initial[^1].Lines.Length != 2 ||
                !initial[^1].Text.EndsWith(last, StringComparison.Ordinal))
                throw new InvalidOperationException($"Clean paragraph {scene}: " + string.Join(" / ", initial.Select(g => g.Text)));

            scenes++;
            var original = lines.Select(l => l.Text).ToArray();
            int y = lines[^1].Bounds.Y;
            var expected = initial.Select(g => (g.Text, g.Lines.Length)).ToArray();
            var prior = expected;
            var upper = Render(font, x, last, 1, animated);
            var lower = Render(font, x, last, 2, animated);
            int errors = 0;
            // Повтор фазы даёт трекеру время подтвердить сомнительное изменение.
            for (int cycle = 0; cycle < 3; cycle++)
            foreach (var pixels in new[] { upper, upper, lower, upper, clean, clean })
            {
                var current = (await ReadAsync(pixels)).Select(g => (g.Text, g.Lines.Length)).ToArray();
                frames++;
                if (!lines.Select(l => l.Text).SequenceEqual(original)) changedText++;
                if (!lines.Any(l => Math.Abs(l.Bounds.Y - y) < 15)) missing++;
                if (!current.SequenceEqual(prior)) transitions++;
                if (!current.SequenceEqual(expected))
                {
                    changedGroups++;
                    if (measure && errors++ == 0)
                        Console.WriteLine($"Changed {scene}: " + string.Join(" / ", current.Select(g => g.Text)));
                }
                prior = current;
            }

            foreach (string value in new[] { "32", "37" })
            {
                var groups = await ReadAsync(Render(font, x, $"before the guard opens gate {value}.", 0, animated));
                if (!groups.Any(g => g.Text.EndsWith($"gate {value}.", StringComparison.Ordinal)))
                    throw new InvalidOperationException($"Stale gate number {value} in {scene}");
            }
            var next = await ReadAsync(Render(font, x, "until the rain has stopped.", 0, animated));
            if (!next.Any(g => g.Text.EndsWith("rain has stopped.", StringComparison.Ordinal)) ||
                next.Any(g => g.Text.Contains("gate") || g.Text.Contains("harbor")))
                throw new InvalidOperationException($"Stale phrase in {scene}");
            if ((await ReadAsync(new byte[clean.Length])).Length != 0 || lines.Count != 0)
                throw new InvalidOperationException($"Stale group after clearing {scene}");
        }

        Console.WriteLine($"Marker stress: {scenes} scenes, {frames} frames, {changedText} changed text, " +
            $"{changedGroups} changed groups, {transitions} group transitions, {missing} missing last row");
        await CheckOutlineAsync(ocr, measure);
        if (!measure && (changedText != 0 || changedGroups != 0 || missing != 0))
            throw new InvalidOperationException("Dialogue changed under a moving chevron");
    }

    private static async Task CheckOutlineAsync(EnglishOcr ocr, bool measure)
    {
        var scene = new DrawingVisual();
        using (var dc = scene.RenderOpen())
        {
            dc.DrawRectangle(Brushes.MidnightBlue, null, new Rect(0, 0, Width, Height));
            dc.DrawText(Label("This is what we found:", "Segoe UI", 66), new Point(110, 340));
        }
        var clean = Pixels(scene);
        var reader = new FrameOcr(ocr);
        var tracker = new TextHeightTracker();
        await reader.UpdateAsync(null, clean, Width, Height, default, quiet: true);
        var original = tracker.Track(reader.Lines, true);
        if (original.Count != 1 || !original[0].Text.EndsWith(':'))
            throw new InvalidOperationException("Missing colon in the clean dialogue");
        var box = original[0].Bounds;

        // Верхняя грань заходит на двоеточие. Контур остаётся на месте и меняет яркость.
        byte[] Outline(byte brightness)
        {
            var pixels = clean.ToArray();
            int left = box.X + box.Width - 10, top = box.Y + (box.Height - 46) / 2;
            for (int y = 0; y < 46; y++)
            {
                int inset = y * 25 / 45;
                for (int x = inset; x < 54 - inset; x++)
                    if (y < 4 || x < inset + 4 || x >= 50 - inset)
                        pixels.AsSpan(4 * ((top + y) * Width + left + x), 3).Fill(brightness);
            }
            return pixels;
        }

        var bright = Outline(255);
        // Начинаем уже с видимого указателя. Разные сборки OCR могут вернуть
        // букву разного регистра или вообще не включить её в строку.
        var merged = box;
        merged.Width += 44;
        foreach (char suffix in "Vv")
        {
            var raw = original[0] with { Text = original[0].Text + suffix, Bounds = merged };
            var trimmed = DialogueMarker.TrimOutline(raw, bright, Width);
            if (trimmed.Text != original[0].Text || Math.Abs(trimmed.Bounds.Width - box.Width) > 6)
                throw new InvalidOperationException("Outline on the first frame");
            var key = raw with { Text = "Use key: V" };
            if (DialogueMarker.TrimOutline(key, bright, Width) != key)
                throw new InvalidOperationException("Separated key after a colon");
        }
        int unstable = 0;
        var previous = clean;
        var current = original;
        foreach (var frame in new[] { bright, clean, Outline(170), bright })
        {
            if (await reader.UpdateAsync(previous, frame, Width, Height, default, quiet: true) || tracker.NeedsConfirmation)
                current = tracker.Track(LineStabilizer.Stabilize(current, reader.Lines), false);
            if (!original.SequenceEqual(current)) unstable++;
            previous = frame;
        }
        Console.WriteLine($"Outline over colon: {unstable} changed text or bounds in 4 frames");
        if (!measure && unstable != 0)
            throw new InvalidOperationException("Unstable dialogue at the colon");
    }

    private static FormattedText Label(string text, string font, double size = 36) => new(text,
        CultureInfo.GetCultureInfo("en-US"), FlowDirection.LeftToRight, new Typeface(font), size, Brushes.White, 1);

    private static byte[] Render(string font, double x, string last, int phase, bool animated)
    {
        var scene = new DrawingVisual();
        using (var dc = scene.RenderOpen())
        {
            var shade = (byte)(animated ? 24 + phase * 14 : 24);
            var background = new LinearGradientBrush(Color.FromRgb(15, 21, 39), Color.FromRgb(shade, shade, 92), 45);
            dc.DrawRectangle(background, null, new Rect(0, 0, Width, Height));
            dc.DrawText(Label("The sky is still dark.", font), new Point(x, 380));
            dc.DrawText(Label("We should hurry to reach the docks", font), new Point(x, 432));
            var text = Label(last, font);
            dc.DrawText(text, new Point(x, 484));
            if (phase != 0)
            {
                double left = x + text.Width - 5, top = 484 + text.Baseline - (phase == 1 ? 17 : 10);
                double half = phase == 1 ? 12 : 9;
                var tip = new Point(left + half, top + half);
                var pen = new Pen(Brushes.White, 4);
                dc.DrawLine(pen, new Point(left, top), tip);
                dc.DrawLine(pen, tip, new Point(left + 2 * half, top));
            }
        }
        return Pixels(scene);
    }

    private static byte[] Pixels(DrawingVisual scene)
    {
        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(scene);
        var pixels = new byte[Width * Height * 4];
        bitmap.CopyPixels(pixels, Width * 4, 0);
        return pixels;
    }
}
