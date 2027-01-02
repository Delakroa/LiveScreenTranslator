namespace LiveScreenTranslator.Reader;

internal static class DialogueLayout
{
    private static readonly HashSet<string> KeepWithNext = new(StringComparer.OrdinalIgnoreCase)
    {
        "в", "во", "к", "ко", "с", "со", "на", "за", "по", "о", "об", "у", "из", "до",
        "от", "под", "над", "без", "для", "при", "через", "и", "а", "но", "не"
    };

    internal static string[] Split(string text, OcrLine[] lines)
    {
        if (lines.Length == 0) return [];
        if (lines.Length == 1) return [text];
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length <= lines.Length)
            return [.. words, .. Enumerable.Repeat("", lines.Length - words.Length)];

        var result = new string[lines.Length];
        var lengths = new int[words.Length + 1];
        for (int i = 0; i < words.Length; i++)
            lengths[i + 1] = lengths[i] + words[i].Length + 1;

        double remaining = lines.Sum(line => (double)Math.Max(1, line.Bounds.Width));
        int start = 0;
        for (int i = 0; i < lines.Length - 1; i++)
        {
            int width = Math.Max(1, lines[i].Bounds.Width);
            double target = lengths[start] + (lengths[^1] - lengths[start]) * (width / remaining);
            // Каждой следующей строке оставляем хотя бы слово. Предлог переносим вместе с ним.
            int last = words.Length - (lines.Length - i - 1);
            int end = start + 1;
            double best = double.MaxValue;
            for (int j = end; j <= last; j++)
            {
                double cost = Math.Abs(lengths[j] - target) + (KeepWithNext.Contains(words[j - 1]) ? 5 : 0);
                if (cost >= best) continue;
                best = cost;
                end = j;
            }
            result[i] = string.Join(' ', words, start, end - start);
            remaining -= width;
            start = end;
        }
        result[^1] = string.Join(' ', words, start, words.Length - start);
        return result;
    }
}
