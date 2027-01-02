namespace LiveScreenTranslator.Reader;

// Абзац определяется по геометрии, независимо от того, какие строки переведутся вместе.
internal sealed class ParagraphTracker
{
    private sealed record Slot(OcrLine Line, string? Pending);
    private List<Slot> _slots = [];
    internal bool NeedsConfirmation => _slots.Any(s => s.Pending != null);

    internal IReadOnlyList<OcrLine> Track(IReadOnlyList<OcrLine> lines, bool reset)
    {
        if (reset) _slots.Clear();
        var result = lines.ToArray();
        // Распознавание иногда принимает конец предложения и мерцающий указатель
        // за непарную скобку с отдельной буквой. Без подтверждения не исправляем её.
        for (int i = 0; i < result.Length; i++)
        {
            var line = result[i];
            if (line.Text.Length < 5 || !line.Text.EndsWith("] V", StringComparison.Ordinal)) continue;
            if (Find(line, Height(line)) is not { Line: var old } ||
                !old.Text.EndsWith('.') || Math.Abs(line.Bounds.Width - old.Bounds.Width) > 1.5 * old.InkHeight ||
                !line.Text.AsSpan(0, line.Text.Length - 3).SequenceEqual(old.Text.AsSpan(0, old.Text.Length - 1)))
                continue;
            result[i] = line with { Text = old.Text };
        }
        lines = result;
        var next = new List<Slot>();
        var indices = Enumerable.Range(0, lines.Count)
            .Where(i => IsText(lines[i])).OrderBy(i => lines[i].Bounds.Y).ToArray();
        var used = new bool[lines.Count];
        foreach (int i in indices)
        {
            if (used[i]) continue;
            var rows = new List<int> { i };
            foreach (int j in indices)
            {
                if (used[j] || j == i) continue;
                var previous = lines[rows[^1]];
                var candidate = lines[j];
                int gap = candidate.Bounds.Y - previous.Bounds.Y;
                if (gap > 3 * Height(previous)) break;
                int h = Math.Max(Height(lines[i]), Height(candidate));
                if (gap < .85 * h || gap > 2.45 * h ||
                    Math.Min(Height(lines[i]), Height(candidate)) < .68 * h ||
                    Math.Abs(lines[i].Bounds.X - candidate.Bounds.X) > h)
                    continue;
                rows.Add(j);
            }
            if (rows.Count < 2 || !rows.Any(j => lines[j].Text.Length >= 20 &&
                    lines[j].Text.Contains(' ') && lines[j].Bounds.Width >= 7 * Height(lines[j]))) continue;

            int height = rows.Select(j => Height(lines[j])).Order().ElementAt((rows.Count - 1) / 2);
            var matches = rows.Select(j => Find(lines[j], height)).ToArray();
            var prior = matches.FirstOrDefault(m => m != null)?.Line;
            if (prior != null) height = prior.InkHeight;
            int right = 0;
            int start = next.Count;
            for (int n = 0; n < rows.Count; n++)
            {
                int index = rows[n];
                used[index] = true;
                var line = lines[index];
                var box = line.Bounds;
                string text = line.Text;
                // Мигающий треугольник продолжения после точки иногда читается как отдельная V.
                // Последней строкой абзаца часто оказывается одно короткое слово.
                bool last = n == rows.Count - 1;
                if (last) text = RemoveMarker(text);
                string? pending = null;
                if (matches[n] is Slot slot)
                {
                    var old = slot.Line;
                    var anchor = old.Bounds;
                    // При допечатывании строки её ширина меняется, высота и начало остаются.
                    box.Y = anchor.Y;
                    if (Math.Abs(box.X - anchor.X) <= Math.Max(3, height / 6))
                        box.X = anchor.X;
                    if (last && text.EndsWith(':') && old.Text.EndsWith('.') &&
                        text.AsSpan(0, text.Length - 1).SequenceEqual(old.Text.AsSpan(0, old.Text.Length - 1)))
                        text = old.Text;
                    if (text != old.Text && Math.Abs(box.Width - anchor.Width) <= height * 1.5 &&
                        !ChangedLabel(old.Text, text) &&
                        IsMinorChange(old.Text, text) && slot.Pending != text)
                    {
                        pending = text;
                        text = old.Text;
                    }
                    if (text == old.Text && Math.Abs(box.Width - anchor.Width) <= height * 1.5)
                        box = anchor;
                }
                right = Math.Max(right, box.X + box.Width);
                result[index] = new OcrLine(text, box, height);
                next.Add(new Slot(result[index], pending));
            }
            // Считаем ширину по закреплённым рамкам. Мигающая метка в конце
            // самой длинной строки не должна растягивать буквы во всём абзаце.
            if (prior != null && right < prior.ColumnRight && prior.ColumnRight - right <= height)
                right = prior.ColumnRight;
            for (int n = 0; n < rows.Count; n++)
            {
                var line = result[rows[n]] with { ColumnRight = right };
                result[rows[n]] = line;
                next[start + n] = next[start + n] with { Line = line };
            }
        }
        _slots = next;
        return result;
    }

