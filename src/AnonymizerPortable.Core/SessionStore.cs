using System.Text.Json;

namespace AnonymizerPortable.Core;

/// <summary>Метаданные сессии обезличивания.</summary>
public sealed class SessionInfo
{
    public string Id { get; set; } = string.Empty;

    public string SourcePath { get; set; } = string.Empty;

    public string OutputPath { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Локальное хранилище сессий: исходная таблица и карта замен.
/// В анонимизированный файл записывается скрытый маркер с идентификатором сессии,
/// поэтому восстановление не требует вручную выбирать карту или исходник.
/// </summary>
public static class SessionStore
{
    private const int MaxSessions = 30;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string RootDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AnonymizerPortable",
        "sessions");

    /// <summary>Сохраняет исходник и карту замен, возвращает идентификатор сессии.</summary>
    public static string Create(RestoreMap map, string originalPath, string outputPath)
    {
        var id = Guid.NewGuid().ToString("N");
        var directory = Path.Combine(RootDirectory, id);
        Directory.CreateDirectory(directory);

        try
        {
            if (File.Exists(originalPath))
            {
                var extension = Path.GetExtension(originalPath);
                File.Copy(originalPath, Path.Combine(directory, "original" + extension), true);
            }
        }
        catch
        {
            // Копия исходника — страховка; если не удалась, карта всё равно достаточна.
        }

        map.Save(Path.Combine(directory, "map.json"));

        var info = new SessionInfo
        {
            Id = id,
            SourcePath = originalPath,
            OutputPath = outputPath
        };
        File.WriteAllText(Path.Combine(directory, "session.json"), JsonSerializer.Serialize(info, JsonOptions));

        Cleanup();
        return id;
    }

    public static bool Exists(string id) =>
        !string.IsNullOrWhiteSpace(id) && File.Exists(Path.Combine(RootDirectory, id, "map.json"));

    public static RestoreMap? TryLoadMap(string id)
    {
        if (!Exists(id))
        {
            return null;
        }

        try
        {
            return RestoreMap.Load(Path.Combine(RootDirectory, id, "map.json"));
        }
        catch
        {
            return null;
        }
    }

    public static SessionInfo? TryLoadInfo(string id)
    {
        var path = Path.Combine(RootDirectory, id, "session.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SessionInfo>(File.ReadAllText(path), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Удаляет старые сессии, чтобы не занимать диск.</summary>
    public static void Cleanup()
    {
        try
        {
            if (!Directory.Exists(RootDirectory))
            {
                return;
            }

            var directories = new DirectoryInfo(RootDirectory)
                .GetDirectories()
                .OrderByDescending(directory => directory.LastWriteTimeUtc)
                .Skip(MaxSessions)
                .ToList();

            foreach (var directory in directories)
            {
                try
                {
                    directory.Delete(true);
                }
                catch
                {
                    // Занятый файл удалится при следующей очистке.
                }
            }
        }
        catch
        {
            // Очистка не критична.
        }
    }
}
