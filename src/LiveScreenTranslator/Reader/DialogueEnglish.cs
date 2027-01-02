using System.Text.RegularExpressions;

namespace LiveScreenTranslator.Reader;

// Перефразируем только для модели. На экране и при проверке чисел остаётся исходная реплика.
internal static class DialogueEnglish
{
    private static readonly Regex Command = new(@"^\s*(?:press|hold|tap|release|while holding)\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Gerund = new(
        @"\b(doin|standin|waitin|comin|headin|tellin|sayin|lookin|goin|tryin|talkin|walkin|runnin)['’](?!\w)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool EndsInClippedVerb(string text)
    {
        if (text.Length == 0 || text[^1] is not ('’' or '\'')) return false;
        return Gerund.IsMatch(text[(text.LastIndexOf(' ') + 1)..]);
    }

    internal static string Normalize(string text)
    {
        if (text.Length < 5 || text.AsSpan().IndexOfAny("[]{}|%") >= 0 || Command.IsMatch(text))
            return text;

        // Произвольное окончание in’ может оказаться частью имени или концом цитаты.
        if (text.Contains('’'))
            text = Regex.Replace(text, @"(?<=[a-zA-Z])’(?=(?:s|t|m|ve|re|ll|d)\b)", "'");
        if (text.Contains('’') || text.Contains('\''))
            text = Gerund.Replace(text, "$1g");

        // Сначала проверяем длинную идиому. В сочетании «stopped dead ahead»
        // слово dead относится к направлению движения, а не к остановке.
        text = Regex.Replace(text, @"\bstopped dead in (?:my|your|his|her|its|our|their) tracks\b", "froze in place");
        text = Regex.Replace(text, @"\bstopped dead(?=[.,!?…;:]|$)", "stopped abruptly");
        text = Regex.Replace(text, @"\bknocked the wind out of\b", "knocked the breath out of");
        text = Regex.Replace(text, @", (?:with )?the wind knocked (?:clean |right )?out of (?:me|her|him|us|them)(?=[.!?…]|$)",
            ", unable to breathe");
        text = Regex.Replace(text, @"\b(get|got) ((?:quickly |slowly |nimbly )?)back to (?:my|your|his|her|its|our|their) feet\b",
            m => m.Groups[2].Value + (m.Groups[1].Value == "get" ? "stand" : "stood") + " up again");
        text = Regex.Replace(text, @"\b(to|and|will|can|must|might|could|should|would|[Tt]hey|[Ww]e|[Yy]ou|I) square off with\b",
            "$1 confront");
        text = Regex.Replace(text, @"\bsquared off with\b", "confronted");
        text = Regex.Replace(text, @"\bscouting party\b", "scouting group");
        text = Regex.Replace(text, @"\braiding party\b", "group of raiders");
        return Regex.Replace(text, @"^(\s*[""“‘']?)Look lively(?=[!,])", "$1Hurry up");
    }
}