    // Даже одна новая буква в подписи может означать смену говорящего.
    private static bool ChangedLabel(string a, string b)
    {
        int i = a.IndexOf(':'), j = b.IndexOf(':');
        return (i is >= 2 and <= 40 || j is >= 2 and <= 40) &&
            (i != j || !a.AsSpan(0, i).SequenceEqual(b.AsSpan(0, j)));
    }

    private static string RemoveMarker(string text)
    {
        if (text.Length >= 4 && text[^1] is '▼' or '▽' && text[^2] is '.' or '!' or '?' or '…' &&
            char.IsAsciiLetter(text[^3]))
            return text[..^1];
        if (text.Length < 5 || text[^2] != ' ' || text[^1] is not ('V' or 'v' or '▽' or '▼'))
            return text;
        var ending = text.AsSpan(0, text.Length - 2).TrimEnd("\"”’'".AsSpan());
        if (ending.Length < 3 || !char.IsAsciiLetter(ending[^2]) && ending[^2] is not ('.' or '!' or '?')) return text;
        if (ending[^1] is '.' or '!' or '?' or '…') return text[..^2];
        if (text.Length >= 16 && text[^3] == ':') return text[..^3] + ".";
        return text;
    }

    private Slot? Find(OcrLine line, int height) => _slots.FirstOrDefault(s =>
        Math.Abs(s.Line.Bounds.Y - line.Bounds.Y) <= Math.Clamp(height / 5, 2, 10) &&
        Math.Abs(s.Line.Bounds.X - line.Bounds.X) <= height &&
        Math.Abs(s.Line.InkHeight - height) <= s.Line.InkHeight * .33);

    private static int Height(OcrLine line) => line.InkHeight > 0 ? line.InkHeight : line.Bounds.Height;
    private static bool IsText(OcrLine line) => Height(line) >= 8 && line.Text.Length >= 2 &&
        line.Text.AsSpan().IndexOfAny("[]{}|") < 0 &&
        GameGlossary.Lookup(line.Text) == null;

    // Подтверждаем небольшую правку на следующем кадре. Новые строки, заметные изменения
    // и числа показываем сразу. Исчезнувшая строка никогда не переносится в новый кадр.
    private static bool IsMinorChange(string a, string b)
    {
        int size = Math.Min(a.Length, b.Length);
        if (size < 16 || size > 256 || Math.Abs(a.Length - b.Length) > 3 ||
            a.Any(char.IsAsciiDigit) || b.Any(char.IsAsciiDigit) ||
            a.Contains('%') || b.Contains('%')) return false;
        int prefix = 0, suffix = 0;
        while (prefix < size && a[prefix] == b[prefix]) prefix++;
        while (suffix < size - prefix && a[^(suffix + 1)] == b[^(suffix + 1)]) suffix++;
        int changes = Math.Max(2, size / 10);
        if (Math.Max(a.Length, b.Length) - prefix - suffix <= changes) return true;
        // На движущемся фоне несколько разных букв могут исказиться в одном замере.
        // Сравниваем только изменившуюся часть, без сохранения дополнительных копий текста.
        var left = a.AsSpan(prefix, a.Length - prefix - suffix);
        var right = b.AsSpan(prefix, b.Length - prefix - suffix);
        Span<int> costs = stackalloc int[right.Length + 1];
        for (int j = 0; j <= right.Length; j++) costs[j] = j;
        for (int i = 1; i <= left.Length; i++)
        {
            int diagonal = costs[0];
            int best = costs[0] = i;
            for (int j = 1; j <= right.Length; j++)
            {
                int next = costs[j];
                costs[j] = Math.Min(1 + Math.Min(next, costs[j - 1]),
                    diagonal + (left[i - 1] == right[j - 1] ? 0 : 1));
                best = Math.Min(best, costs[j]);
                diagonal = next;
            }
            if (best > changes) return false;
        }
        return costs[^1] <= changes;
    }
}
