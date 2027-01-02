using System.Text.RegularExpressions;

namespace LiveScreenTranslator.Reader;

internal static class TranslationGuard
{
    private const string Sign = @"(?:[+−-]\s*|–)?";
    private const string Percent = @"(?:\s*%)?";

    // Дефис между цифрами задаёт интервал. В «3 -5» и «3 − 5» минус относится ко второму числу.
    private const string Range = @"(?<range>(?<=[0-9%])(?:-|[ \u00A0\u202F]*[–—][ \u00A0\u202F]*|\s+(?i:до|to)\s+)(?=[0-9]))";
    private const string EnglishThousands = @"(?<grouped>[1-9][0-9]{0,2}(?:,[0-9]{3})+(?![0-9]|,[0-9])(?:\.[0-9]+)?)";
    private static readonly Regex SpacedNumber = new(@"\G" + Sign +
        @"[1-9][0-9]{0,2}(?:[ \u00A0\u202F\u2009][0-9]{3})+(?![0-9])(?:[.,][0-9]+)?" + Percent);

    // Сначала берём скобки целиком, чтобы цифры в [F2] и {0:0.00} не стали числами.
    // Одиночные скобки тоже попадают в проверку, в том числе при ошибке OCR.
    private static readonly Regex Token = new(
        @"\[[^\[\]{}]*\]|\{[^\[\]{}]*\}|[\[\]{}]|(?<=\])\s*\+(?=\s*\[)|(?<=[0-9])\+(?!\s*[0-9])|" + Range + "|" +
        Sign + "(?:" + EnglishThousands + @"|[0-9]+(?:[.,][0-9]+)?)" + Percent + "|%");

    internal static bool PreservesTokens(string original, string translation)
    {
        var expected = ReadTokens(original);
        if (expected is null) return false;

        // Если в источнике нет явных чисел, допустим перевод «two books» как «2 книги».
        bool allowDigits = expected.All(t => t[0] is '[' or '{' or '%');
        var actual = ReadTokens(translation, expected, allowDigits);
        return actual is not null && expected.SequenceEqual(actual, StringComparer.Ordinal);
    }

    private static List<string>? ReadTokens(string text, List<string>? expected = null, bool skipPlainNumbers = false)
    {
        var result = new List<string>();
        int next = 0;
        while (Token.Match(text, next) is { Success: true } match)
        {
            next = match.Index + match.Length;
            if (match.Groups["range"].Success)
            {
                result.Add("–");
                continue;
            }
            string value = match.Value;
            if (value[0] is '[' or ']' or '{' or '}')
            {
                if (value.Length < 3 || value.AsSpan(1, value.Length - 2).Trim().IsEmpty)
                    return null;
                result.Add(value);
            }
            else if (!skipPlainNumbers || !char.IsAsciiDigit(value[0]) || value.EndsWith('%'))
            {
                value = Compact(value);
                // Сохраняем запятые английских тысяч в эталоне. В русском «1,250» может
                // повторять исходное «1,250» или обозначать дробь «1.250», но не заменять «1250».
                if (expected == null && !match.Groups["grouped"].Success)
                    value = value.Replace(',', '.');
                else if (expected != null && result.Count < expected.Count && value != expected[result.Count])
                {
                    string wanted = expected[result.Count].Replace(",", "");
                    if (value.Replace(',', '.') != wanted)
                    {
                        // Пробелы между тройками допустимы только внутри одного ожидаемого числа.
                        var grouped = SpacedNumber.Match(text, match.Index);
                        if (!grouped.Success || Compact(grouped.Value).Replace(',', '.') != wanted)
                            return null;
                        next = grouped.Index + grouped.Length;
                    }
                    value = expected[result.Count];
                }
                result.Add(value);
            }
        }
        return result;
    }

    private static string Compact(string value) => Regex.Replace(value, @"\s+", "").Replace('−', '-').Replace('–', '-');
}
