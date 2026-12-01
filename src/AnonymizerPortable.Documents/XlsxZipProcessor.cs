using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AnonymizerPortable.Core;

namespace AnonymizerPortable.Documents;

/// <summary>Ячейка листа для предпросмотра.</summary>
public sealed record SheetCell(string Address, int Row, string Column, string Text, string Display);

/// <summary>Содержимое одного листа для предпросмотра.</summary>
public sealed record SheetContent(string Name, IReadOnlyList<TextSegment> Segments, IReadOnlyList<SheetCell> Cells);

/// <summary>Результат обработки книги: какие даты были сдвинуты.</summary>
public sealed record XlsxAnonymizeResult(int DateShiftDays, IReadOnlyCollection<string> ShiftedDates);

/// <summary>
/// Безопасная правка XLSX/XLSM на уровне ZIP-контейнера.
/// Переписываются только текстовые узлы (общие строки, inline-строки, кэш сводных,
/// примечания, автофильтры таблиц, кэш диаграмм) и числовые даты.
/// Все остальные части — VBA-проект, стили, связи, calcChain, content types —
/// копируются без изменений.
///
/// Таблицы Excel («Умные таблицы») защищаются отдельно: строка заголовков и итогов
/// не обезличивается, а значения автофильтра заменяются согласованно с данными.
/// Иначе Excel считает таблицу повреждённой и запускает восстановление.
/// </summary>
public static class XlsxZipProcessor
{
    private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace XmlNs = XNamespace.Xml;

    public const int DefaultDateShiftDays = -731;

    private static readonly string[] NameStopWords =
    {
        "не указан", "не указано", "все", "итого", "цена", "заказ", "возврат", "оплата",
        "привязано", "перерасчет", "выручка", "оплачено", "долг", "клиентов", "реализаций",
        "ндс", "наценка", "прибыль", "остаток", "разница", "комментарий", "конфет",
        "дата", "таблица", "сумма", "поле", "названия", "общий итог", "фильтр",
        "строк", "столбц", "период", "месяц", "год", "номер", "клиенты", "задолженност"
    };

    private sealed record ColumnHint(EntityType Type, int HeaderRow);

    private sealed class TableInfo
    {
        public HashSet<int> ProtectedRows { get; } = new();

        public List<string> FilterValues { get; } = new();
    }

    private sealed record StylesInfo(HashSet<int> DateStyles, HashSet<int> TextStyles, Dictionary<int, string> CustomFormats);

    // ------------------------------------------------------------------ чтение

    public static IReadOnlyList<SheetContent> ExtractSheets(string path)
    {
        using var stream = OpenSharedRead(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var shared = ReadSharedStrings(archive);
        var sheetNames = ReadSheetNames(archive);
        var styles = ReadStyles(archive);
        var result = new List<SheetContent>();

        foreach (var entry in archive.Entries.Where(e => IsWorksheet(e.FullName)))
        {
            var document = LoadXml(entry);
            var name = sheetNames.TryGetValue(entry.FullName, out var sheetName) ? sheetName : entry.FullName;
            var hints = BuildHeaderHints(document, shared);
            var segments = new List<TextSegment>();
            var cells = new List<SheetCell>();

            foreach (var cell in document.Descendants(Ns + "c"))
            {
                if (cell.Element(Ns + "f") is not null)
                {
                    continue;
                }

                var address = cell.Attribute("r")?.Value ?? string.Empty;
                var column = ColumnLetters(address);
                var text = GetCellText(cell, shared);
                if (text is null)
                {
                    var numericRaw = GetNumericText(cell);
                    var hintIsDate = hints.TryGetValue(column, out var hint) && hint.Type == EntityType.Date;
                    if (TryGetDate(cell, styles, out var serial)
                        || (hintIsDate && numericRaw is not null && TryParsePlausibleSerial(numericRaw, out serial)))
                    {
                        text = DateTime.FromOADate(serial).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
                    }

                    text ??= numericRaw;
                }
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                segments.Add(new TextSegment(text, $"{name}!{address}"));
                cells.Add(new SheetCell(
                    address,
                    RowNumber(address),
                    ColumnLetters(address),
                    text,
                    text));
            }

            result.Add(new SheetContent(name, segments, cells));
        }

        return result;
    }

    public static IReadOnlyList<TextSegment> Extract(string path) =>
        ExtractSheets(path).SelectMany(sheet => sheet.Segments).ToList();

    public static string ReadAllText(string path) =>
        string.Join("\n", Extract(path).Select(segment => segment.Text));

    /// <summary>
    /// Пометки к листам-дашбордам: сколько диаграмм и их заголовки.
    /// Нужны, чтобы предпросмотр не выглядел «пустым» для листов с диаграммами.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadSheetNotes(string path)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var stream = OpenSharedRead(path);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var sheetNames = ReadSheetNames(archive);

            foreach (var entry in archive.Entries.Where(e => IsWorksheet(e.FullName)))
            {
                var name = sheetNames.TryGetValue(entry.FullName, out var sheetName) ? sheetName : entry.FullName;
                var notes = new List<string>();
                var drawings = ReadRelatedParts(archive, entry.FullName, "/drawing").ToList();
                var chartTitles = new List<string>();

                foreach (var drawing in drawings)
                {
                    foreach (var chart in ReadRelatedParts(archive, drawing, "/chart"))
                    {
                        chartTitles.Add(ReadChartTitle(archive, chart) ?? string.Empty);
                    }
                }

                if (chartTitles.Count > 0)
                {
                    notes.Add($"Лист-дашборд: диаграмм — {chartTitles.Count}.");
                    foreach (var title in chartTitles.Where(title => title.Length > 0).Take(6))
                    {
                        notes.Add($"Диаграмма: «{title}»");
                    }
                }
                else if (drawings.Count > 0)
                {
                    notes.Add("Лист содержит графические объекты (дашборд).");
                }

                if (notes.Count > 0)
                {
                    result[name] = notes;
                }
            }
        }
        catch
        {
            // Пометки — вспомогательная информация; ошибки чтения не критичны.
        }

