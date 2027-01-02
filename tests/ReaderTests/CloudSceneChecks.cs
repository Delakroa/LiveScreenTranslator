using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LiveScreenTranslator;
using LiveScreenTranslator.Cloud;
using LiveScreenTranslator.Reader;

namespace ReaderTests;

// Захват двухстрочной реплики из одного окна. Приёмник работает только в памяти.
internal static class CloudSceneChecks
{
    private const string Late = "Устаревший ответ.";

    internal static async Task RunAsync(string engine)
    {
        const string first = "We have to cross the bridge\nbefore the river freezes.";
        const string translation = "Нам надо перейти мост, пока река не замёрзла.";
        var line = Label(first, 30);
        var command = Label("Choose Character", 150);
        var scene = Scene("Dialogue test", line, command);
        var other = Scene("Other test", Label("The treasure is under the stairs.", 30));
        other.Height = 100;
        other.Top = scene.Top + scene.Height + 8;
        try
        {
            other.Show();
            scene.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var source = Source.Window(Desktop.Handle(scene), scene.Title);
            Check(source.HasSameCaption(), "wrong test window title");
            var receiver = new Receiver();
            var results = Channel.CreateUnbounded<Reading>();
            ReadingSession Start(CloudConsent consent, string? location = null) => new(source, location ?? engine, r => results.Writer.TryWrite(r),
                error => results.Writer.TryComplete(new InvalidOperationException(error)),
                glossary: true, cloud: consent);
            using var session = Start(new CloudConsent(source, receiver, "test-model"));

            var initial = await NextAsync(r => r.Rows.Length == 2);
            Check(initial.Pending && initial.Rows.Any(r => r.FromGlossary && !r.FromCloud &&
                r.Translation == "Выбрать персонажа"), "command blocked by dialogue");
            var request = await receiver.ExpectAsync(first.Replace('\n', ' '));
            request.Answer.SetResult(translation);
            var translated = await NextAsync(r => !r.Pending);
            Check(translated.Rows.Any(r => r.FromCloud && r.LineCount == 2 &&
                r.Translation == translation), "missing cloud dialogue");

            // Перемещение команды подтверждает, что кадр с каждой фазой мигания дошёл до OCR.
            var dpi = VisualTreeHelper.GetDpi(scene);
            var box = translated.Lines[1].Bounds;
            double half = Math.Max(5, Math.Round(translated.Lines[1].InkHeight * .42)) / dpi.DpiScaleX;
            var marker = new System.Windows.Shapes.Polygon
            {
                Fill = Brushes.Black, Points = [new(0, 0), new(2 * half, 0), new(half, half)]
            };
            Canvas.SetLeft(marker, (box.X + box.Width - 2) / dpi.DpiScaleX);
            Canvas.SetTop(marker, (box.Y + box.Height * .35) / dpi.DpiScaleY);
            ((Canvas)scene.Content).Children.Add(marker);
            for (int i = 0; i < 6; i++)
            {
                bool show = i % 2 == 0;
                marker.Visibility = show ? Visibility.Visible : Visibility.Hidden;
                Canvas.SetLeft(command, show ? 155 : 32);
                await NextAsync(r =>
                {
                    Check(!r.Pending && r.Rows.Any(row => row.FromCloud && row.Translation == translation) &&
                        r.Lines.Take(2).Select(l => (l.Bounds, l.Translation))
                            .SequenceEqual(translated.Lines.Take(2).Select(l => (l.Bounds, l.Translation))),
                        "dialogue changed while marker blinked");
                    return r.Lines.Length == 3 && (r.Lines[2].Bounds.X > 100 * dpi.DpiScaleX) == show;
                });
                Check(!receiver.Requests.Reader.TryPeek(out _), "repeated dialogue request while marker blinked");
            }
            ((Canvas)scene.Content).Children.Remove(marker);
            Console.WriteLine("OK six captured marker frames, stable translation, no repeated cloud request");

            Canvas.SetLeft(line, 126);
            var moved = await NextAsync(r => r.Lines.Length == 3 &&
                r.Lines[0].Bounds.X > translated.Lines[0].Bounds.X + 40);
            Check(!moved.Pending && moved.Rows.Any(r => r.FromCloud && r.Translation == translation),
                "lost cached dialogue on movement");

            // Последняя правка в абзаце должна дойти до перевода и без следующего изменения кадра.
            line.Text = first.Replace("river", "rider");
            var edit = await receiver.ExpectAsync(line.Text.Replace('\n', ' '));
            scene.WindowState = WindowState.Minimized;
            var paused = await NextAsync(r => r.CapturePaused);
            Check(!paused.Pending && paused.Lines.Length == 0 && paused.Rows.Length == 0 &&
                edit.Token.IsCancellationRequested, "pending request or text on pause");
            edit.Answer.SetResult(Late);
            line.Text = first;
            scene.WindowState = WindowState.Normal;
            var resumed = await NextAsync(r => !r.CapturePaused && r.Rows.Length == 2);
            Check(!resumed.Pending && resumed.Rows.Any(r => r.FromCloud && r.Translation == translation) &&
                !receiver.Requests.Reader.TryPeek(out _), "stale or repeated request after pause");
            Console.WriteLine("OK static paragraph edit, cloud cancellation on pause and fresh frame on resume");

            // Последняя строка сама подходит для облака. Повторный разбор запросил бы её отдельно.
            const string tail = "hurry up.";
            const string shortText = "We have to " + tail;
            Check(DialogueCloud.IsDialogue(TranslationPlan.Create(tail, true)), "test tail cannot trigger a request");
            line.Text = "We have to\n" + tail;
            var shortRequest = await receiver.ExpectAsync(shortText);
            shortRequest.Answer.SetResult("Поспешим.");
            var concise = await NextAsync(r => !r.Pending &&
                r.Rows.Any(row => row.Original == shortText || row.Original == tail));
            CheckConcise(concise);
            Canvas.SetLeft(line, 32);
            CheckConcise(await NextAsync(r => r.Lines.Length == 3 &&
                r.Lines[0].Bounds.X < concise.Lines[0].Bounds.X - 40));
            Check(!receiver.Requests.Reader.TryPeek(out _), "repeated short translation or separate tail request");

            // Одна фраза с разными подписями. В запрос не попадает подпись.
            foreach (var (name, gender, answer, cached) in new[] {
                ("King", "m", "Я сделал это.", false), ("Queen", "f", "Я сделала это.", false),
                ("King", "m", "Я сделал это.", true) })
            {
                line.Text = name + ": I did it.";
                var current = await NextAsync(r => r.Rows.Any(row => row.Original == line.Text));
                Check(current.Pending == !cached, "speaker cache hit or miss");
                if (current.Pending)
                {
                    var speech = await receiver.ExpectAsync("I did it.");
                    Check(speech.Gender == gender, "wrong cloud speaker gender");
                    speech.Answer.SetResult(answer);
                    current = await NextAsync(r => !r.Pending && r.Rows.Any(row => row.Original == line.Text));
                }
                Check(current.Rows.Any(row => row.FromCloud && row.Gender == gender &&
                    row.Speaker == name.ToUpperInvariant() && row.Translation.EndsWith(answer)),
                    "wrong cached speaker in cloud scene");
            }
            Console.WriteLine("OK cloud speaker change with identical dialogue");

            line.Text = "We need to cross the river.";
            var invalid = await receiver.ExpectAsync(line.Text);
            invalid.Answer.SetResult(line.Text);
            var fallback = await NextAsync(r => !r.Pending && r.Rows.Any(row => row.Original == line.Text));
            Check(fallback.Rows.Any(row => row.Original == line.Text && !row.FromCloud && !row.FromGlossary &&
                row.Translation.Any(c => c is >= 'А' and <= 'я')), "local model did not replace invalid reply");

            line.Text = "The guard let us off the hook this time.";
            var replaced = await receiver.ExpectAsync(line.Text);
            line.Text = "";
            await NextAsync(r => r.Rows.Length == 1 && r.Rows[0].FromGlossary);
            replaced.Answer.SetResult(Late);

            line.Text = "We should get back to the village.";
            var stopped = await receiver.ExpectAsync(line.Text);
            session.Dispose();
            stopped.Answer.SetResult(Late);
            await Task.Delay(350);
            Check(stopped.Token.IsCancellationRequested, "request not cancelled on stop");
            while (results.Reader.TryRead(out var result))
                CheckCurrent(result);
            Check(!receiver.Requests.Reader.TryPeek(out _), "unexpected extra request");

            var consent = new CloudConsent(source, receiver, "test-model");
            using var titleSession = Start(consent);
            var inFlight = await receiver.ExpectAsync(line.Text);
            scene.Title = "Different document";
            Check(source.IsAlive && !source.HasSameCaption(), "window was not renamed in place");
            inFlight.Answer.SetResult(Late);
            await ExpectLocalAsync(line.Text);
            line.Text = "We can see the river.";
            await ExpectLocalAsync(line.Text);
            scene.Title = source.Caption;
            Check(source.HasSameCaption() && !consent.Allows(source), "restoring title restored consent");
            line.Text = "The sun is rising.";
            await ExpectLocalAsync(line.Text);
            titleSession.Dispose();

            // Движок не может стартовать. Распознавание, словарь и ранее разрешённые диалоги продолжают работать.
            string missing = System.IO.Path.Combine(engine, Guid.NewGuid().ToString("N"));
            using var broken = Start(new CloudConsent(source, receiver, "test-model"), missing);
            var dialogue = await receiver.ExpectAsync(line.Text);
            dialogue.Answer.SetResult("Солнце встаёт.");
            await NextAsync(r => !r.Pending && r.LocalNotice != null &&
                r.Rows.Any(row => row.FromCloud && row.Translation == "Солнце встаёт."));
            line.Text = "Search the empty room";
            var degraded = await NextAsync(r => !r.Pending && r.LocalNotice != null &&
                r.Rows.Any(row => row.Original == line.Text && row.Translation.Length == 0));
            Check(degraded.Rows.Any(row => row.FromGlossary && row.Translation == "Выбрать персонажа") &&
                !receiver.Requests.Reader.TryPeek(out _), "worker failure changed dialogue eligibility");
            line.Text = "We can see the river.";
            var afterFailure = await receiver.ExpectAsync(line.Text);
            afterFailure.Answer.SetResult("Мы видим реку.");
            await NextAsync(r => !r.Pending && r.LocalNotice != null &&
                r.Rows.Any(row => row.FromCloud && row.Translation == "Мы видим реку."));
            Console.WriteLine("OK window dialogue, short reply, cache, fallback, late replies, stop, rename and missing engine");

            static void CheckConcise(Reading reading)
            {
                Check(!reading.Pending && reading.Rows.Length == 2 && reading.Rows.Any(r =>
                    r.Original == shortText && r.FromCloud && r.LineCount == 2 && r.Translation == "Поспешим."),
                    "short cloud reply was split or lost");
                Check(reading.Lines.Length == 3 && reading.Lines[0].Translation == "Поспешим." &&
                    !reading.Lines[0].MaskOnly && reading.Lines[1] is { Original: tail, Translation: "", MaskOnly: true },
                    "short reply should cover both original lines");
            }

            async Task ExpectLocalAsync(string text)
            {
                Check(DialogueCloud.IsDialogue(TranslationPlan.Create(text, true)), "expected a cloud-eligible phrase");
                var local = await NextAsync(r => !r.Pending && r.Rows.Any(row => row.Original == text));
                Check(local.CloudDisabled && local.Rows.Any(row => row.Original == text && !row.FromCloud &&
                    !row.FromGlossary && row.Translation.Any(c => c is >= 'А' and <= 'я')),
                    "local translation missing after title change");
                Check(!receiver.Requests.Reader.TryPeek(out _), "cloud request after title change");
            }

            async Task<Reading> NextAsync(Func<Reading, bool> condition)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                while (true)
                {
                    var result = await results.Reader.ReadAsync(timeout.Token);
                    CheckCurrent(result);
                    if (condition(result)) return result;
                }
            }
        }
        finally
        {
            scene.Close();
            other.Close();
        }
    }

    private static void CheckCurrent(Reading result) =>
        Check(result.Rows.All(r => r.Translation != Late) && result.Lines.All(l => l.Translation != Late),
            "stale cloud translation");

    private static TextBlock Label(string text, int top)
    {
        var label = new TextBlock { Text = text, FontSize = 26, FontFamily = new FontFamily("Segoe UI") };
        Canvas.SetLeft(label, 32);
        Canvas.SetTop(label, top);
        return label;
    }

    private static Window Scene(string title, params TextBlock[] labels)
    {
        var canvas = new Canvas { Background = Brushes.White };
        foreach (var label in labels) canvas.Children.Add(label);
        return new Window
        {
            Title = title, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Width = 700, Height = 230,
            Left = Math.Max(0, (SystemParameters.WorkArea.Width - 700) / 2),
            Top = Math.Max(0, (SystemParameters.WorkArea.Height - 340) / 2),
            Foreground = Brushes.Black, Content = canvas
        };
    }

    private sealed record Request(string Model, string Text, CancellationToken Token, string? Gender)
    {
        internal TaskCompletionSource<string> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Receiver : ICloudTranslator
    {
        internal Channel<Request> Requests { get; } = Channel.CreateUnbounded<Request>();

        public Task<string> TranslateAsync(string model, string english, CancellationToken token,
            string? narratorGender = null, Func<bool>? canSend = null)
        {
            var request = new Request(model, english, token, narratorGender);
            Requests.Writer.TryWrite(request);
            // Имитируем сервер, который завершает уже начатый запрос даже после отмены.
            return request.Answer.Task;
        }

        internal async Task<Request> ExpectAsync(string expected)
        {
            var request = await Requests.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
            Check(request.Model == "test-model" && request.Text == expected, "unexpected model, text or duplicate");
            return request;
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
