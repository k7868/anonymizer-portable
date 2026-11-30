using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AnonymizerPortable.Core;

/// <summary>
/// Генерирует замены для сущностей и обеспечивает согласованность:
/// одно и то же значение одного типа всегда получает одну и ту же замену.
///
/// Каждая замена содержит короткий стабильный хеш. Это решает две задачи:
/// 1) уникальность значений в кэше сводных таблиц Excel;
/// 2) возможность точного обратного восстановления даже после правки таблицы.
/// </summary>
public sealed class EntityLinker
{
    private readonly Dictionary<string, string> _map;
    private readonly Dictionary<string, string> _reverse = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _variants = new(StringComparer.Ordinal);
    private readonly Dictionary<EntityType, int> _counters = new();
    private readonly AnonymizationMode _mode;
    private readonly bool _consistent;
    private readonly int _dateShiftDays;

    /// <summary>Сдвиг дат по умолчанию (два года назад) — совпадает с числовыми датами Excel.</summary>
    public const int DefaultDateShiftDays = -731;

    private static readonly Regex PseudonymPattern = new(
        @"^\[(?<type>.+)_(?<number>\d+)(?:~[0-9A-F]+)?\]$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public EntityLinker(
        AnonymizationMode mode,
        bool consistent = true,
        IReadOnlyDictionary<string, string>? existingMap = null,
        int dateShiftDays = DefaultDateShiftDays)
    {
        _mode = mode;
        _consistent = consistent;
        _dateShiftDays = dateShiftDays;
        _map = existingMap is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(existingMap, StringComparer.Ordinal);

        // Восстанавливаем счётчики, чтобы новые псевдонимы не дублировались.
        foreach (var value in _map.Values)
        {
            var match = PseudonymPattern.Match(value);
            if (!match.Success)
            {
                continue;
            }

            var typeName = match.Groups["type"].Value;
            foreach (EntityType type in Enum.GetValues<EntityType>())
            {
                if (string.Equals(EntityTypeNames.Of(type), typeName, StringComparison.Ordinal)
                    && int.TryParse(match.Groups["number"].Value, out var n))
                {
                    _counters[type] = Math.Max(_counters.GetValueOrDefault(type), n);
                }
            }
        }
    }

    public IReadOnlyDictionary<string, string> Map => _map;

    /// <summary>Замена → исходное значение. Используется для обратного восстановления.</summary>
    public IReadOnlyDictionary<string, string> Replacements => _reverse;

    /// <summary>
    /// Замена → все встреченные варианты исходного значения (например, «79991234567»
    /// и «+7 999 123-45-67»). Позволяет вернуть ячейке её исходный вид.
    /// </summary>
    public IReadOnlyDictionary<string, List<string>> Variants => _variants;

    public string GetReplacement(Entity entity)
    {
        // Даты не превращаем в токены: сдвигаем на фиксированное число дней,
        // сохраняя формат. Так предпросмотр и результат выглядят как настоящие даты.
        if (entity.Type == EntityType.Date && _dateShiftDays != 0)
        {
            string? shiftedDate = null;
            if (PiiRules.TryShiftDateText(entity.Value, _dateShiftDays, out var exactDate))
            {
                shiftedDate = exactDate;
            }
            else if (PiiRules.ShiftDatesInText(entity.Value, _dateShiftDays, out var withinText))
            {
                shiftedDate = withinText;
            }

            if (shiftedDate is not null)
            {
                var dateKey = KeyOf(entity);
                if (_consistent && _map.TryGetValue(dateKey, out var existingDate))
                {
                    Remember(existingDate, entity.Value);
                    return existingDate;
                }

                if (_consistent)
                {
                    _map[dateKey] = shiftedDate;
                }

                Remember(shiftedDate, entity.Value);
                return shiftedDate;
            }
        }

        var key = KeyOf(entity);
        if (_consistent && _map.TryGetValue(key, out var existing))
        {
            Remember(existing, entity.Value);
            return existing;
        }

        var replacement = CreateReplacement(entity);
        if (_consistent)
        {
            _map[key] = replacement;
        }

        Remember(replacement, entity.Value);
        return replacement;
    }

    private void Remember(string replacement, string original)
    {
        _reverse.TryAdd(replacement, original);
        if (!_variants.TryGetValue(replacement, out var list))
        {
            list = new List<string>();
            _variants[replacement] = list;
        }

        if (!list.Contains(original, StringComparer.Ordinal))
        {
            list.Add(original);
        }
    }

    public static string KeyOf(Entity entity) => KeyOf(entity.Type, entity.Value);

    public static string KeyOf(EntityType type, string value) =>
        $"{type}|{Normalize(type, value)}";

    private string CreateReplacement(Entity entity) => _mode switch
    {
        AnonymizationMode.Pseudonym => $"{NextPseudonym(entity.Type)}~{ShortHash(KeyOf(entity))}",
        // Хвост из короткого хеша гарантирует уникальность замен: кэш сводных Excel
        // требует, чтобы элементы sharedItems не повторялись, иначе книга «ломается».
        AnonymizationMode.Mask => $"{Mask(entity.Value)}~{ShortHash(KeyOf(entity))}",
        AnonymizationMode.Hash => $"[{EntityTypeNames.Of(entity.Type)}:{ShortHash(KeyOf(entity))}]",
        AnonymizationMode.Redact => $"[{EntityTypeNames.Of(entity.Type)}:УДАЛЕНО:{ShortHash(KeyOf(entity))}]",
        _ => $"{NextPseudonym(entity.Type)}~{ShortHash(KeyOf(entity))}"
    };

    private string NextPseudonym(EntityType type)
    {
        var next = _counters.GetValueOrDefault(type) + 1;
        _counters[type] = next;
        return $"[{EntityTypeNames.Of(type)}_{next}]";
    }

    private static string Mask(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            return "***";
        }

        if (trimmed.Length == 1)
        {
            return "*";
        }

        // Не разрываем суррогатную пару (эмодзи и т. п.), иначе получится невалидный XML.
        var prefixLength = char.IsHighSurrogate(trimmed[0]) && trimmed.Length > 1 ? 2 : 1;
        return trimmed[..prefixLength] + new string('*', Math.Min(trimmed.Length - prefixLength, 12));
    }

    /// <summary>Короткий стабильный хеш значения (10 hex-символов).</summary>
    public static string ShortHash(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes)[..10];
    }

    private static string Normalize(EntityType type, string value)
    {
        // Важно сохранять исходную форму записи (цифры против «+7 999…»):
        // иначе два разных представления получают один токен и восстановление
        // не может вернуть ячейке её первоначальный вид.
        var trimmed = value.Trim();
        return string.Join(' ', trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .ToLowerInvariant();
    }
}
