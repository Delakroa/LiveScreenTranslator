using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;

namespace LiveScreenTranslator.Capture;

// Единственный буфер кадра переходит от захвата к получателю. При замене в очереди
// или остановке сеанса возвращаем его в пул с очисткой.
internal sealed class CapturedFrame(int width, int height) : IDisposable
{
    private byte[]? _bytes = ArrayPool<byte>.Shared.Rent(checked(width * height * 4));
    internal byte[] Bytes => _bytes ?? throw new ObjectDisposedException(nameof(CapturedFrame));
    internal int Width { get; } = width;
    internal int Height { get; } = height;
    internal long Timestamp { get; } = Stopwatch.GetTimestamp();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _bytes, null) is { } bytes)
            ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
    }
}

internal sealed class ScreenCapture : IDisposable
{
    private const DirectXPixelFormat Format = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    private const int FrameCount = 2;
    private const int DeviceRemoved = unchecked((int)0x887A0005);
    private const int DeviceReset = unchecked((int)0x887A0007);
    private readonly CancellationTokenSource _stop = new();
    private readonly TimeSpan _interval;
    private readonly nint _window;
    private readonly Action<CapturedFrame> _onFrame;
    private readonly Action<string> _onError;
    private readonly Action? _onPaused;
    private bool _paused;
    private int _stopped;

    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    private bool Minimized => _window != 0 && IsIconic(_window);
    private static bool HasSize(SizeInt32 size) => size.Width > 0 && size.Height > 0;

    // Буфер BGRA принадлежит захвату и действителен только до возврата из onFrame.
    internal ScreenCapture(nint target, bool isMonitor,
        Action<byte[], int, int, int> onFrame, Action<string> onError, int intervalMs = 50)
        : this(target, isMonitor, frame =>
        {
            using (frame)
                onFrame(frame.Bytes, frame.Width, frame.Height, frame.Width * 4);
        }, onError, intervalMs) { }

    // В этом варианте получатель освобождает кадр после обработки.
    // Сигнал паузы приходит один раз между кадрами. Следующий кадр уже из нового пула.
    internal ScreenCapture(nint target, bool isMonitor,
        Action<CapturedFrame> onFrame, Action<string> onError, int intervalMs, Action? onPaused = null)
    {
        _interval = TimeSpan.FromMilliseconds(intervalMs);
        _window = isMonitor ? 0 : target;
        _onFrame = onFrame;
        _onError = onError;
        _onPaused = onPaused;

        try
        {
            if (!GraphicsCaptureSession.IsSupported())
            {
                _ = Task.Run(() => Stop("На этом компьютере недоступен захват экрана Windows."));
                return;
            }

            // Сразу связываем сеанс с выбранным окном, пока его HWND ещё актуален.
            var item = CaptureInterop.CreateItem(target, isMonitor);
            var token = _stop.Token;
            item.Closed += OnClosed;
            _ = Task.Run(() => CaptureAsync(item, token));
        }
        catch (UnauthorizedAccessException)
        {
            _ = Task.Run(() => Stop("Windows запретила захват выбранного источника."));
        }
        catch (Exception)
        {
            _ = Task.Run(() => Stop("Источник недоступен. Выберите окно или монитор заново."));
        }
    }

    private async Task CaptureAsync(GraphicsCaptureItem item, CancellationToken token)
    {
        try
        {
            // При восстановлении меняется устройство, но никогда не создаётся новый источник по HWND.
            await RunAsync(() => Minimized ? default : item.Size,
                size => CaptureWithDeviceAsync(item, size, token), PauseAsync, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (UnauthorizedAccessException)
        {
            Stop("Windows запретила захват выбранного источника.");
        }
        catch (Exception ex) when (ex.HResult is DeviceRemoved or DeviceReset)
        {
            Stop("Не удалось восстановить захват после сброса видеоустройства. Запустите захват снова.");
        }
        catch (Exception)
        {
            Stop("Не удалось получить кадр. Проверьте источник и запустите захват снова.");
        }
        finally
        {
            try { item.Closed -= OnClosed; }
            catch (ObjectDisposedException) { }
        }
    }

    internal static async Task RunAsync(Func<SizeInt32> getSize, Func<SizeInt32, Task> capture,
        Func<int, CancellationToken, Task> pause, CancellationToken token)
    {
        int recoveries = 0;
        while (!token.IsCancellationRequested)
        {
            int delay = 400;
            try
            {
                var size = getSize();
                if (HasSize(size) && !token.IsCancellationRequested)
                    await capture(size);
            }
            catch (Exception ex) when (recoveries < 2 && ex.HResult is DeviceRemoved or DeviceReset)
            {
                // Лимит общий для всего захвата. Сворачивание и успешные кадры его не сбрасывают.
                delay = 500 * ++recoveries;
            }
            if (!token.IsCancellationRequested)
                await pause(delay, token);
        }
    }

    private Task PauseAsync(int delay, CancellationToken token)
    {
        if (!_paused && Volatile.Read(ref _stopped) == 0)
        {
            _paused = true;
            _onPaused?.Invoke();
        }
        return Task.Delay(delay, token);
    }

    private async Task CaptureWithDeviceAsync(GraphicsCaptureItem item, SizeInt32 size, CancellationToken token)
    {
        using var device = CaptureInterop.CreateDevice();
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, Format, FrameCount, size);
        using var session = pool.CreateCaptureSession(item);
        session.IsCursorCaptureEnabled = false;
        token.ThrowIfCancellationRequested();
        session.StartCapture();

        // При сворачивании освобождаем сеанс, пул и устройство до ожидания нового размера.
        using var timer = new PeriodicTimer(_interval);
        while (await timer.WaitForNextTickAsync(token))
        {
            if (Minimized) return;
            using (var first = pool.TryGetNextFrame())
            {
                if (first is null)
                {
                    if (!HasSize(item.Size)) return;
                    continue;
                }

                using var second = pool.TryGetNextFrame();
                var latest = second ?? first;
                var content = latest.ContentSize;
                if (!HasSize(content)) return;

                if (content.Width == size.Width && content.Height == size.Height)
                {
                    using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(latest.Surface);
                    if (token.IsCancellationRequested || Minimized) return;
                    Deliver(bitmap);
                    continue;
                }

                size = content;
            }

            // Сначала возвращаем обе поверхности, затем заменяем пул под новый размер.
            pool.Recreate(device, Format, FrameCount, size);
        }
    }

    private void Deliver(SoftwareBitmap bitmap)
    {
        CapturedFrame? frame = new(bitmap.PixelWidth, bitmap.PixelHeight);
        try
        {
            bitmap.CopyToBuffer(frame.Bytes.AsBuffer(0, checked(frame.Width * frame.Height * 4)));
            if (Volatile.Read(ref _stopped) != 0) return;
            _paused = false;
            _onFrame(frame);
            frame = null;
        }
        finally
        {
            frame?.Dispose();
        }
    }

    private void OnClosed(GraphicsCaptureItem sender, object args) =>
        Stop("Окно закрыто или монитор отключён. Выберите источник заново.");

    private void Stop(string? error = null)
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
            return;

        // Не выполняем продолжение захвата и освобождение D3D внутри Closed или потока UI.
        _ = CancelAsync();
        if (error is not null)
            _onError(error);
    }

    private async Task CancelAsync()
    {
        using (_stop)
            await _stop.CancelAsync().ConfigureAwait(false);
    }

    public void Dispose() => Stop();
}
