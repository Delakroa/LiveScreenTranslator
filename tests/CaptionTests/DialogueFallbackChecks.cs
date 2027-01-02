using System.Windows;
using LiveScreenTranslator.Reader;

internal static class DialogueFallbackChecks
{
    internal static void Verify()
    {
        int checks = 0;
        void Check(bool success, string name)
        {
            if (!success) throw new InvalidOperationException($"Dialogue fallback: {name}");
            checks++;
        }

        static OcrLine Row(string text, int y) => new(text, new Int32Rect(20, y, 400, 22));
        static TextBlockGroup Group(params OcrLine[] lines) =>
            new(string.Join(' ', lines.Select(l => l.Text)), lines);

        var first = Row("We must search the old watchtower", 70);
        var second = Row("before the winter storms reach this valley.", 100);
        var dialogue = Group(first, second);
        var heading = Group(Row("Journal", 10));
        var other = Group(Row("Can you hear", 170), Row("the bells?", 200));
        TextBlockGroup[] groups = [heading, dialogue, other];
        var cache = new Dictionary<string, string> { [other.Text] = "Слышишь звон?" };
        TextBlockGroup[] Current() => DialogueFallback.Expand(groups, cache);
        Check(Current().SequenceEqual(groups), "pending dialogue and short valid answer");

        cache[dialogue.Text] = "Обыщем старую башню, пока до долины не дошли зимние бури.";
        Check(Current().SequenceEqual(groups), "complete answer");

        cache[dialogue.Text] = "Давай искать.";
        var split = Current();
        Check(split.Select(g => g.Text).SequenceEqual(new[] { heading.Text, first.Text, second.Text, other.Text }),
            "severe shortening of a long dialogue");
        Check(ReferenceEquals(split[1].Lines.Single(), first) && ReferenceEquals(split[2].Lines.Single(), second),
            "original geometry and backdrop references");

        cache[dialogue.Text] = "";
        cache[first.Text] = "Надо обыскать старую башню";
        cache[second.Text] = "";
        Check(Current().All(g => cache.ContainsKey(g.Text) || g == heading),
            "remember failed answer and avoid repeated line requests");
        var parts = Current().Skip(1).Take(2).Select(g => cache[g.Text]).ToArray();
        Check(parts[0] == cache[first.Text] && parts[1] == "", "preserve valid sibling and leave missing text visible");

        var replaced = Group(first, Row("before the next patrol arrives.", 100));
        Check(DialogueFallback.Expand([replaced], cache).Single() == replaced,
            "a stale answer cannot split the new dialogue");
        cache[other.Text] = "Слышишь?";
        Check(Current().All(g => g.Lines.Length == 1), "fewer words than rows");

        var coins = Group(Row("Find 3 gold coins", 240), Row("before the gate closes.", 270));
        cache[coins.Text] = ReadingSession.CheckTranslation(coins.Text, "Найдите монеты до закрытия ворот.");
        Check(cache[coins.Text] == "" && DialogueFallback.Expand([coins], cache).Length == 2,
            "failed token check on a joined translation");
        Check(ReadingSession.CheckTranslation(coins.Lines[0].Text, "Найдите монеты") == "",
            "line answers still require token validation");

        var preview = new DialoguePreview();
        string prefix = "Нам надо обыскать старую башню";
        preview.Track(new(), Group(first), [prefix], false);
        var typing = Group(first, Row("before the winter", 100));
        string[] Next(DialoguePreview old, TextBlockGroup group, bool waiting = true)
        {
            string[] pending = ["", ""];
            new DialoguePreview().Track(old, group, pending, waiting);
            return pending;
        }
        var partial = new DialoguePreview();
        string[] visible = ["", ""];
        partial.Track(preview, typing, visible, true);
        Check(visible.SequenceEqual(new[] { prefix, "" }), "no flash when the next row begins");
        Check(Next(partial, dialogue).SequenceEqual(visible), "keep only unchanged rows while typing");
        Check(Next(partial, replaced)[0] == "", "different continuation");
        Check(Next(partial, dialogue, waiting: false)[0] == "", "confirmed failure clears the preview");
        Check(Next(new(), dialogue)[0] == "", "no match after empty frame");
        Check(Next(preview, Group(Row(first.Text, 40), second))[0] == "", "different position");
        Check(Next(preview, Group(first, Row("before 9 o'clock.", 100)))[0] == "", "new number");
        Check(Next(preview, Group(first, Row("before pressing [X].", 100)))[0] == "", "new button");
        string[] answer = ["Обыщем башню", "до зимних бурь."];
        new DialoguePreview().Track(partial, dialogue, answer, false);
        Check(answer[0] == "Обыщем башню", "full answer replaces the preview");

        void Sentences(string source, params string[] expected) =>
            Check(DialogueSentences.Split(source).SequenceEqual(expected), $"sentences in {source}");

        Sentences("The river has risen.  Did you see the boat? Run!",
            "The river has risen.", "Did you see the boat?", "Run!");
        Sentences("Wait... Did you see that? It moved!",
            "Wait... Did you see that?", "It moved!");
        Sentences("Ask Dr. J. M. Reed at St. Anne's chapel. He knows.",
            "Ask Dr. J. M. Reed at St. Anne's chapel.", "He knows.");
        Sentences("She left the U.S. Army last year. Will she return?",
            "She left the U.S. Army last year.", "Will she return?");
        Sentences("The cost is 2.5 coins. Can you pay it?",
            "The cost is 2.5 coins.", "Can you pay it?");
        Sentences("Wait! Go!", "Wait! Go!");
        Sentences("Did he leave? she whispered. No one answered.",
            "Did he leave? she whispered.", "No one answered.");
        Sentences("Go now. Find her. Help her. Come back. Hurry! Be safe. I mean it.",
            "Go now.", "Find her.", "Help her.", "Come back.", "Hurry!", "Be safe. I mean it.");
        foreach (string protectedLine in new[] {
            "Try again. Press [Space] to open the gate.",
            "We must hurry, {name}. Are you ready?",
            "Press Enter to confirm. Press Esc to return.",
            "Step 1. Find the key to the main gate."
        })
            Sentences(protectedLine, protectedLine);

        string[][] requests = [
            ["Leave now!"],
            ["We need 3 keys.", "Can you find them?", "I will wait here."],
            ["The boat is ready."]
        ];
        string[] replies = ["Уходи!", " Нужно 3 ключа. ", "Найдёшь их?", "Буду ждать здесь.", "Лодка готова."];
        Check(DialogueSentences.Assemble(requests, replies).SequenceEqual(
            new[] { "Уходи!", "Нужно 3 ключа. Найдёшь их? Буду ждать здесь.", "Лодка готова." }),
            "one answer per request in source order");
        replies[2] = "";
        Check(DialogueSentences.Assemble(requests, replies).SequenceEqual(new[] { "Уходи!", "", "Лодка готова." }),
            "missing question rejects only its request");
        replies[1] = "Нам нужны ключи.";
        replies[2] = "Найдёшь все 3?";
        Check(DialogueSentences.Assemble(requests, replies)[1] == "",
            "number moved between sentences");
        Console.WriteLine($"PASS: {checks} dialogue fallback checks");
    }
}
