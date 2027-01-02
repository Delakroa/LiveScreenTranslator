using System.Windows;

namespace LiveScreenTranslator.Reader;

// Узнаём появление треугольника по разнице с кадром, в котором строка была читаема.
// При его исчезновении заново читаем текст под ним, даже если изменилось всего несколько пикселей.
internal sealed class DialogueMarker
{
    internal OcrLine Line { get; }
    private Int32Rect Tail { get; }

    // Сравниваем фазы с исходным фоном. При плавном мигании два соседних
    // кадра могут отличаться едва заметно, а при движении меняются сразу оба края.
    private readonly byte[] _background;
    private readonly byte[] _prefix;
    private readonly bool _light;

    private DialogueMarker(OcrLine line, Int32Rect tail, byte[] before, int width, bool light)
    {
        Line = line;
        Tail = tail;
        _light = light;
        var box = line.Bounds;
        _prefix = new byte[(tail.X - box.X) * box.Height];
        int i = 0;
        for (int y = box.Y; y < box.Y + box.Height; y++)
        for (int x = box.X; x < tail.X; x++)
            _prefix[i++] = InkValue(before, 4 * (width * y + x));
        _background = new byte[tail.Width * tail.Height];
        for (int dy = 0; dy < tail.Height; dy++)
        for (int dx = 0; dx < tail.Width; dx++)
            _background[dy * tail.Width + dx] = (byte)Luma(before, 4 * (width * (tail.Y + dy) + tail.X + dx));
    }

    private static bool Candidate(ReadOnlySpan<char> text, bool requirePunctuation = false)
    {
        text = text.TrimEnd("\"”’'".AsSpan());
        if (text.Length < 3 || text.IndexOfAny("[]{}|%") >= 0 || text.IndexOfAnyInRange('0', '9') >= 0)
            return false;
        if (text[^1] is '.' or '!' or '?' or '…' or ':' or ';' or ',') return true;
        return !requirePunctuation && text.Contains(' ') && char.IsAsciiLetter(text[^1]) && char.IsAsciiLetter(text[^2]);
    }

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

            if (!Candidate(line.Text)) continue;

            int end = box.X + box.Width, x = end - h / 2, y = Math.Max(0, box.Y - h / 4);
            var tail = new Int32Rect(x, y, Math.Min(width, end + 2 * h) - x,
                Math.Min(height, box.Y + box.Height + h * 3 / 4) - y);
            if (FrameOcr.SamePixels(tail, before, after, width) || !Triangle(tail, end, h, before, after, width))
                continue;

            // При смене страницы или другого слова на той же строке не переносим прежний текст.
            var marker = new DialogueMarker(line, tail, before, width, light);
            if (marker.SameInk(after, width)) return marker;
        }
        return null;
    }

    // Если захват начался с яркой фазы, Windows иногда дописывает V прямо
    // к пунктуации. Без опорного кадра требуем верхнюю перекладину и полый
    // контур с наклонным правым краем. Обычная клавиша V остаётся в тексте.
    internal static OcrLine TrimOutline(OcrLine line, byte[] pixels, int width)
    {
        if (line.Text.Length < 5 || line.Text[^1] is not ('v' or 'V') ||
            !Candidate(line.Text.AsSpan(0, line.Text.Length - 1), requirePunctuation: true)) return line;

        var box = line.Bounds;
        int h = line.InkHeight, end = box.X + box.Width;
        if (h is < 12 or > 128 || box.Height > h * 1.6 || box.Width < 3 * h || end + h / 4 >= width)
            return line;

        bool Ink(int x, int y) => Math.Abs(Luma(pixels, 4 * (width * y + x)) -
            Luma(pixels, 4 * (width * y + end + h / 4))) >= 64;

        for (int y = box.Y; y < box.Y + box.Height / 2; y++)
        {
            int right = end;
            while (right > end - h / 5 && !Ink(right - 1, y)) right--;
            int left = right;
            while (left > end - 2 * h && Ink(left - 1, y)) left--;
            int span = right - left;
            if (span < h * .65 || span > h * 1.4 || y + 2 * span / 3 >= box.Y + box.Height) continue;

            // Сверху вниз край должен сместиться к середине основания.
            bool outline = true;
            for (int i = 1; i <= 3; i++)
            {
                int row = y + i * span / 5;
                int edge = right;
                while (edge > left + span / 2 && !Ink(edge - 1, row)) edge--;
                if (Math.Abs(right - edge - i * span / 9) > span / 10 ||
                    i <= 2 && Ink(left + span / 2, row))
                {
                    outline = false;
                    break;
                }
            }
            if (!outline) continue;
            // Учитываем возможное наложение левой части контура на знак препинания.
            box.Width = left + span / 4 - box.X;
            return line with { Text = line.Text[..^1], Bounds = box };
        }
        return line;
    }

    private static int Luma(byte[] pixels, int i) => (pixels[i] + 2 * pixels[i + 1] + pixels[i + 2]) >> 2;

    private static bool Triangle(Int32Rect tail, int end, int h, byte[] before, byte[] after, int width,
        byte[]? backgroundPatch = null)
    {
        // Изменившиеся штрихи должны образовать широкое основание вверху и узкий кончик внизу.
        // Полый шеврон шире и ниже буквы V, его диагонали толще тонких штрихов.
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
                int a = backgroundPatch == null ? Luma(before, p) :
                    backgroundPatch[(y - tail.Y) * tail.Width + x - tail.X];
                int b = Luma(after, p);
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
            // Левый штрих местами сливается с буквой. За краем строки обе стороны
            // должны сужаться, на самой букве надёжно виден только правый штрих.
            else if (bottom != y - 1 || y > top + 2 && (first > end && first < tipLeft - 2 || last > tipRight + 2))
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
        bool chevron = w * 4 >= 5 * rows && rows <= h * .8 && pixels >= rows * 4 &&
            right - tipRight >= rows / 2 && left < end;
        return (baseWidth * 4 >= 3 * w || chevron) && contrast > 16 * pixels && left <= end + h / 2 && right >= end + 2 &&
            rows >= Math.Max(4, h / 5) && rows <= h && w >= rows && w <= h * 1.6 &&
            tipLeft > left && tipRight < right && (tipRight - tipLeft + 1) * 2 <= w;
    }

    internal bool StillVisible(byte[] before, byte[] after, int width)
    {
        var box = Line.Bounds;
        if (!SameInk(after, width)) return false;
        return FrameOcr.SamePixels(Tail, before, after, width) ||
            Triangle(Tail, box.X + box.Width, Line.InkHeight > 0 ? Line.InkHeight : box.Height,
                before, after, width, _background);
    }

    private byte InkValue(byte[] frame, int p) => _light ? EnglishOcr.LightInk(frame, p) : (byte)Luma(frame, p);

    // Слабое изменение сглаживания допустимо, но постепенная смена букв
    // на месте должна сбросить перевод. Сравниваем с началом мигания.
    private bool SameInk(byte[] after, int width)
    {
        var box = Line.Bounds;
        int i = 0, tolerance = _light ? 80 : 32;
        for (int y = box.Y; y < box.Y + box.Height; y++)
        for (int x = box.X; x < Tail.X; x++)
            if (Math.Abs(_prefix[i++] - InkValue(after, 4 * (width * y + x))) > tolerance) return false;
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
