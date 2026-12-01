using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AnonymizerPortable.Core;
using AnonymizerPortable.Documents;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using S = DocumentFormat.OpenXml.Spreadsheet;

var workDirectory = Path.Combine(Path.GetTempPath(), "anonymizer-portable-smoke");
if (Directory.Exists(workDirectory))
{
    Directory.Delete(workDirectory, true);
}

Directory.CreateDirectory(workDirectory);

var pii = new[]
{
    "Иванов Иван Иванович",
    "ivan@example.com",
    "+7 999 123-45-67",
    "7707083893",
    "112-233-445 95",
    "4111 1111 1111 1111",
    "г. Москва, ул. Тверская, д. 1, кв. 5"
};

var service = new DocumentService();
var failures = new List<string>();

// 1. TXT
var textPath = Path.Combine(workDirectory, "sample.txt");
File.WriteAllText(textPath, string.Join("\n", new[]
{
    "Клиент: Иванов Иван Иванович",
    "Email: ivan@example.com",
    "Телефон: +7 999 123-45-67",
    "ИНН: 7707083893, СНИЛС: 112-233-445 95",
    "Карта: 4111 1111 1111 1111",
    "Адрес: г. Москва, ул. Тверская, д. 1, кв. 5"
}), new UTF8Encoding(false));

Check("TXT", textPath, service, pii, failures, File.ReadAllText);

