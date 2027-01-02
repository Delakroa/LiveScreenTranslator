using LiveScreenTranslator.Reader;
using System.Windows;

internal static class SpeakerChecks
{
    internal static void Verify()
    {
        int count = 0;
        void Check(bool success, string reason)
        {
            if (!success) throw new InvalidOperationException($"Speaker: {reason}");
            count++;
        }

        static TextBlockGroup Row(string text, int y = 40, int x = 20, int width = 300) =>
            new(text, [new OcrLine(text, new Int32Rect(x, y, width, 24), 24)]);

        const string data = """
            [
              {"Process":"Sample","English":"Tim","Russian":"Тим","Gender":"m","Narrator":true},
              {"Process":"Sample","English":"Mira","Russian":"Мира","Gender":"f"},
              {"Process":"Other","English":"Mira","Russian":"Мир","Gender":"m"}
            ]
            """;
        var profile = new SpeakerContext(CharacterNames.Parse(data, "Sample"));
        const string words = "I found a coin.";
        SpeakerHint Resolve(string s) => profile.Resolve([Row(s)])[0];

        Check(Resolve(words) == new SpeakerHint(null, "m"), "profile narrator");
        Check(Resolve("MIRA: " + words) == new SpeakerHint("MIRA", "f", words, "Мира:"), "named speaker");
        Check(Resolve("Tim: " + words) == new SpeakerHint("TIM", "m", words, "Тим:"), "named narrator");
        Check(Resolve("Miranda: " + words) == new SpeakerHint("MIRANDA", null, words, "Miranda:"),
            "unknown name must not inherit narrator gender or a substring match");
        Check(Resolve("Mrs. Hall: " + words).Gender == "f", "female title");
        Check(Resolve("Mr. Hall: " + words).Gender == "m", "male title");
        Check(Resolve("Queen:" + words).Gender == "f", "role");
        var queen = Row("Queen: " + words) with { Hint = Resolve("Queen: " + words) };
        Check(TranslationPlan.Create(queen, true).Render(queen, "Я нашла монету.") ==
            "Королева: Я нашла монету.", "localized role");
        var title = Row("Queen:", width: 70);
        title = title with { Hint = profile.Resolve([title, Row(words, 78)])[0] };
        Check(TranslationPlan.Create(title, true).Render(title, "") == "Королева:", "localized label once");
        Check(Resolve("Captain: " + words).Gender == null, "ambiguous role");
        Check(Resolve("I am her daughter.").Gender == "f" && Resolve(words).Gender == "m",
            "explicit evidence applies only to the current unlabelled line");
        foreach (string text in new[]
        {
            "Quest: Find the key.", "Hint:", "Status:", "System: I found a coin.", "Current Objective:", "Options: Select",
            "Battle Speed: Normal", "HP: 10", "Treasure: 32", "Items: Press [X]", "Timer: 00:01",
            "Game Mode: Easy", "Audio Settings: Stereo", "Difficulty: Hard", "Language: English",
            "https://example.test", "Someone: Mira: I did it.", "I said: go.", "It is over."
        })
            Check(!SpeakerContext.TrySplit(text, out _, out _), "false attribution " + text);
        foreach (string text in new[] { "She: I ran.", "HE: I ran.", "System: I ran.", "— I ran.", "“I ran.”" })
            Check(Resolve(text) == default, "skip uncertain attribution " + text);

        var pair = profile.Resolve([Row("Mira:", width: 70), Row(words, 78), Row(words, 114)]);
        Check(pair[0] == new SpeakerHint("MIRA", "f", "", "Мира:"), "separate label");
        Check(pair[1] == new SpeakerHint("MIRA", "f"), "nearby line");
        Check(pair[2] == new SpeakerHint(null, "m"), "no leak to next line");
        foreach (var other in new[] { Row(words, 180), Row(words, 78, 450), Row(words, 40, 150) })
            Check(profile.Resolve([Row("Mira:", width: 70), other])[1].Speaker == null, "unrelated text");
        Check(profile.Resolve([Row("Mira:"), Row("Tim: " + words, 78)])[1].Speaker == "TIM",
            "explicit label overrides nearby text");
        Check(profile.Resolve([Row("Mira:", width: 70), Row("Tim:", x: 120, width: 80),
            Row(words, 78, x: 25, width: 265)])[2] == default, "competing labels");

        var automatic = new SpeakerContext(CharacterNames.Empty);
        SpeakerHint Read(string s) => automatic.Resolve([Row(s)])[0];
        Check(Read("She is my sister.") == default && Read("He is a man.") == default, "pronouns are not names");
        Check(Read("Mira: " + words).Gender == null, "do not guess from spelling");
        foreach (string sentence in new[]
        {
            "Mira took her bag.", "Mira said she was ready.", "Mira is my sister?",
            "Mira is not my sister.", "Mira is my sister's friend.", "Mira is my sister",
            "I thought Mira is my sister.", "“Mira is my sister.”"
        })
        {
            Read(sentence);
            Check(Read("Mira: " + words).Gender == null, "unsafe evidence " + sentence);
        }
        var sameFrame = automatic.Resolve([Row("Mira: " + words), Row("Mira is my sister.", 120)]);
        Check(sameFrame[0].Gender == "f", "same frame evidence");
        Check(Read("MIRA: " + words).Gender == "f" && Read(words).Gender == null, "memory by name only");
        Check(Read("Mira Bell: " + words).Gender == null, "full name only");
        Read("Mira is my brother.");
        Read("Mira is my sister.");
        Check(Read("Mira: " + words).Gender == null, "conflict survives repeated frames");
        Check(Read("Eden: I'm her brother.").Gender == "m" && Read("Eden: " + words).Gender == "m",
            "first person and later line");
        Check(Read("Kim: I’m the queen.").Gender == "f", "typographic apostrophe");
        Check(Read("Guard: I am his brother.").Gender == "m" && Read("Guard: " + words).Gender == null,
            "do not reuse generic role");
        Check(new SpeakerContext(CharacterNames.Empty).Resolve([Row("Eden: " + words)])[0].Gender == null,
            "fresh session");
        Console.WriteLine($"PASS: {count} speaker context checks");
    }
}
