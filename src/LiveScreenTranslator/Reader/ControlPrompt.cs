using System.Text.RegularExpressions;

namespace LiveScreenTranslator.Reader;

// Разбираем только целую команду. Храним обозначения клавиш в том виде, в котором их прочитала Windows.
internal sealed partial record ControlPrompt(string Command, string Action, string Ending)
{
    private const string Button = @"\[[A-Za-z0-9][A-Za-z0-9 +_-]{0,20}\]";

    // У отдельной кнопки нет действия для перевода. Оставляем её на месте даже без словаря.
    [GeneratedRegex(@"\A" + Button + @"(?: *\+ *" + Button + @")*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Keys();

    internal static bool IsBinding(string text) => text.Length is >= 3 and <= 240 && text[0] == '[' && Keys().IsMatch(text);

    [GeneratedRegex(@"^(?:while holding (?<held>" + Button + @"),? )?" +
        @"(?<verb>press and hold|press|hold|tap|release) (?<key>" + Button + @"(?: *\+ *" + Button + @")*)" +
        @"(?<twice> twice)?(?: to (?<action>[a-z][a-z0-9 ',’\-]*))?(?<end>[.!]?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    private static readonly Dictionary<string, string> Actions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jump"] = "прыгнуть", ["roll"] = "сделать перекат", ["dodge"] = "уклониться",
        ["sprint"] = "бежать", ["run"] = "бежать", ["crouch"] = "присесть",
        ["interact"] = "взаимодействовать", ["talk"] = "поговорить", ["examine"] = "осмотреть",
        ["pick up"] = "подобрать", ["use"] = "использовать", ["revive"] = "оживить",
        ["attack"] = "атаковать", ["block"] = "блокировать", ["parry"] = "парировать",
        ["aim"] = "прицелиться", ["fire"] = "выстрелить", ["shoot"] = "выстрелить",
        ["reload"] = "перезарядить оружие", ["fire the arrow"] = "выпустить стрелу",
        ["open inventory"] = "открыть инвентарь", ["open the inventory"] = "открыть инвентарь",
        ["open map"] = "открыть карту", ["open the map"] = "открыть карту",
        ["confirm"] = "подтвердить", ["cancel"] = "отменить", ["continue"] = "продолжить",
        ["skip"] = "пропустить", ["pause"] = "приостановить игру"
    };

    internal static ControlPrompt? Parse(string original)
    {
        if (original.Length > 240 || !original.Contains('[')) return null;
        var m = Pattern().Match(original.Trim());
        if (!m.Success) return null;
        bool twice = m.Groups["twice"].Success;
        string verb = m.Groups["verb"].Value.ToLowerInvariant() switch
        {
            "press" or "tap" => twice ? "дважды нажмите" : "нажмите",
            _ when twice => "",
            "press and hold" => "нажмите и удерживайте",
            "hold" => "удерживайте",
            "release" => "отпустите",
            _ => ""
        };
        if (verb.Length == 0) return null;
        string command = m.Groups["held"].Success
            ? $"Удерживая {m.Groups["held"].Value}, {verb}"
            : char.ToUpperInvariant(verb[0]) + verb[1..];
        return new ControlPrompt($"{command} {m.Groups["key"].Value}",
            m.Groups["action"].Value.Trim(), m.Groups["end"].Value);
    }

    internal string? Lookup() => Action.Length == 0 ? Command + Ending :
        Actions.TryGetValue(Action, out string? action) ? Compose(action) : null;

    // Для незнакомого действия даём модели контекст инфинитива. Кнопки в модель не попадают.
    internal string ModelText => $"To {Action}.";

    internal string WithModelAnswer(string answer)
    {
        string action = answer.Trim().TrimEnd('.');
        if (action.StartsWith("Чтобы ", StringComparison.OrdinalIgnoreCase))
            action = action[6..].TrimStart();
        string verb = action.Split(' ', 2)[0].ToLowerInvariant();
        if (verb.Length < 3 || !(verb.EndsWith("ть") || verb.EndsWith("ти") || verb.EndsWith("чь")
            || verb.EndsWith("ться") || verb.EndsWith("тись") || verb.EndsWith("чься")))
            return "";
        return Compose(char.ToLowerInvariant(action[0]) + action[1..]);
    }

    private string Compose(string action) => $"{Command}, чтобы {action}{Ending}";
}
