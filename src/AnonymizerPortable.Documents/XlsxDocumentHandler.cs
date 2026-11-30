using AnonymizerPortable.Core;

namespace AnonymizerPortable.Documents;

/// <summary>
/// Современные книги Excel: XLSX и XLSM.
/// Правка выполняется на уровне ZIP-контейнера, поэтому макросы, сводные таблицы,
/// срезы, диаграммы, таблицы и стили остаются без изменений.
/// </summary>
public sealed class XlsxDocumentHandler : IDocumentHandler
{
    public string Name => "xlsx";

    public bool CanHandle(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".xlsm", StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<TextSegment> Extract(string path) => XlsxZipProcessor.Extract(path);

    public DocumentWriteResult WriteAnonymized(
        string sourcePath,
        string outputPath,
        Func<string, string> transform,
        Func<string, EntityType, string>? forcedTransform = null,
        AnonymizationSettings? settings = null)
    {
        var result = XlsxZipProcessor.Anonymize(sourcePath, outputPath, transform, forcedTransform, settings);
        return new DocumentWriteResult(outputPath, result.DateShiftDays, result.ShiftedDates);
    }
}
