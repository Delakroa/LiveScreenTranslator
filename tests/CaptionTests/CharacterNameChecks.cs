using LiveScreenTranslator.Reader;

internal static class CharacterNameChecks
{
    internal static void Verify()
    {
        int checks = 0;
        void Check(bool success, string name)
        {
            if (!success) throw new InvalidOperationException($"Name profile: {name}");
            checks++;
        }

        const string data = """
            [
              {"Process":"SampleGame","English":"Sky","Russian":"Скай","Gender":"f"},
              {"Process":"SampleGame","English":"Oak","Russian":"Оки","Gender":"m"},
              {"Process":"SampleGame","English":"A.*","Russian":"Ли","Gender":"m"},
              {}, null
            ]
            """;
        const string text = "Sky went to the bridge.";
        var names = CharacterNames.Parse(data, "samplegame");
        var match = names.Prepare(text);
        Check(match?.Text == "Molly went to the bridge.", "whole name");
        Check(match?.Restore("Молли пошла к мосту.") == "Скай пошла к мосту.", "restore");
        Check(match?.Restore("Молли и Молли.") == null, "duplicate");
        Check(match?.Restore("Моллин дом.") == null, "missing");
        Check(names.Prepare("Sky saw Sky.")?.Restore("Молли увидела Молли.") == "Скай увидела Скай.", "repeat");
        Check(names.Prepare("Oak fell.")?.Restore("Гарри упал.") == "Оки упал.", "second name");
        Check(CharacterNames.Parse(data, "Other").Prepare(text) == null, "other program");
        Check(CharacterNames.Parse("{", "SampleGame").Prepare(text) == null, "invalid file");
        foreach (var s in new[] { "My sky.", "Under Skyline.", "Press [Sky]", "Sky and Oak.", "Sky met Molly.", "Ada." })
            Check(names.Prepare(s) == null, "ambiguous or protected");

        const string profiles = """
            [
              {"Process":"SampleGame","English":"Tim","Russian":"Тим","Gender":"m","Narrator":true},
              {"Process":"SampleGame","English":"Sky","Russian":"Скай","Gender":"f","Narrator":false},
              {"Process":"SampleGame","English":"!","Russian":"Ира","Gender":"f","Narrator":true},
              {"Process":"SampleGame","English":"Oak","Russian":"Оки","Gender":"?","Narrator":true},
              {"Process":"Other","English":"Ada","Russian":"Ада","Gender":"f","Narrator":true}
            ]
            """;
        var male = CharacterNames.Parse(profiles, "samplegame");
        var female = CharacterNames.Parse(profiles, "Other");
        Check(names.NarratorGender == null && CharacterNames.Empty.NarratorGender == null, "opt in only");
        Check(male.NarratorGender == "m" && female.NarratorGender == "f", "valid narrator per process");
        Check(male.Prepare("Tim ran.") == null && female.Prepare("Ada ran.") == null &&
            male.Prepare(text)?.Text == "Molly went to the bridge.", "narrator is not an alias");
        var conflict = CharacterNames.Parse(profiles.Replace("Other", "SampleGame"), "SampleGame");
        Check(conflict.NarratorGender == null && conflict.Prepare(text) != null, "conflicting narrators");

        static string Reply(string source, string answer, string? gender) =>
            DialogueSentences.Assemble([[source]], [answer], gender).Single();

        Check(Reply("I made 3 keys.", "Я сделала 3 ключа.", male.NarratorGender) == "Я сделал 3 ключа.",
            "male narration preserves number");
        Check(Reply("I took one step.", "Я сделала один шаг.", "m") == "Я сделал один шаг.", "counted object");
        Check(Reply("I didn't know.", "Я не знала.", "m") == "Я не знал.", "negation");
        Check(Reply("I made a mistake.", "Я совершил ошибку.", "f") == "Я совершила ошибку.", "mistake");
        Check(Reply("I couldn’t see.", "Я не мог видеть.", "f") == "Я не могла видеть.", "female narration");
        Check(Reply("I turned around.", "Я обернулась.", "m") == "Я обернулся.", "reflexive verb");
        Check(Reply("I found it.", "Я нашла это.", "m") == "Я нашёл это.", "irregular verb");
        Check(Reply("I made 3 keys.", "Я сделала 2 ключа.", "m") == "", "guard before correction");
        Check(Reply("I made it.", "Я сделала это.", null) == "Я сделала это.", "no narrator");
        foreach (var (original, answer) in new[]
        {
            ("She made it.", "Я сделала это."), ("I made it.", "Она сделала это."),
            ("I made it.", "Я сделал это."), ("I made it.", "Я сделала-таки это."),
            ("I played.", "Я играла."), ("I saw it myself.", "Я увидела это сама."),
            ("I came back alone.", "Я вернулась одна."),
            ("I made it and ran.", "Я сделала это и убежала."),
            ("'I made it.'", "Я сделала это."), ("I made it.", "«Я сделала это.»"),
            ("I made it. — Ada", "Я сделала это."), ("I took [X].", "Я взяла [X].")
        })
            Check(Reply(original, answer, "m") == answer, "preserve ambiguous form or speech");

        foreach (string speech in new[] { "Ada: We were waiting. I made a key. I knew the way.",
            "“We were waiting. I made a key. I knew the way.”", "— We were waiting. I made a key. I knew the way." })
        {
            var split = DialogueSentences.Split(speech);
            Check(split.Length == 3 && DialogueSentences.Assemble([split],
                ["Мы ждали.", "Я сделала ключ.", "Я знала дорогу."], "m").Single() ==
                "Мы ждали. Я сделала ключ. Я знала дорогу.", "speech spanning split sentences");
        }
        Check(DialogueSentences.Assemble([DialogueSentences.Split("The door was open. I made a key.")],
            ["Дверь была открыта.", "Я сделала ключ."], "m").Single() == "Дверь была открыта. Я сделал ключ.",
            "unquoted second sentence");
        Console.WriteLine($"PASS: {checks} character name checks");
    }
}
