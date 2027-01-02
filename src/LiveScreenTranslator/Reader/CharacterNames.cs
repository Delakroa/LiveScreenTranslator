using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiveScreenTranslator.Reader;

// Необязательный словарь для несклоняемых имён в выбранном окне.
// Модели проще согласовать глагол со знакомым именем того же рода.
internal sealed class CharacterNames
{
    private sealed record Entry(string Process, string English, string Russian, string Gender, bool Narrator = false);
    private readonly Entry[] _entries;
    private readonly Entry? _narrator;
    internal static readonly CharacterNames Empty = new([]);
    internal string? NarratorGender => _narrator?.Gender;

    private CharacterNames(Entry[] entries)
    {
        // Имя рассказчика может склоняться. Учитываем его в подписи, но не как псевдоним в тексте.
        _entries = entries.Where(e => !e.Narrator).Take(64).ToArray();
        if (entries.Where(e => e.Narrator).Take(2).ToArray() is [var narrator])
            _narrator = narrator;
    }

    internal (string? Gender, string? Russian) Speaker(string name)
    {
        Entry? match = string.Equals(_narrator?.English, name, StringComparison.OrdinalIgnoreCase) ? _narrator : null;
        foreach (var e in _entries)
        {
            if (!string.Equals(e.English, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (match != null && (match.Gender != e.Gender || match.Russian != e.Russian)) return default;
            match = e;
        }
        return (match?.Gender, match?.Russian);
    }

    internal static CharacterNames Load(Source source)
    {
        if (source.IsMonitor || !source.IsAlive) return Empty;
        try
        {
            var file = new FileInfo(Path.Combine(AppContext.BaseDirectory, "names.json"));
            if (!file.Exists || file.Length > 65536) return Empty;
            using var process = Process.GetProcessById((int)source.ProcessId);
            return Parse(File.ReadAllText(file.FullName), process.ProcessName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return Empty;
        }
    }

    internal static CharacterNames Parse(string json, string process)
    {
        try
        {
            var entries = JsonSerializer.Deserialize<Entry?[]>(json) ?? [];
            return new CharacterNames(entries.OfType<Entry>().Where(e =>
                string.Equals(e.Process, process, StringComparison.OrdinalIgnoreCase) &&
                e.English is { Length: >= 2 and <= 32 } && char.IsAsciiLetterUpper(e.English[0]) &&
                e.English.All(char.IsAsciiLetter) && e.Russian is { Length: >= 2 and <= 32 } &&
                e.Russian.All(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё') &&
                e.Gender is "f" or "m").ToArray());
        }
        catch (JsonException) { return Empty; }
    }

    internal sealed record Request(string Text, string Russian, string Alias, int Count)
    {
        internal string? Restore(string answer)
        {
            var match = new Regex($@"\b{Alias}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Count(answer) != Count) return null;
            return match.Replace(answer, Russian);
        }
    }

    internal Request? Prepare(string text)
    {
        if (_entries.Length == 0 || text.AsSpan().IndexOfAny("[]{}|%") >= 0) return null;
        Request? result = null;
        foreach (var e in _entries)
        {
            if (!text.Contains(e.English, StringComparison.Ordinal)) continue;
            var word = new Regex($@"\b{e.English}\b");
            int count = word.Count(text);
            if (count == 0) continue;
            // При двух разных именах или совпадении с подсказкой оставляем исходный запрос.
            var (alias, russian) = e.Gender == "f" ? ("Molly", "Молли") : ("Harry", "Гарри");
            if (result != null || text.Contains(alias, StringComparison.OrdinalIgnoreCase) ||
                text.Contains(russian, StringComparison.OrdinalIgnoreCase)) return null;
            result = new Request(word.Replace(text, alias), e.Russian, russian, count);
        }
        return result;
    }
}
