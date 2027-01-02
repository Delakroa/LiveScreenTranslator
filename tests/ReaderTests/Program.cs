using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LiveScreenTranslator;
using LiveScreenTranslator.Capture;
using LiveScreenTranslator.Reader;

// Запуск в интерактивном сеансе Windows. Захват ограничен окном с тестовой строкой.
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        string engine = Path.GetFullPath(args.FirstOrDefault() ??
            Path.Combine(AppContext.BaseDirectory, "../../../../../artifacts/engine"));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                if (args.Contains("--pad-check"))
                    await ReaderTests.PadChecks.RunAsync(engine);
                else if (args.Contains("--cloud-scene"))
                    await ReaderTests.CloudSceneChecks.RunAsync(engine);
                else if (args.Contains("--capture-checks"))
                    await ReaderTests.CaptureChecks.RunAsync();
                else if (args.Contains("--cloud"))
                {
                    await ReaderTests.ChatGptClientChecks.RunAsync();
                    await ReaderTests.ChatGptAuthChecks.RunAsync();
                    await ReaderTests.HybridChecks.RunAsync();
                }
                else if (args.Contains("--type"))
                    await TypeTests.VerifyAsync();
                else if (args.Contains("--marker"))
                    await MarkerTrial.RunAsync(args.Contains("--measure"));
                else if (args.Contains("--marker-stress"))
                    await MarkerStress.RunAsync(args.Contains("--measure"));
                else if (args.Contains("--benchmark"))
                    await OcrBenchmark.RunAsync();
                else if (args.Contains("--prompts"))
                    await PromptTrial.RunAsync(engine);
                else if (args.Contains("--narrator"))
                    await ReaderTests.NarratorTrial.RunAsync(engine);
                else
                {
                    WindowFitTest.Verify();
                    await TypeTests.VerifyAsync();
                    await TestAsync(engine, args.Contains("--quiet"));
                }
                Console.WriteLine("PASS reader");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"FAIL {ex.GetType().Name} {ex.GetBaseException().Message}");
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    private static async Task TestAsync(string engine, bool quiet)
    {
        int coins = Random.Shared.Next(120, 450), platform = Random.Shared.Next(520, 950);
        var text = new TextBlock
        {
            Text = $"Collect {coins} silver coins",
            FontFamily = new FontFamily("Segoe UI"), FontSize = 26, Foreground = Brushes.Black
        };
        Canvas.SetLeft(text, 32);
        Canvas.SetTop(text, 30);
        var window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Width = 700, Height = 230,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new Canvas { Background = Brushes.White, Children = { text } }
        };
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var source = Source.Window(Desktop.Handle(window), "Synthetic");
        byte[] before = await CaptureAsync(source.Handle);
        using var overlay = new ReaderOverlay();
        var layer = Application.Current.Windows.Cast<Window>().Single(w => w != window);
        var layerHandle = Desktop.Handle(layer);
        bool activated = false;
        layer.Activated += (_, _) => activated = true;
        var results = Channel.CreateUnbounded<Reading>();
        using var session = new ReadingSession(source, engine, r => results.Writer.TryWrite(r),
            error => results.Writer.TryComplete(new InvalidOperationException(error)), quiet);

        var initial = await ExpectAsync("new text", coins);
        await CheckLayerAsync("initial overlay");

        // На движущемся меню у одной надписи высота рамки может измениться более чем вдвое.
        foreach (int height in new[] { 52, 66, 116, 52 })
        {
            var sample = initial[0] with { Bounds = new Int32Rect(24, 22, 420, height) };
            overlay.Present(source.Area(), [sample], source.Handle, 28);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var drawing = VisualTreeHelper.GetDrawing((FrameworkElement)layer.Content);
            Check(drawing != null && HasGlyphs(drawing) && FixedGlyphs(drawing, 28), "font size changed with OCR");
        }
        Console.WriteLine("OK fixed size on animated bounds");
        Present(initial);

        // Игра выходит поверх перевода без смены текста, позиции или размера окна.
        window.Topmost = true;
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(IsAbove(source.Handle, layerHandle), "test target did not cover overlay");
            Present(initial);
            await CheckLayerAsync("raise above topmost target");

            overlay.Hide();
            Check(!layer.IsVisible, "overlay still visible after Hide");
            Present(initial);
            await CheckLayerAsync("restore above topmost target after Hide");
        }
        finally
        {
            window.Topmost = false;
        }
        await CheckStableAsync();

        Canvas.SetLeft(text, 130);
        Canvas.SetTop(text, 145);
        await ExpectAsync("moved text", coins, cached: true);

        text.Text = $"The train leaves from platform {platform}";
        await ExpectAsync("replacement", platform);
        text.Text = "";
        var empty = await results.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Check(!empty.Pending && empty.Lines.Length == 0, "stale reading after clearing text");
        Present(empty.Lines);
        Check(!layer.IsVisible, "overlay still visible after clearing text");
        await CheckStableAsync();
        Console.WriteLine("OK cleared text");

        Canvas.SetTop(text, 40);
        Canvas.SetLeft(text, 32);
        text.Text = "We have to cross the bridge\nbefore the river freezes.";
        var joined = await NextFinal();
        Check(joined.Rows.Length == 1 && joined.Rows[0].LineCount == 2 &&
            joined.Rows[0].Original == text.Text.Replace('\n', ' ') &&
            joined.Rows[0].Translation.Length > 0 && joined.Lines.Length == 2 &&
            string.Join(' ', joined.Lines.Select(l => l.Translation)) == joined.Rows[0].Translation, "wrapped dialogue");
        Present(joined.Lines);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(HasGlyphs(VisualTreeHelper.GetDrawing((FrameworkElement)layer.Content)), "missing dialogue");
        session.SetOptions(glossary: false, joinDialogues: false);
        var separate = await NextFinal();
        Check(separate.Rows.Length == 2 && separate.Rows.All(row => row.LineCount == 1), "line-by-line switch");
        Console.WriteLine("OK joined dialogue and line-by-line switch");

        text.Text = "Choose Character";
        await NextFinal();
        session.SetOptions(glossary: true, joinDialogues: true);
        var term = await NextFinal();
        Check(term.Rows.Length == 1 && term.Rows[0].FromGlossary &&
            term.Rows[0].Translation == "Выбрать персонажа", "dictionary switch");
        Console.WriteLine("OK dictionary switch");

        text.Text = "Press [Space] to jump";
        var jump = await NextFinal();
        Check(jump.Rows.Length == 1 && jump.Rows[0].IsPrompt && jump.Rows[0].FromGlossary &&
            jump.Lines[0].Translation == "Нажмите [Space], чтобы прыгнуть", "keyboard label");
        Present(jump.Lines);
        session.SetOptions(glossary: false, joinDialogues: true);
        var guarded = await NextFinal();
        Check(guarded.Rows.Length == 1 && !guarded.Rows[0].FromGlossary &&
            (guarded.Lines[0].Translation == "" || guarded.Lines[0].Translation.Contains("[Space]")),
            "unsafe answer when glossary is disabled");
        session.SetOptions(glossary: true, joinDialogues: true);
        Check((await NextFinal()).Rows.Single().FromGlossary, "restore prompt after raw answer");

        text.Text = "Hold [X] to light the lantern.";
        var held = await NextFinal();
        Check(held.Rows.Single().IsPrompt && !held.Rows[0].FromGlossary &&
            held.Lines.Single().Translation.StartsWith("Удерживайте [X], чтобы "), "translated action");
        text.Text = "Press [Y] to light the lantern.";
        var changed = await NextFinal();
        Check(changed.Lines.Single().Translation ==
            held.Lines[0].Translation.Replace("Удерживайте [X]", "Нажмите [Y]"), "changed binding");
        Console.WriteLine("OK protected controls, model translation and key change");

        window.WindowState = WindowState.Minimized;
        var paused = await NextFinal();
        Check(paused.CapturePaused && paused.Lines.Length == 0 && paused.Rows.Length == 0, "stale text on pause");
        Present(paused.Lines);
        Check(!layer.IsVisible, "overlay visible while minimized");
        text.Text = "Choose Character";
        window.WindowState = WindowState.Normal;
        var restored = await NextFinal();
        Check(!restored.CapturePaused && restored.Rows.Single().Original == text.Text &&
            restored.Lines.Single().Translation == "Выбрать персонажа", "fresh frame after restore");
        Present(restored.Lines);
        Check(layer.IsVisible, "overlay missing after restore");
        Console.WriteLine("OK minimize, clear, resume on fresh frame");

        foreach (var (label, gender, expected) in new[] {
            ("King", "m", "Король: Я сделал это."), ("Queen", "f", "Королева: Я сделала это."),
            ("King", "m", "Король: Я сделал это.") })
        {
            text.Text = label + ": I did it.";
            var reading = await NextFinal();
            var row = reading.Rows.Single();
            Check(row.Original == text.Text && row.Speaker == label.ToUpperInvariant() && row.Gender == gender &&
                row.Translation == expected && !row.FromCloud && row.Translation == reading.Lines.Single().Translation,
                $"speaker agreement for {label} on PC: {row.Original} / {row.Translation}");
            Present(reading.Lines);
        }
        Console.WriteLine("OK local speaker agreement and cache on repeated lines");

        async Task<Reading> NextFinal()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Reading result;
            do result = await results.Reader.ReadAsync(timeout.Token); while (result.Pending);
            return result;
        }

        void Present(TranslatedLine[] lines)
        {
            var foreground = Source.GetForegroundWindow();
            overlay.Present(source.Area(), lines, source.Handle);
            Check(!activated && Source.GetForegroundWindow() == foreground, "overlay took focus");
        }

        async Task CheckLayerAsync(string step)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(layer.IsVisible && IsAbove(layerHandle, source.Handle), $"{step}: wrong Z-order");
            Check(!activated && Source.GetForegroundWindow() != layerHandle, $"{step}: overlay took focus");
            var surface = (FrameworkElement)layer.Content;
            Check(Desktop.OnScreen(surface) == source.Area() &&
                VisualTreeHelper.GetDrawing(surface) is { } drawing && HasGlyphs(drawing),
                $"{step}: missing translation");
            byte[] after = await CaptureAsync(source.Handle);
            Check(before.AsSpan().SequenceEqual(after), $"{step}: changed captured pixels");
            Console.WriteLine($"OK {step}");
        }

        async Task<TranslatedLine[]> ExpectAsync(string step, int number, bool cached = false)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            Reading result;
            do
            {
                result = await results.Reader.ReadAsync(timeout.Token);
                Check(result.Lines.Length == 1 && result.Lines[0].Original == text.Text, $"{step}: OCR");
                Check(!cached || !result.Pending, $"{step}: lost translation cache");
                Present(result.Lines.Where(l => l.Translation.Length > 0).ToArray());
            } while (result.Pending);

            var line = result.Lines[0];
            Check(line.Translation.Any(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё') &&
                string.Concat(line.Translation.Where(char.IsAsciiDigit)) == number.ToString(),
                $"{step}: missing Cyrillic or changed number");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var surface = (FrameworkElement)layer.Content;
            var area = source.Area();
            Check(layer.IsVisible && Desktop.OnScreen(surface) == area &&
                result.Width == area.Width && result.Height == area.Height, $"{step}: overlay area");
            var original = Desktop.OnScreen(text);
            var center = surface.PointFromScreen(new Point(
                original.X + original.Width / 2, original.Y + original.Height / 2));
            var drawing = VisualTreeHelper.GetDrawing(surface);
            Check(drawing != null && drawing.Bounds.Contains(center) && drawing.Bounds.Height < 70 &&
                HasGlyphs(drawing), $"{step}: displayed translation position");
            Console.WriteLine($"OK {step} ({result.ElapsedMs} ms from frame to result)");
            return result.Lines;
        }

        async Task CheckStableAsync()
        {
            await Task.Delay(650);
            Check(!results.Reader.TryPeek(out _) && !results.Reader.Completion.IsCompleted,
                "repeated reading or capture failure on unchanged window");
        }
    }

    private static bool IsAbove(nint upper, nint lower)
    {
        const uint Previous = 3; // GW_HWNDPREV
        var visited = new HashSet<nint>();
        for (var hwnd = GetWindow(lower, Previous); hwnd != 0 && visited.Add(hwnd); hwnd = GetWindow(hwnd, Previous))
            if (hwnd == upper)
                return true;
        return false;
    }

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hwnd, uint command);

    private static bool HasGlyphs(Drawing drawing) => drawing is GlyphRunDrawing ||
        drawing is DrawingGroup group && group.Children.Any(HasGlyphs);

    private static bool FixedGlyphs(Drawing drawing, double size) => drawing switch
    {
        GlyphRunDrawing glyphs => Math.Abs(glyphs.GlyphRun.FontRenderingEmSize - size) < 0.01,
        DrawingGroup group => (group.Transform == null || group.Transform.Value.M11 == 1 && group.Transform.Value.M22 == 1)
            && group.Children.All(child => FixedGlyphs(child, size)),
        _ => true
    };

    private static async Task<byte[]> CaptureAsync(nint hwnd)
    {
        var frame = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var capture = new ScreenCapture(hwnd, false,
            (pixels, _, height, stride) => frame.TrySetResult(pixels.AsSpan(0, stride * height).ToArray()),
            error => frame.TrySetException(new InvalidOperationException(error)));
        return await frame.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static void Check(bool success, string message)
    {
        if (!success)
            throw new InvalidOperationException(message);
    }
}
