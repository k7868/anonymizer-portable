using System.Text.Json;
using System.Text.Json.Serialization;

namespace AnonymizerPortable.Core;

/// <summary>
/// Карта обратного восстановления: какие замены были сделаны и как вернуть исходные значения.
/// Файл кладётся рядом с результатом (<c>файл.xlsx.anonmap.json</c>) и не зависит от позиций ячеек,
/// поэтому восстановление работает даже после добавления листов, строк и столбцов.
/// </summary>
public sealed class RestoreMap
{
    public string SourcePath { get; set; } = string.Empty;

    public AnonymizationMode Mode { get; set; } = AnonymizationMode.Pseudonym;

    /// <summary>Замена → исходное значение.</summary>
    public Dictionary<string, string> Replacements { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Замена → все варианты исходного значения (числовой и форматированный).</summary>
    public Dictionary<string, List<string>> Variants { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Сдвиг дат в днях (отрицательный — назад). 0, если даты не менялись.</summary>
    public int DateShiftDays { get; set; }

    /// <summary>Значения (серийные номера и ISO-строки) уже сдвинутых дат.</summary>
    public HashSet<string> ShiftedDates { get; set; } = new(StringComparer.Ordinal);

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string PathFor(string outputPath) => outputPath + ".anonmap.json";

    public void Save(string path)
    {
        CreatedUtc = DateTime.UtcNow;
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
    }

    public static RestoreMap Load(string path)
    {
        var json = File.ReadAllText(path);
        var map = JsonSerializer.Deserialize<RestoreMap>(json, JsonOptions) ?? new RestoreMap();
        map.Replacements = new Dictionary<string, string>(map.Replacements, StringComparer.Ordinal);
        map.Variants = new Dictionary<string, List<string>>(map.Variants, StringComparer.Ordinal);
        map.ShiftedDates = new HashSet<string>(map.ShiftedDates, StringComparer.Ordinal);
        return map;
    }

    /// <summary>
    /// Ищет карту рядом с файлом: сначала точное имя, затем единственный *.anonmap.json в папке.
    /// </summary>
    public static string? FindNear(string filePath)
    {
        var exact = PathFor(filePath);
        if (File.Exists(exact))
        {
            return exact;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        var candidates = Directory.GetFiles(directory, "*.anonmap.json");
        return candidates.Length == 1 ? candidates[0] : null;
    }
}
