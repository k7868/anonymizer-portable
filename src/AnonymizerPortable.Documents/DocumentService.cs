using AnonymizerPortable.Core;

namespace AnonymizerPortable.Documents;

public sealed record AnonymizationResult(
    string SourcePath,
    string OutputPath,
    IReadOnlyList<EntityRecord> Entities,
    IReadOnlyDictionary<string, string> Mapping,
    IReadOnlyDictionary<string, string> Replacements,
    IReadOnlyDictionary<string, List<string>> Variants,
    int DateShiftDays = 0,
    IReadOnlyCollection<string>? ShiftedDates = null,
    string? SessionId = null);

/// <summary>Ячейка предпросмотра «до и после».</summary>
public sealed record PreviewCell(string Address, int Row, string Column, string Before, string After, bool Changed);

/// <summary>Предпросмотр одного листа «до и после».</summary>
public sealed record SheetPreview(
    string Name,
    string Before,
    string After,
    IReadOnlyList<PreviewCell> Cells,
    IReadOnlyList<string> Columns,
    IReadOnlyList<string>? Notes = null);

/// <summary>Фасад: выбирает обработчик по расширению, ищет сущности и пишет результат.</summary>
public sealed class DocumentService
{
    private readonly IReadOnlyList<IDocumentHandler> _handlers;
    private readonly DetectorPipeline _pipeline;
    private readonly UserRulesStore _rules;

    public DocumentService(
        DetectorPipeline? pipeline = null,
        IEnumerable<IDocumentHandler>? handlers = null,
        UserRulesStore? rules = null)
    {
        _rules = rules ?? UserRulesStore.Load();
        _pipeline = pipeline ?? new DetectorPipeline(
            _rules,
            new RegexDetector(),
            new DictionaryDetector(),
            new UserRuleDetector(_rules));

        _handlers = (handlers ?? new IDocumentHandler[]
        {
            new XlsxDocumentHandler(),
            new LegacyExcelDocumentHandler(),
            new OdsDocumentHandler(),
            new DocxDocumentHandler(),
            new PdfDocumentHandler(),
            new TextDocumentHandler()
        }).ToList();
    }

    public static string SupportedFilter =>
        "Все поддерживаемые|*.txt;*.md;*.csv;*.tsv;*.json;*.xml;*.html;*.htm;*.log;*.docx;*.xlsx;*.xlsm;*.xls;*.xlsb;*.ods;*.pdf" +
        "|Документы Word|*.docx" +
        "|Таблицы Excel|*.xlsx;*.xlsm;*.xls;*.xlsb" +
        "|OpenDocument|*.ods" +
        "|PDF|*.pdf" +
        "|Текстовые|*.txt;*.md;*.csv;*.tsv;*.json;*.xml;*.html;*.log" +
        "|Все файлы|*.*";

    public IReadOnlyList<IDocumentHandler> Handlers => _handlers;

    public UserRulesStore Rules => _rules;

    public IDocumentHandler Resolve(string path)
    {
        var handler = _handlers.FirstOrDefault(h => h.CanHandle(path));
        return handler ?? throw new NotSupportedException(
            $"Формат «{Path.GetExtension(path)}» не поддерживается.");
    }

    public IReadOnlyList<TextSegment> Extract(string path) => Resolve(path).Extract(path);

    /// <summary>Содержимое по листам (для многостраничных книг).</summary>
    public IReadOnlyList<SheetContent> ExtractSheets(string path)
    {
        if (Resolve(path) is XlsxDocumentHandler)
        {
            return XlsxZipProcessor.ExtractSheets(path);
        }

        var segments = Extract(path);
        var cells = segments
            .Select((segment, index) => new SheetCell($"R{index + 1}", index + 1, "A", segment.Text, segment.Text))
            .ToList();
        return new[] { new SheetContent("Документ", segments, cells) };
    }

    /// <summary>Поиск сущностей во всех фрагментах (для предпросмотра в UI).</summary>
    public IReadOnlyList<EntityRecord> Detect(string path, AnonymizationSettings settings)
    {
        var result = new List<EntityRecord>();
        foreach (var sheet in ExtractSheets(path))
        {
            foreach (var segment in sheet.Segments)
            {
                foreach (var entity in _pipeline.Detect(segment.Text, settings))
                {
                    result.Add(entity.ToRecord());
                }
            }
        }

        return result;
    }

