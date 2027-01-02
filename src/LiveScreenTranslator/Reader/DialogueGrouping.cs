namespace LiveScreenTranslator.Reader;

internal sealed record TextBlockGroup(string Text, OcrLine[] Lines, bool IsFallback = false)
{
    internal SpeakerHint Hint { get; init; }
    internal TranslationKey DialogueKey => new(Hint.Body ?? Text, Hint.Speaker, Hint.Gender);
}

internal static class DialogueGrouping
{
    internal static TextBlockGroup[] Group(IReadOnlyList<OcrLine> lines, bool recognizeSpeakers = false)
    {
        if (lines.Count == 0)
            return [];

        // Порядок обхода OCR может отличаться от порядка чтения на экране.
        var sorted = lines.OrderBy(Top).ThenBy(l => l.Bounds.X).ToArray();
        var groups = new List<TextBlockGroup>(sorted.Length);
        for (int start = 0; start < sorted.Length;)
        {
            int end = start + 1;
            string startText = sorted[start].Text;
            if (recognizeSpeakers && startText.Contains(':') && SpeakerContext.TrySplit(startText, out _, out var body))
                startText = body;
            if (end < sorted.Length && !HasNeighbour(start) && CanStart(startText))
            {
                while (end < sorted.Length && end - start < 4 && !HasNeighbour(end) &&
                       CanContinue(sorted[start], sorted[end - 1], sorted[end]))
                    end++;
            }

            var rows = sorted[start..end];
            string text = rows.Length == 1 ? rows[0].Text : string.Join(' ', rows.Select(row => row.Text.Trim()));
            groups.Add(new TextBlockGroup(text, rows));
            start = end;
        }
        return groups.ToArray();

        // Два фрагмента на одной высоте могут быть столбцами меню или метками кнопок.
        bool HasNeighbour(int i) =>
            (i > 0 && SameRow(sorted[i - 1], sorted[i])) ||
            (i + 1 < sorted.Length && SameRow(sorted[i], sorted[i + 1]));
    }

    private static int Height(OcrLine l) => l.InkHeight > 0 ? l.InkHeight : l.Bounds.Height;
    private static double Top(OcrLine l) => l.Bounds.Y + (l.Bounds.Height - Height(l)) / 2.0;

    private static bool SameRow(OcrLine upper, OcrLine lower) =>
        Top(lower) - Top(upper) < Height(upper) * .65;

    private static bool CanStart(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 3 || IsLabel(text))
            return false;
        // Отсекаем имена, названия локаций и заголовки в Title Case.
        return words.Any(word => char.IsAsciiLetterLower(word[0]) &&
            word is not ("a" or "an" or "of" or "the" or "in" or "and" or "to"));
    }

    private static bool CanContinue(OcrLine first, OcrLine previous, OcrLine next)
    {
        var a = first.Bounds;
        var b = next.Bounds;
        int height = Math.Min(Height(first), Height(next));
        bool paragraph = first.ColumnRight > 0 && first.ColumnRight == next.ColumnRight;
        double gap = Top(next) - Top(previous) - Height(previous);
        if (paragraph)
            gap = b.Y - previous.Bounds.Y - Height(previous);
        if (height <= 0 || Math.Max(Height(first), Height(next)) > height * 1.45 ||
            gap < -height * .15 || gap > height * (paragraph ? 1.45 : 1.1) || b.Width > a.Width * 1.5)
            return false;

        // Диалоги часто выровнены слева, субтитры — по центру.
        double centreDelta = a.X - b.X + (a.Width - b.Width) / 2.0;
        if (Math.Abs(a.X - b.X) > height && Math.Abs(centreDelta) > height)
            return false;

        string head = previous.Text.TrimEnd();
        string tail = next.Text.Trim();
        if (head.Length == 0 || !char.IsAsciiLetterOrDigit(head[^1]) && head[^1] != ',' &&
            !DialogueEnglish.EndsInClippedVerb(head) ||
            tail.Length == 0 || IsLabel(paragraph && tail.Length >= 16 ? tail.TrimEnd(':') : tail))
            return false;

        // Заглавная буква обычно отмечает начало следующей фразы. Исключение — местоимение I.
        return char.IsAsciiLetterLower(tail[0]) ||
            (tail[0] == 'I' && tail.Length > 1 && tail[1] is ' ' or '\'' or '’');
    }

    private static bool IsLabel(string text) =>
        text.Length == 0 || !(char.IsAsciiLetter(text[0]) || text[0] is '"' or '“' or '\'') ||
        text.AsSpan().IndexOfAny("[]{}|:/") >= 0 || GameGlossary.Lookup(text) != null;
}
