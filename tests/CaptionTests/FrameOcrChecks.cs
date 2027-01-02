using System.Windows;
using LiveScreenTranslator.Reader;

internal static class FrameOcrChecks
{
    internal static void Verify()
    {
        VerifyMarker();
        foreach (string key in new[] { "[E]", "[X]", "[2]", "[Space]", "[F2] + [Q]" })
            foreach (bool glossary in new[] { true, false })
                Check(TranslationPlan.Create(key, glossary) is { Term: "", Prompt: null }, "isolated control");
        Check(!ControlPrompt.IsBinding("[E] to jump") && !ControlPrompt.IsBinding("[X"), "not a key");
        Check(OcrBand.Changes([1, 2, 3, 4, 5], [1, 2, 3, 4, 6], 1, 1) == default, "pool padding");
        Check(OcrBand.Changes([1, 2, 3, 4], [1, 2, 4, 4], 1, 1) == new OcrBand(0, 1), "changed pixel");
        var before = new byte[40 * 1000];
        var after = before.ToArray();
        after[40 * 456 + 39] = 1;
        after[40 * 540] = 1;
        var band = OcrBand.Changes(before, after, 10, 1000);
        Check(band == new OcrBand(456, 541), "outer changed rows");
        Check(FrameOcr.SamePixels(Row(450).Bounds, before, after, 10), "unchanged neighbor on same row");
        after[40 * 456 + 4] = 1;
        Check(!FrameOcr.SamePixels(Row(450).Bounds, before, after, 10), "changed text bounds");
        OcrLine[] lines = [Row(340), Row(380), Row(603), Row(800)];
        Check(band.Expand(1000, lines) == new OcrBand(330, 643), "keep neighbors whole");
        Check(new OcrBand(0, 1).Expand(1000, []) == new OcrBand(0, 65), "clip top");
        Check(new OcrBand(999, 1000).Expand(1000, []) == new OcrBand(935, 1000), "clip bottom");
        Check(new OcrBand(0, 437).Expand(1000, []) == new OcrBand(0, 1000), "full fallback");

        var pixels = new byte[1093 * 4];
        new Random(26).NextBytes(pixels);
        for (int i = 0; i < 256; i++)
            pixels.AsSpan(4 * i, 3).Fill((byte)i);
        foreach (bool light in new[] { false, true })
        {
            var gray = new byte[pixels.Length / 4];
            EnglishOcr.ConvertGray(pixels, gray, light);
            for (int j = 0; j < gray.Length; j++)
            {
                int b = pixels[4 * j], g = pixels[4 * j + 1], r = pixels[4 * j + 2];
                int expected = light ? Math.Clamp(4 * (Math.Min(b, Math.Min(g, r)) - 116), 0, 255)
                    : (b + g + g + r) / 4;
                Check(gray[j] == expected, "grayscale conversion");
            }
        }

        static OcrLine Row(int y) => new("label", new Int32Rect(1, y, 7, 30));
        static void Check(bool success, string reason)
        {
            if (!success) throw new InvalidOperationException(reason);
        }
    }

