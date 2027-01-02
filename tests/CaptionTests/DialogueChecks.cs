using System.Windows;
using LiveScreenTranslator.Reader;

internal static class DialogueChecks
{
    internal static void Verify()
    {
        int checks = 0;
        static OcrLine Row(string text, int y, int x = 60, int width = 300, int height = 20) =>
            new(text, new Int32Rect(x, y, width, height));

        void Check(string name, OcrLine[] input, params int[] expectedCounts)
        {
            var groups = DialogueGrouping.Group(input);
            var ordered = input.OrderBy(line => line.Bounds.Y).ThenBy(line => line.Bounds.X);
            if (!groups.Select(g => g.Lines.Length).SequenceEqual(expectedCounts) ||
                !groups.SelectMany(g => g.Lines).SequenceEqual(ordered) ||
                groups.Any(g => g.Text != string.Join(' ', g.Lines.Select(line => line.Text))))
                throw new InvalidOperationException($"Dialogue grouping: {name}");
            checks++;
        }

        var first = Row("We have to cross the bridge", 100);
        var second = Row("before the river freezes.", 129, 64, 272, 19);
        Check("empty", []);
        Check("single", [first], 1);
        Check("OCR order", [second, first], 2);
        Check("animated bounds", [first, Row("before the river freezes.", 119, height: 40) with { InkHeight = 20 }], 2);
        Check("centred subtitle", [first, Row("before dawn.", 127, 145, 130)], 2);
        Check("three rows, no period", [Row("Keep your lantern hidden", 10),
            Row("until you reach the cabin", 39), Row("at the end of the road", 68)], 3);
        Check("comma and pronoun", [Row("If you find the lost sailors,", 10),
            Row("I'll give you 20 coins.", 40)], 2);
        Check("limit", [Row("Take this letter to the", 10), Row("old guard who lives", 40),
            Row("beside the fountain", 70), Row("at the southern edge", 100),
            Row("of the city.", 130)], 4, 1);
        Check("speaker", [Row("Captain Vale", 70), first, second], 1, 2);
        Check("title", [Row("Guard of the Gate", 100), second], 1, 1);
        Check("separate sentences", [Row("We came too late.", 100), second], 1, 1);
        Check("quoted sentence", [Row("He said, “We should go.”", 100), second], 1, 1);
        Check("spoken ending", [Row("Why are you waitin’", 100), Row("by the river?", 129)], 2);
        Check("ending quote", [Row("I saw the sign ‘cabin’", 100), second], 1, 1);
        Check("next speaker", [first, Row("Iris is waiting.", 130)], 1, 1);
        Check("button", [Row("Hold [E] to open", 100), second], 1, 1);
        Check("choice", [first, Row("2. take the ferry", 130)], 1, 1);
        Check("glossary heading", [Row("In the field", 100), second], 1, 1);
        Check("glossary action", [first, Row("cancel", 130)], 1, 1);
        Check("gap", [first, Row("before dawn.", 167)], 1, 1);
        Check("font", [first, Row("before dawn.", 130, height: 12)], 1, 1);
        Check("other column", [first, Row("before dawn.", 129, x: 510)], 1, 1);
        Check("parallel columns", [first, Row("Press to continue", 102, 470),
            second, Row("or leave the game", 130, 474)], 1, 1, 1, 1);
        Console.WriteLine($"PASS: {checks} dialogue grouping checks");

        int layouts = 0;
        void Split(string text, int[] widths, params string[] expected)
        {
            var rows = widths.Select((w, i) => Row("Sample", i * 30, width: w)).ToArray();
            var actual = DialogueLayout.Split(text, rows);
            if (!actual.SequenceEqual(expected))
                throw new InvalidOperationException($"Unexpected wrapping: {string.Join(" | ", actual)}");
            layouts++;
        }

        Split("", [100], "");
        Split("  Одна строка.  ", [100], "  Одна строка.  ");
        Split("", [100, 100], "", "");
        Split("Вперёд!", [160, 200, 150], "Вперёд!", "", "");
        Split("Мы идём к башне", [200, 100], "Мы идём", "к башне");
        Split("мост город поле ночь", [300, 100], "мост город поле", "ночь");
        Split("мост город поле ночь", [100, 300], "мост", "город поле ночь");
        Split("мост город поле ночь", [100, 200, 100], "мост", "город поле", "ночь");
        Split("  мост\tгород  поле\nночь ", [100, 100], "мост город", "поле ночь");
        Split("У нас нет 20 монет.", [10, 200, 200, 200], "У нас", "нет", "20", "монет.");
        Console.WriteLine($"PASS: {layouts} dialogue layout checks");
    }
}
