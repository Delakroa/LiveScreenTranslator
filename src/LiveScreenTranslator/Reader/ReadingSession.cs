using System.Diagnostics;
using System.Threading.Channels;
using LiveScreenTranslator.Capture;

namespace LiveScreenTranslator.Reader;

internal sealed record Readout(string Original, string Translation, bool FromGlossary, int LineCount, bool IsPrompt,
    bool FromCloud = false, string? Speaker = null, string? Gender = null);
internal sealed record Reading(int Width, int Height, TranslatedLine[] Lines, Readout[] Rows, bool Pending, long ElapsedMs,
    string? CloudNotice = null, long PadStamp = 0, bool CloudDisabled = false, string? LocalNotice = null,
    bool CapturePaused = false)
{
    internal WritingState PadState => WritingPad.StateOf(PadStamp);
}

internal sealed class ReadingSession : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly ScreenCapture _capture;
    private readonly Source _source;
    private readonly CharacterNames _names;
    internal string? NarratorGender => _names.NarratorGender;
    private readonly Action<Reading> _onResult;
    private readonly Action<string> _onError;
    private readonly record struct FrameInput(CapturedFrame? Frame, int Epoch, long PadStamp);
    private readonly Channel<FrameInput> _frames = Channel.CreateBounded<FrameInput>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest }, old => old.Frame?.Dispose());
    private int _captureEpoch;
    private bool _capturePaused;
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(1);
    private readonly object _gate = new();
    private readonly Dictionary<TranslationKey, string> _cache = [];
    private readonly HashSet<TranslationKey> _fromCloud = [];
    private SpeakerContext? _speakers;
    private readonly DialogueCloud? _cloud;
    internal bool HasCloud => _cloud != null;
    private readonly string? _enginePath;
    private bool _localUnavailable;
    private string? _localNotice;
    private readonly bool _quiet;
    private bool _glossary, _joinDialogues;
    private TextBlockGroup[] _sourceGroups = [];
    private TextBlockGroup[] _groups = [];
    private TranslationPlan[] _plans = [];
    private DialoguePreview _preview = new();
    private DialogueTail? _tail;
    private IReadOnlyList<OcrLine> _lines = [];
    private CaptionBackdrop[] _backgrounds = [];
    private int _width, _height;
    private long _timestamp;
    private long _padStamp;
    private int _disposed;

    internal ReadingSession(Source target, string? enginePath, Action<Reading> onResult, Action<string> onError,
        bool quiet = false, bool glossary = false, bool joinDialogues = true, CloudConsent? cloud = null)
    {
        _source = target;
        _names = enginePath == null ? CharacterNames.Empty : CharacterNames.Load(target);
        _enginePath = enginePath;
        _quiet = quiet;
        _glossary = glossary && enginePath != null;
        _joinDialogues = joinDialogues && enginePath != null;
        _onResult = onResult;
        _onError = onError;
        if (enginePath != null && cloud?.Allows(target) == true)
            _cloud = new DialogueCloud(target, cloud, _gate, CompleteCloud);
        _capture = new ScreenCapture(target.Handle, target.IsMonitor, Enqueue, Fail,
            intervalMs: quiet ? 500 : 200, onPaused: OnPaused);
        _ = Task.Run(RunAsync);
    }

    private void Enqueue(CapturedFrame frame)
    {
        // Если окно переименовали во время захвата, возврат заголовка к концу OCR не разрешает отправку.
        _cloud?.CheckWindow();
        if (!_frames.Writer.TryWrite(new(frame, Volatile.Read(ref _captureEpoch), WritingPad.Stamp(_source))))
            frame.Dispose();
    }

    private void OnPaused()
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            // Сбросим и кадр в очереди, и результат OCR, который ещё может прийти.
            _frames.Writer.TryWrite(new(null, Interlocked.Increment(ref _captureEpoch), 0));
            _cloud?.CancelAll();
            _sourceGroups = _groups = [];
            _speakers = null;
            _plans = [];
            _lines = [];
            _backgrounds = [];
            _preview = new();
            _tail = null;
            _width = _height = 0;
            _padStamp = 0;
            _capturePaused = true;
            _timestamp = Stopwatch.GetTimestamp();
            Publish();
        }
    }

    private async Task RunAsync()
    {
        var token = _stop.Token;
        try
        {
            await Task.WhenAll(ObserveAsync(token), TranslateAsync(token), WatchConsentAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            while (_frames.Reader.TryRead(out var frame))
                frame.Frame?.Dispose();
            _stop.Dispose();
        }
    }

    // У статичного окна может долго не быть кадров. Не ждём следующего OCR для отмены запросов.
    private async Task WatchConsentAsync(CancellationToken token)
    {
        if (_cloud == null) return;
        while (_cloud.CheckWindow())
            await Task.Delay(200, token);
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0 || _cloud.Disabled) return;
            PreparePlans();
            Publish();
        }
    }

    // Если Windows перестала выдавать кадры после мелкой правки, один раз подтверждаем
    // последний результат. Пустая очередь в остальное время не требует таймера.
    private async ValueTask<FrameInput?> NextAsync(bool confirm, CancellationToken token)
    {
        if (!confirm) return await _frames.Reader.ReadAsync(token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(_quiet ? 550 : 250);
        try { return await _frames.Reader.ReadAsync(timeout.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
    }

    private async Task ObserveAsync(CancellationToken token)
    {
        CapturedFrame? previous = null;
        try
        {
            var ocr = new FrameOcr(new EnglishOcr());
            var heights = new TextHeightTracker();
            int epoch = 0;
            long previousStamp = 0;
            bool confirm = false;
            while (!token.IsCancellationRequested)
            {
                var input = await NextAsync(confirm, token);
                long stamp = WritingPad.Stamp(_source);
                // Пока кадр ждал в очереди, редактор мог начать ввод уже другой фразы.
                if (input is { Frame: { } queued } && input.Value.PadStamp != stamp)
                {
                    queued.Dispose();
                    continue;
                }
                bool pending = confirm;
                confirm = false;
                bool readable = WritingPad.StateOf(stamp) is WritingState.None or WritingState.Ready;
                if (input is { } next)
                {
                    using var last = previous;
                    previous = next.Frame;
                    bool reusable = epoch == next.Epoch && stamp == previousStamp;
                    epoch = next.Epoch;
                    previousStamp = stamp;
                    if (previous == null || epoch != Volatile.Read(ref _captureEpoch)) continue;

                    if (readable)
                    {
                        byte[]? prior = reusable && last != null && previous.Width == last.Width &&
                            previous.Height == last.Height ? last.Bytes : null;
                        if (!await ocr.UpdateAsync(prior, previous.Bytes, previous.Width, previous.Height, token, _quiet)
                            && !pending) continue;
                    }
                }
                else if (stamp != previousStamp || previous == null) continue;

                var frame = previous;
                if (WritingPad.Stamp(_source) != stamp) continue;
                IReadOnlyList<OcrLine> raw = readable ? ocr.Lines : [];
                int top = stamp == 0 ? WindowFit.ClientTop(_source, frame.Width, frame.Height) : WritingPad.HeaderPixels(_source);
                if (top > 0) raw = raw.Where(l => l.Bounds.Y + l.Bounds.Height > top).ToArray();
                lock (_gate)
                {
                    if (epoch != _captureEpoch || Volatile.Read(ref _disposed) != 0) continue;
                    bool padChanged = stamp != _padStamp;
                    bool sameSize = _width == frame.Width && _height == frame.Height;
                    bool reset = !sameSize || padChanged;
                    var lines = heights.Track(reset ? raw : LineStabilizer.Stabilize(_lines, raw), reset);
                    confirm = input != null && heights.NeedsConfirmation;
                    var backgrounds = lines.Select(line =>
                        CaptionBackdrop.Sample(frame.Bytes, frame.Width, frame.Height, line.Bounds)).ToArray();
                    bool unchanged = !reset && _lines.SequenceEqual(lines);
                    if (unchanged)
                    {
                        for (int i = 0; i < backgrounds.Length; ++i)
                            if (_backgrounds[i].SimilarTo(backgrounds[i]))
                                backgrounds[i] = _backgrounds[i];
                        if (_backgrounds.SequenceEqual(backgrounds)) continue;
                    }
                    if (padChanged) _cloud?.CancelAll();
                    if (reset)
                    {
                        _preview = new();
                        _tail = null;
                    }
                    if (!unchanged) _lines = lines;
                    _capturePaused = false;
                    _padStamp = stamp;
                    _backgrounds = backgrounds;
                    _width = frame.Width;
                    _height = frame.Height;
                    _timestamp = frame.Timestamp;
                    if (!unchanged) GroupLines();
                    Publish();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (ChannelClosedException) when (token.IsCancellationRequested) { }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("Установите компонент"))
        {
            Fail(ex.Message);
        }
        catch (Exception)
        {
            Fail("Windows не смогла распознать текст. Проверьте компонент OCR для английского языка.");
        }
        finally { previous?.Dispose(); }
    }

    internal void SetOptions(bool glossary, bool joinDialogues)
    {
        lock (_gate)
        {
            if (_enginePath == null || Volatile.Read(ref _disposed) != 0)
                return;
            _cloud?.CancelAll();
            if (_glossary != glossary)
            {
                _cache.Clear();
                _fromCloud.Clear();
                _speakers = null;
            }
            _glossary = glossary;
            _joinDialogues = joinDialogues;
            _preview = new();
            if (_width == 0) return;
            _timestamp = Stopwatch.GetTimestamp();
            GroupLines();
            Publish();
        }
    }

    private void GroupLines()
    {
        _sourceGroups = _joinDialogues ? DialogueGrouping.Group(_lines, _glossary) :
            _lines.Select(l => new TextBlockGroup(l.Text, [l])).ToArray();
        if (_glossary && _sourceGroups.Length > 0)
        {
            // На мониторе могут сменяться разные программы. Не переносим сведения между кадрами.
            if (_source.IsMonitor || _padStamp != 0) _speakers = null;
            var hints = (_speakers ??= new SpeakerContext(_names)).Resolve(_sourceGroups);
            for (int i = 0; i < hints.Length; i++)
                _sourceGroups[i] = _sourceGroups[i] with { Hint = hints[i] };
        }
        _tail = _joinDialogues
            ? DialogueTail.Observe(_sourceGroups, _tail, Environment.TickCount64, _quiet)
            : null;
        PreparePlans();
    }

    private void PreparePlans()
    {
        _groups = DialogueFallback.Expand(_sourceGroups, _cache, _fromCloud);
        _plans = _groups.Select(g => TranslationPlan.Create(g, _glossary)).ToArray();
        if (_enginePath == null || Volatile.Read(ref _disposed) != 0) return;
        // При повторном разборе группы её фрагменты обрабатываются только на ПК.
        _cloud?.Update(_plans.Where((p, i) => !_groups[i].IsFallback && NeedsModel(p)), _padStamp);
        if (!_localUnavailable && _plans.Any(NeedsLocal)) _changes.Writer.TryWrite(true);
    }

    private bool NeedsModel(TranslationPlan plan) =>
        plan.Term == null && !_cache.ContainsKey(plan.Key);

    private bool NeedsLocal(TranslationPlan plan) => NeedsModel(plan) && _cloud?.Pending(plan.Key) != true;

    private bool Waiting(TranslationPlan plan) => NeedsModel(plan) &&
        (!_localUnavailable || _cloud?.Pending(plan.Key) == true);

    // Вызывается под _gate. В случае ошибки тот же план забирает локальный движок.
    private void CompleteCloud(TranslationKey key, string answer)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (answer.Length > 0)
        {
            _cache[key] = answer;
            _fromCloud.Add(key);
        }
        PreparePlans();
        TrimCache();
        Publish();
    }

    private void TrimCache()
    {
        if (_cache.Count <= 512) return;
        var current = _plans.Select(p => p.Key).ToHashSet();
        // Иначе очистка кеша снова запустит неудачную склейку на следующем кадре.
        current.UnionWith(_sourceGroups.Where(g => g.Lines.Length > 1).Select(g => g.DialogueKey));
        foreach (var key in _cache.Keys.Where(k => !current.Contains(k)).ToArray())
        {
            _cache.Remove(key);
            _fromCloud.Remove(key);
        }
    }

    private async Task TranslateAsync(CancellationToken token)
    {
        if (_enginePath is null)
            return;
        await LocalModel.RunWithRecoveryAsync(RunWorkerAsync, ReportFailure, token);

        void ReportFailure(bool retry)
        {
            lock (_gate)
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                _localUnavailable = !retry;
                _localNotice = retry ? "Перезапускаю локальный переводчик…"
                    : "Локальный перевод недоступен. Распознавание продолжается. Проверьте папку engine и Visual C++ Redistributable x64.";
                // Сигнал для неподвижного кадра уже мог быть прочитан упавшим процессом.
                if (retry) _changes.Writer.TryWrite(true);
                Publish();
            }
        }

        async Task RunWorkerAsync()
        {
            // В гибридном режиме загружаем движок параллельно с захватом.
            // Тогда после тайм-аута не приходится ещё и запускать Python.
            if (_cloud == null && !await _changes.Reader.WaitToReadAsync(token)) return;
            token.ThrowIfCancellationRequested();
            using var model = new LocalModel(_enginePath, _quiet);
            await model.WaitAsync(token);
            lock (_gate)
            {
                if (_localNotice != null)
                {
                    _localNotice = null;
                    Publish();
                }
            }
            await foreach (var change in _changes.Reader.ReadAllAsync(token))
            {
                while (!token.IsCancellationRequested)
                {
                    TranslationKey[] batch;
                    bool useGlossary;
                    int delay = 0;
                    lock (_gate)
                    {
                        useGlossary = _glossary;
                        long now = Environment.TickCount64;
                        var ready = new List<TranslationKey>(8);
                        foreach (var plan in _plans)
                        {
                            if (!NeedsLocal(plan)) continue;
                            int wait = _tail?.Remaining(plan.ModelText, now) ?? 0;
                            if (wait > 0) delay = wait;
                            else if (!ready.Contains(plan.Key)) ready.Add(plan.Key);
                            if (ready.Count == 8) break;
                        }
                        batch = ready.ToArray();
                    }
                    // При поступлении следующего кадра готовая фраза не должна
                    // ждать окончания паузы для уже исчезнувшего фрагмента.
                    if (batch.Length == 0 && delay > 0)
                    {
                        await Task.Delay(Math.Min(delay, 50), token);
                        continue;
                    }
                    if (batch.Length == 0)
                        break;
                    string[] answers = await DialogueSentences.TranslateAsync(model, batch, token,
                        useGlossary ? _names : null);
                    lock (_gate)
                    {
                        if (_glossary != useGlossary) continue;
                        // Пока модель работала, состав реплик или режим перевода мог измениться.
                        bool relevant = false;
                        for (int i = 0; i < batch.Length; ++i)
                        {
                            if (!_plans.Any(p => NeedsLocal(p) && p.Key == batch[i]))
                                continue;
                            _cache[batch[i]] = CheckTranslation(batch[i].Text, answers[i]);
                            relevant = true;
                        }
                        if (!relevant) continue;

                        // Новый план попадёт в следующую итерацию даже на неподвижном кадре.
                        if (_groups.Any(g => g.Lines.Length > 1 && batch.Contains(g.DialogueKey)))
                            PreparePlans();

                        TrimCache();
                        Publish();
                    }
                }
            }
        }
    }

    internal static string CheckTranslation(string original, string translation)
    {
        if (string.IsNullOrWhiteSpace(translation) || original == translation ||
            !translation.Any(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё') ||
            !TranslationGuard.PreservesTokens(original, translation))
            return "";
        return translation.Trim();
    }

    // Оба потока публикуют под одной блокировкой. Получатель ставит снимок в очередь UI.
    private void Publish()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        bool pending = _enginePath != null && _plans.Any(Waiting);
        var rows = new List<Readout>(_groups.Length);
        var lines = new List<TranslatedLine>(_lines.Count);
        var nextPreview = new DialoguePreview();
        var backgrounds = new Dictionary<OcrLine, CaptionBackdrop>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < _lines.Count; ++i)
            backgrounds[_lines[i]] = _backgrounds[i];
        for (int j = 0; j < _groups.Length; j++)
        {
            var group = _groups[j];
            var plan = _plans[j];
            string translation = plan.Render(group, _cache.GetValueOrDefault(plan.Key, ""));
            rows.Add(new Readout(group.Text, translation, plan.Term is { Length: > 0 }, group.Lines.Length, plan.Prompt != null,
                plan.Term == null && _fromCloud.Contains(plan.Key), plan.Speaker, plan.Gender));
            var parts = DialogueLayout.Split(translation, group.Lines);
            if (_joinDialogues && _enginePath != null)
                nextPreview.Track(_preview, group, parts, Waiting(plan));
            // Если одна фраза короче числа строк, закрываем остаток оригинала тем же фоном.
            for (int i = 0; i < group.Lines.Length; i++)
            {
                var line = group.Lines[i];
                lines.Add(new TranslatedLine(line.Text, parts[i], line.Bounds, backgrounds[line],
                    line.InkHeight, MaskOnly: translation.Length > 0 && parts[i].Length == 0, ColumnRight: line.ColumnRight));
            }
        }
        _preview = nextPreview;
        _onResult(new Reading(_width, _height, lines.ToArray(), rows.ToArray(), pending,
            (long)Stopwatch.GetElapsedTime(_timestamp).TotalMilliseconds, _cloud?.Notice, _padStamp,
            _cloud?.Disabled == true, _localNotice, _capturePaused));
    }

    private void Fail(string message) => Stop(message);

    public void Dispose() => Stop(null);

    private void Stop(string? error)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        lock (_gate) _cloud?.CancelAll();
        // Ошибка создания источника может прийти до возврата из конструктора ScreenCapture.
        _capture?.Dispose();
        _stop.Cancel();
        _frames.Writer.TryComplete();
        _changes.Writer.TryComplete();
        if (error != null) _onError(error);
    }
}

