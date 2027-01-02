namespace LiveScreenTranslator.Reader;

// Пока игра печатает последнее предложение, не переводим заново каждую его часть.
// Ожидание ограничено даже при остановке захвата на неподвижном кадре.
internal sealed record DialogueTail(string Text, long Until)
{
    internal static DialogueTail? Observe(TextBlockGroup[] groups, DialogueTail? previous, long now, bool quiet)
    {
        if (groups.Length == 0) return null;
        var group = groups[^1];
        var last = group.Lines[^1];
        if (last.ColumnRight <= 0 || group.Text.Length == 0 ||
            group.Text.AsSpan().IndexOfAny("[]{}|%") >= 0 || group.Text.Any(char.IsAsciiDigit))
            return null;
        var end = group.Text.AsSpan().TrimEnd("\"”’'".AsSpan());
        if (end.IsEmpty || end[^1] is '.' or '!' or '?' or '…' or ':') return null;
        string text = group.DialogueKey.Text;
        if (previous?.Text == text) return previous;
        return new DialogueTail(text, now + (quiet ? 620 : 280));
    }

    internal int Remaining(string text, long now) => text == Text ? (int)Math.Max(0, Until - now) : 0;
}