    private static void VerifyMarker()
    {
        const int width = 340, height = 150;
        var line = new OcrLine("Wait for me.", new(20, 40, 180, 30), 30);
        var neighbor = new OcrLine("Another line", new(20, 110, 150, 25), 25);
        foreach (bool dark in new[] { false, true })
        {
            byte paper = dark ? (byte)230 : (byte)20, ink = dark ? (byte)20 : (byte)230;
            var clean = new byte[width * height * 4];
            Array.Fill(clean, paper);
            for (int x = 20; x < 190; x += 8)
                for (int y = 40; y < 70; y++)
                    Paint(clean, x, y, ink);
            for (int x = 196; x < 200; x++)
                for (int y = 66; y < 70; y++)
                    Paint(clean, x, y, ink);

            var shown = clean.ToArray();
            Draw(shown, 195, 59, ink);
            var changes = OcrBand.Changes(clean, shown, width, height);
            var marker = Find(line, clean, shown) ?? throw new InvalidOperationException("Missing triangle");
            Check(marker.OnlyChange(clean, shown, width, changes), "only marker");
            Check(Find(line, shown, clean) == null, "read the uncovered word");
            Check(Find(line with { Text = "Wait 3 seconds." }, clean, shown) == null, "number");
            Check(Find(line with { Text = "Press [V]." }, clean, shown) == null, "control");
            Check(Find(line with { Text = "Chapter V" }, clean, shown) == null, "roman numeral");

            var lower = clean.ToArray();
            Draw(lower, 197, 68, 120);
            Draw(lower, 195, 66, ink);
            Check(Find(line, clean, lower) != null, "lower marker with a shadow");
            var far = clean.ToArray();
            Draw(far, 230, 59, ink);
            Check(Find(line, clean, far) == null, "distant indicator");
            var cursor = clean.ToArray();
            var letter = clean.ToArray();
            for (int i = 0; i < 10; i++)
            {
                for (int x = 195; x <= 215; x++)
                    Paint(cursor, x, 59 + i, ink);
                Paint(letter, 195 + i, 59 + i, ink);
                Paint(letter, 215 - i, 59 + i, ink);
            }
            Check(Find(line, clean, cursor) == null, "rectangular highlight");
            Check(Find(line, clean, letter) == null, "ordinary V");
            Check(Find(line with { Text = "Wait for me:" }, clean, shown) != null, "colon");
            Check(Find(line with { Text = "Wait for me" }, clean, shown) != null, "no punctuation");
            Check(Find(line with { Text = "Use key: V" }, clean, shown) == null, "key after a colon");
            var binding = line with { Text = "Use key:V", Bounds = new(20, 40, 196, 30) };
            Check(DialogueMarker.TrimOutline(binding, letter, width) == binding, "real V on the first frame");
            Check(DialogueMarker.TrimOutline(binding, cursor, width) == binding, "box on the first frame");
            var shifted = shown.ToArray();
            Paint(shifted, 36, 52, paper);
            Check(!marker.StillVisible(shown, shifted, width), "edit under stationary marker");
            Check(Find(line, clean, shifted) == null, "edit and new marker");
            var fade = shown.ToArray();
            Paint(fade, 36, 52, (byte)(dark ? ink + 24 : ink - 24));
            var dim = shown.ToArray();
            Paint(dim, 36, 52, (byte)(dark ? ink + 48 : ink - 48));
            Check(marker.StillVisible(shown, fade, width) && !marker.StillVisible(fade, dim, width), "gradual edit");
            var typed = clean.ToArray();
            for (int y = 0; y < 12; y++)
            for (int stroke = 0; stroke < 2; stroke++)
            {
                Paint(typed, 201 + stroke + 6 * y / 11, 58 + y, ink);
                Paint(typed, 216 - stroke - 6 * y / 11, 58 + y, ink);
            }
            Check(Find(line with { Text = "Talk to Li", InkHeight = 20 }, clean, typed) == null, "appended wide v");
            var correction = clean.ToArray();
            Paint(correction, 188, 60, paper);
            Paint(correction, 190, 60, ink);
            Check(Find(line, clean, correction) == null, "changed last letter");
            Paint(correction, 196, 67, paper);
            Check(Find(line, clean, correction) == null, "changed punctuation");
            var erased = new byte[clean.Length];
            Array.Fill(erased, paper);
            Check(Find(line, shown, erased) == null, "removed phrase");
            Draw(erased, 195, 59, ink);
            Check(Find(line, clean, erased) == null, "removed phrase under marker");

            var animated = shown.ToArray();
            Paint(animated, 295, 59, ink);
            Check(!marker.OnlyChange(clean, animated, width, changes), "another change on same row");
            Check(marker.StillVisible(shown, animated, width), "animation elsewhere");
            if (!dark)
            {
                var filtered = DialogueMarker.Find([line], clean, shown, width, height, changes, light: true)
                    ?? throw new InvalidOperationException("Missing marker after filtering");
                Paint(animated, 21, 60, 75);
                Check(!marker.StillVisible(shown, animated, width) &&
                    filtered.StillVisible(shown, animated, width), "filtered animation behind letters");
                Check(DialogueMarker.Find([line], clean, animated, width, height, changes, light: true) != null,
                    "marker and dark animation in the same frame");
                Paint(animated, 20, 60, paper);
                Check(!filtered.StillVisible(shown, animated, width), "changed light letter");
            }
            Check(marker.Restore([neighbor]).SequenceEqual([line, neighbor]), "missing OCR line");
            var noise = line with { Text = "Wait for mel V", Bounds = new(20, 42, 195, 32) };
            Check(marker.Restore([noise, neighbor]).SequenceEqual([line, neighbor]), "corrupt OCR tail");
            Paint(animated, 184, 60, ink);
            Check(!marker.StillVisible(shown, animated, width), "changed word while visible");
            Check(Find(line, clean, animated) == null, "new phrase and marker");
            Check(!marker.StillVisible(shown, clean, width), "marker gone");
        }
        Console.WriteLine("PASS: light and dark dialogue markers, adjacent edits and background animation");

        static DialogueMarker? Find(OcrLine line, byte[] before, byte[] after) =>
            DialogueMarker.Find([line], before, after, width, height, OcrBand.Changes(before, after, width, height));

        static void Paint(byte[] pixels, int x, int y, byte color) =>
            pixels.AsSpan(4 * (y * width + x), 3).Fill(color);

        static void Draw(byte[] pixels, int left, int top, byte color)
        {
            for (int i = 0; i < 11; i++)
                for (int x = left + i; x <= left + 20 - i; x++)
                    Paint(pixels, x, top + i, color);
        }

        static void Check(bool success, string reason)
        {
            if (!success) throw new InvalidOperationException($"Dialogue marker: {reason}");
        }
    }
}
