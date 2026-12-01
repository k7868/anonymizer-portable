using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace AnonymizerPortable.Core;

/// <summary>Описание доступного обновления (update.json).</summary>
public sealed record UpdateManifest(
    string Version,
    string Url,
    string Sha256,
    string? Notes,
    bool Mandatory);

/// <summary>Результат проверки обновлений.</summary>
public sealed record UpdateCheckResult(
    bool Available,
    string CurrentVersion,
    UpdateManifest? Manifest,
    string Message);

/// <summary>Настройки обновления: адрес манифеста и авто-проверка.</summary>
public sealed class UpdateSettings
{
    public string? ManifestUrl { get; set; }

    public bool AutoCheck { get; set; } = true;

    public DateTime? LastCheckUtc { get; set; }

    private static string StateDirectory
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(root, "AnonymizerPortable");
        }
    }

    private static string StatePath => Path.Combine(StateDirectory, "update-settings.json");

    /// <summary>
    /// Читает адрес манифеста из update-config.json рядом с exe.
    /// Переменная окружения ANONYMIZER_UPDATE_URL имеет приоритет (удобно для тестов).
    /// </summary>
    public static UpdateSettings Load()
    {
        var settings = new UpdateSettings();

        try
        {
            var configPath = Path.Combine(AppContext.BaseDirectory, "update-config.json");
            if (File.Exists(configPath))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(configPath));
                var root = document.RootElement;
                if (root.TryGetProperty("manifestUrl", out var manifestUrl))
                {
                    settings.ManifestUrl = manifestUrl.GetString();
                }

                if (root.TryGetProperty("autoCheck", out var autoCheck) && autoCheck.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    settings.AutoCheck = autoCheck.GetBoolean();
                }
            }

            if (File.Exists(StatePath))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(StatePath));
                var root = document.RootElement;
                if (root.TryGetProperty("lastCheckUtc", out var lastCheck)
                    && lastCheck.TryGetDateTime(out var parsed))
                {
                    settings.LastCheckUtc = parsed;
                }

                if (root.TryGetProperty("autoCheck", out var autoCheckState)
                    && autoCheckState.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    settings.AutoCheck = autoCheckState.GetBoolean();
                }
            }
        }
        catch
        {
            // Настройки обновления не критичны для работы приложения.
        }

        if (string.IsNullOrWhiteSpace(settings.ManifestUrl))
        {
            // Адрес может быть вшит в exe при сборке релиза: -p:UpdateManifestUrl=...
            var metadata = (Assembly.GetEntryAssembly() ?? typeof(UpdateSettings).Assembly)
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => attribute.Key == "UpdateManifestUrl");
            if (!string.IsNullOrWhiteSpace(metadata?.Value))
            {
                settings.ManifestUrl = metadata!.Value;
            }
        }

        var overrideUrl = Environment.GetEnvironmentVariable("ANONYMIZER_UPDATE_URL");
        if (!string.IsNullOrWhiteSpace(overrideUrl))
        {
            settings.ManifestUrl = overrideUrl;
        }

        return settings;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(StateDirectory);
            var json = JsonSerializer.Serialize(new
            {
                lastCheckUtc = LastCheckUtc,
                autoCheck = AutoCheck
            });
            File.WriteAllText(StatePath, json);
        }
        catch
        {
            // Не удалось сохранить состояние — не критично.
        }
    }
}

/// <summary>
/// Проверка и установка обновлений. Сеть используется только для загрузки манифеста
/// и самого exe по HTTPS; телеметрии нет.
/// </summary>
public static class UpdateService
{
    private static readonly HttpClient Client = CreateClient();

