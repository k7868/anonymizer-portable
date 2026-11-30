using System.Text.Json;

namespace AnonymizerPortable.Core;

/// <summary>Профиль пользователя: имя и дата первого запуска.</summary>
public sealed class UserProfile
{
    public string Name { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Хранит имя пользователя в <c>%LOCALAPPDATA%</c>, поэтому оно переживает
/// обновления приложения и замену exe.
/// </summary>
public static class UserProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AnonymizerPortable",
        "profile.json");

    public static UserProfile Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var profile = JsonSerializer.Deserialize<UserProfile>(File.ReadAllText(FilePath), JsonOptions);
                if (profile is not null && !string.IsNullOrWhiteSpace(profile.Name))
                {
                    profile.Name = NormalizeName(profile.Name);
                    return profile;
                }
            }
        }
        catch
        {
            // Повреждённый профиль заменяется новым.
        }

        return new UserProfile();
    }

    public static void Save(UserProfile profile)
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        profile.Name = NormalizeName(profile.Name);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(profile, JsonOptions));
    }

    /// <summary>
    /// Приводит имя к виду «Никита» / «Nikita»: убирает лишние пробелы и
    /// делает первую букву каждого слова заглавной.
    /// </summary>
    public static string NormalizeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var words = raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var normalized = words.Select(NormalizeWord).Where(word => word.Length > 0);
        return string.Join(' ', normalized);
    }

    private static string NormalizeWord(string word)
    {
        // Обрабатываем дефисные имена: «анна-мария» → «Анна-Мария».
        var parts = word.Split('-');
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length == 0)
            {
                continue;
            }

            parts[i] = char.ToUpperInvariant(part[0]) + part[1..].ToLowerInvariant();
        }

        return string.Join('-', parts);
    }
}