// 2. DOCX
var docxPath = Path.Combine(workDirectory, "sample.docx");
using (var document = WordprocessingDocument.Create(docxPath, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
{
    var main = document.AddMainDocumentPart();
    main.Document = new Document(new Body(
        new Paragraph(new Run(new Text("Клиент: Иванов Иван Иванович"))),
        new Paragraph(new Run(new Text("Email: ivan@example.com, телефон: +7 999 123-45-67"))),
        new Paragraph(new Run(new Text("Адрес: г. Москва, ул. Тверская, д. 1, кв. 5"))),
        new Paragraph(new Run(new Text("ИНН 7707083893")))));
    main.Document.Save();
}

Check("DOCX", docxPath, service, pii, failures, path =>
{
    using var document = WordprocessingDocument.Open(path, false);
    return string.Join("\n", document.MainDocumentPart!.Document.Body!.Descendants<Text>().Select(t => t.Text));
});

// 3. XLSX
var xlsxPath = Path.Combine(workDirectory, "sample.xlsx");
var xlsxRows = new List<IReadOnlyList<object?>>
{
    new object?[] { "ФИО", "Иванов Иван Иванович" },
    new object?[] { "Email", "ivan@example.com" },
    new object?[] { "Телефон", "+7 999 123-45-67" },
    new object?[] { "Адрес", "г. Москва, ул. Тверская, д. 1, кв. 5" }
};
XlsxHelper.Write(xlsxPath, new[] { new SheetInput("Данные", xlsxRows) });

Check("XLSX", xlsxPath, service, pii, failures, XlsxHelper.ReadAllText);

// 4. ODS
var odsPath = Path.Combine(workDirectory, "sample.ods");
CreateOds(odsPath);
Check("ODS", odsPath, service, pii, failures, ReadOds);

// 5. Контакты: числовые телефон и ИНН, e-mail, адрес, организация с юрформой в конце.
var contactsPath = Path.Combine(workDirectory, "contacts.xlsx");
var contactRows = new List<IReadOnlyList<object?>>
{
    new object?[] { "Телефон", "Email", "ИНН", "Адрес", "Контрагент", "Менеджер" },
    new object?[]
    {
        79991234567L, "ivan@example.com", 7707083893L,
        "г. Москва, ул. Тверская, д. 1, кв. 5", "Волга-Трейд ООО", "Иванов Иван Иванович"
    },
    new object?[]
    {
        "+7 999 123-45-67", "petr@example.com", "500100732259",
        "г. Казань, ул. Баумана, д. 10", "Ромашка ООО", "Петров Пётр Петрович"
    }
};
XlsxHelper.Write(contactsPath, new[] { new SheetInput("Контакты", contactRows) });
Check("CONTACTS", contactsPath, service, new[]
{
    "79991234567", "+7 999 123-45-67", "ivan@example.com", "petr@example.com",
    "7707083893", "500100732259", "г. Москва, ул. Тверская, д. 1, кв. 5",
    "г. Казань, ул. Баумана, д. 10", "Волга-Трейд ООО", "Ромашка ООО",
    "Иванов Иван Иванович", "Петров Пётр Петрович"
}, failures, ReadXlsxValues);

// 5. Референсный XLSM: макросы, сводные, срезы, диаграммы, таблицы не должны пострадать.
var reference = FindReference();
if (reference is null)
{
    Console.WriteLine("XLSM REF: референс не найден, проверка пропущена");
}
else
{
    try
    {
        var clean = Path.Combine(workDirectory, "reference.clean.xlsm");
        var result = service.AnonymizeFile(reference, clean, new AnonymizationSettings());
        Console.WriteLine($"XLSM REF: найдено {result.Entities.Count}, замен {result.Mapping.Count}");

        foreach (var name in EntryNames(reference))
        {
            if (IsTargetedPart(name))
            {
                continue;
            }

            if (!EntryEquals(reference, clean, name))
            {
                failures.Add($"XLSM REF: изменена защищённая часть — {name}");
            }
        }

        if (!EntryNames(reference).SequenceEqual(EntryNames(clean), StringComparer.Ordinal))
        {
            failures.Add("XLSM REF: изменился набор частей архива");
        }

        if (EntryEquals(reference, clean, "xl/sharedStrings.xml"))
        {
            failures.Add("XLSM REF: общие строки не изменились");
        }

        using var document = SpreadsheetDocument.Open(clean, false);
        if (document.WorkbookPart?.Workbook is null)
        {
            failures.Add("XLSM REF: книга не читается после обработки");
        }

        if (document.WorkbookPart?.VbaProjectPart is null)
        {
            failures.Add("XLSM REF: VBA-проект потерян");
        }

        Console.WriteLine("XLSM REF: структура и VBA сохранены");

        var previews = service.Preview(reference, new AnonymizationSettings());
        Console.WriteLine($"PREVIEW: листов {previews.Count}");
        if (previews.Count < 2)
        {
            failures.Add("PREVIEW: не удалось получить листы");
        }

        else
        {
            if (!previews.Any(preview => !string.Equals(preview.Before, preview.After, StringComparison.Ordinal)))
            {
                failures.Add("PREVIEW: нет различий до/после");
            }

            if (previews.Any(preview => preview.After.Contains("Волга-Трейд ООО", StringComparison.Ordinal)))
            {
                failures.Add("PREVIEW: организация осталась в результате");
            }
        }

        if (!previews.Any(preview => preview.Notes is { Count: > 0 }))
        {
            failures.Add("PREVIEW: нет пометок о диаграммах для листов-дашбордов");
        }
        else
        {
            Console.WriteLine("PREVIEW: пометки о диаграммах дашбордов есть");
        }

        foreach (var mode in new[] { AnonymizationMode.Mask, AnonymizationMode.Redact })
        {
            var modePath = Path.Combine(workDirectory, $"reference.{mode}.xlsm");
            service.AnonymizeFile(reference, modePath, new AnonymizationSettings { Mode = mode });

            if (HasDuplicatePivotStrings(modePath))
            {
                failures.Add($"XLSM REF: режим {mode} создаёт дубликаты в кэше сводных");
            }

            using var modeDocument = SpreadsheetDocument.Open(modePath, false);
            if (modeDocument.WorkbookPart?.Workbook is null)
            {
                failures.Add($"XLSM REF: режим {mode} — книга не читается");
            }

            Console.WriteLine($"XLSM REF: режим {mode} — сводные уникальны, книга читается");
        }
    }
    catch (Exception ex)
    {
        failures.Add("XLSM REF: исключение — " + ex.Message);
    }
}

// 6. Даты: текстовые форматы и настоящие даты Excel.
try
{
    var datesPath = Path.Combine(workDirectory, "dates.xlsx");
    var dateSerial = new DateTime(2026, 1, 31).ToOADate();
    CreateDateWorkbook(datesPath, dateSerial);

    var datesClean = Path.Combine(workDirectory, "dates.clean.xlsx");
    var datesResult = service.AnonymizeFile(datesPath, datesClean, new AnonymizationSettings());
    var datesText = ReadXlsxValues(datesClean);

    foreach (var value in new[] { "12.01.2026", "2026-01-31", "12 января 2026", "01.02.26" })
    {
        if (datesText.Contains(value, StringComparison.Ordinal))
        {
            failures.Add($"DATES: текстовая дата осталась — «{value}»");
        }
    }

    var datePreviews = service.Preview(datesPath, new AnonymizationSettings());
    if (datePreviews.Any(preview => Regex.IsMatch(preview.After, "~[0-9A-F]{10}")))
    {
        failures.Add("DATES: в предпросмотре даты остались токенами вместо сдвинутых дат");
    }

    var originalSerial = dateSerial.ToString(CultureInfo.InvariantCulture);
    foreach (var address in new[] { "A2", "B2" })
    {
        var shifted = ReadCellValue(datesClean, address);
        if (shifted is null || shifted == originalSerial)
        {
            failures.Add($"DATES: дата Excel в {address} не сдвинута (без стиля — по заголовку)");
        }
    }

    DocumentService.SaveRestoreMap(datesResult);
    var datesMap = RestoreMap.Load(RestoreMap.PathFor(datesResult.OutputPath));
    var datesRestored = Path.Combine(workDirectory, "dates.restored.xlsx");
    service.RestoreFile(datesClean, datesRestored, datesMap);
    foreach (var address in new[] { "A2", "B2" })
    {
        var restoredSerial = ReadCellValue(datesRestored, address);
        if (restoredSerial != originalSerial)
        {
            failures.Add($"DATES: дата {address} не восстановлена ({restoredSerial} != {originalSerial})");
        }
    }

    var restoredText = ReadXlsxValues(datesRestored);
    if (!restoredText.Contains("01.02.26 0:00", StringComparison.Ordinal))
    {
        failures.Add("DATES: текстовая дата со временем не восстановлена");
    }

    Console.WriteLine("DATES: даты со стилем и без стиля обработаны и восстановлены");
}
catch (Exception ex)
{
    failures.Add("DATES: исключение — " + ex.Message);
}

// 7. Ручной выбор: только выбранные ячейки.
try
{
    var manual = new ManualSelection { OnlySelected = true, Force = true };
    manual.Ranges.Add(new ManualRange { Cells = "F2" });

    var manualPath = Path.Combine(workDirectory, "contacts.manual.xlsx");
    service.AnonymizeFile(contactsPath, manualPath, new AnonymizationSettings { Manual = manual });
    var manualValues = ReadXlsxValues(manualPath);

    if (manualValues.Contains("Иванов Иван Иванович", StringComparison.Ordinal))
    {
        failures.Add("MANUAL: выбранная ячейка не обезличена");
    }

    if (!manualValues.Contains("ivan@example.com", StringComparison.Ordinal))
    {
        failures.Add("MANUAL: режим «только выбранные» затронул чужие ячейки");
    }

    // Выбор мышью передаётся как ExplicitCells: «Лист|F2».
    var explicitManual = new ManualSelection { OnlySelected = true, Force = true };
    explicitManual.ExplicitCells.Add(ManualSelection.CellKey("Контакты", "F2"));
    var explicitPath = Path.Combine(workDirectory, "contacts.explicit.xlsx");
    service.AnonymizeFile(contactsPath, explicitPath, new AnonymizationSettings { Manual = explicitManual });
    var explicitValues = ReadXlsxValues(explicitPath);
    if (explicitValues.Contains("Иванов Иван Иванович", StringComparison.Ordinal))
    {
        failures.Add("MANUAL: ячейка, выбранная мышью, не обезличена");
    }

    if (!explicitValues.Contains("ivan@example.com", StringComparison.Ordinal))
    {
        failures.Add("MANUAL: выбор мышью затронул невыбранные ячейки");
    }

    Console.WriteLine("MANUAL: ручной выбор ячейки и выбор мышью работают");
}
catch (Exception ex)
{
    failures.Add("MANUAL: исключение — " + ex.Message);
}

// 7b. Регрессия: выборочная обработка не трогает невыбранные ячейки, даты не портятся.
try
{
    var regressionDates = Path.Combine(workDirectory, "regression.dates.xlsx");
    var regressionSerial = new DateTime(2026, 1, 31).ToOADate();
    var regressionOriginal = regressionSerial.ToString(CultureInfo.InvariantCulture);
    CreateDateWorkbook(regressionDates, regressionSerial);
    var originalCells = new[] { "A2", "B2", "A3", "B3", "A4", "A5" }
        .ToDictionary(address => address, address => ReadCellValue(regressionDates, address));

    // a) «Только выбранные» + одна ячейка A3: остальные ячейки, включая даты, байт в байт.
    var onlyA3 = new ManualSelection { OnlySelected = true, Force = true };
    onlyA3.ExplicitCells.Add(ManualSelection.CellKey("Даты", "A3"));
    var onlyA3Path = Path.Combine(workDirectory, "regression.onlyA3.xlsx");
    service.AnonymizeFile(regressionDates, onlyA3Path, new AnonymizationSettings { Manual = onlyA3 });
    foreach (var (address, before) in originalCells)
    {
        var after = ReadCellValue(onlyA3Path, address);
        if (address == "A3")
        {
            if (after == before)
            {
                failures.Add("REGRESSION: выбранная ячейка A3 не обработана");
            }
        }
        else if (after != before)
        {
            failures.Add($"REGRESSION: невыбранная ячейка {address} изменилась ({before} → {after})");
        }
    }

    // b) Категория «Даты» выключена — даты остаются как были.
    var noDatesTypes = new AnonymizationSettings().EnabledTypes.Where(type => type != EntityType.Date).ToHashSet();
    var noDatesPath = Path.Combine(workDirectory, "regression.nodates.xlsx");
    service.AnonymizeFile(regressionDates, noDatesPath, new AnonymizationSettings { EnabledTypes = noDatesTypes });
    foreach (var (address, before) in originalCells)
    {
        var after = ReadCellValue(noDatesPath, address);
        if (after != before)
        {
            failures.Add($"REGRESSION: при выключенных датах изменилась {address} ({before} → {after})");
        }
    }

    // c) Предпросмотр в режиме «только выбранные» помечает изменёнными только выбранные ячейки.
    var preview = service.Preview(contactsPath, new AnonymizationSettings { Manual = new ManualSelection
    {
        OnlySelected = true,
        Force = true,
        ExplicitCells = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ManualSelection.CellKey("Контакты", "F2") }
    } });
    var changed = preview.SelectMany(sheet => sheet.Cells.Where(cell => cell.Changed).Select(cell => sheet.Name + "|" + cell.Address)).ToList();
    if (changed.Count == 0 || changed.Any(key => !string.Equals(key, "Контакты|F2", StringComparison.OrdinalIgnoreCase)))
    {
        failures.Add("REGRESSION: превью «только выбранные» помечает лишние ячейки: " + string.Join(", ", changed.Take(10)));
    }

    // d) Пустой выбор в режиме «только выбранные» — файл без изменений.
    var emptyPreview = service.Preview(contactsPath, new AnonymizationSettings { Manual = new ManualSelection { OnlySelected = true, Force = true } });
    if (emptyPreview.Any(sheet => sheet.Cells.Any(cell => cell.Changed)))
    {
        failures.Add("REGRESSION: пустой выбор в режиме «только выбранные» всё равно меняет ячейки");
    }

    Console.WriteLine("REGRESSION: невыбранные ячейки и даты не изменяются, превью соответствует выбору");
}
catch (Exception ex)
{
    failures.Add("REGRESSION: исключение — " + ex);
}

// 8. Обратное восстановление после изменения таблицы.
try
{
    var anonPath = Path.Combine(workDirectory, "contacts.reversible.xlsx");
    var anonResult = service.AnonymizeFile(contactsPath, anonPath, new AnonymizationSettings());
    DocumentService.SaveRestoreMap(anonResult);

    var modifiedPath = Path.Combine(workDirectory, "contacts.modified.xlsx");
    ModifyWorkbook(anonPath, modifiedPath);

    var map = RestoreMap.Load(RestoreMap.PathFor(anonPath));
    var restoredPath = Path.Combine(workDirectory, "contacts.restored.xlsx");
    service.RestoreFile(modifiedPath, restoredPath, map);

    var restoredValues = ReadXlsxValues(restoredPath);
    foreach (var value in new[]
             {
                 "Иванов Иван Иванович", "ivan@example.com", "79991234567", "+7 999 123-45-67",
                 "7707083893", "г. Москва, ул. Тверская, д. 1, кв. 5", "Волга-Трейд ООО"
             })
    {
        if (!restoredValues.Contains(value, StringComparison.Ordinal))
        {
            failures.Add($"RESTORE: значение не вернулось — «{value}»");
        }
    }

    if (Regex.IsMatch(restoredValues, "~[0-9A-F]{10}"))
    {
        failures.Add("RESTORE: в результате остались токены замен");
    }

    Console.WriteLine("RESTORE: значения возвращены после добавления листа и строк");
}
catch (Exception ex)
{
    failures.Add("RESTORE: исключение — " + ex.Message);
}

// 8b. Авто-восстановление по маркеру сессии, без указания карты.
try
{
    var sessionSource = Path.Combine(workDirectory, "session.source.xlsx");
    File.Copy(contactsPath, sessionSource, true);
    var sessionAnon = Path.Combine(workDirectory, "session.anonymized.xlsx");
    var sessionResult = service.AnonymizeFile(sessionSource, sessionAnon, new AnonymizationSettings(), rememberOriginal: true);
    if (sessionResult.SessionId is null)
    {
        failures.Add("SESSION: сессия не создана");
    }
    else if (!SessionStore.Exists(sessionResult.SessionId))
    {
        failures.Add("SESSION: данные сессии не сохранены");
    }

    var sessionModified = Path.Combine(workDirectory, "session.modified.xlsx");
    ModifyWorkbook(sessionAnon, sessionModified);

    var sessionRestored = Path.Combine(workDirectory, "session.restored.xlsx");
    service.RestoreFile(sessionModified, sessionRestored); // карта не передаётся

    var sessionValues = ReadXlsxValues(sessionRestored);
    foreach (var value in new[]
             {
                 "Иванов Иван Иванович", "ivan@example.com", "79991234567",
                 "7707083893", "г. Москва, ул. Тверская, д. 1, кв. 5", "Волга-Трейд ООО"
             })
    {
        if (!sessionValues.Contains(value, StringComparison.Ordinal))
        {
            failures.Add($"SESSION: значение не вернулось без карты — «{value}»");
        }
    }

    if (Regex.IsMatch(sessionValues, "~[0-9A-F]{10}"))
    {
        failures.Add("SESSION: в результате остались токены замен");
    }

    Console.WriteLine("SESSION: авто-восстановление по маркеру без карты работает");
}
catch (Exception ex)
{
    failures.Add("SESSION: исключение — " + ex.Message);
}

// 9. Таблицы Excel: заголовки и автофильтры согласованы, книга валидна.
if (reference is not null)
{
    try
    {
        var baselineErrors = CountValidationErrors(reference);
        foreach (var mode in new[] { AnonymizationMode.Pseudonym, AnonymizationMode.Mask, AnonymizationMode.Hash })
        {
            var modePath = Path.Combine(workDirectory, $"reference.table.{mode}.xlsm");
            service.AnonymizeFile(reference, modePath, new AnonymizationSettings { Mode = mode });

            CheckTableIntegrity(reference, modePath, mode, failures);

            var errors = CountValidationErrors(modePath);
            if (errors != baselineErrors)
            {
                failures.Add($"TABLES: режим {mode} — ошибок валидации {errors}, у эталона {baselineErrors}");
            }
        }

        Console.WriteLine("TABLES: заголовки и автофильтры согласованы, валидация как у эталона");
    }
    catch (Exception ex)
    {
        failures.Add("TABLES: исключение — " + ex.Message);
    }
}

// 10. Обучаемые правила: «оставить это значение» должно переживать повторную обработку.
try
{
    var rules = new UserRulesStore();
    rules.Keep(EntityType.Person, "Иванов Иван Иванович");

    var rulesService = new DocumentService(rules: rules);
    var keepPath = Path.Combine(workDirectory, "contacts.keep.xlsx");
    rulesService.AnonymizeFile(contactsPath, keepPath, new AnonymizationSettings());

    var keptOutput = ReadXlsxValues(keepPath);
    if (!keptOutput.Contains("Иванов Иван Иванович", StringComparison.Ordinal))
    {
        failures.Add("RULES: сохранённое значение было заменено");
    }

    if (keptOutput.Contains("ivan@example.com", StringComparison.Ordinal))
    {
        failures.Add("RULES: остальные значения не обезличены");
    }

    Console.WriteLine("RULES: пользовательское правило применено");
}
catch (Exception ex)
{
    failures.Add("RULES: исключение — " + ex.Message);
}

Console.WriteLine();
if (failures.Count == 0)
{
    Console.WriteLine("SMOKE TEST PASSED");
    return 0;
}

Console.WriteLine("SMOKE TEST FAILED:");
foreach (var failure in failures)
{
    Console.WriteLine("  - " + failure);
}

return 1;

static void Check(
    string label,
    string sourcePath,
    DocumentService service,
    IReadOnlyList<string> pii,
    List<string> failures,
    Func<string, string> reader)
{
    try
    {
        var detected = service.Detect(sourcePath, new AnonymizationSettings());
        if (detected.Count == 0)
        {
            failures.Add($"{label}: не найдено ни одной сущности");
            return;
        }

        var outputPath = Path.Combine(Path.GetDirectoryName(sourcePath)!, Path.GetFileNameWithoutExtension(sourcePath) + ".clean" + Path.GetExtension(sourcePath));
        var result = service.AnonymizeFile(sourcePath, outputPath, new AnonymizationSettings());
        var output = reader(result.OutputPath);

        foreach (var value in pii)
        {
            if (output.Contains(value, StringComparison.Ordinal))
            {
                failures.Add($"{label}: значение осталось в результате — «{value}»");
            }
        }

        if (result.Mapping.Count == 0)
        {
            failures.Add($"{label}: словарь замен пуст");
        }

        Console.WriteLine($"{label}: OK, найдено {detected.Count}, замен {result.Mapping.Count}");
    }
    catch (Exception ex)
    {
        failures.Add($"{label}: исключение — {ex.Message}");
    }
}

static void CreateOds(string path)
{
    var content = """
<?xml version="1.0" encoding="UTF-8"?>
<office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
  xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
  xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" office:version="1.2">
  <office:body>
    <office:spreadsheet>
      <table:table table:name="Лист1">
        <table:table-row>
          <table:table-cell><text:p>Иванов Иван Иванович</text:p></table:table-cell>
          <table:table-cell><text:p>ivan@example.com</text:p></table:table-cell>
        </table:table-row>
        <table:table-row>
          <table:table-cell><text:p>+7 999 123-45-67</text:p></table:table-cell>
          <table:table-cell><text:p>г. Москва, ул. Тверская, д. 1, кв. 5</text:p></table:table-cell>
        </table:table-row>
      </table:table>
    </office:spreadsheet>
  </office:body>
</office:document-content>
""";

    using var stream = File.Create(path);
    using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
    var entry = archive.CreateEntry("content.xml");
    using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
    writer.Write(content);
}

static string ReadOds(string path)
{
    using var stream = File.OpenRead(path);
    using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
    var entry = archive.GetEntry("content.xml")!;
    using var reader = new StreamReader(entry.Open());
    return reader.ReadToEnd();
}

static string? FindReference()
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    for (var i = 0; i < 8 && directory is not null; i++, directory = directory.Parent)
    {
        var candidate = Path.Combine(directory.FullName, "samples", "reference.xlsm");
        if (File.Exists(candidate))
        {
            return candidate;
        }
    }

    return null;
}

