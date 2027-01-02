using System.Windows.Media.Imaging;
using LiveScreenTranslator.Scene;
using LiveScreenTranslator.Reader;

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
    }
}
