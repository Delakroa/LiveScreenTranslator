using System.Windows;
using System.Windows.Media;
using LiveScreenTranslator.Reader;

internal static class OverlayGeometryChecks
{
    internal static void Verify()
    {
        var area = new Int32Rect(-1940, -20, 320, 180);
        for (int dx = -3; dx <= 3; dx++)
        for (int dy = -3; dy <= 3; dy++)
        {
            bool expected = dx is >= -2 and <= 2 && dy is >= -2 and <= 2;
            if (ReaderOverlay.FitsFrame(area, area.Width + dx, area.Height + dy) != expected)
                throw new InvalidOperationException($"Unexpected frame tolerance ({dx}, {dy})");
        }
        if (ReaderOverlay.FitsFrame(default, 1, 1) ||
            ReaderOverlay.FitsFrame(new(0, 0, 1, 1), 0, 1) ||
            ReaderOverlay.FitsFrame(new(0, 0, 1, 1), 1, 0))
            throw new InvalidOperationException("Empty frame or window accepted");

        var desktop = new Int32Rect(-1920, 0, 3840, 1080);
        var viewport = ReaderOverlay.Clip(area, desktop);
        if (viewport != new Int32Rect(-1920, 0, 300, 160))
            throw new InvalidOperationException("Unexpected clipping at the left monitor");

        // Размер маски не зависит от шрифта. Строка и разметка неизменны,
        // чтобы перерисовку вызвала только смена DPI.
        var box = new Int32Rect(60, 40, 120, 40);
        var backdrop = CaptionBackdrop.Sample(new byte[320 * 180 * 4], 320, 180, box);
        VerifyIndentedDialogue(backdrop);
        TranslatedLine[] lines = [new("Test", "", box, backdrop, MaskOnly: true)];
        var surface = new ReaderOverlay.Surface();
        foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2, 1 })
        {
            VisualTreeHelper.SetRootDpi(surface, new DpiScale(scale, scale));
            surface.Update(lines, area.X - viewport.X, area.Y - viewport.Y);
            surface.Measure(new Size(300, 160));
            surface.Arrange(new Rect(0, 0, 300, 160));
            surface.UpdateLayout();
            var bounds = VisualTreeHelper.GetDrawing(surface).Bounds;
            if (bounds.IsEmpty || Math.Abs(bounds.X * scale - 40) > .01 ||
                Math.Abs(bounds.Y * scale - 20) > .01 || Math.Abs(bounds.Width * scale - 120) > .01 ||
                Math.Abs(bounds.Height * scale - 40) > .01)
                throw new InvalidOperationException($"Overlay bounds {bounds} at scale {scale}");
        }

        // После переноса обратно на основной монитор снимаем смещение. Кадр
        // на два пикселя шире и выше окна, правая нижняя маска должна обрезаться.
        surface.Update([lines[0] with { Bounds = new Int32Rect(300, 160, 22, 22) }]);
        surface.Measure(new Size(320, 180));
        surface.Arrange(new Rect(0, 0, 320, 180));
        surface.UpdateLayout();
        if (VisualTreeHelper.GetDrawing(surface).Bounds != new Rect(300, 160, 20, 20))
            throw new InvalidOperationException("Overlay escaped the window at its bottom right corner");
        Console.WriteLine("PASS: frame tolerance, clipping and overlay DPI changes");
    }

    private static void VerifyIndentedDialogue(CaptionBackdrop backdrop)
    {
        var lead = new TranslatedLine("I left the lantern by the old gate",
            "Я оставил фонарь у ворот", new(175, 40, 442, 24), backdrop, 20);
        var tail = new TranslatedLine("before the sun went down.",
            "до заката.", new(145, 83, 240, 24), backdrop, 25);
        TranslatedLine[] source = [tail, lead];
        var pair = DialogueBounds.Align(source, []);
        if (pair.Any(l => l.ColumnRight != 617 || l.InkHeight != 20) ||
            pair[0].Bounds != tail.Bounds || pair[1].Bounds != lead.Bounds ||
            source[0] != tail || source[1] != lead)
            throw new InvalidOperationException("Reversed dialogue order, indent or original metrics changed");

        var partial = DialogueBounds.Align([tail], pair);
        if (partial.Length != 1 || partial[0] != pair[0] ||
            !DialogueBounds.Align([lead, tail], partial).SequenceEqual(pair.Reverse()))
            throw new InvalidOperationException("Temporary loss of the first row changed the second");
        var replaced = tail with { Original = "Next page", Translation = "Далее" };
        if (DialogueBounds.Align([replaced], partial)[0] != replaced ||
            DialogueBounds.Align([], pair).Length != 0 || DialogueBounds.Align([tail], [])[0] != tail)
            throw new InvalidOperationException("Old layout retained after a page change");

        Unchanged(lead, tail with { Original = "Change Lead Character" });
        Unchanged(lead, tail with { Original = "Press [V] to continue" });
        Unchanged(lead, tail with { Original = "You have 30 seconds" });
        Unchanged(lead, tail with { Bounds = new(25, 83, 240, 24) });
        Unchanged(lead, tail with { Bounds = new(145, 160, 240, 24) });
        Unchanged(lead, tail with { InkHeight = 38 });
        Unchanged(lead, tail, tail with { Bounds = new(720, 84, 220, 24) });
        Unchanged(lead, tail, lead with { Bounds = new(730, 39, 390, 24) });
        Unchanged(lead with { ColumnRight = 650 }, tail with { ColumnRight = 590 });
        Console.WriteLine("PASS: indented dialogue, missing rows, controls and adjacent columns");

        static void Unchanged(params TranslatedLine[] lines)
        {
            var expected = lines.ToArray();
            if (!DialogueBounds.Align(lines, []).SequenceEqual(expected))
                throw new InvalidOperationException("Independent labels incorrectly aligned");
        }
    }
}
