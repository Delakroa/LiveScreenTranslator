namespace LiveScreenTranslator.Reader;

// Имя остаётся на ПК. Одинаковые слова разных говорящих могут требовать разных ответов.
internal readonly record struct TranslationKey(string Text, string? Speaker = null, string? Gender = null);

// В кеше ответов модели хранится только перевод её входа. Одно действие может
// повторяться с разными кнопками или с другой командой в следующем кадре.
internal sealed record TranslationPlan(string Original, string? Term, ControlPrompt? Prompt)
{
    internal string? Speaker { get; init; }
    internal string? Gender { get; init; }
    internal TranslationKey Key => new(ModelText, Speaker, Gender);

    internal static TranslationPlan Create(TextBlockGroup group, bool glossary)
    {
        var hint = group.Hint;
        if (hint.Body == "") return new(group.Text, ReadingSession.CheckTranslation(group.Text, hint.Label ?? ""), null);
        var plan = Create(hint.Body ?? group.Text, glossary && group.Lines.Length == 1);
        return plan.Prompt == null && plan.Term == null
            ? plan with { Speaker = hint.Speaker, Gender = hint.Gender } : plan;
    }

    internal string Render(TextBlockGroup group, string answer)
    {
        string text = Term ?? Resolve(answer);
        return text.Length == 0 || group.Hint.Label == null || group.Hint.Body == "" ? text :
            ReadingSession.CheckTranslation(group.Text, group.Hint.Label + " " + text);
    }

    internal static TranslationPlan Create(string original, bool glossary)
    {
        if (ControlPrompt.IsBinding(original)) return new(original, "", null);
        if (!glossary) return new(original, null, null);
        var prompt = ControlPrompt.Parse(original);
        string? term = prompt != null ? prompt.Lookup() : GameGlossary.Lookup(original);
        if (term != null && !TranslationGuard.PreservesTokens(original, term))
            term = "";
        return new(original, term, prompt);
    }

    internal string ModelText => Prompt?.ModelText ?? Original;

    // Ответ модели уже проверен относительно ModelText. После сборки проверяем
    // полную команду относительно оригинала, включая положение кнопок и числа.
    internal string Resolve(string answer) => Prompt == null || answer.Length == 0 ? answer :
        ReadingSession.CheckTranslation(Original, Prompt.WithModelAnswer(answer));
}
