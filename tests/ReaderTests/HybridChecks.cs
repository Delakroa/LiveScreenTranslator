using System.Threading.Channels;
using System.Windows;
using System.Windows.Interop;
using LiveScreenTranslator.Cloud;
using LiveScreenTranslator.Reader;

namespace ReaderTests;

internal static class HybridChecks
{
    internal static async Task RunAsync()
    {
        static TranslationPlan Plan(string text) => TranslationPlan.Create(text, true);
        foreach (string local in new[] { "Press [Space] to jump.", "Choose Character", "100%", "Press A now.",
            "Reach {target}.", "Not finished yet", "Send me an email at a@example.org." })
            Check(!DialogueCloud.IsDialogue(Plan(local)), "local rule");
        var first = Plan("I owe you one.");
        var second = Plan("We should get back to the village.");
        var third = Plan("Did you see the guard?");
        Check(DialogueCloud.IsDialogue(first), "short dialogue");

        // Настоящий дескриптор, но окно не показываем, захват не запускаем.
        var window = new Window();
        try
        {
            var source = Source.Window(new WindowInteropHelper(window).EnsureHandle(), "Synthetic");
            var stub = new Stub();
            var consent = new CloudConsent(source, stub, "fake");
            var monitor = source with { IsMonitor = true };
            Check(consent.Allows(source) && !consent.Allows(source with { }) && !consent.Allows(monitor) &&
                !(consent with { Window = monitor }).Allows(monitor), "unapproved source");
            var gate = new object();
            long time = 0;
            var results = Channel.CreateUnbounded<(string, string)>();
            var route = new DialogueCloud(source, consent, gate, (text, answer) =>
                results.Writer.TryWrite((text, answer)), () => time);
            void Update(params TranslationPlan[] plans) { lock (gate) route.Update(plans); }
            async Task Expect(string text, string answer)
            {
                var value = await results.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                Check(value == (text, answer), "unexpected cloud result");
            }

            Update(first);
            Update(first);
            await Expect(first.Original, "");
            Check(stub.Calls == 1 && route.Notice != null, "offline");
            Update(first, second);
            Check(!route.Pending(second.ModelText), "retry during cooldown");
            time = 16000;
            Update(first, second, third);
            await Expect(third.Original, "Ты видел стражника?");
            Check(stub.Calls == 2 && route.Notice == null, "recovery must skip old phrases");
            Update();
            stub.Failure = CloudFailure.Quota;
            Update(second);
            await Expect(second.Original, "");
            time += 60000;
            Update(third);
            Check(!route.Pending(third.ModelText) && stub.Calls == 3 && route.Notice != null, "quota");
            window.Close();
            Check(!consent.Allows(source), "closed window");
            Console.WriteLine("OK consent, monitor isolation, dialogue selection, cooldown and quota");
        }
        finally { if (new WindowInteropHelper(window).Handle != 0) window.Close(); }
    }

    private sealed class Stub : ICloudTranslator
    {
        internal int Calls;
        internal CloudFailure? Failure = CloudFailure.Offline;

        public Task<string> TranslateAsync(string model, string english, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            if (Failure is { } failure)
            {
                Failure = null;
                throw new CloudException(failure, "Synthetic");
            }
            return Task.FromResult("Ты видел стражника?");
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