    /// <summary>Предпросмотр «до и после» по каждому листу.</summary>
    public IReadOnlyList<SheetPreview> Preview(string path, AnonymizationSettings settings, int maxChars = 20000)
    {
        var before = ExtractSheets(path);

        if (Resolve(path) is XlsxDocumentHandler)
        {
            var temp = Path.Combine(
                Path.GetTempPath(),
                "anonymizer-preview-" + Guid.NewGuid().ToString("N") + Path.GetExtension(path));

            try
            {
                var result = AnonymizeFile(path, temp, settings);
                var after = XlsxZipProcessor.ExtractSheets(result.OutputPath);
                var notes = XlsxZipProcessor.ReadSheetNotes(path);
                return BuildPreviews(before, after, maxChars, notes);
            }
            finally
            {
                try
                {
                    File.Delete(temp);
                }
                catch
                {
                    // Временный файл удалится позже средствами ОС.
                }
            }
        }

        var linker = new EntityLinker(settings.Mode, settings.KeepConsistency);
        var previews = new List<SheetPreview>();

        foreach (var sheet in before)
        {
            var beforeText = string.Join("\n\n", sheet.Segments.Select(s => s.Text));
            var afterText = string.Join("\n\n", sheet.Segments.Select(segment =>
            {
                var entities = _pipeline.Detect(segment.Text, settings);
                return ReplacementEngine.Apply(segment.Text, entities, linker.GetReplacement);
            }));

            var cells = sheet.Cells
                .Select(cell => new PreviewCell(cell.Address, cell.Row, cell.Column, cell.Text, cell.Text, false))
                .ToList();

            previews.Add(new SheetPreview(
                sheet.Name,
                Truncate(beforeText, maxChars),
                Truncate(afterText, maxChars),
                cells,
                new[] { "A" }));
        }

        return previews;
    }

    public AnonymizationResult AnonymizeFile(
        string sourcePath,
        string outputPath,
        AnonymizationSettings settings,
        IReadOnlyDictionary<string, string>? existingMapping = null,
        bool rememberOriginal = false)
    {
        var handler = Resolve(sourcePath);
        var linker = new EntityLinker(settings.Mode, settings.KeepConsistency, existingMapping);
        var detected = new List<EntityRecord>();

        var writeResult = handler.WriteAnonymized(
            sourcePath,
            outputPath,
            text =>
            {
                var entities = _pipeline.Detect(text, settings);
                foreach (var entity in entities)
                {
                    detected.Add(entity.ToRecord());
                }

                return ReplacementEngine.Apply(text, entities, linker.GetReplacement);
            },
            (text, type) =>
            {
                if (string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }

                var entity = new Entity(type, 0, text.Length, text, 0.99, "column");
                if (settings.KeepTypes.Contains(type)
                    || settings.KeepKeys.Contains(EntityLinker.KeyOf(entity))
                    || _rules.ShouldKeep(entity))
                {
                    return text;
                }

                detected.Add(entity.ToRecord());
                return linker.GetReplacement(entity);
            },
            settings);

        var map = new RestoreMap
        {
            SourcePath = sourcePath,
            Mode = settings.Mode,
            Replacements = new Dictionary<string, string>(linker.Replacements, StringComparer.Ordinal),
            Variants = linker.Variants.ToDictionary(
                pair => pair.Key,
                pair => new List<string>(pair.Value),
                StringComparer.Ordinal),
            DateShiftDays = writeResult.DateShiftDays,
            ShiftedDates = new HashSet<string>(
                writeResult.ShiftedDates ?? Array.Empty<string>(),
                StringComparer.Ordinal)
        };

        string? sessionId = null;
        if (rememberOriginal && handler is XlsxDocumentHandler)
        {
            try
            {
                sessionId = SessionStore.Create(map, sourcePath, writeResult.OutputPath);
                XlsxZipProcessor.WriteSessionMarker(writeResult.OutputPath, sessionId);
            }
            catch
            {
                // Маркер — удобство; без него останется карта замен рядом с файлом.
                sessionId = null;
            }
        }

        return new AnonymizationResult(
            sourcePath,
            writeResult.OutputPath,
            detected,
            linker.Map,
            linker.Replacements,
            linker.Variants,
            writeResult.DateShiftDays,
            writeResult.ShiftedDates,
            sessionId);
    }

    /// <summary>Сохраняет карту замен рядом с результатом.</summary>
    public static RestoreMap SaveRestoreMap(AnonymizationResult result, string? path = null)
    {
        var map = new RestoreMap
        {
            SourcePath = result.SourcePath,
            Replacements = new Dictionary<string, string>(result.Replacements, StringComparer.Ordinal),
            Variants = result.Variants.ToDictionary(
                pair => pair.Key,
                pair => new List<string>(pair.Value),
                StringComparer.Ordinal),
            DateShiftDays = result.DateShiftDays,
            ShiftedDates = new HashSet<string>(result.ShiftedDates ?? Array.Empty<string>(), StringComparer.Ordinal)
        };

        map.Save(path ?? RestoreMap.PathFor(result.OutputPath));
        return map;
    }

