using System.Buffers;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using LiveScreenTranslator.Capture;

namespace LiveScreenTranslator.Reader;

internal sealed record Reading(int Width, int Height, TranslatedLine[] Lines, bool Pending, long ElapsedMs);

internal sealed class ReadingSession : IDisposable
{
    private sealed record Frame(byte[] Bytes, int Width, int Height, long Timestamp) : IDisposable
    {
        public void Dispose() => ArrayPool<byte>.Shared.Return(Bytes, clearArray: true);
    }

    private readonly CancellationTokenSource _stop = new();
    private readonly ScreenCapture _capture;
    private readonly Action<Reading> _onResult;
    private readonly Action<string> _onError;
    private readonly Channel<Frame> _frames = Channel.CreateBounded<Frame>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest }, old => old.Dispose());
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(1);
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);
    private readonly string? _enginePath;
    private readonly bool _quiet;
    private IReadOnlyList<OcrLine> _lines = [];
    private CaptionBackdrop[] _backgrounds = [];
    private int _width, _height;
    private long _timestamp;
    private int _disposed;

    internal ReadingSession(Source target, string? enginePath, Action<Reading> onResult, Action<string> onError,
        bool quiet = false)
    {
        _enginePath = enginePath;
        _quiet = quiet;
        _onResult = onResult;
        _onError = onError;
        _capture = new ScreenCapture(target.Handle, target.IsMonitor, Enqueue, Fail, intervalMs: quiet ? 500 : 200);
        _ = Task.Run(RunAsync);
    }

    private void Enqueue(byte[] pixels, int width, int height, int stride)
    {
        int length = checked(stride * height);
        var frame = new Frame(ArrayPool<byte>.Shared.Rent(length), width, height, Stopwatch.GetTimestamp());
        Buffer.BlockCopy(pixels, 0, frame.Bytes, 0, length);
        if (!_frames.Writer.TryWrite(frame))
            frame.Dispose();
    }

    private async Task RunAsync()
    {
        var token = _stop.Token;
        try
        {
            await Task.WhenAll(ObserveAsync(token), TranslateAsync(token));
        }
        finally
        {
            while (_frames.Reader.TryRead(out var frame))
                frame.Dispose();
            _stop.Dispose();
        }
    }

    internal static bool IsSameFrame(byte[] last, byte[] next, int width, int height)
    {
        int size = checked(width * height * 4);
        return last.AsSpan(0, size).SequenceEqual(next.AsSpan(0, size));
    }

    private async Task ObserveAsync(CancellationToken token)
    {
        Frame? previous = null;
        try
        {
            var ocr = new EnglishOcr();
            await foreach (var frame in _frames.Reader.ReadAllAsync(token))
            {
                // Один кадр остаётся в памяти до следующего сравнения, включая паузы на статичном экране.
                var last = previous;
                previous = frame;
                using (last)
                {
                    if (last != null && last.Width == frame.Width && last.Height == frame.Height &&
                        IsSameFrame(last.Bytes, frame.Bytes, frame.Width, frame.Height))
                        continue;
                }
                var raw = await ocr.ReadAsync(frame.Bytes, frame.Width, frame.Height, token);
                bool sameSize = _width == frame.Width && _height == frame.Height;
                var lines = sameSize ? LineStabilizer.Stabilize(_lines, raw) : raw;
                var backgrounds = lines.Select(line =>
                    CaptionBackdrop.Sample(frame.Bytes, frame.Width, frame.Height, line.Bounds)).ToArray();
                bool unchanged = sameSize && _lines.SequenceEqual(lines);
                if (unchanged)
                {
                    for (int i = 0; i < backgrounds.Length; ++i)
                        if (_backgrounds[i].SimilarTo(backgrounds[i]))
                            backgrounds[i] = _backgrounds[i];
                    if (_backgrounds.SequenceEqual(backgrounds))
                        continue;
                }
                lock (_gate)
                {
                    _lines = lines;
                    _backgrounds = backgrounds;
                    _width = frame.Width;
                    _height = frame.Height;
                    _timestamp = frame.Timestamp;
                    Publish();
                    if (!unchanged)
                        _changes.Writer.TryWrite(true);
                }
            }
        }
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

    private async Task TranslateAsync(CancellationToken token)
    {
        if (_enginePath is null)
            return;
        try
        {
            using var model = new LocalModel(_enginePath, _quiet);
            await model.WaitAsync(token);
            await foreach (var change in _changes.Reader.ReadAllAsync(token))
            {
                while (!token.IsCancellationRequested)
                {
                    string[] batch;
                    lock (_gate)
                    {
                        batch = _lines.Select(line => line.Text).Distinct()
                            .Where(text => !_cache.ContainsKey(text)).Take(8).ToArray();
                    }
                    if (batch.Length == 0)
                        break;
                    string[] answers = await model.TranslateAsync(batch, token);
                    lock (_gate)
                    {
                        for (int i = 0; i < batch.Length; ++i)
                            _cache[batch[i]] = CheckTranslation(batch[i], answers[i]);

                        // Оставляем текущие надписи даже на густо заполненном экране.
                        if (_cache.Count > 512)
                        {
                            var current = _lines.Select(line => line.Text).ToHashSet();
                            foreach (string key in _cache.Keys.Where(k => !current.Contains(k)).ToArray())
                                _cache.Remove(key);
                        }
                        // Ответ старому кадру может пригодиться только для совпавших строк нового.
                        if (_lines.Any(l => batch.Contains(l.Text)))
                            Publish();
                    }
                }
            }
        }
        catch (Exception)
        {
            Fail("Не удалось выполнить локальный перевод. Проверьте папку engine и Visual C++ Redistributable x64.");
        }
    }

    internal static string CheckTranslation(string original, string translation)
    {
        // Не закрываем оригинал, если модель потеряла или изменила явное число.
        static IEnumerable<string> Numbers(string s) => Regex.Matches(s, @"[0-9]+").Select(m => m.Value);
        if (string.IsNullOrWhiteSpace(translation) || original == translation ||
            !translation.Any(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё') ||
            (original.Any(char.IsAsciiDigit) && !Numbers(original).SequenceEqual(Numbers(translation))))
            return "";
        return translation.Trim();
    }

    // Оба потока публикуют под одной блокировкой. Получатель ставит снимок в очередь UI.
    private void Publish()
    {
        if (_stop.IsCancellationRequested)
            return;
        bool pending = _enginePath != null && _lines.Any(l => !_cache.ContainsKey(l.Text));
        var lines = _lines.Select((l, i) =>
            new TranslatedLine(l.Text, _cache.GetValueOrDefault(l.Text, ""), l.Bounds, _backgrounds[i])).ToArray();
        _onResult(new Reading(_width, _height, lines, pending, (long)Stopwatch.GetElapsedTime(_timestamp).TotalMilliseconds));
    }

    private void Fail(string message)
    {
        if (Volatile.Read(ref _disposed) == 0)
            _onError(message);
        Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        // Ошибка создания источника может прийти до возврата из конструктора ScreenCapture.
        _capture?.Dispose();
        _stop.Cancel();
        _frames.Writer.TryComplete();
        _changes.Writer.TryComplete();
    }
}
