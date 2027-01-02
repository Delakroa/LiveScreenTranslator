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
        Console.WriteLine($"PASS: {checks} character name checks");
    }
}
