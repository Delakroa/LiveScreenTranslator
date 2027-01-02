using System.Globalization;
using System.Text;

namespace LiveScreenTranslator.Reader;

// Только полное совпадение короткой команды. Внутри реплик слова не подменяем.
internal static class GameGlossary
{
    private static readonly Dictionary<string, string> Terms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["New Game"] = "Новая игра", ["Continue"] = "Продолжить", ["Resume"] = "Продолжить",
        ["Load Game"] = "Загрузить игру", ["Save Game"] = "Сохранить игру",
        ["Load"] = "Загрузить", ["Save"] = "Сохранить", ["Quit"] = "Выйти", ["Exit"] = "Выход",
        ["Return to Title"] = "В главное меню", ["Settings"] = "Настройки", ["Options"] = "Настройки",
        ["Controls"] = "Управление", ["Controller Controls"] = "Управление геймпадом",
        ["Keyboard Controls"] = "Управление с клавиатуры", ["Controller Settings"] = "Настройки геймпада",
        ["Customize"] = "Настроить", ["Menu"] = "Меню", ["Main Menu"] = "Главное меню",
        ["Pause"] = "Пауза", ["Retry"] = "Повторить", ["Confirm"] = "Подтвердить",
        ["Cancel"] = "Отмена", ["Select"] = "Выбор", ["Move"] = "Движение",
        ["Run"] = "Бег", ["Walk"] = "Ходьба", ["Jump"] = "Прыжок",
        ["Talk"] = "Говорить", ["Interact"] = "Взаимодействовать", ["Examine"] = "Осмотреть",
        ["Attack"] = "Атака", ["Defend"] = "Защита", ["Flee"] = "Сбежать", ["Escape"] = "Сбежать",
        ["Equip"] = "Экипировать", ["Equipment"] = "Снаряжение", ["Inventory"] = "Инвентарь",
        ["Items"] = "Предметы", ["Key Items"] = "Ключевые предметы",
        ["Open Key Item Window"] = "Открыть ключевые предметы",
        ["Character"] = "Персонаж", ["Choose Character"] = "Выбрать персонажа",
        ["Select Character"] = "Выбрать персонажа", ["Change Character"] = "Сменить персонажа",
        ["Change Lead Character"] = "Сменить лидера отряда", ["Party"] = "Отряд",
        ["Change View"] = "Сменить вид", ["Camera"] = "Камера", ["Map"] = "Карта",
        ["In the Field"] = "На карте", ["In Battle"] = "В бою",
        ["Battle Speed"] = "Скорость боя", ["Low-Speed Mode"] = "Замедление",
        ["High-Speed Mode"] = "Ускорение", ["Auto-Battle"] = "Автобой",
        ["Battle Boosts"] = "Усиления в бою", ["No Random Battles"] = "Без случайных боёв",
        ["Open Door"] = "Открыть дверь", ["Close Door"] = "Закрыть дверь"
    };

    internal static string? Lookup(string text)
    {
        if (text.Length is < 2 or > 60)
            return null;
        string key = string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Replace('–', '-').Replace('‑', '-').TrimEnd('.');
        if (key.Any(c => c > 127))
        {
            // В декоративном шрифте OCR иногда добавляет диакритику к латинским буквам.
            key = string.Concat(key.Normalize(NormalizationForm.FormD)
                .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
        }
        if (Terms.TryGetValue(key, out string? full))
            return full;
        var pair = key.Split('/', StringSplitOptions.TrimEntries);
        if (pair.Length == 2 && Terms.TryGetValue(pair[0], out var first) && Terms.TryGetValue(pair[1], out var second))
            return $"{first} / {second.ToLowerInvariant()}";
        int space = key.IndexOf(' ');
        if (space > 0 && key[..space] is "ESC" or "Esc" or "Tab" or "Enter" or "Shift" or "Ctrl" &&
            Terms.TryGetValue(key[(space + 1)..], out var action))
            return $"{action} ({key[..space]})";
        return null;
    }
}
