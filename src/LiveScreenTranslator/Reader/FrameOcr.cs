using System.Windows;

namespace LiveScreenTranslator.Reader;

// Полоса во всю ширину кадра. Нижняя граница не входит в область.
internal readonly record struct OcrBand(int Top, int Bottom)
{
    internal int Height => Bottom - Top;

    internal static OcrBand Changes(byte[] previous, byte[] pixels, int width, int height)
    {
        int stride = checked(width * 4);
        int size = checked(stride * height);
        int prefix = previous.AsSpan(0, size).CommonPrefixLength(pixels.AsSpan(0, size));
        if (prefix == size) return default;
        int top = prefix / stride;
        int bottom = height;
        while (bottom > top + 1)
        {
            int offset = (bottom - 1) * stride;
            if (!previous.AsSpan(offset, stride).SequenceEqual(pixels.AsSpan(offset, stride))) break;
            bottom--;
        }
        return new(top, bottom);
    }

    internal bool Overlaps(OcrLine line) =>
        line.Bounds.Y < Bottom && line.Bounds.Y + line.Bounds.Height > Top;

    internal OcrBand Expand(int height, IReadOnlyList<OcrLine> lines)
    {
        // Оставляем место для контекста и не режем уже известные строки по краям.
        int top = Math.Max(0, Top - 64), bottom = Math.Min(height, Bottom + 64);
        bool expanded;
        do
        {
            if (bottom - top > height / 2) return new(0, height);
            expanded = false;
            foreach (var line in lines)
            {
                int y = line.Bounds.Y;
                int end = y + line.Bounds.Height;
                if (y >= bottom + 3 || end <= top - 3) continue;
                y = Math.Max(0, y - 10);
                end = Math.Min(height, end + 10);
                if (y < top) { top = y; expanded = true; }
                if (end > bottom) { bottom = end; expanded = true; }
            }
        } while (expanded);
        return new(top, bottom);
    }
}

internal sealed class FrameOcr(EnglishOcr ocr)
{
    internal IReadOnlyList<OcrLine> Lines { get; private set; } = [];
    internal int ScannedRows { get; private set; }
    private bool _light;
    private DialogueMarker? _marker;

    // previous соответствует Lines. После паузы, смены размера или режима ввода передаём null.
    internal async Task<bool> UpdateAsync(byte[]? previous, byte[] pixels, int width, int height,
        CancellationToken token, bool quiet)
    {
        token.ThrowIfCancellationRequested();
        var full = new OcrBand(0, height);
        var changes = previous == null ? full : OcrBand.Changes(previous, pixels, width, height);
        ScannedRows = 0;
        if (changes.Height == 0) return false;

        bool light = EnglishOcr.HasLightParagraph(pixels, width, height);
        // На фоне может идти анимация даже во время неподвижной фазы мигания.
        if (previous == null || light != _light) _marker = null;
        else
        {
            if (_marker == null || !_marker.StillVisible(previous, pixels, width))
                _marker = DialogueMarker.Find(Lines, previous, pixels, width, height, changes, light);
            if (_marker != null && _marker.OnlyChange(previous, pixels, width, changes)) return false;
        }

        var band = changes.Height < height / 2 && light == _light && EnglishOcr.Scale(width, height) == 1
            ? changes.Expand(height, Lines) : full;
        var rows = await ReadAsync(band);
        if (band != full)
        {
            // При обрезке новой строки или потере неизменного соседа перепроверяем весь кадр.
            if (rows.Any(r => band.Top > 0 && r.Bounds.Y <= band.Top + 2 ||
                              band.Bottom < height && r.Bounds.Y + r.Bounds.Height >= band.Bottom - 2) ||
                Lines.Any(old => band.Overlaps(old) &&
                    !rows.Any(r => r.Text == old.Text && Math.Abs(r.Bounds.Y - old.Bounds.Y) <= 3 &&
                                   Math.Abs(r.Bounds.X - old.Bounds.X) <= 3) &&
                    (!changes.Overlaps(old) || SamePixels(old.Bounds, previous!, pixels, width))))
                rows = await ReadAsync(full);
            else
                rows = Lines.Where(line => !band.Overlaps(line)).Concat(rows)
                    .OrderBy(line => line.Bounds.Y).ThenBy(line => line.Bounds.X).ToArray();
        }
        Lines = _marker?.Restore(rows) ?? rows;
        if (_marker != null && !Lines.Contains(_marker.Line)) _marker = null;
        if (Lines.Any(l => l.Text.EndsWith('V') || l.Text.EndsWith('v')))
            Lines = Lines.Select(l => DialogueMarker.TrimOutline(l, pixels, width)).ToArray();
        _light = light;
        return true;

        Task<IReadOnlyList<OcrLine>> ReadAsync(OcrBand area)
        {
            ScannedRows += area.Height;
            return ocr.ReadRowsAsync(pixels, width, height, area, token, quiet, light);
        }
    }

    // У соседних колонок одна высота. Мигающий значок справа не меняет текст слева.
    internal static bool SamePixels(Int32Rect box, byte[] previous, byte[] pixels, int width)
    {
        int bytes = box.Width * 4;
        for (int y = box.Y; y < box.Y + box.Height; y++)
        {
            int offset = (y * width + box.X) * 4;
            if (!previous.AsSpan(offset, bytes).SequenceEqual(pixels.AsSpan(offset, bytes))) return false;
        }
        return true;
    }
}
