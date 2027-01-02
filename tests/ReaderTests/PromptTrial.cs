using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveScreenTranslator.Reader;

// Сравнение на чистом тексте без запуска захвата. Печатаются только вымышленные строки ниже.
internal static class PromptTrial
{
    internal static async Task RunAsync(string engine)
    {
        string[] samples =
        [
            "Hold [X] to disarm the trap.",
            "Tap [B] twice to roll.",
            "While holding [LT], press [Y] to mark a target.",
            "Release [RT] to fire the arrow.",
            "Press [A] to spend 3 shards per rune.",
            "Don't press [LB] until the seal turns blue.",
            "Hold [E] to revive",
            "Press [F] to talk.",
            "Hold [Shift] to sprint.",
            "Press [Space] to jump",
            "Press [A] to open the gate.",
            "Press [Tab] to open inventory.",
            "Press [E] to climb.",
            "Tap [A] to dodge.",
            "Hold [RB] to sprint.",
            "Release [LT] to stop aiming.",
            "Press [F] to inspect the cracked sundial.",
            "Tap [Y] to ring the brass bell.",
            "Hold [X] to thaw the frozen lock.",
            "Release [RT] to launch the signal flare.",
        ];
        await CheckOcrAsync(samples[..12]);
        using var model = new LocalModel(engine, quiet: true);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await model.WaitAsync(limit.Token);
        foreach (var group in new[] { samples[..12], samples[12..] })
        {
            var raw = await model.TranslateAsync(group, limit.Token);
            var plans = group.Select(text => TranslationPlan.Create(text, true)).ToArray();
            var inputs = plans.Where(p => p.Term == null).Select(p => p.ModelText).Distinct().ToArray();
            var answers = await model.TranslateAsync(inputs, limit.Token);
            var cache = inputs.Zip(answers).ToDictionary(p => p.First,
                p => ReadingSession.CheckTranslation(p.First, p.Second));
            int rawKept = 0, shown = 0;
            for (int i = 0; i < plans.Length; i++)
            {
                var plan = plans[i];
                var result = plan.Term ?? plan.Resolve(cache[plan.ModelText]);
                if (TranslationGuard.PreservesTokens(plan.Original, raw[i])) rawKept++;
                if (result.Length > 0)
                {
                    if (!TranslationGuard.PreservesTokens(plan.Original, result))
                        throw new InvalidOperationException("Changed tokens");
                    shown++;
                }
                Console.WriteLine($"{plan.Original} | {raw[i]} | {(result == "" ? "—" : result)}");
            }
            Console.WriteLine($"Out of {plans.Length}: raw preserved tokens {rawKept}, " +
                $"shown with protected tokens {shown}, kept original {plans.Length - shown}");
        }
    }

    private static async Task CheckOcrAsync(string[] samples)
    {
        var ocr = new EnglishOcr();
        const int height = 200;
        int frames = 0, exact = 0, buttons = 0;
        foreach (int width in new[] { 1600, 1040 })
        foreach (string font in new[] { "Segoe UI", "Georgia" })
        foreach (bool dark in new[] { false, true })
        foreach (string sample in samples)
        {
            var source = new DrawingVisual();
            using (var context = source.RenderOpen())
            {
                context.DrawRectangle(dark ? Brushes.MidnightBlue : Brushes.White, null, new Rect(0, 0, width, height));
                var text = new FormattedText(sample, CultureInfo.GetCultureInfo("en-US"),
                    FlowDirection.LeftToRight, new Typeface(font), dark ? 36 : 26, dark ? Brushes.White : Brushes.Black, 1);
                context.DrawText(text, new Point(32, 40));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(source);
            byte[] pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            var lines = await ocr.ReadAsync(pixels, width, height, CancellationToken.None, quiet: true);
            string read = string.Join(' ', lines.Select(l => l.Text));
            frames++;
            if (read == sample) exact++;
            if (Keys(sample).SequenceEqual(Keys(read))) buttons++;
        }
        Console.WriteLine($"OCR on {frames} frames: exact {exact}, buttons preserved {buttons}");

        static IEnumerable<string> Keys(string text) => Regex.Matches(text, @"\[[^\]]+\]").Select(m => m.Value);
    }
}
