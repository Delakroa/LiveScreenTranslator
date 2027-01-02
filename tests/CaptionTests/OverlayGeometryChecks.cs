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
}
