using AnonymizerPortable.Core;

namespace AnonymizerPortable.Documents;

/// <summary>Результат записи обезличенного документа.</summary>
public sealed record DocumentWriteResult(
    string OutputPath,
    int DateShiftDays = 0,
    IReadOnlyCollection<string>? ShiftedDates = null);

/// <summary>Обработчик конкретного формата документа.</summary>
public interface IDocumentHandler
{
    string Name { get; }

    bool CanHandle(string path);

    IReadOnlyList<TextSegment> Extract(string path);

    /// <summary>
    /// Записывает анонимизированную копию. Возвращает фактический путь результата
    /// (для форматов, которые конвертируются, он может отличаться от запрошенного).
    /// <paramref name="forcedTransform"/> применяется к целым значениям, тип которых
    /// определён по заголовку колонки (например, «Клиент» → организация).
    /// </summary>
    DocumentWriteResult WriteAnonymized(
        string sourcePath,
        string outputPath,
        Func<string, string> transform,
        Func<string, EntityType, string>? forcedTransform = null,
        AnonymizationSettings? settings = null);
}
