using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace AnonymizerPortable.Documents;

/// <summary>Строки листа для создания новой книги.</summary>
public sealed record SheetInput(string Name, IReadOnlyList<IReadOnlyList<object?>> Rows);

/// <summary>
/// Создание новых книг XLSX (используется при конвертации XLS/XLSB).
/// Чтение и правка существующих XLSX/XLSM выполняются в <see cref="XlsxZipProcessor"/>.
/// </summary>
public static class XlsxHelper
{
    public static IReadOnlyList<TextSegment> Extract(string path) => XlsxZipProcessor.Extract(path);

    public static string ReadAllText(string path) => XlsxZipProcessor.ReadAllText(path);

    public static void Write(string path, IEnumerable<SheetInput> sheets)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new Workbook();
        var sheetsElement = workbookPart.Workbook.AppendChild(new Sheets());

        uint sheetId = 1;
        foreach (var input in sheets)
        {
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            var sheetData = new SheetData();
            worksheetPart.Worksheet = new Worksheet(sheetData);

            uint rowIndex = 1;
            foreach (var values in input.Rows)
            {
                var row = new Row { RowIndex = rowIndex };
                var columnIndex = 1;

                foreach (var value in values)
                {
                    if (value is null)
                    {
                        columnIndex++;
                        continue;
                    }

                    var cell = new Cell { CellReference = ColumnName(columnIndex) + rowIndex };
                    SetValue(cell, value);
                    row.Append(cell);
                    columnIndex++;
                }

                sheetData.Append(row);
                rowIndex++;
            }

            worksheetPart.Worksheet.Save();
            sheetsElement.Append(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = sheetId++,
                Name = input.Name
            });
        }

        workbookPart.Workbook.Save();
    }

    private static void SetValue(Cell cell, object value)
    {
        switch (value)
        {
            case bool boolean:
                cell.CellValue = new CellValue(boolean ? "1" : "0");
                cell.DataType = new EnumValue<CellValues>(CellValues.Boolean);
                break;
            case double or float or int or long or short or decimal or byte or sbyte or uint or ulong or ushort:
                cell.CellValue = new CellValue(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
                cell.DataType = new EnumValue<CellValues>(CellValues.Number);
                break;
            case DateTime dateTime:
                cell.InlineString = new InlineString(new Text(dateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
                {
                    Space = SpaceProcessingModeValues.Preserve
                });
                cell.DataType = new EnumValue<CellValues>(CellValues.InlineString);
                break;
            default:
                var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                cell.InlineString = new InlineString(new Text(text)
                {
                    Space = SpaceProcessingModeValues.Preserve
                });
                cell.DataType = new EnumValue<CellValues>(CellValues.InlineString);
                break;
        }
    }

    private static string ColumnName(int index)
    {
        var name = string.Empty;
        while (index > 0)
        {
            var modulo = (index - 1) % 26;
            name = (char)('A' + modulo) + name;
            index = (index - 1) / 26;
        }

        return name;
    }
}