internal static class DialogueFallback
{
    // В кеше хранятся уже проверенные ответы. Отсутствие ключа означает ожидание,
    // а пустое значение — что модель не вернула пригодного перевода.
    internal static TextBlockGroup[] Expand(TextBlockGroup[] groups, IReadOnlyDictionary<TranslationKey, string> cache,
        IReadOnlySet<TranslationKey>? acceptedCloud = null)
    {
        List<TextBlockGroup>? expanded = null;
        for (int i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            if (group.Lines.Length > 1 && acceptedCloud?.Contains(group.DialogueKey) != true &&
                cache.TryGetValue(group.DialogueKey, out var answer) &&
                NeedsSeparateLines(group, answer))
            {
                expanded ??= [.. groups.Take(i)];
                for (int j = 0; j < group.Lines.Length; j++)
                {
                    var line = group.Lines[j];
                    var hint = group.Hint with { Label = null, Body = null };
                    if (j == 0 && group.Hint.Label != null &&
                        SpeakerContext.TrySplit(line.Text, out _, out var body))
                        hint = group.Hint with { Body = body };
                    expanded.Add(new TextBlockGroup(line.Text, [line], IsFallback: true) { Hint = hint });
                }
            }
            else
                expanded?.Add(group);
        }
        return expanded?.ToArray() ?? groups;
    }

    private static bool NeedsSeparateLines(TextBlockGroup group, string answer)
    {
        // Если слов меньше, чем строк, при переносе пришлось бы скрыть часть оригинала.
        if (answer.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length < group.Lines.Length)
            return true;

        // Короткие переводы могут быть лаконичными. Проверяем резкое сокращение длинных фраз.
        int letters = group.DialogueKey.Text.Count(char.IsLetterOrDigit);
        return letters >= 48 && answer.Count(char.IsLetterOrDigit) * 3 <= letters;
    }
}
