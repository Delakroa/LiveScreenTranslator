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
        var scene = Scene(line, Label("Choose Character", 150));
        var other = Scene(Label("The treasure is under the stairs.", 30));
        other.Height = 100;
        other.Top = scene.Top + scene.Height + 8;
        try
        {
            other.Show();
            scene.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var source = Source.Window(Desktop.Handle(scene), "Test window");
            var receiver = new Receiver();
            var results = Channel.CreateUnbounded<Reading>();
            using var session = new ReadingSession(source, engine, r => results.Writer.TryWrite(r),
                error => results.Writer.TryComplete(new InvalidOperationException(error)),
                glossary: true, cloud: new CloudConsent(source, receiver, "test-model"));

            var initial = await NextAsync(r => r.Rows.Length == 2);
            Check(initial.Pending && initial.Rows.Any(r => r.FromGlossary && !r.FromCloud &&
                r.Translation == "Выбрать персонажа"), "command blocked by dialogue");
            var request = await receiver.ExpectAsync(first.Replace('\n', ' '));
            request.Answer.SetResult(translation);
            var translated = await NextAsync(r => !r.Pending);
            Check(translated.Rows.Any(r => r.FromCloud && r.LineCount == 2 &&
                r.Translation == translation), "missing cloud dialogue");

            Canvas.SetLeft(line, 126);
            var moved = await NextAsync(r => r.Lines.Length == 3 &&
                r.Lines[0].Bounds.X > translated.Lines[0].Bounds.X + 40);
            Check(!moved.Pending && moved.Rows.Any(r => r.FromCloud && r.Translation == translation),
                "lost cached dialogue on movement");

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
            Console.WriteLine("OK window-only dialogue, local command, cache, model fallback, late replies and stop");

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

    private static Window Scene(params TextBlock[] labels)
    {
        var canvas = new Canvas { Background = Brushes.White };
        foreach (var label in labels) canvas.Children.Add(label);
        return new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowActivated = false, ShowInTaskbar = false, Width = 700, Height = 230,
            Left = Math.Max(0, (SystemParameters.WorkArea.Width - 700) / 2),
            Top = Math.Max(0, (SystemParameters.WorkArea.Height - 340) / 2),
            Foreground = Brushes.Black, Content = canvas
        };
    }

    private sealed record Request(string Model, string Text, CancellationToken Token)
    {
        internal TaskCompletionSource<string> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Receiver : ICloudTranslator
    {
        internal Channel<Request> Requests { get; } = Channel.CreateUnbounded<Request>();

        public Task<string> TranslateAsync(string model, string english, CancellationToken token, string? narratorGender = null)
        {
            var request = new Request(model, english, token);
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
