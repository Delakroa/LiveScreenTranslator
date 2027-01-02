using System.Text.RegularExpressions;

namespace LiveScreenTranslator.Reader;

// Speaker нужен только для различения реплик в сеансе. Body == "" у отдельной подписи.
internal readonly record struct SpeakerHint(string? Speaker, string? Gender, string? Body = null, string? Label = null);

internal sealed class SpeakerContext(CharacterNames names)
{
    private const string Word = @"[A-Z][A-Za-z]{0,20}(?:['’-][A-Za-z]{1,14})?";
    private static readonly Regex Name = new(@"\A(?:(?:" + Word + @"|Mr\.|Mrs\.|Ms\.|Dr\.) )?" + Word + @"\z");
    private static readonly HashSet<string> Headings = new(StringComparer.OrdinalIgnoreCase)
    {
        "HP", "MP", "XP", "AP", "SP", "EXP", "Level", "LV", "Gold", "Time", "Score", "Points",
        "Damage", "Health", "Power", "Speed", "Bonus", "Cost", "Price", "Total", "Remaining",
        "Quest", "Mission", "Objective", "Task", "Goal", "Reward", "Rewards", "Hint", "Tip", "Tips",
        "Help", "Warning", "Alert", "Error", "Message", "Note", "System", "Status", "Result", "Name",
        "Description", "Action", "Options", "Item", "Location", "Chapter", "Day", "Round", "Tutorial",
        "Mode", "Settings", "Difficulty", "Volume", "Audio", "Video", "Language", "Resolution",
        "Display", "Brightness", "Graphics", "Controls", "Subtitles", "Quality", "Sound", "Music",
        "Press", "Hold", "Click", "Version", "Current", "Next", "New", "Your", "My", "The",
        "He", "She", "It", "This", "That", "Who", "What", "Where", "When", "How"
    };

