namespace LiveScreenTranslator.Reader;

// Отступ первой строки бывает шире буквы. OCR может разбить такой абзац
// на независимые фразы. Выравниваем только их отображение после перевода.
internal static class DialogueBounds
{
    internal static TranslatedLine[] Align(TranslatedLine[] lines, TranslatedLine[] previous)
    {
        if (lines.Length == 0) return lines;
        if (lines.Length == 1)
        {
            // При пропуске соседней строки сохраняем разметку только у оставшейся.
            var only = lines[0];
            if (only.ColumnRight == 0 && previous.FirstOrDefault(l => l.ColumnRight > 0 &&
                l.Bounds == only.Bounds && l.Original == only.Original) is { } anchor)
                return [only with { InkHeight = anchor.InkHeight, ColumnRight = anchor.ColumnRight }];
            return lines;
        }

        if (lines.All(l => l.ColumnRight > 0)) return lines;
        var order = Enumerable.Range(0, lines.Length).OrderBy(i => lines[i].Bounds.Y).ToArray();
        TranslatedLine[]? aligned = null;
        for (int n = 1; n < order.Length; n++)
        {
            int i = order[n - 1], j = order[n];
            var first = lines[i];
            var next = lines[j];
            if (first.ColumnRight > 0 && next.ColumnRight > 0) continue;
            var a = first.Bounds;
            var b = next.Bounds;
            int h = first.InkHeight, indent = a.X - b.X, gap = b.Y - a.Y;
            if (h < 8 || next.InkHeight < .7 * h || next.InkHeight > 1.4 * h ||
                gap < Math.Max(a.Height, h) || gap > 2.5 * h || indent < h / 2 || indent > 2 * h ||
                a.Width < 9 * h || b.X + b.Width > a.X + a.Width ||
                !Prose(first.Original, true) || !Prose(next.Original, false)) continue;

            // Если на высоте любой из строк есть сосед, это могут быть две
            // колонки меню, сочетание клавиш или подпись с числом.
            if (n >= 2 && lines[order[n - 2]].Bounds.Y + h * .7 > a.Y ||
                n + 1 < order.Length && lines[order[n + 1]].Bounds.Y < b.Y + h * .7) continue;

            int right = Math.Max(a.X + a.Width, first.ColumnRight);
            if (next.ColumnRight > 0) h = next.InkHeight;
            aligned ??= lines.ToArray();
            if (first.ColumnRight == 0) aligned[i] = first with { InkHeight = h, ColumnRight = right };
            if (next.ColumnRight == 0) aligned[j] = next with { InkHeight = h, ColumnRight = right };
            n++;
        }
        return aligned ?? lines;
    }

    private static bool Prose(string text, bool first)
    {
        if (text.AsSpan().IndexOfAny("[]{}|%") >= 0 || text.Any(char.IsAsciiDigit) ||
            GameGlossary.Lookup(text) != null) return false;
        if (!first) return text.Length >= 2 && text.Any(char.IsAsciiLetterLower);
        return text.Length >= 20 && text.Count(c => c == ' ') >= 3 &&
            text.Split(' ').Any(word => word.Length >= 3 && char.IsAsciiLetterLower(word[0]));
    }
}
