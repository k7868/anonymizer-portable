using System.Text;
using AnonymizerPortable.Core;

namespace AnonymizerPortable.Documents;

/// <summary>TXT, MD, CSV, TSV, JSON, XML, HTML, LOG и другие текстовые форматы.</summary>
public sealed class TextDocumentHandler : IDocumentHandler
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".csv", ".tsv", ".json", ".xml", ".html", ".htm", ".log", ".rtf", ".ini", ".yaml", ".yml"
    };

    public string Name => "text";

    public bool CanHandle(string path) => Extensions.Contains(Path.GetExtension(path));

    public IReadOnlyList<TextSegment> Extract(string path)
    {
        var text = TextFile.ReadAllText(path);
        return new[] { new TextSegment(text, Path.GetFileName(path)) };
    }

    public DocumentWriteResult WriteAnonymized(
        string sourcePath,
        string outputPath,
        Func<string, string> transform,
        Func<string, EntityType, string>? forcedTransform = null,
        AnonymizationSettings? settings = null)
    {
        var text = TextFile.ReadAllText(sourcePath, out Encoding encoding);
        TextFile.WriteAllText(outputPath, transform(text), encoding);
        return new DocumentWriteResult(outputPath);
    }
}
