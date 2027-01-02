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
        var window = new Window { Title = "Synthetic" };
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
            var results = Channel.CreateUnbounded<(TranslationKey, string)>();
            var route = new DialogueCloud(source, consent, gate, (key, answer) =>
                results.Writer.TryWrite((key, answer)), () => time);
            void Update(params TranslationPlan[] plans) { lock (gate) route.Update(plans); }
            async Task Expect(TranslationPlan plan, string answer)
            {
                var value = await results.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                Check(value == (plan.Key, answer), "unexpected cloud result");
            }

            Update(first);
            Update(first);
            await Expect(first, "");
            Check(stub.Calls == 1 && route.Notice != null, "offline");
            Update(first, second);
            Check(!route.Pending(second.Key), "retry during cooldown");
            time = 16000;
            Update(first, second, third);
            await Expect(third, "Ты видел стражника?");
            Check(stub.Calls == 2 && route.Notice == null, "recovery must skip old phrases");
            Update();
            stub.Failure = CloudFailure.Quota;
            Update(second);
            await Expect(second, "");
            time += 60000;
            Update(third);
            Check(!route.Pending(third.Key) && stub.Calls == 3 && route.Notice != null, "quota");
            await CheckSpeakersAsync(source);
            await CheckTimeoutsAsync(consent);
            await CheckRenameAsync(window, source, first);
            await CheckRecoveryAsync();
            window.Close();
            Check(!consent.Allows(source), "closed window");
            Console.WriteLine("OK consent, monitor isolation, dialogue selection, cooldown and quota");
        }
        finally { if (new WindowInteropHelper(window).Handle != 0) window.Close(); }
    }

    private static async Task CheckSpeakersAsync(Source source)
    {
        const string line = "I did it.";
        static TranslationPlan Labeled(string speaker, string gender)
        {
            string original = $"{speaker}: {line}";
            var group = new TextBlockGroup(original, [new OcrLine(original, new Int32Rect(20, 50, 180, 24))])
            {
                Hint = new SpeakerHint(speaker, gender, line, speaker + ":")
            };
            return TranslationPlan.Create(group, true);
        }
        var first = Labeled("Eli", "m");
        var second = Labeled("Leo", "m");
        var third = Labeled("Mira", "f");
        var unknown = third with { Gender = "OtherPrivateData" };
        var gate = new object();
        var provider = new ContextStub();
        var results = Channel.CreateUnbounded<(TranslationKey, string)>();
        var monitor = source with { IsMonitor = true };
        var blocked = new DialogueCloud(monitor, new CloudConsent(monitor, provider, "fake"), gate,
            (key, answer) => results.Writer.TryWrite((key, answer)));
        lock (gate) blocked.Update([first]);
        await Expect(first, "");
        Check(blocked.Disabled && !provider.Requests.Reader.TryPeek(out _), "speaker context enabled a monitor");

        var route = new DialogueCloud(source, new CloudConsent(source, provider, "fake", 8000), gate,
            (key, answer) => results.Writer.TryWrite((key, answer)));
        void Update(params TranslationPlan[] plans) { lock (gate) route.Update(plans); }
        async Task<ContextRequest> Request(string? gender)
        {
            var request = await provider.Requests.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Check(request.Model == "fake" && request.Text == line && request.Gender == gender,
                "provider received an unexpected speaker label, history or gender");
            return request;
        }
        async Task Expect(TranslationPlan plan, string answer)
        {
            var actual = await results.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Check(actual == (plan.Key, answer), "answer crossed speaker contexts");
        }

        try
        {
            // Даже когда род и реплика совпали, смена персонажа отменяет старый запрос.
            Update(first);
            var stale = await Request("m");
            Update(second);
            Check(stale.Token.IsCancellationRequested, "speaker change did not cancel request");
            stale.Answer.SetResult("Запоздалый ответ.");
            var male = await Request("m");
            Update(second, third, third);
            var female = await Request("f");
            lock (gate)
                Check(!route.Pending(first.Key) && route.Pending(second.Key) && route.Pending(third.Key),
                    "concurrent identical phrases");

            // Ответы приходят в обратном порядке. Отказ для одного ключа не блокирует соседний.
            female.Answer.SetResult("Я сделала это.");
            await Expect(third, "Я сделала это.");
            male.Answer.SetResult(line);
            await Expect(second, "");
            Update(second, first);
            var newMale = await Request("m");
            lock (gate)
                Check(!route.Pending(second.Key) && route.Pending(first.Key), "fallback crossed speakers");
            newMale.Answer.SetResult("Я сделал это.");
            await Expect(first, "Я сделал это.");

            Update(unknown);
            var neutral = await Request(null);
            Update(third);
            Check(neutral.Token.IsCancellationRequested, "gender change did not cancel request");
            neutral.Answer.SetResult("Старый вариант.");
            var corrected = await Request("f");
            corrected.Answer.SetResult("Я сделала это.");
            await Expect(third, "Я сделала это.");
            Check(!results.Reader.TryPeek(out _) && !provider.Requests.Reader.TryPeek(out _),
                "duplicate speaker request or late response");
            Console.WriteLine("OK concurrent speakers, gender changes, private context and late replies");
        }
        finally { lock (gate) route.CancelAll(); }
    }

    private sealed record ContextRequest(string Model, string Text, string? Gender, CancellationToken Token)
    {
        internal TaskCompletionSource<string> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ContextStub : ICloudTranslator
    {
        internal readonly Channel<ContextRequest> Requests = Channel.CreateUnbounded<ContextRequest>();

        public Task<string> TranslateAsync(string model, string english, CancellationToken token,
            string? narratorGender = null, Func<bool>? canSend = null)
        {
            var request = new ContextRequest(model, english, narratorGender, token);
            Requests.Writer.TryWrite(request);
            // Тестовый провайдер может вернуть ответ после отмены.
            return request.Answer.Task;
        }
    }

    private static async Task CheckRenameAsync(Window window, Source source, TranslationPlan plan)
    {
        var stub = new Stub { Failure = null };
        var consent = new CloudConsent(source, stub, "fake");
        var gate = new object();
        var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var route = new DialogueCloud(source, consent, gate, (_, answer) => result.TrySetResult(answer));
        lock (gate) route.Update([plan]);
        window.Title = "Another document";
        Check(await result.Task.WaitAsync(TimeSpan.FromSeconds(5)) == "" && stub.Calls == 0 &&
            route.Disabled && route.Notice != null, "title change during debounce");
        window.Title = source.Caption;
        lock (gate) route.Update([plan]);
        Check(!route.Pending(plan.Key) && !consent.Allows(source) &&
            new CloudConsent(source, stub, "fake").Allows(source), "reapproval after title change");
    }

    private static async Task CheckRecoveryAsync()
    {
        int starts = 0;
        var notices = new List<bool>();
        await LocalModel.RunWithRecoveryAsync(() => ++starts == 1
            ? Task.FromException(new TimeoutException()) : Task.CompletedTask, notices.Add, default);
        Check(starts == 2 && notices.SequenceEqual([true]), "local recovery after timeout");
        notices.Clear();
        starts = 0;
        await LocalModel.RunWithRecoveryAsync(() =>
        {
            starts++;
            throw new System.IO.IOException();
        }, notices.Add, default);
        Check(starts == 2 && notices.SequenceEqual([true, false]), "local retry limit");
        using var stop = new CancellationTokenSource();
        await LocalModel.RunWithRecoveryAsync(() =>
        {
            starts++;
            stop.Cancel();
            return Task.FromCanceled(stop.Token);
        }, notices.Add, stop.Token);
        Check(starts == 3 && notices.Count == 2, "cancellation must not restart local model");
        Console.WriteLine("OK title change, fresh consent, local restart, retry limit and cancellation");
    }

    private static async Task CheckTimeoutsAsync(CloudConsent consent)
    {
        static TranslationPlan Plan(string text) => TranslationPlan.Create(text, false);
        var lost = Plan("The wind has changed.");
        var first = Plan("We should get back to the village.");
        var fast = Plan("Did you see the guard?");
        var slow = Plan("I need to find my brother.");
        var slower = Plan("The road winds through the forest.");
        var duringPause = Plan("We have to leave now.");
        var recovered = Plan("Did you see the tower?");
        var stub = new SlowStub();
        var gate = new object();
        long time = 0;
        var results = Channel.CreateUnbounded<(TranslationKey, string)>();
        var route = new DialogueCloud(consent.Window, consent with { Translator = stub, WaitMs = 100 },
            gate, (key, answer) => results.Writer.TryWrite((key, answer)), () => time);
        void Update(params TranslationPlan[] plans) { lock (gate) route.Update(plans); }
        async Task Expect(TranslationPlan plan, string answer)
        {
            var actual = await results.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            Check(actual == (plan.Key, answer), "timeout routing");
            if (answer.Length == 0) await ExpectCancelled(plan);
        }
        async Task ExpectCancelled(TranslationPlan plan)
        {
            var cancelled = await stub.Cancelled.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            Check(cancelled == plan.ModelText, "provider cancellation");
        }

        try
        {
            // Снятая с экрана реплика не должна считаться первым тайм-аутом.
            // Снимаем её при входе в провайдер, независимо от скорости потока WPF.
            stub.OnFirstRequest = () => Update();
            Update(lost);
            await ExpectCancelled(lost);
            Update(first);
            await Expect(first, "");
            stub.Quick = true;
            Update(first, fast);
            await Expect(fast, "Ты видел стражника?");
            Check(route.Notice == null, "success after one timeout");

            // Успех обнуляет счётчик. До паузы нужны два новых тайм-аута подряд.
            stub.Quick = false;
            Update(slow);
            await Expect(slow, "");
            Update(slow, slower);
            await Expect(slower, "");
            time = 14_999;
            Update(slow, slower, duringPause);
            Check(!route.Pending(duringPause.Key), "timeout cooldown");
            time = 15_000;
            stub.Quick = true;
            Update(slow, slower, duringPause, recovered);
            await Expect(recovered, "Ты видел башню?");
            Check(route.Notice == null && stub.Calls.SequenceEqual(
                new[] { lost, first, fast, slow, slower, recovered }.Select(p => p.ModelText)), "timeout replay");
        }
        finally { lock (gate) route.CancelAll(); }
    }

    private sealed class SlowStub : ICloudTranslator
    {
        internal Action? OnFirstRequest;
        internal readonly Channel<string> Cancelled = Channel.CreateUnbounded<string>();
        internal readonly System.Collections.Concurrent.ConcurrentQueue<string> Calls = new();
        internal bool Quick;

        public async Task<string> TranslateAsync(string model, string english, CancellationToken token,
            string? narratorGender = null, Func<bool>? canSend = null)
        {
            Calls.Enqueue(english);
            if (Quick) return english.Contains("tower") ? "Ты видел башню?" : "Ты видел стражника?";
            Interlocked.Exchange(ref OnFirstRequest, null)?.Invoke();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { Cancelled.Writer.TryWrite(english); }
            throw new InvalidOperationException("Ожидалась отмена запроса.");
        }
    }

    private sealed class Stub : ICloudTranslator
    {
        internal int Calls;
        internal CloudFailure? Failure = CloudFailure.Offline;

        public Task<string> TranslateAsync(string model, string english, CancellationToken token,
            string? narratorGender = null, Func<bool>? canSend = null)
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
