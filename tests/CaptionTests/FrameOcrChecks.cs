using System.Windows;
using LiveScreenTranslator.Reader;

internal static class FrameOcrChecks
{
    internal static void Verify()
    {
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
        Check(FrameOcr.SamePixels(Row(450), before, after, 10), "unchanged neighbor on same row");
        after[40 * 456 + 4] = 1;
        Check(!FrameOcr.SamePixels(Row(450), before, after, 10), "changed text bounds");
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
}
