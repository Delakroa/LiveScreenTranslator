using System.Text.RegularExpressions;

namespace LiveScreenTranslator.Reader;

internal static class DialogueSentences
{
    private static readonly Regex Command = new(@"^\s*(?:press|hold|tap|release|while holding)\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Boundary = new(@"[.!?]\s+(?=[A-Z])");
    // Апостроф внутри английского слова, например didn't, не открывает цитату.
    private static readonly Regex SpeechMarker = new(
        @"[""«»‹›“”„‘\[\]{}():|\r\n—–<>]|(?:^|\s)-|(?<![A-Za-z])['’]|['’](?![A-Za-z])");
    private static readonly Regex FirstPerson = new(@"^Я (?:не )?(?<verb>[а-яё]+)(?=[ .!?…]|$)");
    private static readonly Regex Ambiguous = new(
        @"[,;]|[.!?…]\s|\b(?:и|или|но|а|да|сама?|должен|должна)\b|\b(?:один|одна)(?=[.!?…]|$)");
    private static readonly (string Male, string Female)[] Narration =
    [
        ("сделал", "сделала"), ("совершил", "совершила"), ("сказал", "сказала"), ("спросил", "спросила"),
        ("ответил", "ответила"), ("понял", "поняла"), ("подумал", "подумала"),
        ("знал", "знала"), ("хотел", "хотела"), ("мог", "могла"), ("решил", "решила"),
        ("видел", "видела"), ("увидел", "увидела"), ("слышал", "слышала"),
        ("услышал", "услышала"), ("взял", "взяла"), ("начал", "начала"),
        ("забыл", "забыла"), ("вспомнил", "вспомнила"), ("открыл", "открыла"),
        ("успел", "успела"), ("заметил", "заметила"), ("встал", "встала"),
        ("вернулся", "вернулась"), ("остановился", "остановилась"),
        ("поднялся", "поднялась"), ("обернулся", "обернулась"),
        ("пошёл", "пошла"), ("пошел", "пошла"), ("нашёл", "нашла"), ("нашел", "нашла"),
        ("пришёл", "пришла"), ("пришел", "пришла")
    ];
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "Mr", "Mrs", "Ms", "Dr", "Prof", "Sr", "Jr", "Sir", "Rev", "St", "Mt", "Ft",
        "Capt", "Lt", "Col", "Gen", "Maj", "Sgt", "Pvt", "Cmdr", "No", "Vol", "Ch",
        "Co", "Inc", "Ltd", "Esq", "vs", "etc", "approx", "Dept"
    };

    internal static Task<string[]> TranslateAsync(LocalModel model, string[] batch, CancellationToken token,
        CharacterNames? glossary = null) => TranslateAsync(model.TranslateAsync, batch, token, glossary);

    internal static Task<string[]> TranslateAsync(LocalModel model, TranslationKey[] batch, CancellationToken token,
        CharacterNames? glossary) => TranslateAsync(model.TranslateAsync, batch.Select(k => k.Text).ToArray(),
            token, glossary, batch.Select(k => k.Gender).ToArray());

    internal static async Task<string[]> TranslateAsync(Func<string[], CancellationToken, Task<string[]>> translate,
        string[] batch, CancellationToken token, CharacterNames? glossary = null, string?[]? genders = null)
    {
        // Модель иногда пропускает вопрос в середине длинной реплики.
        // Передаём предложения по отдельности, собираем в исходном порядке.
        var groups = batch.Select(Split).ToArray();
        var parts = groups.SelectMany(group => group).ToArray();
        if (glossary == null)
            return Assemble(groups, await TranslatePartsAsync(parts).ConfigureAwait(false));

        var plain = parts.Select(DialogueEnglish.Normalize).ToArray();
        var names = plain.Select(glossary.Prepare).ToArray();
        var inputs = plain.Select((text, i) => names[i]?.Text ?? text).ToArray();
        var answers = await TranslatePartsAsync(inputs).ConfigureAwait(false);
        var retry = new List<int>();
        for (int i = 0; i < answers.Length; i++)
        {
            if (names[i] is not { } name) continue;
            if (name.Restore(answers[i]) is { } restored) answers[i] = restored;
            else retry.Add(i);
        }
        if (retry.Count > 0)
        {
            var fallback = await TranslatePartsAsync(retry.Select(i => plain[i]).ToArray()).ConfigureAwait(false);
            for (int j = 0; j < retry.Count; j++) answers[retry[j]] = fallback[j];
        }
        return Assemble(groups, answers, glossary.NarratorGender, genders);

        // Восемь реплик могут дать до 48 предложений. Ограничиваем каждый
        // запрос к локальному процессу, включая повтор без подстановки имён.
        async Task<string[]> TranslatePartsAsync(string[] texts)
        {
            const int limit = 12;
            if (texts.Length <= limit)
                return await translate(texts, token).ConfigureAwait(false);

            var result = new string[texts.Length];
            for (int start = 0; start < texts.Length; start += limit)
            {
                token.ThrowIfCancellationRequested();
                var chunk = texts[start..Math.Min(start + limit, texts.Length)];
                var translated = await translate(chunk, token).ConfigureAwait(false);
                translated.CopyTo(result, start);
            }
            return result;
        }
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

    private static string AgreeWithNarrator(string source, string answer, string gender)
    {
        if (!source.StartsWith("I ", StringComparison.Ordinal) || source.Length <= 2 ||
            !char.IsAsciiLetterLower(source[2]) || Ambiguous.IsMatch(answer))
            return answer;
        var verb = FirstPerson.Match(answer).Groups["verb"];
        if (!verb.Success) return answer;
        foreach (var (male, female) in Narration)
        {
            if (verb.Value != (gender == "m" ? female : male)) continue;
            return answer[..verb.Index] + (gender == "m" ? male : female) + answer[(verb.Index + verb.Length)..];
        }
        return answer;
    }

    internal static string[] Assemble(string[][] groups, string[] answers, string? narratorGender = null,
        string?[]? genders = null)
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
            // После разбиения фраза внутри кавычек может выглядеть как отдельное «I …».
            // Пропускаем всю реплику, если хотя бы в одной её части есть признаки чужой речи.
            // Неизвестный говорящий с подписью не наследует род рассказчика.
            string? gender = genders == null ? narratorGender : genders[i];
            if (gender is "m" or "f" &&
                !source.Any(s => SpeechMarker.IsMatch(s)) && !translated.Any(s => SpeechMarker.IsMatch(s)))
                for (int j = 0; j < source.Length; j++)
                    translated[j] = AgreeWithNarrator(source[j], translated[j], gender);
            result[i] = translated.Contains("") ? "" : string.Join(' ', translated);
        }
        return result;
    }
}
