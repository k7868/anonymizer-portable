using AnonymizerPortable.Core;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace AnonymizerPortable.Documents;

/// <summary>DOCX: обработка абзацев основного документа, таблиц, колонтитулов.</summary>
public sealed class DocxDocumentHandler : IDocumentHandler
{
    public string Name => "docx";

    public bool CanHandle(string path) =>
        string.Equals(Path.GetExtension(path), ".docx", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<TextSegment> Extract(string path)
    {
        var segments = new List<TextSegment>();
        using var document = WordprocessingDocument.Open(path, false);
        var index = 0;

        foreach (var paragraph in AllParagraphs(document))
        {
            var text = ParagraphText(paragraph);
            if (!string.IsNullOrWhiteSpace(text))
            {
                segments.Add(new TextSegment(text, $"Абзац {++index}"));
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
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.Copy(sourcePath, outputPath, overwrite: true);

        using var document = WordprocessingDocument.Open(outputPath, true);
        foreach (var paragraph in AllParagraphs(document))
        {
            TransformParagraph(paragraph, transform);
        }

        document.MainDocumentPart?.Document.Save();
        return new DocumentWriteResult(outputPath);
    }

    private static IEnumerable<Paragraph> AllParagraphs(WordprocessingDocument document)
    {
        var main = document.MainDocumentPart;
        if (main?.Document?.Body is not null)
        {
            foreach (var paragraph in main.Document.Body.Descendants<Paragraph>())
            {
                yield return paragraph;
            }
        }

        foreach (var header in main?.HeaderParts ?? Enumerable.Empty<HeaderPart>())
        {
            foreach (var paragraph in header.Header?.Descendants<Paragraph>() ?? Enumerable.Empty<Paragraph>())
            {
                yield return paragraph;
            }
        }

        foreach (var footer in main?.FooterParts ?? Enumerable.Empty<FooterPart>())
        {
            foreach (var paragraph in footer.Footer?.Descendants<Paragraph>() ?? Enumerable.Empty<Paragraph>())
            {
                yield return paragraph;
            }
        }
    }

    private static string ParagraphText(Paragraph paragraph) =>
        string.Concat(paragraph.Descendants<Text>().Select(t => t.Text));

    private static void TransformParagraph(Paragraph paragraph, Func<string, string> transform)
    {
        var texts = paragraph.Descendants<Text>().ToList();
        if (texts.Count == 0)
        {
            return;
        }

        var combined = string.Concat(texts.Select(t => t.Text));
        if (string.IsNullOrEmpty(combined))
        {
            return;
        }

        var replaced = transform(combined);
        if (string.Equals(replaced, combined, StringComparison.Ordinal))
        {
            return;
        }

        texts[0].Text = replaced;
        texts[0].Space = SpaceProcessingModeValues.Preserve;
        for (var i = 1; i < texts.Count; i++)
        {
            texts[i].Text = string.Empty;
        }
    }
}
