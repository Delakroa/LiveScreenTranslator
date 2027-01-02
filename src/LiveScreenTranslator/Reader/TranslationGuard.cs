using System.Text.RegularExpressions;

namespace LiveScreenTranslator.Reader;

internal static class TranslationGuard
{
    // Сначала берём скобки целиком, чтобы цифры в [F2] и {0:0.00} не стали числами.
    // Одиночные скобки тоже попадают в проверку, в том числе при ошибке OCR.
    private static readonly Regex Token = new(
        @"\[[^\[\]{}]*\]|\{[^\[\]{}]*\}|[\[\]{}]|(?<=\])\s*\+(?=\s*\[)|(?:[+−-]\s*)?[0-9]+(?:[.,][0-9]+)?(?:\s*%)?|%");

    internal static bool PreservesTokens(string original, string translation)
    {
        var expected = ReadTokens(original);
        if (expected is null) return false;

        // Если в источнике нет явных чисел, допустим перевод «two books» как «2 книги».
        bool allowDigits = expected.All(t => t[0] is '[' or '{' or '%');
        var actual = ReadTokens(translation, allowDigits);
        return actual is not null && expected.SequenceEqual(actual, StringComparer.Ordinal);
    }

    private static List<string>? ReadTokens(string text, bool skipPlainNumbers = false)
    {
        var result = new List<string>();
        foreach (Match match in Token.Matches(text))
        {
            string value = match.Value;
            if (value[0] is '[' or ']' or '{' or '}')
            {
                if (value.Length < 3 || value.AsSpan(1, value.Length - 2).Trim().IsEmpty)
                    return null;
                result.Add(value);
            }
            else if (!skipPlainNumbers || !char.IsAsciiDigit(value[0]) || value.EndsWith('%'))
            {
                // Допускаем «− 2,5 %» вместо «-2.5%», не меняя текст самого перевода.
                result.Add(Regex.Replace(value, @"\s+", "").Replace('−', '-').Replace(',', '.'));
            }
        }
        return result;
    }
}