    /// <summary>
    /// Ищет карту замен для файла: сначала по скрытому маркеру сессии внутри книги,
    /// затем — по файлу <c>*.anonmap.json</c> рядом. <paramref name="source"/> описывает,
    /// откуда взята карта (для журнала и сообщений).
    /// </summary>
    public RestoreMap? FindRestoreMap(string path, out string source)
    {
        source = string.Empty;

        if (Resolve(path) is XlsxDocumentHandler)
        {
            var sessionId = XlsxZipProcessor.ReadSessionMarker(path);
            if (sessionId is not null)
            {
                var sessionMap = SessionStore.TryLoadMap(sessionId);
                if (sessionMap is not null)
                {
                    source = "сессия " + sessionId;
                    return sessionMap;
                }
            }
        }

        var near = RestoreMap.FindNear(path);
        if (near is not null)
        {
            source = near;
            return RestoreMap.Load(near);
        }

        return null;
    }

    /// <summary>Восстанавливает исходные значения в изменённой копии документа.</summary>
    public string RestoreFile(string sourcePath, string outputPath, RestoreMap? map = null)
    {
        if (Resolve(sourcePath) is not XlsxDocumentHandler)
        {
            throw new NotSupportedException(
                "Обратное восстановление поддерживается для XLSX/XLSM. Для остальных форматов используйте исходный файл.");
        }

        map ??= FindRestoreMap(sourcePath, out _)
            ?? throw new InvalidOperationException(
                "Не найдена карта замен: в книге нет маркера сессии, рядом нет *.anonmap.json.");

        XlsxZipProcessor.Restore(sourcePath, outputPath, map);
        return outputPath;
    }

    private static IReadOnlyList<SheetPreview> BuildPreviews(
        IReadOnlyList<SheetContent> before,
        IReadOnlyList<SheetContent> after,
        int maxChars,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? notes = null)
    {
        var result = new List<SheetPreview>();

        for (var i = 0; i < before.Count; i++)
        {
            var afterSheet = i < after.Count ? after[i] : null;
            var beforeText = string.Join("\n\n", before[i].Segments.Select(s => s.Text));
            var afterText = afterSheet is null
                ? string.Empty
                : string.Join("\n\n", afterSheet.Segments.Select(s => s.Text));

            var afterByAddress = afterSheet?.Cells
                .GroupBy(cell => cell.Address, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Text, StringComparer.Ordinal)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);

            var cells = new List<PreviewCell>();
            foreach (var cell in before[i].Cells)
            {
                afterByAddress.TryGetValue(cell.Address, out var afterValue);
                afterValue ??= string.Empty;
                cells.Add(new PreviewCell(
                    cell.Address,
                    cell.Row,
                    cell.Column,
                    cell.Display,
                    afterValue,
                    !string.Equals(cell.Display, afterValue, StringComparison.Ordinal)));
            }

            // Добавляем ячейки, которых не было до обработки (не должны появляться,
            // но на всякий случай показываем).
            var known = new HashSet<string>(cells.Select(cell => cell.Address), StringComparer.Ordinal);
            if (afterSheet is not null)
            {
                foreach (var cell in afterSheet.Cells.Where(cell => !known.Contains(cell.Address)))
                {
                    cells.Add(new PreviewCell(cell.Address, cell.Row, cell.Column, string.Empty, cell.Text, true));
                }
            }

            var columns = cells
                .Select(cell => cell.Column)
                .Where(column => column.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(ColumnOrder)
                .ToList();

            IReadOnlyList<string>? sheetNotes = null;
            notes?.TryGetValue(before[i].Name, out sheetNotes);
            result.Add(new SheetPreview(
                before[i].Name,
                Truncate(beforeText, maxChars),
                Truncate(afterText, maxChars),
                cells,
                columns,
                sheetNotes));
        }

        return result;
    }

    private static int ColumnOrder(string column)
    {
        var index = 0;
        foreach (var ch in column)
        {
            if (ch is < 'A' or > 'Z')
            {
                return int.MaxValue;
            }

            index = index * 26 + (ch - 'A' + 1);
        }

        return index;
    }

    private static string Truncate(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..maxChars] + "\n…";
}
