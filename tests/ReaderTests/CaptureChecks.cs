using System.Runtime.InteropServices;
using LiveScreenTranslator.Capture;
using Windows.Graphics;

namespace ReaderTests;

internal static class CaptureChecks
{
    private const int Removed = unchecked((int)0x887A0005);
    private const int Reset = unchecked((int)0x887A0007);
    private static readonly SizeInt32 Ready = new() { Width = 1280, Height = 720 };

    internal static async Task RunAsync()
    {
        await CheckSizesAsync();
        await CheckRecoveryAsync();
        await CheckCancellationAsync();
        Console.WriteLine("OK capture size, pause, recovery budget, access denial and cancellation");
    }

    private static async Task CheckSizesAsync()
    {
        using var stop = new CancellationTokenSource();
        // Свёрнутое окно, неполный размер, первый сеанс и восстановление с другим размером.
        SizeInt32[] sizes = [default, new() { Width = 1280 }, new() { Height = 720 }, Ready,
            default, new() { Width = 800, Height = 600 }];
        int index = 0, waits = 0;
        var frames = new List<(int, int)>();
        await ScreenCapture.RunAsync(() => sizes[index++], size =>
        {
            frames.Add((size.Width, size.Height));
            if (index == sizes.Length) stop.Cancel();
            return Task.CompletedTask;
        }, (delay, _) =>
        {
            Check(delay > 0, "busy loop on empty size");
            waits++;
            return Task.CompletedTask;
        }, stop.Token);
        Check(frames.SequenceEqual([(1280, 720), (800, 600)]) && waits == sizes.Length - 1,
            "capture only at a positive size and resume with the new size");
    }

    private static async Task CheckRecoveryAsync()
    {
        var delays = new List<int>();
        Task Pause(int ms, CancellationToken token)
        {
            delays.Add(ms);
            return Task.CompletedTask;
        }

        int attempts = 0;
        try
        {
            await ScreenCapture.RunAsync(() => Ready, _ => ++attempts switch
            {
                1 => Task.FromException(new COMException("removed", Removed)),
                2 => Task.CompletedTask, // Возврат после сворачивания не обнуляет счётчик.
                3 => throw new COMException("reset", Reset),
                4 => throw new COMException("removed", Removed),
                _ => throw new InvalidOperationException("unbounded device recovery")
            }, Pause, default);
            throw new InvalidOperationException("device failure not reported");
        }
        catch (COMException ex) when (ex.HResult == Removed)
        {
            Check(attempts == 4 && delays.Count == 3 && delays[0] > 0 && delays[2] > delays[0],
                "two recoveries per source, with backoff");
        }

        delays.Clear();
        try
        {
            await ScreenCapture.RunAsync(() => Ready, _ => throw new UnauthorizedAccessException(), Pause, default);
            throw new InvalidOperationException("access denial not reported");
        }
        catch (UnauthorizedAccessException)
        {
            Check(delays.Count == 0, "access denial must not restart capture");
        }
    }

    private static async Task CheckCancellationAsync()
    {
        foreach (bool recovering in new[] { false, true })
        {
            using var stop = new CancellationTokenSource();
            int reads = 0;
            var task = ScreenCapture.RunAsync(() =>
            {
                reads++;
                return recovering ? Ready : default;
            }, _ => throw new COMException("reset", Reset),
                (_, token) => Task.Delay(Timeout.Infinite, token), stop.Token);
            stop.Cancel();
            try { await task.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            Check(reads == 1, "stop while waiting for size or recovery");
        }
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException($"Capture: {reason}");
    }
}
