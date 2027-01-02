using LiveScreenTranslator.Reader;

internal static class ControlPromptChecks
{
    internal static void Verify()
    {
        int checks = 0;
        void Check(bool success, string scenario)
        {
            if (!success) throw new InvalidOperationException($"Control prompt: {scenario}");
            checks++;
        }
        static string? Known(string text) => TranslationPlan.Create(text, true).Term;

        Check(Known("Hold [E] to revive") == "Удерживайте [E], чтобы оживить", "hold");
        Check(Known("Tap [B] twice to roll.") == "Дважды нажмите [B], чтобы сделать перекат.", "twice");
        Check(Known("PRESS [Space] TO JUMP!") == "Нажмите [Space], чтобы прыгнуть!", "case");
        Check(Known("Release [RT] to fire the arrow.") == "Отпустите [RT], чтобы выпустить стрелу.", "release");
        Check(Known("Hold [Ctrl] + [F2] to sprint") == "Удерживайте [Ctrl] + [F2], чтобы бежать", "combination");
        Check(Known("Press and hold [RB]") == "Нажмите и удерживайте [RB]", "no action");
        Check(Known("While holding [L T], tap [X] to dodge.") ==
            "Удерживая [L T], нажмите [X], чтобы уклониться.", "second button");

        foreach (string text in new[] { "Don't press [LB] to jump.", "Hold [X] twice to revive",
            "Tap [Bl twice to roll.", "Press [A] and [B] to jump", "We should press [A] to jump.",
            "Press the lever to jump.", "Press [A] to jump. Then run.", "Press [X] to jump or press [Y] to roll." })
            Check(ControlPrompt.Parse(text) == null, text);

        var first = TranslationPlan.Create("Hold [X] to light the lantern.", true);
        var second = TranslationPlan.Create("Press [Y] to light the lantern.", true);
        Check(first.Term == null && first.ModelText == "To light the lantern." &&
            first.ModelText == second.ModelText, "only the action goes to the model");
        Check(first.Resolve("Чтобы зажечь фонарь.") == "Удерживайте [X], чтобы зажечь фонарь.", "prefix");
        Check(second.Resolve("Зажечь фонарь.") == "Нажмите [Y], чтобы зажечь фонарь.", "reuse for another key");
        Check(first.Resolve("") == "" && first.Resolve("Поехали.") == "", "missing or unsuitable action");
        Check(first.Resolve("Зажечь [B] фонарь.") == "", "invented key");
        var amount = TranslationPlan.Create("Tap [F1] to buy 8 apples.", true);
        Check(amount.Resolve("Купить 3 яблока.") == "" &&
            amount.Resolve("Купить 8 яблок.") == "Нажмите [F1], чтобы купить 8 яблок.", "number");
        var raw = TranslationPlan.Create("Press [Space] to jump", false);
        Check(raw.Prompt == null && raw.Term == null && raw.ModelText == raw.Original, "glossary disabled");
        Check(ReadingSession.CheckTranslation(raw.Original, "Нажмите [Космос], чтобы прыгнуть") == "",
            "guard even with glossary disabled");
        Console.WriteLine($"PASS: {checks} control prompt checks");
    }
}
