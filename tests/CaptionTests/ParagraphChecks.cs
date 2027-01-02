using LiveScreenTranslator.Reader;
using System.Windows;

internal static class ParagraphChecks
{
    internal static void Verify()
    {
        int checks = 0;
        void Check(bool value, string name)
        {
            if (!value) throw new InvalidOperationException($"Paragraph: {name}");
            checks++;
        }

        static OcrLine Row(string text, int row, int width, int height = 32, int left = 200) =>
            new(text, new Int32Rect(left, 80 + row * 68, width, height + 6), height);
        OcrLine[] page =
        [
            Row("When the carriage reached the old bridge", 0, 750, 32, 217),
            Row("the horses stopped at the water's edge.", 1, 770, 41),
            Row("There was no way to cross the river", 2, 680),
            Row("before the guards arrived.", 3, 425)
        ];
        var tracker = new TextHeightTracker();
        var stable = tracker.Track(page, true);
        Check(stable.All(l => l.InkHeight == 32 && l.ColumnRight == 970), "one column");
        var reference = DialogueGrouping.Group(stable).Select(g => g.Text).ToArray();
        Check(reference.Length == 2, "two sentences with line breaks");
        foreach (var suffix in new[] { ". V", ":", ": V", ".", ". ▽", ". V", "] V" })
        {
            var changed = page.ToArray();
            changed[3] = Row("before the guards arrived" + suffix, 3, 455, 41, 202);
            var result = tracker.Track(changed, false);
            Check(result.SequenceEqual(stable), "blinking marker and unstable bounds");
            Check(DialogueGrouping.Group(result).Select(g => g.Text).SequenceEqual(reference), "group stability");
        }
        var noisy = page.ToArray();
        noisy[2] = Row("There was no way to cr0ss the river", 2, 680);
        Check(tracker.Track(noisy, false)[2].Text == noisy[2].Text, "do not freeze numbers");
        tracker.Track(page, true);
        noisy[2] = Row("There was no way to cross fhe rlver", 2, 680);
        Check(tracker.Track(noisy, false)[2].Text == page[2].Text && tracker.NeedsConfirmation,
            "isolated OCR noise");
        Check(tracker.Track(noisy, false)[2].Text == noisy[2].Text && !tracker.NeedsConfirmation,
            "confirmed update");
        foreach (int width in new[] { 140, 370, 610 })
        {
            var growing = page.ToArray();
            growing[3] = Row("before the guards arrived."[..(width / 30 + 1)], 3, width, 41);
            var last = tracker.Track(growing, false)[3];
            Check(last.InkHeight == 32 && last.Bounds.Width == width && last.Text == growing[3].Text,
                "typing changes width and text");
        }
        Check(tracker.Track([], false).Count == 0, "empty page");
        var pair = tracker.Track([page[0], page[1], Row("Choose a destination", 0, 380, 32, 1100),
            Row("The road to the ferry", 1, 390, 32, 1100), Row("Heading", 4, 420, 76)], true);
        Check(pair[0].ColumnRight == 970 && pair[2].ColumnRight == 1490 &&
            pair[4].ColumnRight == 0, "independent columns and heading");
        Check(tracker.Track([page[0]], true)[0].ColumnRight == 0, "reset");
        var marker = Row("before the guards arrived] V", 3, 455);
        Check(tracker.Track([page[2], marker], true)[1].Text == marker.Text, "no invented punctuation");
        var button = Row("before the guards arrived [V]", 3, 455);
        Check(tracker.Track([page[2], button], false)[1].Text == button.Text, "button is not a continuation marker");
        var male = Row("Mr. Hall: I found a coin.", 0, 500);
        var female = Row("Mrs. Hall: I found a coin.", 0, 515);
        tracker.Track([male, page[1]], true);
        Check(tracker.Track([female, page[1]], false)[0].Text == female.Text && !tracker.NeedsConfirmation,
            "speaker label changes immediately");
        Check(tracker.Track([page[2], Row("before the rain.▼", 3, 340)], true)[1].Text == "before the rain.",
            "attached triangle after punctuation");
        foreach (var ending in new[] { "home.", "Go!", "here?”", "why!?”", "the old tower." })
        {
            var shortLine = Row(ending, 3, 712);
            var before = tracker.Track([page[2], shortLine], true);
            var after = tracker.Track([page[2], Row(ending + " V", 3, 756)], false);
            Check(before.SequenceEqual(after), "short marker cannot resize the column");
            Check(tracker.Track([page[2], Row(ending + " V", 3, 756)], true)[1].Text == ending,
                "first frame already contains the marker");
        }
        foreach (string value in new[] { "Chapter V", "Press V", "key: V", "End. [V]", "level 5. V" })
            Check(tracker.Track([page[2], Row(value, 3, 300)], true)[1].Text == value, "retain a real V");
        DialogueTail? Tail(string value, DialogueTail? old, long now, bool quiet = true)
        {
            var lines = tracker.Track([page[2], Row(value, 3, 320)], true);
            return DialogueTail.Observe(DialogueGrouping.Group(lines), old, now, quiet);
        }
        var typed = Tail("before the", null, 1000)!;
        Check(typed.Remaining(typed.Text, 1000) == 620 && typed.Remaining("Other text", 1000) == 0,
            "wait only for the unfinished last group");
        var more = Tail("before the rain", typed, 1510)!;
        Check(more.Until == 2130 && Tail("before the rain", more, 1800) == more &&
            more.Remaining(more.Text, 2130) == 0, "pause ends even on a static page");
        Check(Tail("before the rain", null, 1000, false)?.Until == 1280, "normal speed");
        foreach (var final in new[] { "before the rain.", "before the rain?”", "before the rain!", "before 3" })
            Check(Tail(final, more, 1600) == null, "immediate final sentence or number");
        Check(DialogueTail.Observe(DialogueGrouping.Group([page[0]]), typed, 1700, true) == null,
            "standalone caption is immediate");
        Check(DialogueTail.Observe([], typed, 1700, true) == null, "empty frame cancels wait");
        Console.WriteLine($"PASS: {checks} paragraph checks");
    }
}
