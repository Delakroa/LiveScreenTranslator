namespace LiveScreenTranslator.Reader;

// Привязка высоты к надписи живёт только в пределах одного источника и одного разрешения.
internal sealed class TextHeightTracker
{
    private record Anchor(string Key, int Width, int Height, int X, int Y, int Misses);
    private List<Anchor> _anchors = [];
    private readonly ParagraphTracker _paragraphs = new();
    internal bool NeedsConfirmation => _paragraphs.NeedsConfirmation;

    internal IReadOnlyList<OcrLine> Track(IReadOnlyList<OcrLine> current, bool reset)
    {
        if (reset) _anchors.Clear();
        current = _paragraphs.Track(current, reset);
        var next = new List<Anchor>(current.Count);
        var result = new OcrLine[current.Count];
        var used = new bool[_anchors.Count];
        for (int i = 0; i < current.Count; i++)
        {
            var line = current[i];
            if (line.ColumnRight > 0)
            {
                result[i] = line;
                continue;
            }
            var b = line.Bounds;
            string key = string.Concat(line.Text.Where(char.IsAsciiLetter));
            int height = line.InkHeight > 0 ? line.InkHeight : b.Height;
            int best = -1, distance = int.MaxValue;
            for (int j = 0; j < _anchors.Count; j++)
            {
                var old = _anchors[j];
                if (used[j] || Math.Abs(b.Width - old.Width) > Math.Max(5, old.Width / 8))
                    continue;
                int d = Math.Abs(b.X - old.X) + Math.Abs(b.Y - old.Y);
                bool sameText = string.Equals(old.Key, key, StringComparison.OrdinalIgnoreCase);
                // Даже краткая ошибка OCR не должна изменять кегль в прежней позиции.
                if (!sameText && (d > old.Height / 2 || Math.Abs(height - old.Height) > old.Height / 4))
                    continue;
                int score = d + old.Misses * old.Height + (sameText ? 0 : old.Height * 4);
                if (d <= 6 * old.Height && score < distance)
                    (best, distance) = (j, score);
            }
            int width = b.Width;
            if (best >= 0)
            {
                used[best] = true;
                height = _anchors[best].Height;
                width = _anchors[best].Width;
            }
            next.Add(new Anchor(key, width, height, b.X, b.Y, 0));
            result[i] = line with { InkHeight = height };
        }
        // На один пропущенный замер запоминаем только размер. Старый текст на экран не возвращается.
        for (int j = 0; j < _anchors.Count; j++)
            if (!used[j] && _anchors[j].Misses == 0)
                next.Add(_anchors[j] with { Misses = 1 });
        _anchors = next;
        return result;
    }
}
