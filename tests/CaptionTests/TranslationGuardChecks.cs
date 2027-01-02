using LiveScreenTranslator.Reader;

internal static class TranslationGuardChecks
{
    internal static void Verify()
    {
        (string source, string answer, bool valid)[] cases =
        [
            ("Two books", "2 книги", true),
            ("Hold [X] to disarm the trap.", "Удерживайте [X], чтобы обезвредить ловушку.", true),
            ("Hold [X] to disarm the trap.", "Удерживайте [Х], чтобы обезвредить ловушку.", false),
            ("Press [Space] to jump", "Нажмите [Космос], чтобы прыгнуть", false),
            ("Press [A]", "Нажмите A", false),
            ("Press [A]", "Нажмите [a]", false),
            ("Jump", "Прыжок [A]", false),
            ("Press [A] then [A]", "Нажмите [A]", false),
            ("Press [X] + [Y]", "Нажмите [X] и затем [Y]", false),
            ("Press [X] + [Y]", "Нажмите [X]+[Y]", true),
            ("Hold [LT], press [Y]", "Удерживайте [LT], нажмите [Y]", true),
            ("Hold [LT], press [Y]", "Удерживайте [Y], нажмите [LT]", false),
            ("Tap [F2] twice", "Нажмите [F2] 2 раза", true),
            ("Tap [F2] twice", "Нажмите [F3] 2 раза", false),
            ("Use [A] 3 times", "Используйте [A] трижды", false),
            ("Press [A] 2 times then [B]", "Нажмите [A], затем [B] 2 раза", false),
            ("{name} gained {xp} XP.", "{name} получает {xp} опыта.", true),
            ("{name} gained {xp} XP.", "{имя} получает {xp} опыта.", false),
            ("{name} gained {xp} XP.", "{name} получает опыт.", false),
            ("Time {0:0.00}", "Время {0:0.00}", true),
            ("Time {0:0.00}", "Время {0:0,00}", false),
            ("Hold [A", "Удерживайте [A", false),
            ("Hold [A]", "Удерживайте [A]]", false),
            ("Hold []", "Удерживайте []", false),
            ("Cost { }", "Цена { }", false),
            ("Hold [[X]]", "Удерживайте [[X]]", false),
            ("Gain +15% speed", "Скорость + 15\u00A0%", true),
            ("Gain +15% speed", "Скорость 15%", false),
            ("Gain +15% speed", "Скорость +15", false),
            ("Lose -2.5% health", "Здоровье − 2,5 %", true),
            ("Lose -2.5% health", "Здоровье +2,5%", false),
            ("Lose -2.5% health", "Здоровье −25%", false),
            ("3 of 10 books", "10 из 3 книг", false),
            ("3 of 10 books", "3 из 10 книг, 1 осталось", false),
            ("Power {bonus}%", "Сила {bonus}", false)
        ];
        foreach (var (source, answer, valid) in cases)
            if (TranslationGuard.PreservesTokens(source, answer) != valid)
                throw new InvalidOperationException($"Unexpected token check for {source} → {answer}");
        Console.WriteLine($"PASS: {cases.Length} translation token checks");
    }
}
