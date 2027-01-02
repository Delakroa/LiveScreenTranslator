using System.Windows.Media.Imaging;
using LiveScreenTranslator.Scene;
using LiveScreenTranslator.Reader;
using System.Windows;

internal static class Program
{
    [STAThread]
    public static void Main()
    {
        int count = 0;
        foreach (var scale in new[] { 1.0, 1.25, 1.5, 1.75, 2.0 })
        {
            var labels = new Captions(scale);
            foreach (var cue in new[] { Cue.Open, Cue.Close, Cue.Goal })
            {
                var label = labels[cue];
                Check(label.English, cue == Cue.Goal ? Cue.None : cue);
                Check(label.Russian, Cue.None);
            }

            void Check(BitmapSource image, Cue expected)
            {
                int w = image.PixelWidth + 8, h = image.PixelHeight + 8, stride = w * 4 + 16;
                byte[] frame = new byte[stride * h];
                image.CopyPixels(frame, stride, 4 * stride + 16);
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    AssertCue(4 + dx, 4 + dy, expected);

                AssertCue(-10, -5, Cue.None);
                AssertCue(w - 6, h - 5, Cue.None);
                Array.Clear(frame);
                AssertCue(4, 4, Cue.None);
                Array.Fill(frame, (byte)255);
                AssertCue(4, 4, Cue.None);

                void AssertCue(int x, int y, Cue want)
                {
                    var found = labels.DetectCommand(frame, w, h, stride, x, y);
                    if (found != want)
                        throw new InvalidOperationException($"scale={scale}, ({x},{y}), expected {want}, detected {found}");
                    count++;
                }
            }
        }
        Console.WriteLine($"PASS: {count} caption checks");

        (string source, string answer, bool show)[] checks =
        [
            ("3 of 10 books", "3 из 10 книг", true),
            ("3 of 10 books", "3 книги", false),
            ("3 of 10 books", "10 из 3 книг", false),
            ("3 of 10 books", "3 из 100 книг", false),
            ("Item 28", "  ", false),
            ("Item 28", "Item 28", false),
            ("Item 28", "New item 28", false),
            ("Two books", "2 книги", true)
        ];
        foreach (var (source, answer, show) in checks)
        {
            string value = ReadingSession.CheckTranslation(source, answer);
            if (value != (show ? answer : ""))
                throw new InvalidOperationException("Unexpected translation filter decision");
        }
        Console.WriteLine($"PASS: {checks.Length} translation checks");
        VerifyPresentation();
        DialogueChecks.Verify();
        DialogueEnglishChecks.Verify();
        CharacterNameChecks.Verify();
        DialogueFallbackChecks.Verify();
        ParagraphChecks.Verify();
        TranslationGuardChecks.Verify();
        ControlPromptChecks.Verify();
        VerifyHeight();
    }

    private static void VerifyHeight()
    {
        var tracker = new TextHeightTracker();
        OcrLine label = new("The forest gate", new Int32Rect(524, 345, 440, 66), 53);
        tracker.Track([label], true);
        foreach (int h in new[] { 52, 66, 116, 52, 93, 66 })
        {
            var sample = label with { Bounds = new Int32Rect(472, 429, 432, h), InkHeight = h };
            if (tracker.Track([sample], false).Single().InkHeight != 53)
                throw new InvalidOperationException("Text height drifted");
        }
        if (tracker.Track([], false).Count != 0 ||
            tracker.Track([label with { InkHeight = 72 }], false).Single().InkHeight != 53)
            throw new InvalidOperationException("Transient OCR loss");
        var bigger = label with { Bounds = new Int32Rect(520, 360, 660, 99), InkHeight = 80 };
        if (tracker.Track([bigger], false).Single().InkHeight != 80 ||
            tracker.Track([label], true).Single().InkHeight != 53)
            throw new InvalidOperationException("Real change of scale");
        Console.WriteLine("PASS: text height, movement, OCR loss and scaling");
    }

    private static void VerifyPresentation()
    {
        int checks = 0;
        void Check(bool success, string name)
        {
            if (!success) throw new InvalidOperationException(name);
            checks++;
        }

        Check(GameGlossary.Lookup("Run / Cancel") == "Бег / отмена", "composite command");
        Check(GameGlossary.Lookup("Select Character") == "Выбрать персонажа", "game terminology");
        Check(GameGlossary.Lookup("ESC Menu") == "Меню (ESC)", "key label");
        Check(GameGlossary.Lookup("Run to the river.") == null, "dialogue stays with the model");
        Check(GameGlossary.Lookup("Run / river") == null, "unknown half");
        Check(GameGlossary.Lookup("Attack 12") == null, "number must not be dropped");
        Check(ReadingSession.IsSameFrame([1, 2, 3, 4, 5], [1, 2, 3, 4, 6], 1, 1), "ignore pool padding");
        Check(!ReadingSession.IsSameFrame([1, 2, 3, 4], [1, 2, 4, 4], 1, 1), "changed pixel");

        var viewport = new Int32Rect(0, 0, 2560, 1440);
        Check(ReaderOverlay.Clip(new(-1, -31, 2562, 1472), viewport) == viewport, "client fits");
        Check(ReaderOverlay.Clip(new(7, 0, 2562, 1472), viewport) == new Int32Rect(7, 0, 2553, 1440), "window edge");
        Check(ReaderOverlay.Clip(new(-80, 31, 20, 20), viewport).IsEmpty, "outside desktop");

        var box = new Int32Rect(12, 16, 120, 20);
        var buffer = Enumerable.Repeat((byte)220, 160 * 56 * 4).ToArray();
        for (int y = box.Y; y < box.Y + box.Height; y++)
            Array.Clear(buffer, (y * 160 + box.X) * 4, box.Width * 4);
        var light = CaptionBackdrop.Sample(buffer, 160, 56, box);
        Array.Clear(buffer);
        var dark = CaptionBackdrop.Sample(buffer, 160, 56, box);
        Check(light.UseDarkText && light.SampleColor.R == 220 && light.Background.IsFrozen, "light panel");
        Check(!dark.UseDarkText && dark.Background.IsFrozen && !light.SimilarTo(dark), "dark panel");
        Check(dark.SimilarTo(CaptionBackdrop.Sample(buffer, 160, 56, new(0, 0, 120, 20))), "edge");

        var original = new OcrLine("Score 25", box);
        IReadOnlyList<OcrLine> previous = [original];
        foreach (int d in new[] { -3, 1, 4, -4, 3, 0, -2, 2 })
        {
            var sample = new OcrLine("Score 26", new(12 + d, 16 - d / 2, 120 - d, 20 + d));
            previous = LineStabilizer.Stabilize(previous, [sample]);
            Check(previous.Single().Text == "Score 26" && previous[0].Bounds == box, "stable font with fresh counter");
        }
        var moved = original with { Bounds = new(50, 16, 120, 22) };
        var result = LineStabilizer.Stabilize([original], [moved]).Single();
        Check(result.Bounds.X == 50 && result.Bounds.Height == box.Height, "follow motion");
        var larger = original with { Bounds = new(12, 16, 180, 30) };
        Check(LineStabilizer.Stabilize([original], [larger]).Single() == larger, "actual scale change");
        Check(!LineStabilizer.Stabilize([original], []).Any(), "clear immediately");
        var second = original with { Bounds = new(12, 56, 120, 20) };
        Check(LineStabilizer.Stabilize([original, second], [second, original]).SequenceEqual([second, original]),
            "duplicate text and different reading order");
        Console.WriteLine($"PASS: {checks} presentation checks");
    }
}
