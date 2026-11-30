namespace AnonymizerPortable.Core;

/// <summary>
/// Ручной выбор области обезличивания: лист, столбцы, строки или конкретные ячейки.
/// Форматы: столбцы «A,C,D:H», строки «2,5,10:20», ячейки «B5,C7:D9».
/// </summary>
public sealed class ManualRange
{
    /// <summary>Имя листа. Пусто — все листы.</summary>
    public string? Sheet { get; set; }

    public string? Columns { get; set; }

    public string? Rows { get; set; }

    public string? Cells { get; set; }

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Columns)
        && string.IsNullOrWhiteSpace(Rows)
        && string.IsNullOrWhiteSpace(Cells);

    public bool Matches(string sheetName, string column, int row)
    {
        if (!string.IsNullOrWhiteSpace(Sheet)
            && !string.Equals(Sheet.Trim(), sheetName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(Cells))
        {
            return MatchesCells(column, row);
        }

        var hasColumns = !string.IsNullOrWhiteSpace(Columns);
        var hasRows = !string.IsNullOrWhiteSpace(Rows);
        if (!hasColumns && !hasRows)
        {
            return false;
        }

        var columnMatch = !hasColumns || InColumns(column);
        var rowMatch = !hasRows || InRows(row);
        return columnMatch && rowMatch;
    }

    private bool MatchesCells(string column, int row)
    {
        var columnIndex = ColumnIndex(column);
        foreach (var token in Cells!.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = token.Trim().Replace("$", string.Empty);
            if (trimmed.Length == 0)
            {
                continue;
            }

            var parts = trimmed.Split(':');
            if (parts.Length == 2)
            {
                var from = ParseCell(parts[0]);
                var to = ParseCell(parts[1]);
                if (from is null || to is null)
                {
                    continue;
                }

                var minCol = Math.Min(from.Value.Column, to.Value.Column);
                var maxCol = Math.Max(from.Value.Column, to.Value.Column);
                var minRow = Math.Min(from.Value.Row, to.Value.Row);
                var maxRow = Math.Max(from.Value.Row, to.Value.Row);
                if (columnIndex >= minCol && columnIndex <= maxCol && row >= minRow && row <= maxRow)
                {
                    return true;
                }
            }
            else
            {
                var single = ParseCell(parts[0]);
                if (single is not null && single.Value.Column == columnIndex && single.Value.Row == row)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool InColumns(string column)
    {
        var index = ColumnIndex(column);
        foreach (var token in Columns!.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = token.Trim().Replace("$", string.Empty);
            if (trimmed.Length == 0)
            {
                continue;
            }

            var parts = trimmed.Split(':');
            var from = ColumnIndex(parts[0]);
            var to = parts.Length == 2 ? ColumnIndex(parts[1]) : from;
            if (from < 0 || to < 0)
            {
                continue;
            }

            if (index >= Math.Min(from, to) && index <= Math.Max(from, to))
            {
                return true;
            }
        }

        return false;
    }

    private bool InRows(int row)
    {
        foreach (var token in Rows!.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = token.Trim().Split(':');
            if (!int.TryParse(parts[0], out var from))
            {
                continue;
            }

            var to = parts.Length == 2 && int.TryParse(parts[1], out var parsed) ? parsed : from;
            if (row >= Math.Min(from, to) && row <= Math.Max(from, to))
            {
                return true;
            }
        }

        return false;
    }

    private static (int Column, int Row)? ParseCell(string value)
    {
        var end = 0;
        while (end < value.Length && char.IsLetter(value[end]))
        {
            end++;
        }

        if (end == 0 || !int.TryParse(value[end..], out var row) || row <= 0)
        {
            return null;
        }

        return (ColumnIndex(value[..end]), row);
    }

    private static int ColumnIndex(string letters)
    {
        if (string.IsNullOrWhiteSpace(letters))
        {
            return -1;
        }

        var index = 0;
        foreach (var ch in letters.Trim().ToUpperInvariant())
        {
            if (ch is < 'A' or > 'Z')
            {
                return -1;
            }

            index = index * 26 + (ch - 'A' + 1);
        }

        return index;
    }
}

/// <summary>Набор ручных областей и режим их применения.</summary>
public sealed class ManualSelection
{
    public List<ManualRange> Ranges { get; set; } = new();

    /// <summary>
    /// Ячейки, выбранные мышью в предпросмотре. Ключи вида «Лист|B5»:
    /// у каждого листа своё выделение, и оно сохраняется при переключении листов.
    /// </summary>
    public HashSet<string> ExplicitCells { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Обрабатывать только выбранные области, остальное оставить как есть.</summary>
    public bool OnlySelected { get; set; }

    /// <summary>Обезличивать значения в выбранных ячейках принудительно, даже если шаблоны ничего не нашли.</summary>
    public bool Force { get; set; } = true;

    public bool IsEmpty =>
        ExplicitCells.Count == 0 && (Ranges.Count == 0 || Ranges.All(range => range.IsEmpty));

    public static string CellKey(string sheetName, string address) =>
        $"{sheetName}|{address.Trim().ToUpperInvariant()}";

    public bool IsExplicitlySelected(string sheetName, string column, int row) =>
        ExplicitCells.Contains(CellKey(sheetName, column + row));

    public bool Matches(string sheetName, string column, int row)
    {
        // Выбор мышью хранится отдельно для каждого листа.
        if (IsExplicitlySelected(sheetName, column, row))
        {
            return true;
        }

        return Ranges.Any(range => !range.IsEmpty && range.Matches(sheetName, column, row));
    }

    public ManualSelection Clone() => new()
    {
        OnlySelected = OnlySelected,
        Force = Force,
        ExplicitCells = new HashSet<string>(ExplicitCells, StringComparer.OrdinalIgnoreCase),
        Ranges = Ranges.Select(range => new ManualRange
        {
            Sheet = range.Sheet,
            Columns = range.Columns,
            Rows = range.Rows,
            Cells = range.Cells
        }).ToList()
    };
}
