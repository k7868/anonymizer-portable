using AnonymizerPortable.Core;

namespace AnonymizerPortable.Desktop;

/// <summary>
/// Выделение ячеек мышью. Общее для главного окна и окна предпросмотра:
/// у каждого листа своё выделение, ключи вида «Лист|B5».
/// </summary>
public sealed class CellSelectionModel
{
    private readonly HashSet<string> _cells = new(StringComparer.OrdinalIgnoreCase);
    private (string Sheet, int Column, int Row)? _anchor;
    private HashSet<string>? _dragBase;

    public event EventHandler? Changed;

    public IReadOnlyCollection<string> Cells => _cells;

    public int Count => _cells.Count;

    public bool Contains(string sheet, string address) =>
        _cells.Contains(ManualSelection.CellKey(sheet, address));

    public int CountOnSheet(string sheet) =>
        _cells.Count(key => key.StartsWith(sheet + "|", StringComparison.OrdinalIgnoreCase));

    /// <summary>Клик по ячейке: обычный — выбрать (повторный — снять), Ctrl — добавить/убрать, Shift — диапазон.</summary>
    public void Press(string sheet, int column, int row, bool shift, bool control)
    {
        var key = Key(sheet, column, row);
        if (shift && _anchor is { } anchor && Same(anchor.Sheet, sheet))
        {
            AddRange(sheet, anchor.Column, anchor.Row, column, row);
        }
        else if (control)
        {
            if (!_cells.Remove(key))
            {
                _cells.Add(key);
            }

            _anchor = (sheet, column, row);
        }
        else
        {
            var sheetKeys = _cells.Where(item => item.StartsWith(sheet + "|", StringComparison.OrdinalIgnoreCase)).ToList();
            if (sheetKeys.Count == 1 && string.Equals(sheetKeys[0], key, StringComparison.OrdinalIgnoreCase))
            {
                _cells.Remove(key);
            }
            else
            {
                foreach (var item in sheetKeys)
                {
                    _cells.Remove(item);
                }

                _cells.Add(key);
            }

            _anchor = (sheet, column, row);
        }

        _dragBase = new HashSet<string>(_cells, StringComparer.OrdinalIgnoreCase);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Протягивание мышью: прямоугольник от точки нажатия до текущей ячейки.</summary>
    public void DragTo(string sheet, int column, int row)
    {
        if (_anchor is not { } anchor || !Same(anchor.Sheet, sheet) || _dragBase is null)
        {
            return;
        }

        _cells.Clear();
        _cells.UnionWith(_dragBase);
        AddRange(sheet, anchor.Column, anchor.Row, column, row);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void EndDrag() => _dragBase = null;

    public void ClearSheet(string? sheet)
    {
        var removed = sheet is null
            ? _cells.RemoveWhere(_ => true)
            : _cells.RemoveWhere(item => item.StartsWith(sheet + "|", StringComparison.OrdinalIgnoreCase));
        _anchor = null;
        if (removed > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Clear()
    {
        var had = _cells.Count > 0;
        _cells.Clear();
        _anchor = null;
        if (had)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public static int ColumnIndex(string letters)
    {
        var index = 0;
        foreach (var ch in letters.ToUpperInvariant())
        {
            if (ch is < 'A' or > 'Z')
            {
                return 0;
            }

            index = index * 26 + (ch - 'A' + 1);
        }

        return index;
    }

    public static string ColumnName(int index)
    {
        var name = string.Empty;
        while (index > 0)
        {
            var remainder = (index - 1) % 26;
            name = (char)('A' + remainder) + name;
            index = (index - 1) / 26;
        }

        return name;
    }

    private void AddRange(string sheet, int c1, int r1, int c2, int r2)
    {
        var minC = Math.Min(c1, c2);
        var maxC = Math.Max(c1, c2);
        var minR = Math.Min(r1, r2);
        var maxR = Math.Max(r1, r2);

        // Защита от случайного выделения миллиона ячеек.
        if ((long)(maxC - minC + 1) * (maxR - minR + 1) > 200_000)
        {
            return;
        }

        for (var c = minC; c <= maxC; c++)
        {
            for (var r = minR; r <= maxR; r++)
            {
                _cells.Add(Key(sheet, c, r));
            }
        }
    }

    private static string Key(string sheet, int column, int row) =>
        ManualSelection.CellKey(sheet, ColumnName(column) + row);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
