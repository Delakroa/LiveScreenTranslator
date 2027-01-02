namespace LiveScreenTranslator.Reader;

// Игра допечатывает конец фразы, а перевод всей группы ещё не готов.
// Сохраняем на экране только уже переведённые строки неизменившегося начала.
internal sealed class DialoguePreview
{
    private readonly Dictionary<(int X, int Y), (TextBlockGroup Group, string[] Parts)> _shown = [];

    internal void Track(DialoguePreview previous, TextBlockGroup group, string[] parts, bool waiting)
    {
        if (group.Text.Length < 16 || group.Text.Any(char.IsAsciiDigit) ||
            group.Text.AsSpan().IndexOfAny("[]{}|%") >= 0)
            return;

        var first = group.Lines[0].Bounds;
        var key = (first.X, first.Y);
        if (waiting && group.Lines.Length > 1 && previous._shown.TryGetValue(key, out var old) &&
            old.Group.Hint.Speaker == group.Hint.Speaker && old.Group.Hint.Gender == group.Hint.Gender &&
            group.Text.StartsWith(old.Group.Text, StringComparison.Ordinal))
        {
            for (int i = 0; i < Math.Min(group.Lines.Length, old.Group.Lines.Length); i++)
            {
                var line = group.Lines[i];
                var before = old.Group.Lines[i];
                if (line.Text != before.Text || line.Bounds.X != before.Bounds.X || line.Bounds.Y != before.Bounds.Y)
                    break;
                parts[i] = old.Parts[i];
            }
        }
        // Пустой ответ модели, смена страницы и исчезновение строки удаляют старый перевод.
        // В таблицу и кеш попадает только реальный ответ для текущего текста.
        if (parts[0].Length > 0) _shown[key] = (group, parts);
    }
}
