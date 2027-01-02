namespace LiveScreenTranslator.Reader;

// В кеше ответов модели хранится только перевод её входа. Одно действие может
// повторяться с разными кнопками или с другой командой в следующем кадре.
internal sealed record TranslationPlan(string Original, string? Term, ControlPrompt? Prompt)
{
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