static bool IsTargetedPart(string name) =>
    name.Equals("xl/sharedStrings.xml", StringComparison.OrdinalIgnoreCase)
    || (name.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
    || (name.StartsWith("xl/pivotCache/pivotCacheDefinition", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
    || (name.StartsWith("xl/pivotCache/pivotCacheRecords", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
    || (name.StartsWith("xl/comments", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
    || (name.StartsWith("xl/tables/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && !name.Contains("/_rels/", StringComparison.OrdinalIgnoreCase))
    || (name.StartsWith("xl/charts/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));

static string[] EntryNames(string path)
{
    using var archive = ZipFile.OpenRead(path);
    return archive.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
}

static bool EntryEquals(string first, string second, string name)
{
    var left = EntryHash(first, name);
    var right = EntryHash(second, name);
    return left is not null && right is not null && left.AsSpan().SequenceEqual(right);
}

static string ReadXlsxValues(string path)
{
    using var document = SpreadsheetDocument.Open(path, false);
    var workbookPart = document.WorkbookPart!;
    var shared = workbookPart.SharedStringTablePart?.SharedStringTable?
        .Elements<S.SharedStringItem>()
        .Select(item => item.InnerText)
        .ToList() ?? new List<string>();

    var builder = new StringBuilder();
    foreach (var sheet in workbookPart.Workbook.Sheets!.Elements<S.Sheet>())
    {
        var worksheetPart = (WorksheetPart)workbookPart.GetPartById(sheet.Id!.Value!);
        foreach (var cell in worksheetPart.Worksheet.Descendants<S.Cell>())
        {
            var type = cell.DataType?.Value;
            string? value;
            if (type == S.CellValues.SharedString)
            {
                value = int.TryParse(cell.CellValue?.Text, out var index) && index >= 0 && index < shared.Count
                    ? shared[index]
                    : null;
            }
            else
            {
                value = cell.InlineString?.InnerText ?? cell.CellValue?.Text;
            }

            if (!string.IsNullOrEmpty(value))
            {
                builder.AppendLine(value);
            }
        }
    }

    return builder.ToString();
}

static bool HasDuplicatePivotStrings(string path)
{
    using var archive = ZipFile.OpenRead(path);
    foreach (var entry in archive.Entries.Where(e =>
        e.FullName.StartsWith("xl/pivotCache/pivotCacheDefinition", StringComparison.OrdinalIgnoreCase)
        && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
    {
        using var stream = entry.Open();
        var document = XDocument.Load(stream);
        var values = document.Descendants()
            .Where(e => e.Name.LocalName == "s")
            .Select(e => (string?)e.Attribute("v"))
            .Where(v => v is not null)
            .ToList();

        if (values.Count != values.Distinct(StringComparer.Ordinal).Count())
        {
            return true;
        }
    }

    return false;
}

static byte[]? EntryHash(string path, string name)
{
    using var archive = ZipFile.OpenRead(path);
    var entry = archive.GetEntry(name);
    if (entry is null)
    {
        return null;
    }

    using var stream = entry.Open();
    return SHA256.HashData(stream);
}

static int CountValidationErrors(string path)
{
    using var document = SpreadsheetDocument.Open(path, false);
    var validator = new OpenXmlValidator(FileFormatVersions.Office2016);
    return validator.Validate(document).Count();
}

static void CreateDateWorkbook(string path, double dateSerial)
{
    using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
    var workbookPart = document.AddWorkbookPart();
    workbookPart.Workbook = new S.Workbook();
    var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
    var sheetData = new S.SheetData();
    worksheetPart.Worksheet = new S.Worksheet(sheetData);

    var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
    stylesPart.Stylesheet = new S.Stylesheet(
        new S.Fonts(new S.Font()) { Count = 1U },
        new S.Fills(new S.Fill()) { Count = 1U },
        new S.Borders(new S.Border()) { Count = 1U },
        new S.CellStyleFormats(new S.CellFormat { NumberFormatId = 0U }) { Count = 1U },
        new S.CellFormats(
            new S.CellFormat { NumberFormatId = 0U },
            new S.CellFormat { NumberFormatId = 14U, ApplyNumberFormat = true }) { Count = 2U },
        new S.CellStyles(new S.CellStyle { Name = "Normal", FormatId = 0U }) { Count = 1U });
    stylesPart.Stylesheet.Save();

    static S.Cell TextCell(string reference, string text) => new()
    {
        CellReference = reference,
        DataType = S.CellValues.InlineString,
        InlineString = new S.InlineString(new S.Text(text))
    };

    void AddTextRow(uint index, string column, string text)
    {
        var row = new S.Row { RowIndex = index };
        row.Append(TextCell(column + index, text));
        sheetData.Append(row);
    }

    // Две колонки «Дата»: A — с дата-форматом ячейки, B — без него.
    var headerRow = new S.Row { RowIndex = 1U };
    headerRow.Append(TextCell("A1", "Дата"));
    headerRow.Append(TextCell("B1", "Дата"));
    sheetData.Append(headerRow);

    var dateRow = new S.Row { RowIndex = 2U };
    dateRow.Append(new S.Cell
    {
        CellReference = "A2",
        StyleIndex = 1U,
        CellValue = new S.CellValue(dateSerial.ToString(CultureInfo.InvariantCulture))
    });
    // B2 — серийный номер даты без дата-формата: должен сдвинуться по заголовку колонки.
    dateRow.Append(new S.Cell
    {
        CellReference = "B2",
        CellValue = new S.CellValue(dateSerial.ToString(CultureInfo.InvariantCulture))
    });
    sheetData.Append(dateRow);

    var textRow = new S.Row { RowIndex = 3U };
    textRow.Append(TextCell("A3", "12.01.2026"));
    textRow.Append(TextCell("B3", "01.02.26 0:00"));
    sheetData.Append(textRow);

    AddTextRow(4U, "A", "2026-01-31");
    AddTextRow(5U, "A", "12 января 2026");

    workbookPart.Workbook.AppendChild(new S.Sheets(new S.Sheet
    {
        Name = "Даты",
        SheetId = 1U,
        Id = workbookPart.GetIdOfPart(worksheetPart)
    }));
    workbookPart.Workbook.Save();
}

static string? ReadCellValue(string path, string reference)
{
    using var document = SpreadsheetDocument.Open(path, false);
    var workbookPart = document.WorkbookPart!;
    var shared = workbookPart.SharedStringTablePart?.SharedStringTable?
        .Elements<S.SharedStringItem>()
        .Select(item => item.InnerText)
        .ToList() ?? new List<string>();

    foreach (var sheet in workbookPart.Workbook.Sheets!.Elements<S.Sheet>())
    {
        var worksheetPart = (WorksheetPart)workbookPart.GetPartById(sheet.Id!.Value!);
        foreach (var cell in worksheetPart.Worksheet.Descendants<S.Cell>())
        {
            if (cell.CellReference?.Value != reference)
            {
                continue;
            }

            if (cell.DataType?.Value == S.CellValues.SharedString)
            {
                return int.TryParse(cell.CellValue?.Text, out var index) && index >= 0 && index < shared.Count
                    ? shared[index]
                    : null;
            }

            return cell.InlineString?.InnerText ?? cell.CellValue?.Text;
        }
    }

    return null;
}

static string? FindToken(WorkbookPart workbookPart)
{
    var shared = workbookPart.SharedStringTablePart?.SharedStringTable;
    if (shared is not null)
    {
        foreach (var item in shared.Elements<S.SharedStringItem>())
        {
            if (Regex.IsMatch(item.InnerText, "~[0-9A-F]{10}"))
            {
                return item.InnerText;
            }
        }
    }

    foreach (var sheet in workbookPart.Workbook.Sheets!.Elements<S.Sheet>())
    {
        var worksheetPart = (WorksheetPart)workbookPart.GetPartById(sheet.Id!.Value!);
        foreach (var cell in worksheetPart.Worksheet.Descendants<S.Cell>())
        {
            var text = cell.InlineString?.InnerText;
            if (text is not null && Regex.IsMatch(text, "~[0-9A-F]{10}"))
            {
                return text;
            }
        }
    }

    return null;
}

static void ModifyWorkbook(string source, string target)
{
    File.Copy(source, target, true);
    using var document = SpreadsheetDocument.Open(target, true);
    var workbookPart = document.WorkbookPart!;
    var sheets = workbookPart.Workbook.Sheets!;
    var token = FindToken(workbookPart) ?? throw new InvalidOperationException("В книге нет токенов замен");

    var firstSheet = sheets.Elements<S.Sheet>().First();
    firstSheet.Name = "Переименованный";
    var firstPart = (WorksheetPart)workbookPart.GetPartById(firstSheet.Id!.Value!);
    var lastRow = firstPart.Worksheet.Descendants<S.Row>().LastOrDefault();
    var rowIndex = (lastRow?.RowIndex?.Value ?? 1U) + 1U;
    var appendedRow = new S.Row { RowIndex = rowIndex };
    appendedRow.Append(new S.Cell
    {
        CellReference = "A" + rowIndex,
        DataType = S.CellValues.InlineString,
        InlineString = new S.InlineString(new S.Text(token))
    });
    firstPart.Worksheet.Append(appendedRow);
    firstPart.Worksheet.Save();

    var addedPart = workbookPart.AddNewPart<WorksheetPart>();
    var addedData = new S.SheetData();
    addedPart.Worksheet = new S.Worksheet(addedData);
    var addedRow = new S.Row { RowIndex = 1U };
    addedRow.Append(new S.Cell
    {
        CellReference = "A1",
        DataType = S.CellValues.InlineString,
        InlineString = new S.InlineString(new S.Text(token))
    });
    addedData.Append(addedRow);

    sheets.Append(new S.Sheet
    {
        Name = "Добавленный",
        SheetId = (uint)(sheets.Elements<S.Sheet>().Count() + 1),
        Id = workbookPart.GetIdOfPart(addedPart)
    });
    workbookPart.Workbook.Save();
}

static void CheckTableIntegrity(string referencePath, string outputPath, AnonymizationMode mode, List<string> failures)
{
    var ns = XNamespace.Get("http://schemas.openxmlformats.org/spreadsheetml/2006/main");
    var pkg = XNamespace.Get("http://schemas.openxmlformats.org/package/2006/relationships");

    var outputTables = ReadTableParts(outputPath, ns, pkg);
    var referenceTables = ReadTableParts(referencePath, ns, pkg);

    foreach (var pair in outputTables)
    {
        var part = pair.Key;
        var info = pair.Value;
        var cells = ReadSheetCells(outputPath, info.SheetPart, ns);

        for (var i = 0; i < info.Names.Count; i++)
        {
            var address = ColumnName(info.StartColumn + i) + info.StartRow;
            cells.TryGetValue(address, out var header);
            if (!string.Equals(header, info.Names[i], StringComparison.Ordinal))
            {
                failures.Add($"TABLES: {part} — заголовок «{info.Names[i]}» не совпадает с ячейкой «{header}»");
            }
        }

        foreach (var filter in info.Filters)
        {
            if (filter.ColumnId is null)
            {
                continue;
            }

            var column = ColumnName(info.StartColumn + filter.ColumnId.Value);
            var found = cells.Any(cell =>
                cell.Key.StartsWith(column, StringComparison.Ordinal)
                && int.TryParse(cell.Key[column.Length..], out var row)
                && row > info.StartRow
                && string.Equals(cell.Value, filter.Value, StringComparison.Ordinal));
            if (!found)
            {
                failures.Add($"TABLES: {part} — значение автофильтра «{filter.Value}» отсутствует в данных");
            }
        }

        if (referenceTables.TryGetValue(part, out var referenceInfo))
        {
            foreach (var original in referenceInfo.Filters)
            {
                if (string.IsNullOrEmpty(original.Value))
                {
                    continue;
                }

                if (info.Filters.Any(current => string.Equals(current.Value, original.Value, StringComparison.Ordinal)))
                {
                    failures.Add($"TABLES: режим {mode} — автофильтр «{original.Value}» не обезличен");
                }
            }
        }
    }
}

static Dictionary<string, TablePartInfo> ReadTableParts(string path, XNamespace ns, XNamespace pkg)
{
    using var archive = ZipFile.OpenRead(path);
    var shared = ReadArchiveSharedStrings(archive, ns);
    var tableSheet = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    foreach (var entry in archive.Entries.Where(entry =>
                 entry.FullName.StartsWith("xl/worksheets/_rels/", StringComparison.OrdinalIgnoreCase)
                 && entry.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))
    {
        var sheetPart = "xl/worksheets/" + Path.GetFileName(entry.FullName)[..^".rels".Length];
        using var stream = entry.Open();
        var document = XDocument.Load(stream);
        foreach (var relationship in document.Descendants(pkg + "Relationship"))
        {
            var target = (string?)relationship.Attribute("Target");
            if (string.IsNullOrEmpty(target) || !target.Contains("tables/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var normalized = target.Replace('\\', '/').TrimStart('.', '/');
            tableSheet["xl/" + normalized] = sheetPart;
        }
    }

    var result = new Dictionary<string, TablePartInfo>(StringComparer.OrdinalIgnoreCase);
    foreach (var entry in archive.Entries.Where(entry =>
                 entry.FullName.StartsWith("xl/tables/", StringComparison.OrdinalIgnoreCase)
                 && entry.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                 && !entry.FullName.Contains("/_rels/", StringComparison.OrdinalIgnoreCase)))
    {
        if (!tableSheet.TryGetValue(entry.FullName, out var sheetPart))
        {
            continue;
        }

        using var stream = entry.Open();
        var document = XDocument.Load(stream);
        var root = document.Root!;
        var reference = (string?)root.Attribute("ref");
        if (reference is null)
        {
            continue;
        }

        var parts = reference.Split(':');
        var start = parts[0];
        var end = parts.Length > 1 ? parts[1] : parts[0];
        var startRow = RowNumberLocal(start);
        var endRow = RowNumberLocal(end);
        var headerCount = Math.Max((int?)root.Attribute("headerRowCount") ?? 1, 1);
        var names = root.Descendants(ns + "tableColumn")
            .Select(column => (string?)column.Attribute("name") ?? string.Empty)
            .ToList();

        var info = new TablePartInfo
        {
            SheetPart = sheetPart,
            StartColumn = ColumnIndexLocal(ColumnLettersLocal(start)),
            StartRow = startRow
        };
        info.Names.AddRange(names);

        foreach (var filterColumn in root.Descendants(ns + "filterColumn"))
        {
            var columnId = (int?)filterColumn.Attribute("colId");
            foreach (var filter in filterColumn.Descendants(ns + "filter"))
            {
                var value = (string?)filter.Attribute("val");
                if (!string.IsNullOrEmpty(value))
                {
                    info.Filters.Add((columnId, value));
                }
            }
        }

        _ = endRow;
        _ = headerCount;
        result[entry.FullName] = info;
    }

    return result;
}

static Dictionary<string, string> ReadSheetCells(string path, string sheetPart, XNamespace ns)
{
    using var archive = ZipFile.OpenRead(path);
    var shared = ReadArchiveSharedStrings(archive, ns);
    var entry = archive.GetEntry(sheetPart);
    var result = new Dictionary<string, string>(StringComparer.Ordinal);
    if (entry is null)
    {
        return result;
    }

    using var stream = entry.Open();
    var document = XDocument.Load(stream);
    foreach (var cell in document.Descendants(ns + "c"))
    {
        var reference = (string?)cell.Attribute("r");
        if (reference is null)
        {
            continue;
        }

        var type = (string?)cell.Attribute("t");
        string? value;
        if (type == "s")
        {
            value = int.TryParse(cell.Element(ns + "v")?.Value, out var index) && index >= 0 && index < shared.Count
                ? shared[index]
                : null;
        }
        else if (type == "inlineStr")
        {
            value = string.Concat(cell.Descendants(ns + "t").Select(text => text.Value));
        }
        else
        {
            value = cell.Element(ns + "v")?.Value;
        }

        if (value is not null)
        {
            result[reference] = value;
        }
    }

    return result;
}

static List<string> ReadArchiveSharedStrings(ZipArchive archive, XNamespace ns)
{
    var entry = archive.GetEntry("xl/sharedStrings.xml");
    if (entry is null)
    {
        return new List<string>();
    }

    using var stream = entry.Open();
    var document = XDocument.Load(stream);
    return document.Descendants(ns + "si")
        .Select(item => string.Concat(item.Descendants(ns + "t").Select(text => text.Value)))
        .ToList();
}

static string ColumnLettersLocal(string reference)
{
    var end = 0;
    while (end < reference.Length && char.IsLetter(reference[end]))
    {
        end++;
    }

    return reference[..end].ToUpperInvariant();
}

static int RowNumberLocal(string reference)
{
    var start = 0;
    while (start < reference.Length && char.IsLetter(reference[start]))
    {
        start++;
    }

    return int.TryParse(reference[start..], out var row) ? row : 0;
}

static int ColumnIndexLocal(string letters)
{
    var index = 0;
    foreach (var ch in letters)
    {
        index = index * 26 + (ch - 'A' + 1);
    }

    return index;
}

static string ColumnName(int index)
{
    var result = string.Empty;
    while (index > 0)
    {
        var remainder = (index - 1) % 26;
        result = (char)('A' + remainder) + result;
        index = (index - 1) / 26;
    }

    return result;
}

sealed class TablePartInfo
{
    public string SheetPart { get; set; } = string.Empty;

    public int StartColumn { get; set; }

    public int StartRow { get; set; }

    public List<string> Names { get; } = new();

    public List<(int? ColumnId, string Value)> Filters { get; } = new();
}
