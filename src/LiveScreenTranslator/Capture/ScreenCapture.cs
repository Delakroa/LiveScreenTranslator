using System.Buffers;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;

namespace LiveScreenTranslator.Capture;

internal sealed class ScreenCapture : IDisposable
{
    private const DirectXPixelFormat Format = DirectXPixelFormat.B8G8R8A8UIntNormalized;
    private const int FrameCount = 2;
    private readonly PeriodicTimer _timer;
    private readonly Action<byte[], int, int, int> _onFrame;
    private readonly Action<string> _onError;
    private int _stopped;

    // Буфер BGRA принадлежит захвату и действителен только до возврата из onFrame.
    internal ScreenCapture(nint target, bool isMonitor,
        Action<byte[], int, int, int> onFrame, Action<string> onError, int intervalMs = 50)
    {
        _timer = new PeriodicTimer(TimeSpan.FromMilliseconds(intervalMs));
        _onFrame = onFrame;
        _onError = onError;

        try
        {
            if (!GraphicsCaptureSession.IsSupported())
            {
                _ = Task.Run(() => Stop("На этом компьютере недоступен захват экрана Windows."));
                return;
            }

            // Сразу связываем сеанс с выбранным окном, пока его HWND ещё актуален.
            var item = CaptureInterop.CreateItem(target, isMonitor);
            item.Closed += OnClosed;
            _ = Task.Run(() => CaptureAsync(item));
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

    private async Task CaptureAsync(GraphicsCaptureItem item)
    {
        try
        {
            if (Volatile.Read(ref _stopped) != 0)
                return;

            using var device = CaptureInterop.CreateDevice();
            var size = item.Size;
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, Format, FrameCount, size);
            using var session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            session.StartCapture();

            // Один потребитель, пропущенные тики не образуют очередь работы на CPU.
            while (await _timer.WaitForNextTickAsync())
            {
                using (var first = pool.TryGetNextFrame())
                {
                    if (first is null)
                        continue;

                    using var second = pool.TryGetNextFrame();
                    var latest = second ?? first;
                    var content = latest.ContentSize;
                    if (content.Width <= 0 || content.Height <= 0)
                        continue;

                    if (content.Width == size.Width && content.Height == size.Height)
                    {
                        using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(latest.Surface);
                        Deliver(bitmap);
                        continue;
                    }

                    size = content;
                }

                // Сначала возвращаем обе поверхности, затем заменяем пул под новый размер.
                pool.Recreate(device, Format, FrameCount, size);
            }
        }
        catch (UnauthorizedAccessException)
        {
            Stop("Windows запретила захват выбранного источника.");
        }
        catch (Exception)
        {
            Stop("Не удалось получить кадр. Проверьте источник и запустите захват снова.");
        }
        finally
        {
            item.Closed -= OnClosed;
        }
    }

    private void Deliver(SoftwareBitmap bitmap)
    {
        int stride = checked(bitmap.PixelWidth * 4);
        int length = checked(stride * bitmap.PixelHeight);
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            bitmap.CopyToBuffer(buffer.AsBuffer(0, length));
            if (Volatile.Read(ref _stopped) == 0)
                _onFrame(buffer, bitmap.PixelWidth, bitmap.PixelHeight, stride);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    private void OnClosed(GraphicsCaptureItem sender, object args) =>
        Stop("Окно закрыто или монитор отключён. Выберите источник заново.");

    private void Stop(string? error = null)
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
            return;

        // Освобождением D3D и сеанса занимается цикл после последнего чтения поверхности.
        _timer.Dispose();
        if (error is not null)
            _onError(error);
    }

    public void Dispose() => Stop();
}
