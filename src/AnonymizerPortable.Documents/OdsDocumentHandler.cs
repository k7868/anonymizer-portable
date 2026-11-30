using System.IO.Compression;
using System.Xml.Linq;
using AnonymizerPortable.Core;

namespace AnonymizerPortable.Documents;

/// <summary>OpenDocument Spreadsheet (.ods): правка content.xml внутри zip-контейнера.</summary>
public sealed class OdsDocumentHandler : IDocumentHandler
{
    private static readonly XNamespace OfficeNs = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace TextNs = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    private static readonly XNamespace TableNs = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";

    public string Name => "ods";

    public bool CanHandle(string path) =>
        string.Equals(Path.GetExtension(path), ".ods", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<TextSegment> Extract(string path)
    {
        var document = LoadContent(path);
        var segments = new List<TextSegment>();
        var sheetIndex = 0;

        foreach (var table in document.Descendants(TableNs + "table"))
        {
            sheetIndex++;
            var rowIndex = 0;
            foreach (var row in table.Descendants(TableNs + "table-row"))
            {
                rowIndex++;
                var cellIndex = 0;
                foreach (var cell in row.Elements(TableNs + "table-cell"))
                {
                    cellIndex++;
                    var text = CellText(cell);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        segments.Add(new TextSegment(text, $"{table.Attribute(TableNs + "name")?.Value ?? $"Лист{sheetIndex}"}!R{rowIndex}C{cellIndex}"));
                    }
                }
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

        using var sourceStream = File.Open(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var sourceArchive = new ZipArchive(sourceStream, ZipArchiveMode.Read);
        using var targetStream = File.Create(outputPath);
        using var targetArchive = new ZipArchive(targetStream, ZipArchiveMode.Create);

        foreach (var entry in sourceArchive.Entries)
        {
            var targetEntry = targetArchive.CreateEntry(entry.FullName, CompressionLevel.Optimal);
            using var targetEntryStream = targetEntry.Open();

            if (entry.FullName == "content.xml")
            {
                var document = LoadContent(entry);
                foreach (var paragraph in document.Descendants(TextNs + "p"))
                {
                    TransformTextElement(paragraph, transform);
                }

                document.Save(targetEntryStream, SaveOptions.DisableFormatting);
            }
            else
            {
                using var entryStream = entry.Open();
                entryStream.CopyTo(targetEntryStream);
            }
        }

        return new DocumentWriteResult(outputPath);
    }

    private static XDocument LoadContent(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = archive.GetEntry("content.xml")
            ?? throw new InvalidDataException("В файле ODS отсутствует content.xml");
        return LoadContent(entry);
    }

    private static XDocument LoadContent(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
    }

    private static string CellText(XElement cell) =>
        string.Concat(cell.Descendants(TextNs + "p").Select(p => string.Concat(p.DescendantNodes().OfType<XText>().Select(t => t.Value))));

    private static void TransformTextElement(XElement paragraph, Func<string, string> transform)
    {
        var textNodes = paragraph.DescendantNodes().OfType<XText>().ToList();
        if (textNodes.Count == 0)
        {
            return;
        }

        var combined = string.Concat(textNodes.Select(t => t.Value));
        if (string.IsNullOrEmpty(combined))
        {
            return;
        }

        var replaced = transform(combined);
        if (string.Equals(replaced, combined, StringComparison.Ordinal))
        {
            return;
        }

        textNodes[0].Value = replaced;
        for (var i = 1; i < textNodes.Count; i++)
        {
            textNodes[i].Value = string.Empty;
        }
    }
}
