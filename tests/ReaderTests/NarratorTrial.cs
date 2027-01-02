using LiveScreenTranslator.Reader;

namespace ReaderTests;

// Одинаковый локальный движок с двумя профилями. Снимки экрана и сеть не нужны.
internal static class NarratorTrial
{
    internal static async Task RunAsync(string engine)
    {
        const string data = """
            [{"Process":"Trial","English":"Tim","Russian":"Тим","Gender":"m","Narrator":true}]
            """;
        string[] phrases = [
            "I did it.", "I did it myself.", "I made a mistake.", "I heard the bell.",
            "I took the map.", "I found a coin.", "I knew the way.", "I didn't know.",
            "She did it.", "Mira: I did it.", "The pilot said, \"I made a mistake.\""
        ];
        using var model = new LocalModel(engine, quiet: true);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await model.WaitAsync(timeout.Token);
        var original = await DialogueSentences.TranslateAsync(model, phrases, timeout.Token, CharacterNames.Empty);
        var male = await DialogueSentences.TranslateAsync(model, phrases, timeout.Token, CharacterNames.Parse(data, "Trial"));
        var female = await DialogueSentences.TranslateAsync(model, phrases, timeout.Token,
            CharacterNames.Parse(data.Replace("\"m\"", "\"f\""), "Trial"));
        for (int i = 0; i < phrases.Length; i++)
        {
            Console.WriteLine($"{phrases[i]} | {original[i]} | {male[i]} | {female[i]}");
            if (i >= phrases.Length - 3 && (original[i] != male[i] || original[i] != female[i]))
                throw new InvalidOperationException("Narrator changed attributed speech or third person");
        }
        if (male.SequenceEqual(female))
            throw new InvalidOperationException("Neither profile affected the trial");
    }
}
