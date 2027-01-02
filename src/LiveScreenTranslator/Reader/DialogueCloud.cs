using LiveScreenTranslator.Cloud;

namespace LiveScreenTranslator.Reader;

// Одно нажатие «Разрешить» действует только для выбранного объекта Source и одного сеанса.
internal sealed record CloudConsent(Source Window, ICloudTranslator Translator, string Model, int WaitMs = 3000)
{
    private int _revoked;
    internal bool Revoked => Volatile.Read(ref _revoked) != 0;

    internal bool Allows(Source source)
    {
        if (!ReferenceEquals(Window, source) || source.IsMonitor || string.IsNullOrWhiteSpace(Model) || Revoked)
            return false;
        // Возврат прежнего заголовка не возобновляет разрешение.
        if (!source.HasSameCaption()) Interlocked.Exchange(ref _revoked, 1);
        return !Revoked;
    }
}

// Изменение планов, приём ответа и остановка сериализуются с публикацией кадра.
// Запрос не занимает поток локального переводчика и не получает доступ к пикселям.
internal sealed class DialogueCloud(Source source, CloudConsent consent, object gate,
    Action<TranslationKey, string> completed, Func<long>? clock = null)
{
    private long Now => clock?.Invoke() ?? Environment.TickCount64;
    private readonly Dictionary<TranslationKey, CancellationTokenSource> _active = [];
    private readonly HashSet<TranslationKey> _local = [];
    private long _retryAfter;
    private int _timeouts;
    internal string? Notice { get; private set; }
    internal bool Disabled { get; private set; }

    // Чтение заголовка у окна того же процесса может потребовать потока UI. Вызывать вне gate.
    internal bool CheckWindow() => consent.Allows(source);

    private void Disable()
    {
        Disabled = true;
        CancelAll();
        Notice = "Окно закрыто или заголовок изменился. ChatGPT отключён. Чтобы подключить его снова, остановите захват и выберите окно заново.";
    }

    internal static bool IsDialogue(TranslationPlan plan)
    {
        if (plan.Prompt != null || plan.Term != null) return false;
        string text = plan.Key.Text.Trim().TrimEnd('"', '”', '’', '\'');
        if (text.Length is < 6 or > 1200 || text[^1] is not ('.' or '!' or '?' or '…') ||
            text.AsSpan().IndexOfAny("[]{}|%@") >= 0 || text.Contains("://") ||
            !text.Any(char.IsAsciiLetterLower) || text.Count(char.IsAsciiLetter) < 5)
            return false;
        string first = text.Split(' ', 2)[0].ToLowerInvariant();
        return first.Length < text.Length && first is not ("press" or "hold" or "tap" or "click" or "release");
    }

    internal bool Pending(TranslationKey key) => _active.ContainsKey(key);

    internal void Update(IEnumerable<TranslationPlan> missing, long padStamp = 0)
    {
        if (Disabled) return;
        if (consent.Revoked)
        {
            Disable();
            return;
        }
        var visible = missing.Where(IsDialogue).Select(p => p.Key).ToHashSet();
        foreach (var key in _active.Keys.Where(k => !visible.Contains(k)).ToArray())
            Cancel(key);
        _local.IntersectWith(visible);
        foreach (var key in visible)
        {
            if (_active.ContainsKey(key) || _local.Contains(key)) continue;
            // При перегрузке не накапливаем очередь и не перезаписываем уже выбранный перевод на ПК.
            if (_active.Count >= 2 || Now < _retryAfter)
            {
                _local.Add(key);
                continue;
            }
            var stop = new CancellationTokenSource();
            _active.Add(key, stop);
            _ = Task.Run(() => TranslateAsync(key, stop, padStamp));
        }
    }

    private async Task TranslateAsync(TranslationKey key, CancellationTokenSource stop, long padStamp)
    {
        bool CanSend() => !stop.IsCancellationRequested && CheckWindow() && WritingPad.Stamp(source) == padStamp;
        string answer = "";
        CloudFailure? failure = null;
        try
        {
            // Отсекаем меняющиеся кадры, даже если OCR уже увидел точку.
            await Task.Delay(140, stop.Token);
            stop.CancelAfter(Math.Clamp(consent.WaitMs, 100, 8000));
            if (CanSend())
            {
                stop.Token.ThrowIfCancellationRequested();
                // Имя говорящего остаётся в локальном ключе, в запросе только реплика и грамматический род.
                string? gender = key.Gender is "m" or "f" ? key.Gender : null;
                var result = await consent.Translator.TranslateAsync(consent.Model, key.Text, stop.Token, gender, CanSend)
                    .WaitAsync(stop.Token);
                answer = ReadingSession.CheckTranslation(key.Text, result);
            }
            if (answer.Length == 0) failure = CloudFailure.Invalid;
        }
        catch (CloudException ex) { failure = ex.Kind; }
        catch (Exception) { failure = CloudFailure.Offline; }

        bool allowed = CheckWindow();
        lock (gate)
        {
            using (stop)
            {
                if (!_active.TryGetValue(key, out var current) || current != stop) return;
                _active.Remove(key);
                if (WritingPad.Stamp(source) != padStamp) return;
                if (!allowed || consent.Revoked)
                {
                    Disable();
                    completed(key, "");
                    return;
                }
                bool timedOut = stop.IsCancellationRequested;
                if (!timedOut) _timeouts = 0;
                if (timedOut)
                    failure = CloudFailure.Offline;

                if (failure != null)
                {
                    _local.Add(key);
                    if (failure is CloudFailure.Quota or CloudFailure.Region or CloudFailure.SignIn)
                    {
                        _retryAfter = long.MaxValue;
                        CancelAll();
                    }
                    else if (failure != CloudFailure.Invalid && (!timedOut || ++_timeouts >= 2))
                    {
                        _timeouts = 0;
                        _retryAfter = Now + 15_000;
                    }
                    Notice = failure switch
                    {
                        CloudFailure.Quota => "Лимит ChatGPT исчерпан. Перевод на ПК до нового запуска перевода.",
                        CloudFailure.Region => "ChatGPT отказал в доступе. Проверьте доступность модели и регион.",
                        CloudFailure.SignIn => "Нужен повторный вход в ChatGPT. Пока переводим на ПК.",
                        CloudFailure.Invalid => "Ответ не прошёл проверку. Для этой реплики используем перевод на ПК.",
                        _ when timedOut && Now >= _retryAfter => "ChatGPT не успел. Эту реплику переводим на ПК.",
                        _ => "ChatGPT временно недоступен. Следующие 15 с переводит ПК."
                    };
                }
                else if (Now >= _retryAfter)
                    Notice = null;
                completed(key, failure == null ? answer : "");
            }
        }
    }

    private void Cancel(TranslationKey key)
    {
        if (_active.Remove(key, out var source))
            _ = source.CancelAsync();
    }

    internal void CancelAll()
    {
        foreach (var key in _active.Keys.ToArray()) Cancel(key);
        _local.Clear();
    }
}
