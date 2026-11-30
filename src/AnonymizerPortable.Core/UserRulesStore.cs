using System.Text.Json;

namespace AnonymizerPortable.Core;

/// <summary>
/// Пользовательские правила, выработанные в процессе работы.
/// Хранятся рядом с программой в data/user-rules.json (portable-режим).
/// </summary>
public sealed class UserRulesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public HashSet<string> KeepTypes { get; set; } = new();

    /// <summary>Ключ «Тип|нормализованное значение» → исходное значение, которое не трогать.</summary>
    public Dictionary<string, string> KeepValues { get; set; } = new();

    /// <summary>Значения, которые пользователь явно попросил обезличивать всегда.</summary>
    public Dictionary<string, string> AnonymizeValues { get; set; } = new();

    public static string DefaultPath =>
        Path.Combine(AppContext.BaseDirectory, "data", "user-rules.json");

    public static UserRulesStore Load(string? path = null)
    {
        var target = path ?? DefaultPath;
        try
        {
            if (File.Exists(target))
            {
                var json = File.ReadAllText(target);
                return JsonSerializer.Deserialize<UserRulesStore>(json, JsonOptions) ?? new UserRulesStore();
            }
        }
        catch
        {
            // Повреждённый файл правил не должен мешать обработке документов.
        }

        return new UserRulesStore();
    }

    public void Save(string? path = null)
    {
        var target = path ?? DefaultPath;
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(target));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(target, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // Правила — вспомогательные данные; ошибка записи не должна ломать результат.
        }
    }

    public bool ShouldKeep(Entity entity) =>
        KeepTypes.Contains(entity.Type.ToString())
        || KeepValues.ContainsKey(EntityLinker.KeyOf(entity));

    public void Keep(EntityType type, string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        KeepValues[EntityLinker.KeyOf(type, trimmed)] = trimmed;
    }

    public void Anonymize(EntityType type, string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        AnonymizeValues[EntityLinker.KeyOf(type, trimmed)] = trimmed;
    }

    public void KeepType(EntityType type) => KeepTypes.Add(type.ToString());
}

/// <summary>Детектор, который находит значения из пользовательских правил «обезличивать всегда».</summary>
public sealed class UserRuleDetector : IEntityDetector
{
    private readonly UserRulesStore _rules;

    public UserRuleDetector(UserRulesStore rules)
    {
        _rules = rules;
    }

    public string Name => "user-rules";

    public IEnumerable<Entity> Detect(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            yield break;
        }

        foreach (var (key, value) in _rules.AnonymizeValues)
        {
            var separator = key.IndexOf('|');
            if (separator <= 0 || string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (!Enum.TryParse<EntityType>(key[..separator], true, out var type))
            {
                continue;
            }

            var index = 0;
            while (index < text.Length)
            {
                var found = text.IndexOf(value, index, StringComparison.OrdinalIgnoreCase);
                if (found < 0)
                {
                    break;
                }

                yield return new Entity(type, found, value.Length, text.Substring(found, value.Length), 1.0, Name);
                index = found + Math.Max(1, value.Length);
            }
        }
    }
}
