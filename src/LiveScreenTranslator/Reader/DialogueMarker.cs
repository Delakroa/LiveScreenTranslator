using System.Windows;

namespace LiveScreenTranslator.Reader;

// Узнаём появление треугольника по разнице с кадром, в котором строка была читаема.
// При его исчезновении заново читаем текст под ним, даже если изменилось всего несколько пикселей.
internal sealed record DialogueMarker(OcrLine Line, Int32Rect Tail)
{
    internal static DialogueMarker? Find(IReadOnlyList<OcrLine> lines, byte[] before, byte[] after,
        int width, int height, OcrBand changes, bool light = false)
    {
        foreach (var line in lines)
        {
            var box = line.Bounds;
            int h = line.InkHeight > 0 ? line.InkHeight : box.Height;
            if (h is < 9 or > 128 || box.Height > h * 1.6 || box.Width < h ||
                box.Y - h / 4 >= changes.Bottom || box.Y + box.Height + h * 3 / 4 <= changes.Top)
                continue;

            var text = line.Text.AsSpan().TrimEnd("\"”’'".AsSpan());
            if (text.Length < 3 || text[^1] is not ('.' or '!' or '?' or '…') ||
                text.IndexOfAny("[]{}|%") >= 0 || text.IndexOfAnyInRange('0', '9') >= 0)
                continue;

            int end = box.X + box.Width, x = end - h / 2, y = Math.Max(0, box.Y - h / 4);
            var tail = new Int32Rect(x, y, Math.Min(width, end + 2 * h) - x,
                Math.Min(height, box.Y + box.Height + h * 3 / 4) - y);
            if (!Triangle(tail, end, h, before, after, width)) continue;

            // При смене страницы или другого слова на той же строке не переносим прежний текст.
            if (SameInk(new(box.X, box.Y, x - box.X, box.Height), before, after, width, light))
                return new DialogueMarker(line, tail);
        }
        return null;
    }

    private static bool Triangle(Int32Rect tail, int end, int h, byte[] before, byte[] after, int width)
    {
        // Изменившиеся штрихи должны образовать широкое основание вверху и узкий кончик внизу.
        // У буквы V нет горизонтального основания, а у прямоугольного курсора нет сужения.
        int top = -1, bottom = -1, left = 0, right = 0, tipLeft = 0, tipRight = 0;
        int baseWidth = 0, contrast = 0, pixels = 0;
        for (int y = tail.Y; y < tail.Y + tail.Height; y++)
        {
            int first = -1, last = -1, count = 0;
            int stop = tail.X + tail.Width;
            int background = Luma(after, 4 * (width * y + stop - 1));
            for (int x = tail.X; x < stop; x++)
            {
                int p = 4 * (width * y + x);
                int a = Luma(before, p), b = Luma(after, p);
                if (Math.Abs(b - a) < 56) continue;
                contrast += Math.Abs(b - background) - Math.Abs(a - background);
                if (first < 0) first = x;
                last = x;
                count++;
            }
            if (first < 0) continue;
            if (top < 0)
            {
                top = y;
                left = first;
                right = last;
            }
            // Лёгкая тень может расширить основание в первых трёх рядах.
            else if (bottom != y - 1 || y > top + 2 && (first < tipLeft - 2 || last > tipRight + 2))
                return false;
            if (y <= top + 2)
            {
                left = Math.Min(left, first);
                right = Math.Max(right, last);
                baseWidth = Math.Max(baseWidth, count);
            }
            pixels += count;
            tipLeft = first;
            tipRight = last;
            bottom = y;
        }
        int w = right - left + 1, rows = bottom - top + 1;
        // Контраст относительно соседнего фона растёт и для тёмного, и для светлого значка.
        return baseWidth * 4 >= 3 * w && contrast > 16 * pixels && left <= end + h / 2 && right >= end + 2 &&
            rows >= Math.Max(4, h / 5) && rows <= h && w >= rows && w <= h * 1.6 &&
            tipLeft > left && tipRight < right && (tipRight - tipLeft + 1) * 2 <= w;

        static int Luma(byte[] pixels, int i) => (pixels[i] + 2 * pixels[i + 1] + pixels[i + 2]) >> 2;
    }

    internal bool StillVisible(byte[] before, byte[] after, int width, bool light = false) =>
        SameInk(Tail, before, after, width, light) &&
        SameInk(Line.Bounds, before, after, width, light);

    // В тёмном абзаце сравниваем ровно те значения, которые видит OCR после фильтра.
    // Анимация под белыми буквами может менять исходные пиксели каждого кадра.
    private static bool SameInk(Int32Rect box, byte[] before, byte[] after, int width, bool light)
    {
        if (FrameOcr.SamePixels(box, before, after, width)) return true;
        if (!light) return false;
        for (int y = box.Y; y < box.Y + box.Height; y++)
        {
            int start = (width * y + box.X) * 4;
            for (int p = start; p < start + box.Width * 4; p += 4)
                if (EnglishOcr.LightInk(before, p) != EnglishOcr.LightInk(after, p)) return false;
        }
        return true;
    }

    internal bool OnlyChange(byte[] before, byte[] after, int width, OcrBand changes) =>
        changes.Top >= Tail.Y && changes.Bottom <= Tail.Y + Tail.Height &&
        FrameOcr.SamePixels(new(0, changes.Top, Tail.X, changes.Height), before, after, width) &&
        FrameOcr.SamePixels(new(Tail.X + Tail.Width, changes.Top, width - Tail.X - Tail.Width, changes.Height),
            before, after, width);

    // В другом месте экрана идёт анимация. Используем свежий OCR для всех остальных строк.
    internal IReadOnlyList<OcrLine> Restore(IReadOnlyList<OcrLine> rows)
    {
        var box = Line.Bounds;
        int matched = -1;
        for (int i = 0; i < rows.Count; i++)
        {
            var b = rows[i].Bounds;
            if (b.Y >= box.Y + box.Height || b.Y + b.Height <= box.Y ||
                b.X >= box.X + box.Width || b.X + b.Width <= box.X) continue;
            if (matched >= 0 || Math.Abs(b.Y - box.Y) > box.Height / 2 ||
                Math.Abs(b.X - box.X) > box.Height / 2 || b.X + b.Width > Tail.X + Tail.Width ||
                b.Height > box.Height * 1.5) return rows;
            matched = i;
        }
        if (matched < 0)
            return rows.Append(Line).OrderBy(l => l.Bounds.Y).ThenBy(l => l.Bounds.X).ToArray();
        if (rows[matched] == Line) return rows;
        var restored = rows.ToArray();
        restored[matched] = Line;
        return restored;
    }
}
