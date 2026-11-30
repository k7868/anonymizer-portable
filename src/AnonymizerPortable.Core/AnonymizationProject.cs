using System.Text.Json;
using System.Text.Json.Serialization;

namespace AnonymizerPortable.Core;

/// <summary>Сохраняемый проект: источник, настройки, словарь замен и найденные сущности.</summary>
public sealed class AnonymizationProject
{
    public string SourcePath { get; set; } = string.Empty;

    public AnonymizationMode Mode { get; set; } = AnonymizationMode.Pseudonym;

    public bool KeepConsistency { get; set; } = true;

    public List<string> EnabledTypes { get; set; } =
        AnonymizationSettings.CreateDefaultTypes().Select(t => t.ToString()).ToList();

    public Dictionary<string, string> Mapping { get; set; } = new();

    public List<EntityRecord> Entities { get; set; } = new();

    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public AnonymizationSettings ToSettings()
    {
        var types = EnabledTypes
            .Select(name => Enum.TryParse<EntityType>(name, true, out var t) ? t : (EntityType?)null)
            .Where(t => t.HasValue)
            .Select(t => t!.Value);

        return new AnonymizationSettings
        {
            Mode = Mode,
            KeepConsistency = KeepConsistency,
            EnabledTypes = new HashSet<EntityType>(types)
        };
    }

    public void ApplySettings(AnonymizationSettings settings)
    {
        Mode = settings.Mode;
        KeepConsistency = settings.KeepConsistency;
        EnabledTypes = settings.EnabledTypes.Select(t => t.ToString()).ToList();
    }

    public void Save(string path)
    {
        UpdatedUtc = DateTime.UtcNow;
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    public static AnonymizationProject Load(string path)
    {
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<AnonymizationProject>(json, JsonOptions) ?? new AnonymizationProject();
    }
}
