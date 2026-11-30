using AnonymizerPortable.Core;
using AnonymizerPortable.Documents;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;

var service = new DocumentService();

if (args.Length == 0)
{
    PrintHelp();
    return 0;
}

try
{
    switch (args[0].ToLowerInvariant())
    {
        case "formats":
            PrintFormats(service);
            return 0;

        case "validate":
            if (args.Length < 2)
            {
                Console.Error.WriteLine("Укажите путь к файлу: anonymizer validate <файл.xlsx>");
                return 2;
            }

            return Validate(args[1]);

        case "detect":
            if (args.Length < 2)
            {
                Console.Error.WriteLine("Укажите путь к файлу: anonymizer detect <файл>");
                return 2;
            }

            return Detect(service, args[1]);

        case "anonymize":
            if (args.Length < 2)
            {
                Console.Error.WriteLine("Укажите путь к файлу: anonymizer anonymize <файл> [выход] [--mode pseudonym|mask|hash|redact] [--dates]");
                return 2;
            }

            return Anonymize(service, args);

        case "restore":
            if (args.Length < 2)
            {
                Console.Error.WriteLine("Укажите файл: anonymizer restore <изменённый.xlsx> [карта.json] [выход]");
                return 2;
            }

            return Restore(service, args);

        case "update":
            if (args.Length < 3)
            {
                Console.Error.WriteLine("Использование: anonymizer update check|download <manifest-url> [выход]");
                return 2;
            }

            return Update(args);

        case "help":
        case "--help":
        case "-h":
            PrintHelp();
            return 0;

        default:
            Console.Error.WriteLine($"Неизвестная команда: {args[0]}");
            PrintHelp();
            return 2;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine("Ошибка: " + ex.Message);
    return 1;
}

static void PrintHelp()
{
    Console.WriteLine("Anonymizer Portable — локальная анонимизация документов без телеметрии.");
    Console.WriteLine();
    Console.WriteLine("Команды:");
    Console.WriteLine("  anonymizer formats");
    Console.WriteLine("  anonymizer validate <файл.xlsx>");
    Console.WriteLine("  anonymizer detect <файл>");
    Console.WriteLine("  anonymizer anonymize <файл> [выход] [--mode pseudonym|mask|hash|redact] [--dates]");
    Console.WriteLine("                      [--types person,phone,email,address,passport,inn,organization,bank,date]");
    Console.WriteLine("                      [--project файл.json] [--columns A,C] [--rows 2,5:10] [--cells B5,C7:D9] [--only-selected]");
    Console.WriteLine("  anonymizer restore <изменённый.xlsx> [карта.json] [выход]");
    Console.WriteLine("  anonymizer update check <manifest-url>");
    Console.WriteLine("  anonymizer update download <manifest-url> [выход]");
    Console.WriteLine("  anonymizer update apply <manifest-url> <целевой.exe>");
    Console.WriteLine();
    Console.WriteLine("Исходник и карта замен сохраняются в локальной сессии, а в книгу пишется");
    Console.WriteLine("скрытый маркер. Команда restore вернёт исходные значения автоматически,");
    Console.WriteLine("даже после добавления листов и изменения строк и столбцов.");
    Console.WriteLine();
    Console.WriteLine("Форматы: txt, md, csv, tsv, json, xml, html, docx, xlsx, xlsm, xls, xlsb, ods, pdf.");
}

static int Validate(string path)
{
    using var document = SpreadsheetDocument.Open(path, false);
    var validator = new OpenXmlValidator(FileFormatVersions.Office2016);
    var errors = validator.Validate(document).ToList();

    Console.WriteLine($"Ошибок валидации: {errors.Count}");
    foreach (var error in errors.Take(40))
    {
        Console.WriteLine($"{error.Part?.Uri} | {error.Path?.XPath} | {error.Description}");
    }

    return errors.Count == 0 ? 0 : 1;
}

static void PrintFormats(DocumentService service)
{
    Console.WriteLine("Поддерживаемые обработчики:");
    foreach (var handler in service.Handlers)
    {
        Console.WriteLine($"  - {handler.Name}");
    }
}

static int Detect(DocumentService service, string path)
{
    var settings = new AnonymizationSettings();
    var entities = service.Detect(path, settings);
    Console.WriteLine($"Найдено сущностей: {entities.Count}");
    foreach (var entity in entities)
    {
        Console.WriteLine($"{EntityTypeNames.Of(entity.Type),-12} {entity.Confidence,4:P0}  {entity.Value}");
    }

    return 0;
}

static int Anonymize(DocumentService service, string[] args)
{
    var input = args[1];
    var output = args.Length >= 3 && !args[2].StartsWith("--", StringComparison.Ordinal)
        ? args[2]
        : DefaultOutput(input);

    var mode = AnonymizationMode.Pseudonym;
    var anonymizeDates = false;
    string? projectPath = null;
    string? typesArgument = null;
    var manual = new ManualSelection();

    for (var i = 2; i < args.Length; i++)
    {
        if (args[i] == "--dates")
        {
            anonymizeDates = true;
        }
        else if (args[i] == "--types" && i + 1 < args.Length)
        {
            typesArgument = args[++i];
        }
        else if (args[i] == "--mode" && i + 1 < args.Length)
        {
            mode = args[++i].ToLowerInvariant() switch
            {
                "pseudonym" or "pseudo" => AnonymizationMode.Pseudonym,
                "mask" => AnonymizationMode.Mask,
                "hash" => AnonymizationMode.Hash,
                "redact" or "remove" => AnonymizationMode.Redact,
                _ => throw new ArgumentException("Неизвестный режим: " + args[i])
            };
        }
        else if (args[i] == "--project" && i + 1 < args.Length)
        {
            projectPath = args[++i];
        }
        else if (args[i] == "--columns" && i + 1 < args.Length)
        {
            manual.Ranges.Add(new ManualRange { Columns = args[++i] });
        }
        else if (args[i] == "--rows" && i + 1 < args.Length)
        {
            manual.Ranges.Add(new ManualRange { Rows = args[++i] });
        }
        else if (args[i] == "--cells" && i + 1 < args.Length)
        {
            manual.Ranges.Add(new ManualRange { Cells = args[++i] });
        }
        else if (args[i] == "--only-selected")
        {
            manual.OnlySelected = true;
        }
    }

    var settings = new AnonymizationSettings { Mode = mode };
    if (typesArgument is not null)
    {
        settings.EnabledTypes = ParseTypes(typesArgument);
    }

    if (anonymizeDates)
    {
        settings.EnabledTypes.Add(EntityType.Date);
    }

    if (!manual.IsEmpty)
    {
        settings.Manual = manual;
    }

    var result = service.AnonymizeFile(input, output, settings, rememberOriginal: true);

    Console.WriteLine($"Готово: {result.OutputPath}");
    Console.WriteLine($"Уникальных замен: {result.Mapping.Count}");

    DocumentService.SaveRestoreMap(result);
    Console.WriteLine($"Карта замен: {RestoreMap.PathFor(result.OutputPath)}");
    if (result.SessionId is not null)
    {
        Console.WriteLine($"Сессия: {result.SessionId} (восстановление без выбора карты)");
    }

    if (projectPath is not null)
    {
        var project = new AnonymizationProject { SourcePath = input, Mapping = new Dictionary<string, string>(result.Mapping), Entities = result.Entities.ToList() };
        project.ApplySettings(settings);
        project.Save(projectPath);
        Console.WriteLine($"Проект сохранён: {projectPath}");
    }

    return 0;
}

static int Restore(DocumentService service, string[] args)
{
    var input = args[1];
    string? mapPath = null;
    string? output = null;

    for (var i = 2; i < args.Length; i++)
    {
        if (args[i].EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            mapPath = args[i];
        }
        else
        {
            output = args[i];
        }
    }

    RestoreMap? map;
    if (mapPath is not null)
    {
        map = RestoreMap.Load(mapPath);
    }
    else
    {
        map = service.FindRestoreMap(input, out var source);
        if (map is not null)
        {
            Console.WriteLine($"Карта найдена: {source}");
        }
    }

    if (map is null)
    {
        Console.Error.WriteLine("Карта замен не найдена: в книге нет маркера сессии, рядом нет *.anonmap.json.");
        return 2;
    }

    output ??= Path.Combine(
        Path.GetDirectoryName(Path.GetFullPath(input)) ?? ".",
        Path.GetFileNameWithoutExtension(input) + ".restored" + Path.GetExtension(input));

    service.RestoreFile(input, output, map);
    Console.WriteLine($"Восстановлено: {output}");
    Console.WriteLine($"Замен в карте: {map.Replacements.Count}");
    return 0;
}

static int Update(string[] args)
{
    var action = args[1].ToLowerInvariant();
    var manifestUrl = args[2];

    if (action == "check")
    {
        var result = UpdateService.CheckAsync(manifestUrl).GetAwaiter().GetResult();
        Console.WriteLine($"Текущая версия: {result.CurrentVersion}");
        Console.WriteLine(result.Message);
        if (result.Manifest is not null)
        {
            Console.WriteLine($"Новая версия: {result.Manifest.Version}");
            Console.WriteLine($"Ссылка: {result.Manifest.Url}");
            Console.WriteLine($"SHA-256: {result.Manifest.Sha256}");
            if (!string.IsNullOrWhiteSpace(result.Manifest.Notes))
            {
                Console.WriteLine("Изменения: " + result.Manifest.Notes);
            }
        }

        return result.Available ? 0 : 1;
    }

    if (action is "download" or "apply")
    {
        var check = UpdateService.CheckAsync(manifestUrl).GetAwaiter().GetResult();
        if (check.Manifest is null)
        {
            Console.Error.WriteLine(check.Message);
            return 1;
        }

        var progress = new Progress<double>(value => Console.Write($"\r{value:P0}"));
        var path = UpdateService.DownloadAsync(check.Manifest, progress).GetAwaiter().GetResult();
        Console.WriteLine();
        Console.WriteLine($"Скачано и проверено: {path}");

        if (args.Length >= 4)
        {
            File.Copy(path, args[3], overwrite: true);
            Console.WriteLine($"Сохранено: {args[3]}");
        }

        if (action == "apply")
        {
            var target = args.Length >= 4 ? args[3] : UpdateService.ExecutablePath;
            UpdateService.ApplyUpdate(path, target, Environment.ProcessId);
            Console.WriteLine($"Обновление будет установлено после закрытия процесса: {target}");
        }

        return 0;
    }

    Console.Error.WriteLine("Неизвестное действие. Используйте check, download или apply.");
    return 2;
}

static HashSet<EntityType> ParseTypes(string value)
{
    var aliases = new Dictionary<string, EntityType[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["person"] = new[] { EntityType.Person },
        ["фио"] = new[] { EntityType.Person },
        ["phone"] = new[] { EntityType.Phone },
        ["телефон"] = new[] { EntityType.Phone },
        ["email"] = new[] { EntityType.Email },
        ["почта"] = new[] { EntityType.Email },
        ["address"] = new[] { EntityType.Address },
        ["адрес"] = new[] { EntityType.Address },
        ["passport"] = new[] { EntityType.Passport },
        ["паспорт"] = new[] { EntityType.Passport },
        ["inn"] = new[] { EntityType.Inn },
        ["инн"] = new[] { EntityType.Inn },
        ["organization"] = new[] { EntityType.Organization },
        ["company"] = new[] { EntityType.Organization },
        ["компании"] = new[] { EntityType.Organization },
        ["bank"] = new[] { EntityType.BankCard, EntityType.BankAccount, EntityType.Bik, EntityType.Iban, EntityType.Snils },
        ["банк"] = new[] { EntityType.BankCard, EntityType.BankAccount, EntityType.Bik, EntityType.Iban, EntityType.Snils },
        ["date"] = new[] { EntityType.Date },
        ["даты"] = new[] { EntityType.Date },
        ["all"] = Enum.GetValues<EntityType>()
    };

    var result = new HashSet<EntityType>();
    foreach (var token in value.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
    {
        if (aliases.TryGetValue(token, out var mapped))
        {
            foreach (var type in mapped)
            {
                result.Add(type);
            }
        }
        else if (Enum.TryParse<EntityType>(token, true, out var parsed))
        {
            result.Add(parsed);
        }
        else
        {
            throw new ArgumentException($"Неизвестная категория: {token}");
        }
    }

    return result;
}

static string DefaultOutput(string input)
{
    var directory = Path.GetDirectoryName(Path.GetFullPath(input)) ?? ".";
    var name = Path.GetFileNameWithoutExtension(input);
    var extension = Path.GetExtension(input);
    return Path.Combine(directory, name + ".anonymized" + extension);
}
