using System.Data;
using System.Text;
using AnonymizerPortable.Core;
using ExcelDataReader;

namespace AnonymizerPortable.Documents;

/// <summary>
/// Старые и бинарные форматы Excel: XLS, XLSB (а также XLSX на случай fallback).
/// Результат сохраняется в XLSX, так как обратная запись в бинарный формат не поддерживается.
/// </summary>
public sealed class LegacyExcelDocumentHandler : IDocumentHandler
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xls", ".xlsb"
    };

    static LegacyExcelDocumentHandler()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public string Name => "legacy-excel";

    public bool CanHandle(string path) => Extensions.Contains(Path.GetExtension(path));

    public IReadOnlyList<TextSegment> Extract(string path)
    {
        var dataSet = ReadDataSet(path);
        var segments = new List<TextSegment>();

        foreach (DataTable table in dataSet.Tables)
        {
            foreach (DataRow row in table.Rows)
            {
                for (var column = 0; column < table.Columns.Count; column++)
                {
                    if (row[column] is string text && !string.IsNullOrWhiteSpace(text))
                    {
                        segments.Add(new TextSegment(text, $"{table.TableName}!{row.Table.Rows.IndexOf(row) + 1},{column + 1}"));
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
        var dataSet = ReadDataSet(sourcePath);
        var actualOutput = Path.ChangeExtension(outputPath, ".xlsx");
        var sheets = new List<SheetInput>();
        var sheetIndex = 0;

        foreach (DataTable table in dataSet.Tables)
        {
            var sheetName = SanitizeSheetName(string.IsNullOrWhiteSpace(table.TableName)
                ? $"Лист{++sheetIndex}"
                : table.TableName);

            var rows = new List<IReadOnlyList<object?>>();
            var header = new List<object?>();
            for (var column = 0; column < table.Columns.Count; column++)
            {
                header.Add(table.Columns[column].ColumnName);
            }

            rows.Add(header);

            foreach (DataRow row in table.Rows)
            {
                var values = new List<object?>();
                foreach (var value in row.ItemArray)
                {
                    values.Add(value is string text
                        ? transform(text)
                        : value is DBNull ? null : value);
                }

                rows.Add(values);
            }

            sheets.Add(new SheetInput(sheetName, rows));
        }

        XlsxHelper.Write(actualOutput, sheets);
        return new DocumentWriteResult(actualOutput);
    }

    private static DataSet ReadDataSet(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        return reader.AsDataSet(new ExcelDataSetConfiguration
        {
            ConfigureDataTable = _ => new ExcelDataTableConfiguration
            {
                UseHeaderRow = true
            }
        });
    }

    private static string SanitizeSheetName(string name)
    {
        var invalid = new[] { ':', '\\', '/', '?', '*', '[', ']' };
        var sanitized = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return sanitized.Length > 31 ? sanitized[..31] : sanitized;
    }
}