    // Сохраняем только явное утверждение с завершённым сказуемым. "Mira said she ..."
    // и "Mira took her ..." не указывают, к кому относится местоимение.
    private static readonly Regex Identity = new(
        @"\A(?:(?:I am|I['’]m)|(?<name>" + Word + @"(?: " + Word + @")?) is) " +
        @"(?:a|an|the|my|his|her|your|their|our) (?<role>[a-zA-Z]+)[.!](?:\s|\z)");
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "Guard", "Captain", "Doctor", "Soldier", "Merchant", "Stranger", "Villager", "Voice",
        "Unknown", "Traveler", "Traveller", "Child", "Knight", "Sailor", "Narrator", "Player"
    };

    // null в словаре означает противоречие. Повторный кадр его не снимает.
    private readonly Dictionary<string, string?> _known = new(StringComparer.Ordinal);

    internal static bool TrySplit(string text, out string label, out string body)
    {
        label = body = "";
        int colon = text.IndexOf(':');
        if (colon is < 2 or > 40) return false;
        string name = text[..colon].Trim();
        string rest = text[(colon + 1)..].Trim();
        if (!IsName(name) || rest.Length > 0 && !IsSpeech(rest)) return false;
        label = name + ":";
        body = rest;
        return true;
    }

    private static bool IsName(string name) =>
        name.Length >= 2 && Name.IsMatch(name) && !name.Split(' ').Any(Headings.Contains) &&
        GameGlossary.Lookup(name) == null;

    private static bool IsSpeech(string text) =>
        text.Length > 0 && !char.IsAsciiDigit(text[0]) && text.Any(char.IsAsciiLetter) &&
        text.AsSpan().IndexOfAny("[]{}|:@%") < 0 && GameGlossary.Lookup(text) == null;

    private static string? RoleGender(string role) => role.TrimEnd('.').ToUpperInvariant() switch
    {
        "MR" or "SIR" or "LORD" or "KING" or "PRINCE" or "DUKE" or "FATHER" or "BROTHER" or
        "BOY" or "MAN" or "SON" or "HUSBAND" or "UNCLE" or "GRANDFATHER" => "m",
        "MS" or "MRS" or "MISS" or "LADY" or "QUEEN" or "PRINCESS" or "DUCHESS" or "MOTHER" or
        "SISTER" or "GIRL" or "WOMAN" or "DAUGHTER" or "WIFE" or "AUNT" or "GRANDMOTHER" => "f",
        _ => null
    };

    // Устойчивые названия ролей можно перевести без передачи подписи модели.
    // Имена и составные подписи без записи в профиле сохраняем в их исходном виде.
    private static string? RoleName(string name) => name switch
    {
        "KING" => "Король", "QUEEN" => "Королева", "PRINCE" => "Принц", "PRINCESS" => "Принцесса",
        "DUKE" => "Герцог", "DUCHESS" => "Герцогиня", "GUARD" => "Страж", "CAPTAIN" => "Капитан",
        "FATHER" => "Отец", "MOTHER" => "Мать", "BROTHER" => "Брат", "SISTER" => "Сестра",
        "BOY" => "Мальчик", "GIRL" => "Девочка", "MAN" => "Мужчина", "WOMAN" => "Женщина",
        "MERCHANT" => "Торговец", "SOLDIER" => "Солдат", "VOICE" => "Голос", "NARRATOR" => "Рассказчик",
        _ => null
    };

    internal SpeakerHint[] Resolve(TextBlockGroup[] groups)
    {
        var hints = new SpeakerHint[groups.Length];
        for (int i = 0; i < groups.Length; i++)
        {
            if (!TrySplit(groups[i].Text, out var label, out var body)) continue;
            string speaker = label[..^1].ToUpperInvariant();
            if (body.Length == 0)
            {
                int next = Below(groups, i);
                if (next < 0) continue;
                // Две подписи, претендующие на одну фразу, не дают надёжной атрибуции.
                if (hints[next].Speaker != null) hints[next] = new("", null);
                else hints[next] = new(speaker, null);
            }
            hints[i] = new(speaker, null, body, label);
        }

        // Сначала разбираем все утверждения кадра. Подсказка не зависит от порядка выдачи OCR.
        for (int i = 0; i < groups.Length; i++)
        {
            var hint = hints[i];
            string text = hint.Body ?? groups[i].Text;
            if (text.Length > 1200 || text.AsSpan().IndexOfAny("[]{}|:\"“”") >= 0) continue;
            var match = Identity.Match(text);
            if (!match.Success || RoleGender(match.Groups["role"].Value) is not { } gender) continue;
            if (match.Groups["name"].Success)
            {
                string name = match.Groups["name"].Value;
                if (IsName(name)) Remember(name.ToUpperInvariant(), gender);
            }
            else
            {
                if (hint.Speaker != null) Remember(hint.Speaker, gender);
                hints[i] = hint with { Gender = gender };
            }
        }

        for (int i = 0; i < groups.Length; i++)
        {
            var hint = hints[i];
            if (hint.Speaker == "")
            {
                hints[i] = default;
                continue;
            }
            if (hint.Speaker is not { } speaker)
            {
                // На соседнюю неподписанную фразу не переносим последнего говорящего.
                string text = groups[i].Text;
                bool mayBeSpeech = text.Contains(':') || text.Length > 0 && text[0] is '"' or '“' or '‘' or '\'' or '—' or '–';
                hints[i] = hint with { Gender = hint.Gender ?? (mayBeSpeech ? null : names.NarratorGender) };
                continue;
            }
            var (manual, russian) = names.Speaker(speaker);
            russian ??= RoleName(speaker);
            string? gender = RoleGender(speaker.Split(' ')[0]);
            if (_known.TryGetValue(speaker, out var known))
                gender = gender != null && gender != known ? null : known;
            else if (hint.Gender != null)
                gender = gender != null && gender != hint.Gender ? null : hint.Gender;
            hints[i] = hint with
            {
                Gender = manual ?? gender,
                Label = hint.Label != null && russian != null ? russian + ":" : hint.Label
            };
        }
        return hints;
    }

    private void Remember(string speaker, string gender)
    {
        // Безымянный страж в другой сцене может оказаться другим персонажем.
        if (speaker.Length == 0 || Generic.Contains(speaker) || RoleGender(speaker) != null) return;
        if (_known.TryGetValue(speaker, out var previous))
        {
            if (previous != gender) _known[speaker] = null;
        }
        else if (_known.Count < 64) _known.Add(speaker, gender);
    }

    private static int Below(TextBlockGroup[] groups, int index)
    {
        if (groups[index].Lines is not [var label]) return -1;
        var a = label.Bounds;
        int result = -1, nearest = int.MaxValue;
        bool ambiguous = false;
        for (int i = 0; i < groups.Length; i++)
        {
            if (i == index || groups[i].Lines.Length == 0) continue;
            var b = groups[i].Lines[0].Bounds;
            int h = Math.Min(a.Height, b.Height);
            int gap = b.Y - a.Y - a.Height;
            if (h <= 0 || Math.Max(a.Height, b.Height) > 2 * h || gap < -h / 4 || gap > 1.5 * h)
                continue;
            if (Math.Abs(a.X - b.X) > 1.5 * h && Math.Abs((a.X - b.X) + (a.Width - b.Width) / 2.0) > h)
                continue;
            if (Math.Abs(b.Y - nearest) <= h / 2) ambiguous = true;
            else if (b.Y < nearest)
            {
                nearest = b.Y;
                result = i;
                ambiguous = false;
            }
        }
        return result >= 0 && !ambiguous && IsSpeech(groups[result].Text) ? result : -1;
    }
}