        return result;
    }

    private static IEnumerable<string> ReadRelatedParts(ZipArchive archive, string sourcePart, string typeSuffix)
    {
        var slash = sourcePart.LastIndexOf('/');
        var relsPath = slash < 0
            ? "_rels/" + sourcePart + ".rels"
            : sourcePart[..slash] + "/_rels/" + sourcePart[(slash + 1)..] + ".rels";
        var relsEntry = archive.GetEntry(relsPath);
        if (relsEntry is null)
        {
            yield break;
        }

        XDocument rels;
        try
        {
            rels = LoadXml(relsEntry);
        }
        catch
        {
            yield break;
        }

        foreach (var relationship in rels.Descendants(PackageRelNs + "Relationship"))
        {
            var type = (string?)relationship.Attribute("Type");
            if (type is null || !type.EndsWith(typeSuffix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var target = (string?)relationship.Attribute("Target");
            if (!string.IsNullOrEmpty(target))
            {
                yield return NormalizePartPath(target);
            }
        }
    }

    private static string? ReadChartTitle(ZipArchive archive, string chartPart)
    {
        var entry = archive.GetEntry(chartPart);
        if (entry is null)
        {
            return null;
        }

        try
        {
            var document = LoadXml(entry);
            var title = document.Descendants().FirstOrDefault(element => element.Name.LocalName == "title");
            if (title is null)
            {
                return null;
            }

            var text = string.Concat(title.Descendants()
                .Where(element => element.Name.LocalName == "t"
                    && element.Name.NamespaceName == "http://schemas.openxmlformats.org/drawingml/2006/main")
                .Select(element => element.Value));
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
        catch
        {
            return null;
        }
    }

    // ------------------------------------------------------------ анонимизация

    public static XlsxAnonymizeResult Anonymize(
        string sourcePath,
        string outputPath,
        Func<string, string> transform,
        Func<string, EntityType, string>? forcedTransform = null,
        AnonymizationSettings? settings = null)
    {
        settings ??= new AnonymizationSettings();
        var manual = settings.Manual;
        // «Только выбранные» с пустым выбором означает «ничего не менять», а не «обработать всё».
        var manualOnly = manual is { OnlySelected: true };
        var datesEnabled = settings.EnabledTypes.Contains(EntityType.Date);
        var shiftDays = datesEnabled ? DefaultDateShiftDays : 0;
        var shiftedDates = new HashSet<string>(StringComparer.Ordinal);

        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var sourceStream = OpenSharedRead(sourcePath);
        using var source = new ZipArchive(sourceStream, ZipArchiveMode.Read);
        var shared = ReadSharedStrings(source);
        var sheetNames = ReadSheetNames(source);
        var styles = ReadStyles(source);
        var tables = ReadTables(source, sheetNames);

        var worksheets = new List<(ZipArchiveEntry Entry, XDocument Document, string Name, Dictionary<string, ColumnHint> Hints, TableInfo? Table)>();
        var protectedShared = new HashSet<int>();
        var dataShared = new HashSet<int>();

        foreach (var entry in source.Entries.Where(e => IsWorksheet(e.FullName)))
        {
            var document = LoadXml(entry);
            var name = sheetNames.TryGetValue(entry.FullName, out var sheetName) ? sheetName : entry.FullName;
            tables.TryGetValue(name, out var table);
            worksheets.Add((entry, document, name, BuildHeaderHints(document, shared), table));

            foreach (var cell in document.Descendants(Ns + "c"))
            {
                if ((string?)cell.Attribute("t") != "s")
                {
                    continue;
                }

                if (!int.TryParse(cell.Element(Ns + "v")?.Value, out var index))
                {
                    continue;
                }

                if (table is not null && table.ProtectedRows.Contains(RowNumber(cell.Attribute("r")?.Value)))
                {
                    protectedShared.Add(index);
                }
                else
                {
                    dataShared.Add(index);
                }
            }
        }

        var skipShared = manualOnly
            ? new HashSet<int>(Enumerable.Range(0, shared.Count))
            : new HashSet<int>(protectedShared.Where(index => !dataShared.Contains(index)));

        var forcedValues = manualOnly
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : BuildForcedValues(worksheets, shared, forcedTransform, settings.EnabledTypes);

        using var outputStream = File.Create(outputPath);
        using var target = new ZipArchive(outputStream, ZipArchiveMode.Create);

        foreach (var entry in source.Entries)
        {
            byte[]? replacement = null;

            if (entry.FullName == "xl/sharedStrings.xml")
            {
                replacement = manualOnly
                    ? null
                    : TransformSharedStrings(entry, forcedValues, transform, skipShared);
            }
            else if (IsWorksheet(entry.FullName))
            {
                var worksheet = worksheets.FirstOrDefault(item => item.Entry.FullName == entry.FullName);
                if (worksheet.Entry is not null)
                {
                    replacement = TransformWorksheet(
                        worksheet.Document,
                        shared,
                        worksheet.Hints,
                        worksheet.Table,
                        forcedValues,
                        transform,
                        forcedTransform,
                        settings,
                        worksheet.Name,
                        manualOnly,
                        styles,
                        shiftDays,
                        shiftedDates);
                }
            }
            else if (IsPivotDefinition(entry.FullName))
            {
                replacement = manualOnly
                    ? null
                    : TransformPivotDefinition(entry, forcedValues, transform, styles, shiftDays, shiftedDates);
            }
            else if (IsPivotRecords(entry.FullName))
            {
                replacement = manualOnly
                    ? null
                    : TransformPivotRecords(entry, source, styles, shiftDays, shiftedDates);
            }
            else if (IsTable(entry.FullName))
            {
                replacement = manualOnly
                    ? null
                    : TransformTable(entry, forcedValues, transform);
            }
            else if (IsComments(entry.FullName))
            {
                replacement = manualOnly
                    ? null
                    : TransformComments(entry, forcedValues, transform);
            }
            else if (IsChart(entry.FullName))
            {
                replacement = manualOnly
                    ? null
                    : TransformChart(entry, forcedValues, transform, shiftDays, shiftedDates);
            }

            WriteEntry(target, entry, replacement);
        }

        return new XlsxAnonymizeResult(shiftDays, shiftedDates);
    }

    private static Dictionary<string, string> BuildForcedValues(
        IEnumerable<(ZipArchiveEntry Entry, XDocument Document, string Name, Dictionary<string, ColumnHint> Hints, TableInfo? Table)> worksheets,
        IReadOnlyList<string> shared,
        Func<string, EntityType, string>? forcedTransform,
        IReadOnlySet<EntityType> enabledTypes)
    {
        var forced = new Dictionary<string, string>(StringComparer.Ordinal);
        if (forcedTransform is null)
        {
            return forced;
        }

        foreach (var worksheet in worksheets)
        {
            foreach (var cell in worksheet.Document.Descendants(Ns + "c"))
            {
                if (cell.Element(Ns + "f") is not null)
                {
                    continue;
                }

                var column = ColumnLetters(cell.Attribute("r")?.Value);
                // Автозамена по заголовку столбца только для включённых категорий.
                if (!worksheet.Hints.TryGetValue(column, out var hint) || !enabledTypes.Contains(hint.Type))
                {
                    continue;
                }

                var row = RowNumber(cell.Attribute("r")?.Value);
                if (row <= hint.HeaderRow || (worksheet.Table?.ProtectedRows.Contains(row) ?? false))
                {
                    continue;
                }

                var text = GetCellText(cell, shared) ?? GetNumericText(cell);
                if (string.IsNullOrWhiteSpace(text) || IsPlaceholder(text) || IsHeaderLike(text))
                {
                    continue;
                }

                if (!IsValidForType(hint.Type, text))
                {
                    continue;
                }

                var replaced = forcedTransform(text, hint.Type);
                if (!string.IsNullOrEmpty(replaced) && !string.Equals(replaced, text, StringComparison.Ordinal))
                {
                    forced[text] = replaced;
                }
            }
        }

        return forced;
    }

    private static byte[]? TransformSharedStrings(
        ZipArchiveEntry entry,
        IReadOnlyDictionary<string, string> forcedValues,
        Func<string, string> transform,
        HashSet<int> skip) =>
        TransformXml(entry, document =>
        {
            var changed = false;
            var items = document.Descendants(Ns + "si").ToList();
            for (var i = 0; i < items.Count; i++)
            {
                if (skip.Contains(i))
                {
                    continue;
                }

                var item = items[i];
                var text = ConcatTexts(item);
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var replaced = forcedValues.TryGetValue(text, out var forced) ? forced : transform(text);
                if (string.Equals(replaced, text, StringComparison.Ordinal))
                {
                    continue;
                }

                item.RemoveNodes();
                item.Add(CreateText(replaced));
                changed = true;
            }

            return changed;
        });

    private static byte[]? TransformWorksheet(
        XDocument document,
        IReadOnlyList<string> shared,
        IReadOnlyDictionary<string, ColumnHint> hints,
        TableInfo? table,
        IReadOnlyDictionary<string, string> forcedValues,
        Func<string, string> transform,
        Func<string, EntityType, string>? forcedTransform,
        AnonymizationSettings settings,
        string sheetName,
        bool manualOnly,
        StylesInfo styles,
        int shiftDays,
        HashSet<string> shiftedDates)
    {
        var changed = false;
        var manual = settings.Manual;
        var datesEnabled = settings.EnabledTypes.Contains(EntityType.Date);

        foreach (var cell in document.Descendants(Ns + "c"))
        {
            if (cell.Element(Ns + "f") is not null)
            {
                continue;
            }

            var address = cell.Attribute("r")?.Value;
            var column = ColumnLetters(address);
            var row = RowNumber(address);

            // Строки заголовков и итогов «умной таблицы» не трогаем: иначе Excel
            // считает таблицу повреждённой и запускает восстановление.
            if (table is not null && table.ProtectedRows.Contains(row))
            {
                // Если та же общая строка используется и в данных, она будет заменена
                // в sharedStrings. Для заголовка сохраняем исходный текст локально,
                // иначе имя столбца таблицы перестанет совпадать с ячейкой.
                if ((string?)cell.Attribute("t") == "s")
                {
                    var original = GetCellText(cell, shared);
                    if (original is not null)
                    {
                        SetInlineString(cell, original);
                        changed = true;
                    }
                }

                continue;
            }

            var type = (string?)cell.Attribute("t");
            var text = GetCellText(cell, shared);
            var numeric = text is null ? GetNumericText(cell) : null;
            var value = text ?? numeric;
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            var hintIsDate = hints.TryGetValue(column, out var dateHint)
                && dateHint.Type == EntityType.Date
                && row > dateHint.HeaderRow;
            var isDateCell = numeric is not null
                && (TryGetDate(cell, styles, out _)
                    || (hintIsDate && TryParsePlausibleSerial(numeric, out _)));
            var manualMatch = manual is not null
                && !manual.IsEmpty
                && manual.Matches(sheetName, column, row);

            // Даты в ячейках Excel сдвигаем как настоящие даты: тип, сортировка,
            // сводные и графики остаются рабочими.
            if (isDateCell && (manualMatch || (!manualOnly && datesEnabled)))
            {
                if (shiftDays != 0 && TryShiftSerial(numeric!, shiftDays, out var shifted))
                {
                    var valueElement = cell.Element(Ns + "v");
                    if (valueElement is not null)
                    {
                        valueElement.Value = shifted;
                        shiftedDates.Add(shifted);
                        changed = true;
                    }
                }
                else if (manualMatch && shiftDays == 0)
                {
                    var replaced = Forced(forcedTransform, transform, numeric!, hints, column, row, manual!);
                    if (!string.Equals(replaced, numeric, StringComparison.Ordinal))
                    {
                        SetInlineString(cell, replaced);
                        changed = true;
                    }
                }

                continue;
            }

            if (manualMatch)
            {
                var hintType = hints.TryGetValue(column, out var hint) ? hint.Type : EntityType.Custom;
                var replaced = manual!.Force
                    ? forcedTransform?.Invoke(value, hintType) ?? transform(value)
                    : transform(value);
                if (!string.IsNullOrEmpty(replaced) && !string.Equals(replaced, value, StringComparison.Ordinal))
                {
                    SetInlineString(cell, replaced);
                    changed = true;
                }

                continue;
            }

            if (manualOnly)
            {
                continue;
            }

            if (hints.TryGetValue(column, out var columnHint)
                && settings.EnabledTypes.Contains(columnHint.Type)
                && row > columnHint.HeaderRow
                && !IsPlaceholder(value)
                && !IsHeaderLike(value)
                && IsValidForType(columnHint.Type, value))
            {
                string? replaced = forcedValues.TryGetValue(value, out var forced) ? forced : null;
                if (replaced is null && forcedTransform is not null && (type is null || type == "n"))
                {
                    replaced = forcedTransform(value, columnHint.Type);
                }

                if (replaced is not null && !string.Equals(replaced, value, StringComparison.Ordinal))
                {
                    if (type == "s")
                    {
                        // Общая строка уже заменена в sharedStrings.xml.
                        continue;
                    }

                    SetInlineString(cell, replaced);
                    changed = true;
                    continue;
                }
            }

            if (type == "inlineStr")
            {
                var inline = cell.Element(Ns + "is");
                if (inline is null)
                {
                    continue;
                }

                var inlineText = ConcatTexts(inline);
                if (string.IsNullOrEmpty(inlineText))
                {
                    continue;
                }

                var replaced = transform(inlineText);
                if (string.Equals(replaced, inlineText, StringComparison.Ordinal))
                {
                    continue;
                }

                inline.RemoveNodes();
                inline.Add(CreateText(replaced));
                changed = true;
            }
            else if (type == "str")
            {
                var valueElement = cell.Element(Ns + "v");
                var stringValue = valueElement?.Value;
                if (string.IsNullOrEmpty(stringValue))
                {
                    continue;
                }

                var replaced = transform(stringValue);
                if (!string.Equals(replaced, stringValue, StringComparison.Ordinal))
                {
                    valueElement!.Value = replaced;
                    changed = true;
                }
            }
        }

        // Автофильтр на листе тоже хранит значения: заменяем их согласованно с данными.
        if (!manualOnly && document.Descendants(Ns + "autoFilter").Any())
        {
            foreach (var filter in document.Descendants(Ns + "autoFilter").SelectMany(a => a.Descendants(Ns + "filter")))
            {
                var attribute = filter.Attribute("val");
                var text = attribute?.Value;
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var replaced = forcedValues.TryGetValue(text, out var forced) ? forced : transform(text);
                if (!string.Equals(replaced, text, StringComparison.Ordinal))
                {
                    filter.SetAttributeValue("val", replaced);
                    changed = true;
                }
            }
        }

        return changed ? SaveXml(document) : null;
    }

    private static string Forced(
        Func<string, EntityType, string>? forcedTransform,
        Func<string, string> transform,
        string value,
        IReadOnlyDictionary<string, ColumnHint> hints,
        string column,
        int row,
        ManualSelection manual)
    {
        var type = hints.TryGetValue(column, out var hint) ? hint.Type : EntityType.Custom;
        var replaced = manual.Force
            ? forcedTransform?.Invoke(value, type) ?? transform(value)
            : transform(value);
        return replaced;
    }

    private static byte[]? TransformPivotDefinition(
        ZipArchiveEntry entry,
        IReadOnlyDictionary<string, string> forcedValues,
        Func<string, string> transform,
        StylesInfo styles,
        int shiftDays,
        HashSet<string> shiftedDates) =>
        TransformXml(entry, document =>
        {
            var changed = false;
            foreach (var field in document.Descendants(Ns + "cacheField"))
            {
                var sharedItems = field.Element(Ns + "sharedItems");
                if (sharedItems is null)
                {
                    continue;
                }

                // Поле сводной считается датой, если у него дата-формат или
                // в sharedItems есть элементы <d> (ISO-даты).
                var isDate = IsDateFormat((int?)field.Attribute("numFmtId") ?? 0, styles.CustomFormats)
                    || sharedItems.Elements(Ns + "d").Any();

                foreach (var stringItem in sharedItems.Elements(Ns + "s"))
                {
                    var attribute = stringItem.Attribute("v");
                    var text = attribute?.Value;
                    if (string.IsNullOrEmpty(text))
                    {
                        continue;
                    }

                    var replaced = forcedValues.TryGetValue(text, out var forced) ? forced : transform(text);
                    if (!string.Equals(replaced, text, StringComparison.Ordinal))
                    {
                        stringItem.SetAttributeValue("v", replaced);
                        changed = true;
                    }
                }

                if (shiftDays == 0 || !isDate)
                {
                    continue;
                }

                foreach (var dateItem in sharedItems.Elements(Ns + "d"))
                {
                    var attribute = dateItem.Attribute("v");
                    if (attribute is not null && TryShiftIso(attribute.Value, shiftDays, out var shifted))
                    {
                        attribute.Value = shifted;
                        shiftedDates.Add(shifted);
                        changed = true;
                    }
                }

                foreach (var numberItem in sharedItems.Elements(Ns + "n"))
                {
                    var attribute = numberItem.Attribute("v");
                    if (attribute is not null && TryShiftSerial(attribute.Value, shiftDays, out var shifted))
                    {
                        attribute.Value = shifted;
                        shiftedDates.Add(shifted);
                        changed = true;
                    }
                }
            }

            return changed;
        });

    private static byte[]? TransformPivotRecords(
        ZipArchiveEntry entry,
        ZipArchive source,
        StylesInfo styles,
        int shiftDays,
        HashSet<string> shiftedDates)
    {
        if (shiftDays == 0)
        {
            return null;
        }

        var definitionName = entry.FullName.Replace("pivotCacheRecords", "pivotCacheDefinition", StringComparison.OrdinalIgnoreCase);
        var definition = source.GetEntry(definitionName);
        if (definition is null)
        {
            return null;
        }

        var dateFields = new List<bool>();
        var definitionDocument = LoadXml(definition);
        foreach (var field in definitionDocument.Descendants(Ns + "cacheField"))
        {
            var sharedItems = field.Element(Ns + "sharedItems");
            var hasIsoDates = sharedItems is not null && sharedItems.Elements(Ns + "d").Any();
            dateFields.Add(hasIsoDates
                || IsDateFormat((int?)field.Attribute("numFmtId") ?? 0, styles.CustomFormats));
        }

        if (!dateFields.Any(flag => flag))
        {
            return null;
        }

        return TransformXml(entry, document =>
        {
            var changed = false;
            foreach (var record in document.Descendants(Ns + "r"))
            {
                var index = 0;
                foreach (var child in record.Elements())
                {
                    if (child.Name.LocalName is "extLst")
                    {
                        continue;
                    }

                    var isDate = index < dateFields.Count && dateFields[index];
                    index++;
                    if (!isDate)
                    {
                        continue;
                    }

                    var attribute = child.Attribute("v");
                    if (attribute is null)
                    {
                        continue;
                    }

                    if (child.Name.LocalName == "n" && TryShiftSerial(attribute.Value, shiftDays, out var serial))
                    {
                        attribute.Value = serial;
                        shiftedDates.Add(serial);
                        changed = true;
                    }
                    else if (child.Name.LocalName == "d" && TryShiftIso(attribute.Value, shiftDays, out var iso))
                    {
                        attribute.Value = iso;
                        shiftedDates.Add(iso);
                        changed = true;
                    }
                }
            }

            return changed;
        });
    }

    private static byte[]? TransformTable(
        ZipArchiveEntry entry,
        IReadOnlyDictionary<string, string> forcedValues,
        Func<string, string> transform) =>
        TransformXml(entry, document =>
        {
            var changed = false;
            foreach (var filter in document.Descendants(Ns + "filter"))
            {
                var attribute = filter.Attribute("val");
                var text = attribute?.Value;
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var replaced = forcedValues.TryGetValue(text, out var forced) ? forced : transform(text);
                if (!string.Equals(replaced, text, StringComparison.Ordinal))
                {
                    filter.SetAttributeValue("val", replaced);
                    changed = true;
                }
            }

            return changed;
        });

    private static byte[]? TransformComments(
        ZipArchiveEntry entry,
        IReadOnlyDictionary<string, string> forcedValues,
        Func<string, string> transform) =>
        TransformXml(entry, document =>
        {
            var changed = false;
            foreach (var comment in document.Descendants(Ns + "comment"))
            {
                var texts = comment.Descendants(Ns + "t").ToList();
                if (texts.Count == 0)
                {
                    continue;
                }

                var text = string.Concat(texts.Select(t => t.Value));
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var replaced = forcedValues.TryGetValue(text, out var forced) ? forced : transform(text);
                if (string.Equals(replaced, text, StringComparison.Ordinal))
                {
                    continue;
                }

                texts[0].Value = replaced;
                for (var i = 1; i < texts.Count; i++)
                {
                    texts[i].Value = string.Empty;
                }

                changed = true;
            }

            return changed;
        });

    private static byte[]? TransformChart(
        ZipArchiveEntry entry,
        IReadOnlyDictionary<string, string> forcedValues,
        Func<string, string> transform,
        int shiftDays,
        HashSet<string> shiftedDates) =>
        TransformXml(entry, document =>
        {
            var changed = false;

            foreach (var value in document.Descendants().Where(e =>
                         e.Name.LocalName == "v"
                         && e.Parent?.Name.LocalName == "pt"
                         && e.Parent.Parent?.Name.LocalName == "strCache"))
            {
                var text = value.Value;
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var replaced = forcedValues.TryGetValue(text, out var forced) ? forced : transform(text);
                if (!string.Equals(replaced, text, StringComparison.Ordinal))
                {
                    value.Value = replaced;
                    changed = true;
                }
            }

            foreach (var text in document.Descendants().Where(e =>
                         e.Name.LocalName == "t"
                         && e.Name.NamespaceName == "http://schemas.openxmlformats.org/drawingml/2006/main"))
            {
                var content = text.Value;
                if (string.IsNullOrEmpty(content))
                {
                    continue;
                }

                var replaced = transform(content);
                if (!string.Equals(replaced, content, StringComparison.Ordinal))
                {
                    text.Value = replaced;
                    changed = true;
                }
            }

            // Числовые даты в кэше диаграмм (numCache) сдвигаем как даты Excel.
            if (shiftDays != 0)
            {
                foreach (var numCache in document.Descendants().Where(e => e.Name.LocalName == "numCache"))
                {
                    var formatCode = numCache.Elements().FirstOrDefault(e => e.Name.LocalName == "formatCode")?.Value;
                    if (string.IsNullOrEmpty(formatCode) || !LooksLikeDateFormat(formatCode))
                    {
                        continue;
                    }

                    foreach (var value in numCache.Descendants().Where(e =>
                                 e.Name.LocalName == "v"
                                 && e.Parent?.Name.LocalName == "pt"))
                    {
                        if (TryShiftSerial(value.Value, shiftDays, out var shifted))
                        {
                            value.Value = shifted;
                            shiftedDates.Add(shifted);
                            changed = true;
                        }
                    }
                }
            }

            return changed;
        });

    // ------------------------------------------------------------ восстановление

    /// <summary>
    /// Возвращает исходные значения по карте замен. Работает независимо от позиций:
    /// токены ищутся по всему файлу, поэтому добавление листов, строк и столбцов не мешает.
    /// </summary>
    public static void Restore(string sourcePath, string outputPath, RestoreMap map)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var exact = BuildExactVariants(map);
        var patterns = BuildRestorePatterns(map);

        using var sourceStream = OpenSharedRead(sourcePath);
        using var source = new ZipArchive(sourceStream, ZipArchiveMode.Read);
        var styles = ReadStyles(source);
        var dateFieldsByDefinition = new Dictionary<string, List<bool>>(StringComparer.OrdinalIgnoreCase);

        using var outputStream = File.Create(outputPath);
        using var target = new ZipArchive(outputStream, ZipArchiveMode.Create);

        foreach (var entry in source.Entries)
        {
            byte[]? replacement = null;

            if (entry.FullName == "xl/sharedStrings.xml")
            {
                replacement = RestoreSharedStrings(entry, exact, patterns);
            }
            else if (IsWorksheet(entry.FullName))
            {
                replacement = RestoreWorksheet(entry, exact, patterns, styles, map);
            }
            else if (IsPivotDefinition(entry.FullName))
            {
                replacement = RestorePivotDefinition(entry, exact, patterns, map, styles, dateFieldsByDefinition);
            }
            else if (IsPivotRecords(entry.FullName))
            {
                replacement = RestorePivotRecords(entry, source, map, styles, dateFieldsByDefinition);
            }
            else if (IsTable(entry.FullName))
            {
                replacement = RestoreTable(entry, exact, patterns);
            }
            else if (IsComments(entry.FullName))
            {
                replacement = RestoreComments(entry, exact, patterns);
            }
            else if (IsChart(entry.FullName))
            {
                replacement = RestoreChart(entry, exact, patterns, map);
            }

            WriteEntry(target, entry, replacement);
        }
    }

    private static byte[]? RestoreSharedStrings(
        ZipArchiveEntry entry,
        IReadOnlyList<(string Replacement, List<string> Variants)> exact,
        IReadOnlyList<(Regex Pattern, List<string> Variants)> patterns) =>
        TransformXml(entry, document =>
        {
            var changed = false;
            foreach (var item in document.Descendants(Ns + "si"))
            {
                var text = ConcatTexts(item);
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var restored = RestoreText(text, exact, patterns);
                if (string.Equals(restored, text, StringComparison.Ordinal))
                {
                    continue;
                }

                item.RemoveNodes();
                item.Add(CreateText(restored));
                changed = true;
            }

            return changed;
        });

    private static byte[]? RestoreWorksheet(
        ZipArchiveEntry entry,
        IReadOnlyList<(string Replacement, List<string> Variants)> exact,
        IReadOnlyList<(Regex Pattern, List<string> Variants)> patterns,
        StylesInfo styles,
        RestoreMap map)
    {
        var changed = false;
        var document = LoadXml(entry);

        foreach (var cell in document.Descendants(Ns + "c"))
        {
            var type = (string?)cell.Attribute("t");

            if (type == "inlineStr")
            {
                var inline = cell.Element(Ns + "is");
                if (inline is null)
                {
                    continue;
                }

                var text = ConcatTexts(inline);
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var preferNumeric = !IsTextStyle(cell, styles);
                var restored = RestoreText(text, exact, patterns, preferNumeric);
                if (string.Equals(restored, text, StringComparison.Ordinal))
                {
                    continue;
                }

                // Числовые значения, которые при обезличивании стали строками,
                // возвращаем в числовой вид — так ячейка выглядит как в оригинале.
                if (IsNumericValue(restored) && preferNumeric)
                {
                    inline.Remove();
                    cell.SetAttributeValue("t", null);
                    var valueElement = cell.Element(Ns + "v");
                    if (valueElement is null)
                    {
                        valueElement = new XElement(Ns + "v");
                        var extension = cell.Element(Ns + "extLst");
                        if (extension is not null)
                        {
                            extension.AddBeforeSelf(valueElement);
                        }
                        else
                        {
                            cell.Add(valueElement);
                        }
                    }

                    valueElement.Value = restored;
                }
                else
                {
                    inline.RemoveNodes();
                    inline.Add(CreateText(restored));
                }

                changed = true;
            }
            else if (type == "str")
            {
                var valueElement = cell.Element(Ns + "v");
                var text = valueElement?.Value;
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var restored = RestoreText(text, exact, patterns);
                if (!string.Equals(restored, text, StringComparison.Ordinal))
                {
                    valueElement!.Value = restored;
                    changed = true;
                }
            }
            else
            {
                // Числовые даты (в том числе в колонках «Дата» без дата-формата)
                // узнаём по списку сдвинутых значений, а не только по стилю ячейки.
                var valueElement = cell.Element(Ns + "v");
                var raw = valueElement?.Value;
                if (string.IsNullOrEmpty(raw))
                {
                    continue;
                }

                if (map.DateShiftDays != 0
                    && map.ShiftedDates.Contains(raw)
                    && TryShiftSerial(raw, -map.DateShiftDays, out var original))
                {
                    valueElement!.Value = original;
                    changed = true;
                }
            }
        }

        // Автофильтры листа.
        foreach (var filter in document.Descendants(Ns + "autoFilter").SelectMany(a => a.Descendants(Ns + "filter")))
        {
            var attribute = filter.Attribute("val");
            var text = attribute?.Value;
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            var restored = RestoreText(text, exact, patterns);
            if (!string.Equals(restored, text, StringComparison.Ordinal))
            {
                filter.SetAttributeValue("val", restored);
                changed = true;
            }
        }

        return changed ? SaveXml(document) : null;
    }

    private static byte[]? RestorePivotDefinition(
        ZipArchiveEntry entry,
        IReadOnlyList<(string Replacement, List<string> Variants)> exact,
        IReadOnlyList<(Regex Pattern, List<string> Variants)> patterns,
        RestoreMap map,
        StylesInfo styles,
        Dictionary<string, List<bool>> cache) =>
        TransformXml(entry, document =>
        {
            var changed = false;
            var dateFields = new List<bool>();

            foreach (var field in document.Descendants(Ns + "cacheField"))
            {
                var isDate = IsDateFormat((int?)field.Attribute("numFmtId") ?? 0, styles.CustomFormats);
                dateFields.Add(isDate);
                var sharedItems = field.Element(Ns + "sharedItems");
                if (sharedItems is null)
                {
                    continue;
                }

                foreach (var stringItem in sharedItems.Elements(Ns + "s"))
                {
                    var attribute = stringItem.Attribute("v");
                    var text = attribute?.Value;
                    if (string.IsNullOrEmpty(text))
                    {
                        continue;
                    }

                    var restored = RestoreText(text, exact, patterns);
                    if (!string.Equals(restored, text, StringComparison.Ordinal))
                    {
                        stringItem.SetAttributeValue("v", restored);
                        changed = true;
                    }
                }

                if (!isDate || map.DateShiftDays == 0)
                {
                    continue;
                }

                foreach (var dateItem in sharedItems.Elements(Ns + "d"))
                {
                    var attribute = dateItem.Attribute("v");
                    if (attribute is not null
                        && map.ShiftedDates.Contains(attribute.Value)
                        && TryShiftIso(attribute.Value, -map.DateShiftDays, out var original))
                    {
                        attribute.Value = original;
                        changed = true;
                    }
                }

                foreach (var numberItem in sharedItems.Elements(Ns + "n"))
                {
                    var attribute = numberItem.Attribute("v");
                    if (attribute is not null
                        && map.ShiftedDates.Contains(attribute.Value)
                        && TryShiftSerial(attribute.Value, -map.DateShiftDays, out var original))
                    {
                        attribute.Value = original;
                        changed = true;
                    }
                }
            }

            cache[entry.FullName] = dateFields;
            return changed;
        });

    private static byte[]? RestorePivotRecords(
        ZipArchiveEntry entry,
        ZipArchive source,
        RestoreMap map,
        StylesInfo styles,
        Dictionary<string, List<bool>> cache)
    {
        if (map.DateShiftDays == 0)
        {
            return null;
        }

        var definitionName = entry.FullName.Replace("pivotCacheRecords", "pivotCacheDefinition", StringComparison.OrdinalIgnoreCase);
        if (!cache.TryGetValue(definitionName, out var dateFields))
        {
            var definition = source.GetEntry(definitionName);
            if (definition is null)
            {
                return null;
            }

            dateFields = new List<bool>();
            var document = LoadXml(definition);
            foreach (var field in document.Descendants(Ns + "cacheField"))
            {
                dateFields.Add(IsDateFormat((int?)field.Attribute("numFmtId") ?? 0, styles.CustomFormats));
            }

            cache[definitionName] = dateFields;
        }

        if (!dateFields.Any(flag => flag))
        {
            return null;
        }

        return TransformXml(entry, document =>
        {
            var changed = false;
            foreach (var record in document.Descendants(Ns + "r"))
            {
                var index = 0;
                foreach (var child in record.Elements())
                {
                    if (child.Name.LocalName is "extLst")
                    {
                        continue;
                    }

                    var isDate = index < dateFields.Count && dateFields[index];
                    index++;
                    if (!isDate)
                    {
                        continue;
                    }

                    var attribute = child.Attribute("v");
                    if (attribute is null || !map.ShiftedDates.Contains(attribute.Value))
                    {
                        continue;
                    }

                    if (child.Name.LocalName == "n"
                        && TryShiftSerial(attribute.Value, -map.DateShiftDays, out var serial))
                    {
                        attribute.Value = serial;
                        changed = true;
                    }
                    else if (child.Name.LocalName == "d"
                             && TryShiftIso(attribute.Value, -map.DateShiftDays, out var iso))
                    {
                        attribute.Value = iso;
                        changed = true;
                    }
                }
            }

            return changed;
        });
    }

    private static byte[]? RestoreTable(
        ZipArchiveEntry entry,
        IReadOnlyList<(string Replacement, List<string> Variants)> exact,
        IReadOnlyList<(Regex Pattern, List<string> Variants)> patterns) =>
        TransformXml(entry, document =>
        {
            var changed = false;
            foreach (var filter in document.Descendants(Ns + "filter"))
            {
                var attribute = filter.Attribute("val");
                var text = attribute?.Value;
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var restored = RestoreText(text, exact, patterns);
                if (!string.Equals(restored, text, StringComparison.Ordinal))
                {
                    filter.SetAttributeValue("val", restored);
                    changed = true;
                }
            }

            return changed;
        });

    private static byte[]? RestoreComments(
        ZipArchiveEntry entry,
        IReadOnlyList<(string Replacement, List<string> Variants)> exact,
        IReadOnlyList<(Regex Pattern, List<string> Variants)> patterns) =>
        TransformXml(entry, document =>
        {
            var changed = false;
            foreach (var comment in document.Descendants(Ns + "comment"))
            {
                var texts = comment.Descendants(Ns + "t").ToList();
                if (texts.Count == 0)
                {
                    continue;
                }

                var text = string.Concat(texts.Select(t => t.Value));
                var restored = RestoreText(text, exact, patterns);
                if (string.Equals(restored, text, StringComparison.Ordinal))
                {
                    continue;
                }

                texts[0].Value = restored;
                for (var i = 1; i < texts.Count; i++)
                {
                    texts[i].Value = string.Empty;
                }

                changed = true;
            }

            return changed;
        });

    private static byte[]? RestoreChart(
        ZipArchiveEntry entry,
        IReadOnlyList<(string Replacement, List<string> Variants)> exact,
        IReadOnlyList<(Regex Pattern, List<string> Variants)> patterns,
        RestoreMap map) =>
        TransformXml(entry, document =>
        {
            var changed = false;

            foreach (var value in document.Descendants().Where(e =>
                         e.Name.LocalName == "v"
                         && e.Parent?.Name.LocalName == "pt"
                         && e.Parent.Parent?.Name.LocalName == "strCache"))
            {
                var text = value.Value;
                if (string.IsNullOrEmpty(text))
                {
                    continue;
                }

                var restored = RestoreText(text, exact, patterns);
                if (!string.Equals(restored, text, StringComparison.Ordinal))
                {
                    value.Value = restored;
                    changed = true;
                }
            }

            foreach (var text in document.Descendants().Where(e =>
                         e.Name.LocalName == "t"
                         && e.Name.NamespaceName == "http://schemas.openxmlformats.org/drawingml/2006/main"))
            {
                var content = text.Value;
                if (string.IsNullOrEmpty(content))
                {
                    continue;
                }

                var restored = RestoreText(content, exact, patterns);
                if (!string.Equals(restored, content, StringComparison.Ordinal))
                {
                    text.Value = restored;
                    changed = true;
                }
            }

            // Возвращаем сдвинутые числовые даты в кэше диаграмм.
            if (map.DateShiftDays != 0)
            {
                foreach (var numCache in document.Descendants().Where(e => e.Name.LocalName == "numCache"))
                {
                    var formatCode = numCache.Elements().FirstOrDefault(e => e.Name.LocalName == "formatCode")?.Value;
                    if (string.IsNullOrEmpty(formatCode) || !LooksLikeDateFormat(formatCode))
                    {
                        continue;
                    }

                    foreach (var value in numCache.Descendants().Where(e =>
                                 e.Name.LocalName == "v"
                                 && e.Parent?.Name.LocalName == "pt"))
                    {
                        if (map.ShiftedDates.Contains(value.Value)
                            && TryShiftSerial(value.Value, -map.DateShiftDays, out var original))
                        {
                            value.Value = original;
                            changed = true;
                        }
                    }
                }
            }

            return changed;
        });

    private static string RestoreText(
        string text,
        IReadOnlyList<(string Replacement, List<string> Variants)> exact,
        IReadOnlyList<(Regex Pattern, List<string> Variants)> patterns,
        bool preferNumeric = false)
    {
        var result = text;
        foreach (var pair in exact)
        {
            if (result.Contains(pair.Replacement, StringComparison.Ordinal))
            {
                result = result.Replace(pair.Replacement, ChooseVariant(pair.Variants, preferNumeric), StringComparison.Ordinal);
            }
        }

        foreach (var (pattern, variants) in patterns)
        {
            result = pattern.Replace(result, match => ChooseVariant(variants, preferNumeric));
        }

        return result;
    }

    private static string ChooseVariant(List<string> variants, bool preferNumeric)
    {
        if (variants.Count == 0)
        {
            return string.Empty;
        }

        if (preferNumeric)
        {
            return variants.FirstOrDefault(IsNumericValue) ?? variants[0];
        }

        return variants.FirstOrDefault(variant => !IsNumericValue(variant)) ?? variants[0];
    }

    private static List<(string Replacement, List<string> Variants)> BuildExactVariants(RestoreMap map)
    {
        var result = new List<(string, List<string>)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var pair in map.Replacements)
        {
            if (string.IsNullOrEmpty(pair.Key) || !seen.Add(pair.Key))
            {
                continue;
            }

            var variants = map.Variants.TryGetValue(pair.Key, out var list) && list.Count > 0
                ? list
                : new List<string> { pair.Value };
            result.Add((pair.Key, variants));
        }

        foreach (var pair in map.Variants)
        {
            if (string.IsNullOrEmpty(pair.Key) || !seen.Add(pair.Key))
            {
                continue;
            }

            result.Add((pair.Key, pair.Value));
        }

        return result.OrderByDescending(pair => pair.Item1.Length).ToList();
    }

    private static List<(Regex Pattern, List<string> Variants)> BuildRestorePatterns(RestoreMap map)
    {
        var result = new List<(Regex, List<string>)>();
        foreach (var pair in BuildExactVariants(map))
        {
            var match = Regex.Match(pair.Replacement, "[0-9A-F]{10}", RegexOptions.CultureInvariant);
            if (!match.Success)
            {
                continue;
            }

            var hash = Regex.Escape(match.Value);
            var pattern = pair.Replacement.StartsWith("[", StringComparison.Ordinal)
                ? $@"\[[^\[\]\r\n]{{0,120}}?{hash}[^\[\]\r\n]{{0,120}}?\]"
                : $@"[^\s,;:()\[\]]*{hash}[^\s,;:()\[\]]*";

            result.Add((new Regex(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant), pair.Variants));
        }

        return result;
    }

    // ------------------------------------------------------------ таблицы и стили

    private static Dictionary<string, TableInfo> ReadTables(ZipArchive archive, Dictionary<string, string> sheetNames)
    {
        var result = new Dictionary<string, TableInfo>(StringComparer.OrdinalIgnoreCase);
        var tableToSheet = ReadTableSheets(archive);

        foreach (var entry in archive.Entries.Where(e => IsTable(e.FullName)))
        {
            XDocument document;
            try
            {
                document = LoadXml(entry);
            }
            catch
            {
                continue;
            }

            var root = document.Root;
            var reference = (string?)root?.Attribute("ref");
            if (root is null || reference is null || !tableToSheet.TryGetValue(entry.FullName, out var sheetPart))
            {
                continue;
            }

            var name = sheetNames.TryGetValue(sheetPart, out var sheetName) ? sheetName : sheetPart;
            var parts = reference.Split(':');
            var startRow = RowNumber(parts[0]);
            var endRow = RowNumber(parts.Length > 1 ? parts[1] : parts[0]);
            if (startRow <= 0 || endRow < startRow)
            {
                continue;
            }

            var headerCount = Math.Max((int?)root.Attribute("headerRowCount") ?? 1, 1);
            var totalsCount = Math.Max((int?)root.Attribute("totalsRowCount") ?? 0, 0);

            var info = result.TryGetValue(name, out var existing) ? existing : new TableInfo();
            for (var row = startRow; row < startRow + headerCount; row++)
            {
                info.ProtectedRows.Add(row);
            }

            for (var row = endRow - totalsCount + 1; totalsCount > 0 && row <= endRow; row++)
            {
                info.ProtectedRows.Add(row);
            }

            foreach (var filter in root.Descendants(Ns + "filter"))
            {
                var value = (string?)filter.Attribute("val");
                if (!string.IsNullOrEmpty(value))
                {
                    info.FilterValues.Add(value);
                }
            }

            result[name] = info;
        }

        return result;
    }

    private static Dictionary<string, string> ReadTableSheets(ZipArchive archive)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in archive.Entries.Where(e =>
                     e.FullName.StartsWith("xl/worksheets/_rels/", StringComparison.OrdinalIgnoreCase)
                     && e.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))
        {
            var sheetPart = "xl/worksheets/" + Path.GetFileName(entry.FullName)[..^".rels".Length];
            XDocument document;
            try
            {
                document = LoadXml(entry);
            }
            catch
            {
                continue;
            }

            foreach (var relationship in document.Descendants(PackageRelNs + "Relationship"))
            {
                var target = (string?)relationship.Attribute("Target");
                if (string.IsNullOrEmpty(target) || !target.Contains("tables/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var normalized = NormalizePartPath(target);
                result[normalized] = sheetPart;
            }
        }

        return result;
    }

    private static StylesInfo ReadStyles(ZipArchive archive)
    {
        var custom = new Dictionary<int, string>();
        var dates = new HashSet<int>();
        var texts = new HashSet<int>();

        var entry = archive.GetEntry("xl/styles.xml");
        if (entry is null)
        {
            return new StylesInfo(dates, texts, custom);
        }

        XDocument document;
        try
        {
            document = LoadXml(entry);
        }
        catch
        {
            return new StylesInfo(dates, texts, custom);
        }

        foreach (var format in document.Descendants(Ns + "numFmt"))
        {
            var id = (int?)format.Attribute("numFmtId");
            var code = (string?)format.Attribute("formatCode");
            if (id is not null && code is not null)
            {
                custom[id.Value] = code;
            }
        }

        var formats = document.Descendants(Ns + "cellXfs").Elements(Ns + "xf").ToList();
        for (var i = 0; i < formats.Count; i++)
        {
            var formatId = (int?)formats[i].Attribute("numFmtId") ?? 0;
            if (IsDateFormat(formatId, custom))
            {
                dates.Add(i);
            }

            if (IsTextFormat(formatId, custom))
            {
                texts.Add(i);
            }
        }

        return new StylesInfo(dates, texts, custom);
    }

    private static bool IsTextFormat(int numFmtId, IReadOnlyDictionary<int, string> custom)
    {
        if (numFmtId == 49)
        {
            return true;
        }

        return custom.TryGetValue(numFmtId, out var code) && code.Trim().Trim('"') == "@";
    }

    private static bool IsTextStyle(XElement cell, StylesInfo styles)
    {
        var styleIndex = (int?)cell.Attribute("s");
        return styleIndex is not null && styles.TextStyles.Contains(styleIndex.Value);
    }

    private static bool IsDateFormat(int numFmtId, IReadOnlyDictionary<int, string> custom)
    {
        if (numFmtId is >= 14 and <= 22 or >= 27 and <= 36 or >= 45 and <= 47 or >= 50 and <= 58)
        {
            return true;
        }

        if (!custom.TryGetValue(numFmtId, out var code))
        {
            return false;
        }

        return LooksLikeDateFormat(code);
    }

    private static bool LooksLikeDateFormat(string code)
    {
        var cleaned = Regex.Replace(code, "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", string.Empty);
        var lower = cleaned.ToLowerInvariant();
        return lower.Any(ch => ch is 'y' or 'd' or 'h' or 's')
            || (lower.Contains('m') && !lower.Contains("general") && !lower.Contains('0'));
    }

    private static bool TryGetDate(XElement cell, StylesInfo styles, out double serial)
    {
        serial = 0;
        var type = (string?)cell.Attribute("t");
        if (type is not null and not "n")
        {
            return false;
        }

        var styleIndex = (int?)cell.Attribute("s");
        if (styleIndex is null || !styles.DateStyles.Contains(styleIndex.Value))
        {
            return false;
        }

        var raw = cell.Element(Ns + "v")?.Value;
        return raw is not null
            && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out serial)
            && serial > 0;
    }

    private static bool TryShiftSerial(string raw, int days, out string shifted)
    {
        shifted = raw;
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        var result = value + days;
        if (result <= 0)
        {
            return false;
        }

        shifted = result.ToString("0.############", CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>
    /// Проверяет, что число похоже на серийный номер даты Excel (1902–2119).
    /// Нужно для колонок «Дата» без явного дата-формата ячейки.
    /// </summary>
    private static bool TryParsePlausibleSerial(string raw, out double serial) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out serial)
        && serial is >= 1000 and <= 80000;

    private static bool TryShiftIso(string raw, int days, out string shifted)
    {
        shifted = raw;
        if (!DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value))
        {
            return false;
        }

        shifted = value.AddDays(days).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        return true;
    }

    private static bool IsNumericValue(string value) =>
        value.Length > 0
        && value.All(ch => char.IsDigit(ch) || ch is '.' or ',' or '-' or '+')
        && value.Any(char.IsDigit);

    // ------------------------------------------------------------ сессии

    /// <summary>Имя скрытого определённого имени, в котором хранится id сессии.</summary>
    public const string SessionMarkerName = "_AnonymizerSession";

    /// <summary>Читает id сессии из скрытого маркера в xl/workbook.xml (или null).</summary>
    public static string? ReadSessionMarker(string path)
    {
        try
        {
            using var stream = OpenSharedRead(path);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var entry = archive.GetEntry("xl/workbook.xml");
            if (entry is null)
            {
                return null;
            }

            var document = LoadXml(entry);
            var marker = document.Descendants(Ns + "definedName")
                .FirstOrDefault(element => (string?)element.Attribute("name") == SessionMarkerName);
            var raw = marker?.Value?.Trim();
            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }

            raw = raw.TrimStart('=').Trim().Trim('"');
            return raw.Length == 0 ? null : raw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Записывает скрытый маркер сессии в xl/workbook.xml, сохраняя остальные части.</summary>
    public static void WriteSessionMarker(string path, string sessionId)
    {
        var temp = path + ".marker-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var sourceStream = OpenSharedRead(path))
            using (var source = new ZipArchive(sourceStream, ZipArchiveMode.Read))
            using (var outputStream = File.Create(temp))
            using (var target = new ZipArchive(outputStream, ZipArchiveMode.Create))
            {
                foreach (var entry in source.Entries)
                {
                    byte[]? replacement = null;
                    if (entry.FullName == "xl/workbook.xml")
                    {
                        replacement = TransformXml(entry, document => SetSessionMarker(document, sessionId));
                    }

                    WriteEntry(target, entry, replacement);
                }
            }

            File.Move(temp, path, true);
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch
            {
                // Временный файл удалится средствами ОС.
            }
        }
    }

    private static bool SetSessionMarker(XDocument document, string sessionId)
    {
        var root = document.Root;
        if (root is null)
        {
            return false;
        }

        var definedNames = root.Element(Ns + "definedNames");
        if (definedNames is null)
        {
            definedNames = new XElement(Ns + "definedNames");
            var anchor = root.Elements().LastOrDefault(element =>
                element.Name.LocalName is "sheets" or "externalReferences" or "functionGroups");
            if (anchor is not null)
            {
                anchor.AddAfterSelf(definedNames);
            }
            else
            {
                root.AddFirst(definedNames);
            }
        }

        var existing = definedNames.Elements(Ns + "definedName")
            .FirstOrDefault(element => (string?)element.Attribute("name") == SessionMarkerName);
        existing?.Remove();

        // Строковая константа в определённом имени — валидная формула Excel.
        definedNames.Add(new XElement(
            Ns + "definedName",
            new XAttribute("name", SessionMarkerName),
            new XAttribute("hidden", "1"),
            "\"" + sessionId + "\""));

        return true;
    }

    // ------------------------------------------------------------ заголовки

    private static Dictionary<string, ColumnHint> BuildHeaderHints(XDocument sheet, IReadOnlyList<string> shared)
    {
        var hints = new Dictionary<string, ColumnHint>(StringComparer.OrdinalIgnoreCase);

        foreach (var cell in sheet.Descendants(Ns + "c"))
        {
            var row = RowNumber(cell.Attribute("r")?.Value);
            if (row is <= 0 or > 50)
            {
                continue;
            }

            var text = GetCellText(cell, shared);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            var type = ClassifyHeader(text);
            if (type is null)
            {
                continue;
            }

            var column = ColumnLetters(cell.Attribute("r")?.Value);
            if (column.Length == 0)
            {
                continue;
            }

            if (!hints.TryGetValue(column, out var existing) || row < existing.HeaderRow)
            {
                hints[column] = new ColumnHint(type.Value, row);
            }
        }

        return hints;
    }

    private static EntityType? ClassifyHeader(string text)
    {
        var header = NormalizeHeader(text);
        if (header.Length == 0)
        {
            return null;
        }

        if (header.Contains("инн"))
        {
            return EntityType.Inn;
        }

        if (header.Contains("снилс"))
        {
            return EntityType.Snils;
        }

        if (header.Contains("паспорт"))
        {
            return EntityType.Passport;
        }

        if (header.Contains("iban"))
        {
            return EntityType.Iban;
        }

        if (header.Contains("бик"))
        {
            return EntityType.Bik;
        }

        if (header.Contains("телефон") || header == "тел" || header.StartsWith("тел ") || header.Contains("моб"))
        {
            return EntityType.Phone;
        }

        if (header.Contains("mail") || header.Contains("почта"))
        {
            return EntityType.Email;
        }

        if (header.Contains("адрес"))
        {
            return EntityType.Address;
        }

        if (header.Contains("карта"))
        {
            return EntityType.BankCard;
        }

        if (header.Contains("расчетный") || header.Contains("расчётный")
            || header.Contains("р/с") || header.Contains("лицевой счет"))
        {
            return EntityType.BankAccount;
        }

        if (header.Contains("контрагент") || header.Contains("поставщик") || header.Contains("покупател")
            || header.Contains("организац") || header.Contains("компани") || header.Contains("фирма")
            || header.Contains("продавец") || header.Contains("исполнител") || header.Contains("заказчик")
            || header.Contains("перевозчик") || header.Contains("экспедитор")
            || header == "клиент" || header == "клиенты" || header == "наименование")
        {
            return EntityType.Organization;
        }

        if (header.Contains("менеджер") || header.Contains("фио") || header.Contains("сотрудник")
            || header.Contains("водител") || header.Contains("фамили") || header.Contains("представител")
            || header.Contains("контактное лицо"))
        {
            return EntityType.Person;
        }

        if (header.Contains("дата") || header.Contains("date") || header.Contains("срок"))
        {
            return EntityType.Date;
        }

        return null;
    }

    private static string NormalizeHeader(string text)
    {
        var lower = text.ToLowerInvariant().Replace('ё', 'е');
        var builder = new System.Text.StringBuilder(lower.Length);
        foreach (var ch in lower)
        {
            builder.Append(char.IsLetterOrDigit(ch) || ch is '/' or '-' ? ch : ' ');
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool IsPlaceholder(string text)
    {
        var normalized = NormalizeHeader(text);
        return normalized.Length == 0
            || normalized is "не указано" or "не указан" or "все" or "нет" or "-"
            || normalized.StartsWith("итого", StringComparison.Ordinal);
    }

    private static bool IsHeaderLike(string text) => ClassifyHeader(text) is not null;

    private static bool IsValidForType(EntityType type, string text)
    {
        var digits = new string(text.Where(char.IsDigit).ToArray());
        return type switch
        {
            EntityType.Phone => digits.Length is >= 10 and <= 15,
            EntityType.Inn => digits.Length is 10 or 12,
            EntityType.Passport => digits.Length == 10,
            EntityType.BankAccount => digits.Length == 20,
            EntityType.Bik => digits.Length == 9,
            EntityType.Snils => digits.Length == 11,
            EntityType.BankCard => digits.Length is >= 13 and <= 19 && PiiRules.IsLuhnValid(text),
            EntityType.Iban => text.Length >= 15 && text.Count(char.IsLetter) >= 2 && digits.Length >= 10,
            EntityType.Email => text.Contains('@'),
            EntityType.Address => text.Trim().Length >= 5,
            EntityType.Person => LooksLikeName(text) && !text.Any(char.IsDigit),
            EntityType.Organization => LooksLikeName(text) && !text.All(char.IsDigit),
            EntityType.Date => PiiRules.IsDateText(text),
            _ => false
        };
    }

    private static bool LooksLikeName(string text)
    {
        if (text.Length is < 2 or > 120)
        {
            return false;
        }

        if (text.Any(char.IsControl) || text.Contains('_'))
        {
            return false;
        }

        var lower = text.ToLowerInvariant();
        if (NameStopWords.Any(word => lower.Contains(word)))
        {
            return false;
        }

        return text.Count(char.IsLetter) >= 2;
    }

    // ------------------------------------------------------------ XML и ZIP

    private static byte[]? TransformXml(ZipArchiveEntry entry, Func<XDocument, bool> action)
    {
        XDocument document;
        using (var stream = entry.Open())
        {
            document = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
        }

        return action(document) ? SaveXml(document) : null;
    }

    /// <summary>Сохраняет XML без BOM — так же, как это делает Excel.</summary>
    private static byte[] SaveXml(XDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output, SaveOptions.DisableFormatting);
        var bytes = output.ToArray();

        return bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF
            ? bytes[3..]
            : bytes;
    }

    private static void WriteEntry(ZipArchive target, ZipArchiveEntry source, byte[]? replacement)
    {
        var entry = target.CreateEntry(source.FullName, CompressionLevel.Optimal);
        try
        {
            entry.LastWriteTime = source.LastWriteTime;
        }
        catch
        {
            // Некоторые архивы содержат даты вне допустимого диапазона — это не критично.
        }

        using var output = entry.Open();
        if (replacement is not null)
        {
            output.Write(replacement, 0, replacement.Length);
            return;
        }

        using var input = source.Open();
        input.CopyTo(output);
    }

    private static XElement CreateText(string value) =>
        new(Ns + "t", new XAttribute(XmlNs + "space", "preserve"), value);

    private static void SetInlineString(XElement cell, string value)
    {
        cell.Element(Ns + "v")?.Remove();

        var inline = cell.Element(Ns + "is");
        if (inline is null)
        {
            inline = new XElement(Ns + "is");
            var extension = cell.Element(Ns + "extLst");
            if (extension is not null)
            {
                extension.AddBeforeSelf(inline);
            }
            else
            {
                cell.Add(inline);
            }
        }

        inline.RemoveNodes();
        inline.Add(CreateText(value));
        cell.SetAttributeValue("t", "inlineStr");
    }

    private static string ConcatTexts(XElement element) =>
        string.Concat(element.Descendants(Ns + "t").Select(t => t.Value));

    private static string? GetCellText(XElement cell, IReadOnlyList<string> shared)
    {
        var type = (string?)cell.Attribute("t");
        return type switch
        {
            "s" => GetSharedString(cell, shared),
            "inlineStr" => ConcatTexts(cell.Element(Ns + "is") ?? new XElement(Ns + "is")),
            "str" => cell.Element(Ns + "v")?.Value,
            _ => null
        };
    }

    private static string? GetNumericText(XElement cell)
    {
        var type = (string?)cell.Attribute("t");
        return type is null or "n" ? cell.Element(Ns + "v")?.Value : null;
    }

    private static string? GetSharedString(XElement cell, IReadOnlyList<string> shared)
    {
        var value = cell.Element(Ns + "v")?.Value;
        if (int.TryParse(value, out var index) && index >= 0 && index < shared.Count)
        {
            return shared[index];
        }

        return null;
    }

    private static List<string> ReadSharedStrings(ZipArchive archive)
    {
        var entry = archive.GetEntry("xl/sharedStrings.xml");
        if (entry is null)
        {
            return new List<string>();
        }

        var document = LoadXml(entry);
        return document.Descendants(Ns + "si").Select(ConcatTexts).ToList();
    }

    private static Dictionary<string, string> ReadSheetNames(ZipArchive archive)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var workbookEntry = archive.GetEntry("xl/workbook.xml");
        var relsEntry = archive.GetEntry("xl/_rels/workbook.xml.rels");
        if (workbookEntry is null || relsEntry is null)
        {
            return result;
        }

        var targets = new Dictionary<string, string>(StringComparer.Ordinal);
        var rels = LoadXml(relsEntry);
        foreach (var relationship in rels.Descendants(PackageRelNs + "Relationship"))
        {
            var id = (string?)relationship.Attribute("Id");
            var target = (string?)relationship.Attribute("Target");
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
            {
                targets[id] = NormalizePartPath(target);
            }
        }

        var workbook = LoadXml(workbookEntry);
        foreach (var sheet in workbook.Descendants(Ns + "sheet"))
        {
            var name = (string?)sheet.Attribute("name");
            var id = (string?)sheet.Attribute(RelNs + "id");
            if (name is not null && id is not null && targets.TryGetValue(id, out var part))
            {
                result[part] = name;
            }
        }

        return result;
    }

    private static string NormalizePartPath(string target)
    {
        var trimmed = target.Replace('\\', '/');
        while (trimmed.StartsWith("../", StringComparison.Ordinal))
        {
            trimmed = trimmed[3..];
        }

        trimmed = trimmed.TrimStart('/');
        return trimmed.StartsWith("xl/", StringComparison.OrdinalIgnoreCase) ? trimmed : "xl/" + trimmed;
    }

    private static XDocument LoadXml(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
    }

    private static string ColumnLetters(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            return string.Empty;
        }

        var end = 0;
        while (end < reference.Length && char.IsLetter(reference[end]))
        {
            end++;
        }

        return reference[..end].ToUpperInvariant();
    }

    private static int RowNumber(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            return 0;
        }

        var start = 0;
        while (start < reference.Length && char.IsLetter(reference[start]))
        {
            start++;
        }

        return int.TryParse(reference[start..], out var row) ? row : 0;
    }

    private static bool IsWorksheet(string name) =>
        name.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

    private static bool IsPivotDefinition(string name) =>
        name.StartsWith("xl/pivotCache/pivotCacheDefinition", StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

    private static bool IsPivotRecords(string name) =>
        name.StartsWith("xl/pivotCache/pivotCacheRecords", StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

    private static bool IsComments(string name) =>
        name.StartsWith("xl/comments", StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

    private static bool IsTable(string name) =>
        name.StartsWith("xl/tables/", StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
        && !name.Contains("/_rels/", StringComparison.OrdinalIgnoreCase);

    private static bool IsChart(string name) =>
        name.StartsWith("xl/charts/", StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Открывает файл на чтение, даже если он сейчас открыт в Excel:
    /// Excel держит книгу с запретом записи, но чтение с общим доступом возможно.
    /// </summary>
    private static FileStream OpenSharedRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
}
