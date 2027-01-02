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
        var cache = new Dictionary<TranslationKey, string> { [other.DialogueKey] = "Слышишь звон?" };
        TextBlockGroup[] Current() => DialogueFallback.Expand(groups, cache);
        Check(Current().SequenceEqual(groups), "pending dialogue and short valid answer");

        cache[dialogue.DialogueKey] = "Обыщем старую башню, пока до долины не дошли зимние бури.";
        Check(Current().SequenceEqual(groups), "complete answer");

        cache[dialogue.DialogueKey] = "Давай искать.";
        var split = Current();
        Check(split.Select(g => g.Text).SequenceEqual(new[] { heading.Text, first.Text, second.Text, other.Text }),
            "severe shortening of a long dialogue");
        Check(ReferenceEquals(split[1].Lines.Single(), first) && ReferenceEquals(split[2].Lines.Single(), second),
            "original geometry and backdrop references");

        cache[dialogue.DialogueKey] = "";
        cache[new(first.Text)] = "Надо обыскать старую башню";
        cache[new(second.Text)] = "";
        Check(Current().All(g => cache.ContainsKey(g.DialogueKey) || g == heading),
            "remember failed answer and avoid repeated line requests");
        var parts = Current().Skip(1).Take(2).Select(g => cache[g.DialogueKey]).ToArray();
        Check(parts[0] == cache[new(first.Text)] && parts[1] == "", "preserve valid sibling and leave missing text visible");

        var replaced = Group(first, Row("before the next patrol arrives.", 100));
        Check(DialogueFallback.Expand([replaced], cache).Single() == replaced,
            "a stale answer cannot split the new dialogue");
        cache[other.DialogueKey] = "Слышишь?";
        Check(Current().All(g => g.Lines.Length == 1), "fewer words than rows");
        var accepted = DialogueFallback.Expand(groups, cache, new HashSet<TranslationKey> { other.DialogueKey });
        Check(accepted[^1] == other && !accepted[^1].IsFallback &&
            accepted[1].IsFallback && accepted[2].IsFallback && !accepted[0].IsFallback,
            "keep concise cloud reply whole and mark only children of local fallback");

        var coins = Group(Row("Find 3 gold coins", 240), Row("before the gate closes.", 270));
        cache[coins.DialogueKey] = ReadingSession.CheckTranslation(coins.Text, "Найдите монеты до закрытия ворот.");
        Check(cache[coins.DialogueKey] == "" && DialogueFallback.Expand([coins], cache).Length == 2,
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
        var male = new SpeakerHint("REED", "m");
        var female = new SpeakerHint("DALE", "f");
        var spoken = new DialoguePreview();
        spoken.Track(new(), Group(first) with { Hint = male }, [prefix], false);
        Check(Next(spoken, typing with { Hint = male })[0] == prefix, "same speaker preview");
        Check(Next(spoken, typing with { Hint = female })[0] == "" &&
            Next(spoken, typing with { Hint = male with { Gender = null } })[0] == "",
            "never preview another speaker or conflicting evidence");
        var spokenGroup = dialogue with { Hint = male };
        var answers = new Dictionary<TranslationKey, string> { [spokenGroup.DialogueKey] = "" };
        var children = DialogueFallback.Expand([spokenGroup], answers);
        Check(children.Length == 2 && children.All(c => c.Hint == male), "fallback keeps speaker");
        Check(DialogueFallback.Expand([dialogue with { Hint = female }], answers).Length == 1,
            "failed answer only applies to that speaker");
        var labelled = DialogueGrouping.Group([Row("Mrs. Reed: We must search the old watchtower", 70),
            second], recognizeSpeakers: true);
        Check(labelled.Length == 1, "wrapped line after a speaker");
        labelled[0] = labelled[0] with { Hint = new SpeakerContext(CharacterNames.Empty).Resolve(labelled)[0] };
        var plan = TranslationPlan.Create(labelled[0], true);
        Check(plan.Key == new TranslationKey(dialogue.Text, "MRS. REED", "f") &&
            plan.Render(labelled[0], "Я нашла башню.") == "Mrs. Reed: Я нашла башню." &&
            plan.Render(labelled[0], "") == "", "remove label for translation, restore once after success");
        answers[plan.Key] = "";
        var wrapped = DialogueFallback.Expand(labelled, answers);
        Check(wrapped.Length == 2 && wrapped[0].Hint.Body == first.Text && wrapped[0].Hint.Label == "Mrs. Reed:" &&
            wrapped[1].Hint.Label == null && wrapped[1].Hint.Gender == "f", "one label after fallback");
        var mixed = DialogueSentences.Assemble([["I did it."], ["I did it."], ["I did it."]],
            ["Я сделала это.", "Я сделал это.", "Я сделала это."], "m", ["m", "f", null]);
        Check(mixed.SequenceEqual(["Я сделал это.", "Я сделала это.", "Я сделала это."]),
            "speaker-specific agreement within one batch");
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
        VerifyBatches(Check);
        Console.WriteLine($"PASS: {checks} dialogue fallback checks");
    }

    private static void VerifyBatches(Action<bool, string> check)
    {
        static string[] GroupSix(IEnumerable<string> sentences) =>
            sentences.Chunk(6).Select(group => string.Join(' ', group)).ToArray();

        var numbers = Enumerable.Range(1, 48).ToArray();
        var source = numbers.Select(n => $"I saw Sky near gate {n} today.").ToArray();
        var aliases = source.Select(s => s.Replace("Sky", "Molly")).ToArray();
        var replies = new Dictionary<string, string>();
        foreach (int n in numbers)
        {
            replies[source[n - 1]] = $"Я видела Скай у ворот {n}.";
            // Каждое третье имя потеряно. Повторить нужно 16 отдельных предложений.
            replies[aliases[n - 1]] = n % 3 == 0 ? $"Я стояла у ворот {n}." : $"Я видела Молли у ворот {n}.";
        }

        var calls = new List<string[]>();
        Task<string[]> Translate(string[] texts, CancellationToken token)
        {
            calls.Add(texts);
            return Task.FromResult(texts.Select(t => replies[t]).ToArray());
        }

        var batch = GroupSix(source);
        var plain = DialogueSentences.TranslateAsync(Translate, batch, CancellationToken.None).GetAwaiter().GetResult();
        check(calls.Select(c => c.Length).SequenceEqual([12, 12, 12, 12]) &&
            calls.SelectMany(c => c).SequenceEqual(source), "eight dialogues of six sentences, no glossary");
        check(plain.SequenceEqual(GroupSix(source.Select(s => replies[s]))), "plain dialogue order");

        calls.Clear();
        var names = CharacterNames.Parse("""
            [
              {"Process":"Sample","English":"Sky","Russian":"Скай","Gender":"f"},
              {"Process":"Sample","English":"Tim","Russian":"Тим","Gender":"m","Narrator":true}
            ]
            """, "Sample");
        var named = DialogueSentences.TranslateAsync(Translate, batch, CancellationToken.None, names)
            .GetAwaiter().GetResult();
        var retry = source.Where((_, i) => (i + 1) % 3 == 0);
        check(calls.Select(c => c.Length).SequenceEqual([12, 12, 12, 12, 12, 4]) &&
            calls.SelectMany(c => c).SequenceEqual(aliases.Concat(retry)), "batch aliases and retry only lost names");
        check(named.SequenceEqual(GroupSix(numbers.Select(n => $"Я видел Скай у ворот {n}."))),
            "restore sentence order, names and narrator agreement after retry");
    }
}
