using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace LiveScreenTranslator.Reader;

// Процесс обслуживает ровно один сеанс. Никаких кадров и координат в протоколе нет.
internal sealed class LocalModel : IDisposable
{
    private readonly Process _worker;
    private readonly Task<string?> _ready;
    internal static string Location => Path.Combine(AppContext.BaseDirectory, "engine");
    internal static bool Available => File.Exists(Path.Combine(Location, "python.exe")) &&
        File.Exists(Path.Combine(Location, "model", "model.bin"));

    internal LocalModel(string location, bool quiet = false)
    {
        var info = new ProcessStartInfo(Path.Combine(location, "python.exe"))
        {
            WorkingDirectory = location,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "-I", "-B", "-u", "translate.py" }
        };
        if (quiet)
        {
            info.ArgumentList.Add("--quiet");
            info.Environment["OMP_NUM_THREADS"] = "1";
            info.Environment["OPENBLAS_NUM_THREADS"] = "1";
        }
        _worker = Process.Start(info) ?? throw new InvalidOperationException("Не удалось запустить локальную модель.");
        _worker.BeginErrorReadLine();
        _ready = _worker.StandardOutput.ReadLineAsync();
    }

    internal async Task WaitAsync(CancellationToken token)
    {
        if (await _ready.WaitAsync(TimeSpan.FromSeconds(45), token).ConfigureAwait(false) != "READY")
            throw new InvalidOperationException("Не удалось загрузить модель. Проверьте папку engine.");
    }

    // Запросы последовательные. После тайм-аута весь сеанс завершается.
    internal async Task<string[]> TranslateAsync(string[] text, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        await _worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(text).AsMemory(), limit.Token);
        var line = await _worker.StandardOutput.ReadLineAsync(limit.Token);
        if (line is null || JsonSerializer.Deserialize<string[]>(line) is not { } answers || answers.Length != text.Length)
            throw new InvalidOperationException("Не получен ответ от локальной модели.");
        return answers;
    }

    public void Dispose()
    {
        try
        {
            if (!_worker.HasExited)
                _worker.Kill();
        }
        catch (InvalidOperationException) { }
        finally { _worker.Dispose(); }
    }
}