    public static string CurrentVersion
    {
        get
        {
            var assembly = Assembly.GetEntryAssembly() ?? typeof(UpdateService).Assembly;
            var version = assembly.GetName().Version;
            return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AnonymizerPortable-Updater/1.0");
        return client;
    }

    public static async Task<UpdateCheckResult> CheckAsync(string manifestUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(manifestUrl))
        {
            return new UpdateCheckResult(false, CurrentVersion, null, "Адрес обновлений не настроен.");
        }

        if (!IsAllowedUrl(manifestUrl))
        {
            return new UpdateCheckResult(false, CurrentVersion, null, "Разрешены только HTTPS-адреса обновлений.");
        }

        try
        {
            var json = await ReadUrlAsync(manifestUrl, cancellationToken);
            var manifest = ParseManifest(json);
            if (manifest is null)
            {
                return new UpdateCheckResult(false, CurrentVersion, null, "Некорректный манифест обновления.");
            }

            if (!IsAllowedUrl(manifest.Url))
            {
                return new UpdateCheckResult(false, CurrentVersion, null, "В манифесте указан недопустимый адрес загрузки.");
            }

            var current = ParseVersion(CurrentVersion);
            var available = ParseVersion(manifest.Version);
            if (current is null || available is null)
            {
                return new UpdateCheckResult(false, CurrentVersion, null, "Не удалось сравнить версии.");
            }

            return available > current
                ? new UpdateCheckResult(true, CurrentVersion, manifest, $"Доступна версия {manifest.Version}.")
                : new UpdateCheckResult(false, CurrentVersion, null, "У вас последняя версия.");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, CurrentVersion, null, "Не удалось проверить обновления: " + ex.Message);
        }
    }

    /// <summary>Скачивает обновление, проверяет SHA-256 и возвращает путь к файлу.</summary>
    public static async Task<string> DownloadAsync(
        UpdateManifest manifest,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        EnsureSelfUpdateSupported();

        if (!IsAllowedUrl(manifest.Url))
        {
            throw new InvalidOperationException("Недопустимый адрес загрузки обновления.");
        }

        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AnonymizerPortable",
            "updates");
        Directory.CreateDirectory(directory);

        var target = Path.Combine(directory, $"AnonymizerPortable-{SafeVersion(manifest.Version)}.exe");

        if (manifest.Url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            var source = new Uri(manifest.Url).LocalPath;
            File.Copy(source, target, overwrite: true);
            progress?.Report(1);
        }
        else
        {
            using var response = await Client.GetAsync(manifest.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            var length = response.Content.Headers.ContentLength ?? -1;
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var output = File.Create(target);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                total += read;
                if (length > 0)
                {
                    progress?.Report((double)total / length);
                }
            }
        }

        var info = new FileInfo(target);
        if (info.Length < 1_000_000)
        {
            throw new InvalidDataException("Загруженный файл слишком мал и не похож на приложение.");
        }

        var hash = await ComputeSha256Async(target, cancellationToken);
        if (!string.Equals(hash, manifest.Sha256?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(target);
            throw new InvalidDataException("Контрольная сумма обновления не совпала. Обновление отменено.");
        }

        await using (var stream = File.OpenRead(target))
        {
            var header = new byte[2];
            var read = await stream.ReadAsync(header, cancellationToken);
            if (read != 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
            {
                File.Delete(target);
                throw new InvalidDataException("Загруженный файл не является исполняемым файлом Windows.");
            }
        }

        return target;
    }

    /// <summary>
    /// Запускает отдельный скрипт, который дождётся закрытия приложения, заменит exe
    /// и запустит новую версию. Текущая версия сохраняется как *.previous.
    /// </summary>
    public static void ApplyUpdate(string downloadedPath, string targetExePath, int processId)
    {
        EnsureSelfUpdateSupported();

        var backup = targetExePath + ".previous";
        try
        {
            File.Copy(targetExePath, backup, overwrite: true);
        }
        catch
        {
            // Резервная копия не критична.
        }

        var scriptPath = Path.Combine(Path.GetTempPath(), "anonymizer-update-" + Guid.NewGuid().ToString("N") + ".ps1");
        File.WriteAllText(scriptPath, """
param([int]$ProcessId, [string]$Source, [string]$Target)
Start-Sleep -Milliseconds 500
while (Get-Process -Id $ProcessId -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 500 }
for ($i = 0; $i -lt 120; $i++) {
    try {
        Copy-Item -LiteralPath $Source -Destination $Target -Force -ErrorAction Stop
        break
    }
    catch {
        Start-Sleep -Seconds 1
    }
}
Start-Process -FilePath $Target
Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
""");

        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-ExecutionPolicy");
        start.ArgumentList.Add("Bypass");
        start.ArgumentList.Add("-WindowStyle");
        start.ArgumentList.Add("Hidden");
        start.ArgumentList.Add("-File");
        start.ArgumentList.Add(scriptPath);
        start.ArgumentList.Add("-ProcessId");
        start.ArgumentList.Add(processId.ToString());
        start.ArgumentList.Add("-Source");
        start.ArgumentList.Add(downloadedPath);
        start.ArgumentList.Add("-Target");
        start.ArgumentList.Add(targetExePath);

        Process.Start(start);
    }

    /// <summary>Самообновление (замена exe через PowerShell) поддерживается только в Windows-сборке.</summary>
    public static bool IsSelfUpdateSupported => OperatingSystem.IsWindows();

    private static void EnsureSelfUpdateSupported()
    {
        if (!IsSelfUpdateSupported)
        {
            throw new PlatformNotSupportedException(
                "Автообновление доступно только в Windows-сборке. Скачайте архив новой версии со страницы релиза.");
        }
    }

    public static string ExecutablePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "AnonymizerPortable.exe");

    private static async Task<string> ReadUrlAsync(string url, CancellationToken cancellationToken)
    {
        if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return await File.ReadAllTextAsync(new Uri(url).LocalPath, cancellationToken);
        }

        return await Client.GetStringAsync(url, cancellationToken);
    }

    private static UpdateManifest? ParseManifest(string json)
    {
        try
        {
            // Некоторые серверы и PowerShell 5.1 добавляют BOM — убираем его.
            json = json.TrimStart('\uFEFF', '\u200B').Trim();
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var version = root.TryGetProperty("version", out var v) ? v.GetString() : null;
            var url = root.TryGetProperty("url", out var u) ? u.GetString() : null;
            var sha = root.TryGetProperty("sha256", out var s) ? s.GetString() : null;
            var notes = root.TryGetProperty("notes", out var n) ? n.GetString() : null;
            var mandatory = root.TryGetProperty("mandatory", out var m) && m.ValueKind == JsonValueKind.True;

            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(sha))
            {
                return null;
            }

            return new UpdateManifest(version.Trim(), url.Trim(), sha.Trim(), notes, mandatory);
        }
        catch
        {
            return null;
        }
    }

    private static Version? ParseVersion(string value)
    {
        var normalized = value.Trim().TrimStart('v', 'V');
        return Version.TryParse(normalized, out var version) ? version : null;
    }

    private static bool IsAllowedUrl(string url) =>
        url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

    private static string SafeVersion(string value) =>
        new(value.Where(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_').ToArray());

    private static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash);
    }
}
