using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using System.Windows.Controls;
using System.Windows.Threading;
using LiveScreenTranslator;
using LiveScreenTranslator.Cloud;
using LiveScreenTranslator.Reader;

namespace ReaderTests;

internal static class PadChecks
{
    private const string English = "The guard let us off the hook this time.";
    private const string Russian = "На этот раз стражник нас отпустил.";

    internal static async Task RunAsync(string engine)
    {
        var pad = new WritingPad { Width = 760, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            var editor = ((DockPanel)pad.Content).Children.OfType<TextBox>().Single();
            pad.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var source = Source.Window(Desktop.Handle(pad), pad.Title);
            var receiver = new Receiver();
            var results = Channel.CreateUnbounded<Reading>();
            using var session = new ReadingSession(source, engine, r => results.Writer.TryWrite(r),
                error => results.Writer.TryComplete(new InvalidOperationException(error)),
                quiet: false, glossary: true, cloud: new CloudConsent(source, receiver, "pad-model"));

            await ExpectAsync(WritingState.Empty);
            foreach (string input in new[] { "Ворона улетела", "Ворона left the house." })
            {
                editor.Text = input;
                await ExpectAsync(WritingState.Cyrillic);
                await Task.Delay(850);
                editor.Clear();
                await ExpectAsync(WritingState.Empty);
                Check(receiver.Requests.IsEmpty, "Cyrillic or mixed text reached the provider");
            }

            // Даже законченная английская фраза с точкой может оказаться промежуточной.
            editor.Text = "The guard left.";
            await ExpectAsync(WritingState.Typing);
            for (int length = English.Length - 6; length < English.Length; length++)
            {
                editor.Text = English[..length];
                await Task.Delay(60);
            }
            Check(receiver.Requests.IsEmpty, "request while typing");
            long edited = Stopwatch.GetTimestamp();
            editor.Text = English;
            var done = await ExpectAsync(WritingState.Ready);
            Check(done.Rows is [{ Original: English, Translation: Russian, LineCount: 1, FromCloud: true }] &&
                done.Lines is [{ Original: English, Translation: Russian }], "unexpected pad title, OCR or translation");
            Check(receiver.Requests.TryDequeue(out var request) && request.Model == "pad-model" &&
                request.Text == English && Stopwatch.GetElapsedTime(edited, request.Time).TotalMilliseconds >= 600,
                "provider received the wrong phrase or received it too early");

            editor.Text = "Ворона улетела";
            await ExpectAsync(WritingState.Cyrillic);
            await Task.Delay(850);
            editor.Clear();
            await ExpectAsync(WritingState.Empty);
            Check(receiver.Requests.IsEmpty, "extra request after switching back to Cyrillic");
            Console.WriteLine("OK writing pad, Cyrillic and mixed text, typing delay, one English dialogue, reset");

            async Task<Reading> ExpectAsync(WritingState expected)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                while (true)
                {
                    Reading reading;
                    try { reading = await results.Reader.ReadAsync(timeout.Token); }
                    catch (OperationCanceledException) { throw new TimeoutException($"No pad state {expected}"); }
                    if (reading.PadState != WritingState.Ready)
                        Check(reading.Rows.Length == 0 && reading.Lines.Length == 0, "text visible on blocked pad");
                    else
                        Check(expected == WritingState.Ready, "unexpected translation on blocked pad");
                    if (reading.PadState == expected && (expected != WritingState.Ready || !reading.Pending))
                        return reading;
                }
            }
        }
        finally { pad.Close(); }
    }

    private sealed class Receiver : ICloudTranslator
    {
        internal ConcurrentQueue<(string Model, string Text, long Time)> Requests { get; } = new();

        public Task<string> TranslateAsync(string model, string english, CancellationToken token,
            string? narratorGender = null, Func<bool>? canSend = null)
        {
            Requests.Enqueue((model, english, Stopwatch.GetTimestamp()));
            return Task.FromResult(Russian);
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
