using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveScreenTranslator.Reader;

internal static class OcrBenchmark
{
    private const int Iterations = 7;
    private static readonly (string Text, int Size)[] Samples =
    [
        ("The river is too deep to cross alone.", 22),
        ("Have you seen the key to the tower?", 26),
        ("Meet us at the broken gate at sunrise.", 32),
        ("My brother will bring 32 arrows.", 38),
        ("Stay here until the fog clears.", 22),
        ("Take the lantern and follow me.", 32),
        ("Return to the bridge", 14),
        ("The blue torch is fading", 15),
        ("Collect 23 silver coins", 16),
        ("Find the hidden passage", 17),
        ("Go through the forest", 14),
        ("Watch the road ahead", 17)
    ];

    internal static async Task RunAsync()
    {
        // Рисуем кадры на исходном STA-потоке до первого await. Захват экрана не запускается.
        var frames = new (int Width, int Height)[] { (2560, 1440), (1920, 1080), (3840, 2160) }
            .Select(s => (s.Width, s.Height, Render(s.Width, s.Height), Render(s.Width, s.Height, true))).ToArray();
        using var process = Process.GetCurrentProcess();
        var ocr = new EnglishOcr();
        Console.WriteLine($"OCR only, 1 warm-up + {Iterations} samples per mode. CPU time is for this process.");
        foreach (var (width, height, pixels, changed) in frames)
        {
            var results = new[] { new Measurements(), new Measurements() };
            for (int pass = 0; pass <= Iterations; pass++)
            {
                // Меняем порядок, чтобы один режим не оказывался постоянно первым.
                for (int step = 0; step < 2; step++)
                {
                    int mode = (pass + step) % 2;
                    var cpu = process.TotalProcessorTime;
                    long start = Stopwatch.GetTimestamp();
                    var lines = await ocr.ReadAsync(pixels, width, height, CancellationToken.None, mode == 1)
                        .ConfigureAwait(false);
                    double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    var used = process.TotalProcessorTime - cpu;
                    if (pass == 0) continue;

                    var result = results[mode];
                    result.ElapsedMs[pass - 1] = elapsed;
                    result.CpuMs += used.TotalMilliseconds;
                    var found = lines.Select(line => Normalize(line.Text)).ToHashSet();
                    result.Matched.IntersectWith(found);
                }
            }

            for (int mode = 0; mode < results.Length; mode++)
            {
                var result = results[mode];
                Array.Sort(result.ElapsedMs);
                int large = Samples.Count(s => s.Size >= 22 && result.Matched.Contains(Normalize(s.Text)));
                int small = Samples.Count(s => s.Size <= 17 && result.Matched.Contains(Normalize(s.Text)));
                Console.WriteLine($"{width}x{height} {(mode == 0 ? "BGRA" : "Gray8")} " +
                    $"median {result.ElapsedMs[Iterations / 2]:F1} ms, mean CPU {result.CpuMs / Iterations:F1} ms/frame, " +
                    $"matched in all runs: 22-38 px {large}/6, 14-17 px {small}/6");
            }
            await CompareEditsAsync(ocr, process, width, height, pixels, changed);
        }
    }

    private static async Task CompareEditsAsync(EnglishOcr ocr, Process process, int width, int height,
        byte[] before, byte[] after)
    {
        var incremental = new FrameOcr(ocr);
        var results = new[] { new Measurements(), new Measurements() };
        await incremental.UpdateAsync(null, before, width, height, CancellationToken.None, true);
        for (int pass = 0; pass <= Iterations; pass++)
        {
            IReadOnlyList<OcrLine> full = [];
            for (int step = 0; step < 2; step++)
            {
                int mode = (pass + step) % 2;
                var cpu = process.TotalProcessorTime;
                long start = Stopwatch.GetTimestamp();
                if (mode == 0)
                    full = await ocr.ReadAsync(after, width, height, CancellationToken.None, true);
                else
                    await incremental.UpdateAsync(before, after, width, height, CancellationToken.None, true);
                double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var used = process.TotalProcessorTime - cpu;
                if (pass == 0) continue;
                results[mode].ElapsedMs[pass - 1] = elapsed;
                results[mode].CpuMs += used.TotalMilliseconds;
            }
            if (!full.Any(l => l.Text.Contains(pass % 2 == 0 ? "57" : "32")) ||
                !Words(full).SequenceEqual(Words(incremental.Lines)) ||
                incremental.ScannedRows <= 0 || incremental.ScannedRows >= height)
                throw new InvalidOperationException($"Incremental OCR mismatch at {width}x{height}");
            (before, after) = (after, before);
        }

        foreach (var result in results)
        {
            Array.Sort(result.ElapsedMs);
            int rows = result == results[0] ? height : incremental.ScannedRows;
            Console.WriteLine($"{width}x{height} Gray8 edit, {rows} rows, " +
                $"median {result.ElapsedMs[Iterations / 2]:F1} ms, mean CPU {result.CpuMs / Iterations:F1} ms/frame");
        }

        static IEnumerable<string> Words(IReadOnlyList<OcrLine> lines) =>
            lines.Select(line => Normalize(line.Text)).Order(StringComparer.Ordinal);
    }

    private sealed class Measurements
    {
        internal readonly double[] ElapsedMs = new double[Iterations];
        internal double CpuMs;
        internal readonly HashSet<string> Matched = Samples.Select(s => Normalize(s.Text)).ToHashSet();
    }

    private static string Normalize(string text) => string.Concat(text.Where(char.IsAsciiLetterOrDigit)).ToLowerInvariant();

    private static byte[] Render(int width, int height, bool changed = false)
    {
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var background = new LinearGradientBrush(Color.FromRgb(10, 30, 50), Color.FromRgb(32, 64, 82), 90);
            context.DrawRectangle(background, null, new Rect(0, 0, width, height));
            for (int i = 0; i < Samples.Length; i++)
            {
                var (text, size) = Samples[i];
                if (changed && i == 3) text = text.Replace("32", "57");
                bool light = i % 3 == 0;
                var label = new FormattedText(text, CultureInfo.GetCultureInfo("en-US"),
                    FlowDirection.LeftToRight, new Typeface(i % 2 == 0 ? "Segoe UI" : "Segoe UI Semibold"),
                    size, light ? Brushes.Black : Brushes.White, 1);
                double x = i < 6 ? 150 + i % 2 * 17 : width * 0.68;
                double y = 110 + i % 6 * 135 + (i >= 6 ? 45 : 0);
                if (light)
                    context.DrawRectangle(Brushes.Gainsboro, null, new Rect(x - 22, y - 20, label.Width + 44, label.Height + 40));
                context.DrawText(label, new Point(x, y));
            }
        }
        bitmap.Render(visual);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return pixels;
    }
}
