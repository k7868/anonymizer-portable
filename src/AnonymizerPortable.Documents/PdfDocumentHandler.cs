using System.Text;
using AnonymizerPortable.Core;
using UglyToad.PdfPig;

namespace AnonymizerPortable.Documents;

/// <summary>
/// PDF: извлечение текстового слоя. Анонимизированный результат сохраняется как TXT,
/// поскольку корректная правка PDF «на месте» требует отдельного PDF-редактора.
/// Сканированные PDF без текстового слоя требуют OCR (см. Ocr-модуль).
/// </summary>
public sealed class PdfDocumentHandler : IDocumentHandler
{
    public string Name => "pdf";

    public bool CanHandle(string path) =>
        string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<TextSegment> Extract(string path)
    {
        var segments = new List<TextSegment>();
        using var document = PdfDocument.Open(path);

        foreach (var page in document.GetPages())
        {
            var text = page.Text;
            if (!string.IsNullOrWhiteSpace(text))
            {
                segments.Add(new TextSegment(text, $"Страница {page.Number}"));
            }
        }

        return segments;
    }

    public DocumentWriteResult WriteAnonymized(
        string sourcePath,
        string outputPath,
        Func<string, string> transform,
        Func<string, EntityType, string>? forcedTransform = null,
        AnonymizationSettings? settings = null)
    {
        var actualOutput = outputPath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            ? outputPath
            : Path.ChangeExtension(outputPath, ".txt");

        var builder = new StringBuilder();
        using (var document = PdfDocument.Open(sourcePath))
        {
            foreach (var page in document.GetPages())
            {
                builder.AppendLine(transform(page.Text));
                builder.AppendLine();
            }
        }

        TextFile.WriteAllText(actualOutput, builder.ToString(), new UTF8Encoding(false));
        return new DocumentWriteResult(actualOutput);
    }
}
