namespace LiveScreenTranslator.Reader;

internal static class LineStabilizer
{
    internal static IReadOnlyList<OcrLine> Stabilize(
        IReadOnlyList<OcrLine> previous, IReadOnlyList<OcrLine> current)
    {
        if (previous.Count == 0 || current.Count == 0 || previous.SequenceEqual(current))
            return current;

        // Цифры, регистр и пунктуация могут меняться у одного счётчика.
        // Ключ нужен только для сравнения геометрии. Текст всегда берём из текущего кадра.
        static string Key(string text) => string.Concat(text.Where(char.IsAsciiLetter));
        var anchors = Enumerable.Range(0, previous.Count)
            .ToLookup(i => Key(previous[i].Text), StringComparer.OrdinalIgnoreCase);
        var matches = new List<(int Distance, int Old, int New)>();
        for (int i = 0; i < current.Count; i++)
        {
            var box = current[i].Bounds;
            foreach (int j in anchors[Key(current[i].Text)])
            {
                var anchor = previous[j].Bounds;
                int tolerance = Tolerance(anchor.Height);
                int dw = Math.Abs(box.Width - anchor.Width);
                int dh = Math.Abs(box.Height - anchor.Height);
                if (dh > tolerance || dw > 2 * tolerance)
                    continue;

                int dx = Math.Abs(box.X - anchor.X);
                int dy = Math.Abs(box.Y - anchor.Y);
                if (dx <= 4 * anchor.Height && dy <= 4 * anchor.Height)
                    matches.Add((dx + dy + dw + dh, j, i));
            }
        }

        // Сначала ближайшие пары. Две одинаковые надписи не должны занять одно место,
        // даже если OCR вернул их в обратном порядке.
        matches.Sort();
        var usedOld = new bool[previous.Count];
        var usedNew = new bool[current.Count];
        var result = current.ToArray();
        foreach (var (_, j, i) in matches)
        {
            if (usedOld[j] || usedNew[i])
                continue;
            usedOld[j] = usedNew[i] = true;

            var anchor = previous[j].Bounds;
            var box = current[i].Bounds;
            int tolerance = Tolerance(anchor.Height);
            // Сравниваем с последней закреплённой рамкой без усреднения и дрейфа.
            if (Math.Abs(box.X - anchor.X) <= tolerance && Math.Abs(box.Y - anchor.Y) <= tolerance)
                box = anchor;
            else
                box.Height = anchor.Height;
            if (box != current[i].Bounds)
                result[i] = current[i] with { Bounds = box };
        }
        return result;
    }

    private static int Tolerance(int height) => Math.Clamp((height + 4) / 5, 2, 6);
}
