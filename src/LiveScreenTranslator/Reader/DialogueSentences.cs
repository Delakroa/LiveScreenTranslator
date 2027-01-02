using System.Text.RegularExpressions;

namespace LiveScreenTranslator.Reader;

internal static class DialogueSentences
{
    private static readonly Regex Command = new(@"^\s*(?:press|hold|tap|release|while holding)\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Boundary = new(@"[.!?]\s+(?=[A-Z])");
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mr", "Mrs", "Ms", "Dr", "Prof", "Sr", "Jr", "Sir", "Rev", "St", "Mt", "Ft",
        "Capt", "Lt", "Col", "Gen", "Maj", "Sgt", "Pvt", "Cmdr", "No", "Vol", "Ch",
        "Co", "Inc", "Ltd", "Esq", "vs", "etc", "approx", "Dept"
    };

    internal static async Task<string[]> TranslateAsync(LocalModel model, string[] batch, CancellationToken token,
        CharacterNames? glossary = null)
    {
        // Модель иногда пропускает вопрос в середине длинной реплики. Передаём
        // предложения по отдельности, сохраняя один запрос и исходный порядок.
        var groups = batch.Select(Split).ToArray();
        var parts = groups.SelectMany(group => group).ToArray();
        if (glossary == null)
            return Assemble(groups, await model.TranslateAsync(parts, token).ConfigureAwait(false));

        var plain = parts.Select(DialogueEnglish.Normalize).ToArray();
        var names = plain.Select(glossary.Prepare).ToArray();
        var inputs = plain.Select((text, i) => names[i]?.Text ?? text).ToArray();
        var answers = await model.TranslateAsync(inputs, token).ConfigureAwait(false);
        var retry = new List<int>();
        for (int i = 0; i < answers.Length; i++)
        {
            if (names[i] is not { } name) continue;
            if (name.Restore(answers[i]) is { } restored) answers[i] = restored;
            else retry.Add(i);
        }
        if (retry.Count > 0)
        {
            var fallback = await model.TranslateAsync(retry.Select(i => plain[i]).ToArray(), token).ConfigureAwait(false);
            for (int j = 0; j < retry.Count; j++) answers[retry[j]] = fallback[j];
        }
        return Assemble(groups, answers);
    }

    internal static string[] Split(string text)
    {
        if (text.Length < 32 || text.AsSpan().IndexOfAny("[]{}") >= 0 || Command.IsMatch(text))
            return [text];

        const int limit = 6;
        var parts = new List<string>();
        int start = 0;
        foreach (Match boundary in Boundary.Matches(text))
        {
            int end = boundary.Index;
            if (end <= start || end + boundary.Length + 1 >= text.Length ||
                text[end] == '.' && IsNonTerminalDot(text, end))
                continue;
            parts.Add(text[start..(end + 1)]);
            start = end + boundary.Length;
            if (parts.Count == limit - 1) break;
        }
        parts.Add(text[start..]);
        return parts.ToArray();
    }

    private static bool IsNonTerminalDot(string text, int dot)
    {
        // Многоточие, число, инициал или сокращение вроде U.S. Army.
        if (!char.IsAsciiLetter(text[dot - 1])) return true;
        int start = dot - 1;
        while (start > 0 && char.IsAsciiLetter(text[start - 1])) start--;
        return dot - start == 1 || start > 0 && text[start - 1] == '.' ||
            Abbreviations.Contains(text[start..dot]);
    }

    internal static string[] Assemble(string[][] groups, string[] answers)
    {
        // LocalModel проверяет длину ответа. Для каждой исходной заявки нужны
        // все части, иначе оставляем возможность перевести её построчно.
        var result = new string[groups.Length];
        int next = 0;
        for (int i = 0; i < groups.Length; i++)
        {
            var source = groups[i];
            var translated = new string[source.Length];
            for (int j = 0; j < source.Length; j++)
                translated[j] = ReadingSession.CheckTranslation(source[j], answers[next++]);
            result[i] = translated.Contains("") ? "" : string.Join(' ', translated);
        }
        return result;
    }
}
