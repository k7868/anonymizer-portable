using System.Globalization;
using AnonymizerPortable.Documents;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace AnonymizerPortable.Desktop;

public enum SheetViewMode
{
    /// <summary>Значения после обезличивания.</summary>
    After,

    /// <summary>Исходные значения.</summary>
    Before
}

/// <summary>
/// Виртуализированная таблица предпросмотра: рисует только видимые ячейки, поэтому показывает
/// лист любого размера целиком — все строки и все столбцы. Закреплённые заголовки строк и
/// столбцов, масштаб (Ctrl+колесо, «Вписать»), обзорный режим для огромных листов,
/// выделение кликом и протягиванием, панорамирование средней кнопкой мыши.
/// </summary>
public sealed class SheetGridView : Control
{
    private const double BaseRowHeight = 26;
    private const double BaseHeaderHeight = 28;
    private const double BaseFontSize = 12.5;
    private const double MinZoom = 0.08;
    private const double MaxZoom = 2.5;

    private static readonly Typeface Font = new("Inter, Segoe UI, Arial");
    private static readonly Typeface FontBold = new("Inter, Segoe UI, Arial", FontStyle.Normal, FontWeight.SemiBold);

    private static readonly IBrush Background = new ImmutableSolidColorBrush(Color.Parse("#E00A1122"));
    private static readonly IBrush Stripe = new ImmutableSolidColorBrush(Color.FromArgb(9, 255, 255, 255));
    private static readonly IBrush HeaderBackground = new ImmutableSolidColorBrush(Color.Parse("#F2111A30"));
    private static readonly IBrush HeaderText = new ImmutableSolidColorBrush(Color.Parse("#93A3C4"));
    private static readonly IBrush HeaderTextActive = new ImmutableSolidColorBrush(Color.Parse("#CFE0FF"));
    private static readonly IBrush HeaderActive = new ImmutableSolidColorBrush(Color.FromArgb(60, 91, 140, 255));
    private static readonly IBrush PlainText = new ImmutableSolidColorBrush(Color.Parse("#B7C2D8"));
    private static readonly IBrush ChangedTextAfter = new ImmutableSolidColorBrush(Color.Parse("#FFE2A3"));
    private static readonly IBrush ChangedTextBefore = new ImmutableSolidColorBrush(Color.Parse("#FFB3B3"));
    private static readonly IBrush ChangedFill = new ImmutableSolidColorBrush(Color.FromArgb(40, 245, 194, 75));
    private static readonly IBrush ChangedMark = new ImmutableSolidColorBrush(Color.FromArgb(215, 245, 194, 75));
    private static readonly IBrush SelectedFill = new ImmutableSolidColorBrush(Color.FromArgb(62, 91, 140, 255));
    private static readonly IBrush FilledOverview = new ImmutableSolidColorBrush(Color.FromArgb(46, 190, 205, 235));
    private static readonly IPen GridPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#1C2843")), 1);
    private static readonly IPen HeaderPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#2A3961")), 1);
    private static readonly IPen SelectedPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.Parse("#6E9BFF")), 1.4);
    private static readonly IPen HoverPen = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(150, 255, 255, 255)), 1.2);

    private readonly Dictionary<long, PreviewCell> _lookup = new();
    private int[] _rows = Array.Empty<int>();
    private int _firstColumn = 1;
    private double[] _columnWidths = Array.Empty<double>();
    private double[] _columnOffsets = new double[] { 0 };
    private double _rowHeaderWidth = 48;
    private SheetPreview? _sheet;
    private SheetViewMode _mode = SheetViewMode.After;
    private bool _onlyChangedRows;
    private CellSelectionModel? _selection;
    private double _zoom = 1;
    private Vector _offset;
    private (int Column, int Row)? _hover;
    private bool _selecting;
    private Point? _panStart;
    private Vector _panOffset;

    public SheetGridView()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Arrow);
    }

    /// <summary>Вид или масштаб изменились (прокрутка, зум, новые данные).</summary>
    public event EventHandler? ViewChanged;

    /// <summary>Курсор над ячейкой (null — вне таблицы).</summary>
    public event EventHandler<PreviewCell?>? HoverChanged;

    public SheetPreview? Sheet
    {
        get => _sheet;
        set
        {
            _sheet = value;
            Rebuild();
        }
    }

    public SheetViewMode Mode
    {
        get => _mode;
        set
        {
            _mode = value;
            InvalidateVisual();
        }
    }

    public bool OnlyChangedRows
    {
        get => _onlyChangedRows;
        set
        {
            if (_onlyChangedRows == value)
            {
                return;
            }

            _onlyChangedRows = value;
            Rebuild();
        }
    }

    public CellSelectionModel? Selection
    {
        get => _selection;
        set
        {
            if (_selection is not null)
            {
                _selection.Changed -= OnSelectionChanged;
            }

            _selection = value;
            if (_selection is not null)
            {
                _selection.Changed += OnSelectionChanged;
            }

            InvalidateVisual();
        }
    }

    /// <summary>Разрешено ли выделение ячеек мышью.</summary>
    public bool AllowSelection { get; set; } = true;

    public double Zoom => _zoom;

    public Vector Offset => _offset;

    public int RowCount => _rows.Length;

    public int ColumnCount => _columnWidths.Length;

    /// <summary>Полный размер содержимого (без закреплённых заголовков) при текущем масштабе.</summary>
    public Size ContentExtent => new(_columnOffsets[^1] * _zoom, _rows.Length * BaseRowHeight * _zoom);

    /// <summary>Видимая область содержимого (без закреплённых заголовков).</summary>
    public Size ContentViewport => new(
        Math.Max(0, Bounds.Width - _rowHeaderWidth * _zoom),
        Math.Max(0, Bounds.Height - BaseHeaderHeight * HeaderZoom));

    private double HeaderZoom => Math.Max(_zoom, 0.55);

    public void SetView(double zoom, Vector offset)
    {
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        _offset = ClampOffset(offset);
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ScrollTo(Vector offset) => SetView(_zoom, offset);

    /// <summary>Масштаб так, чтобы весь лист поместился в окно.</summary>
    public void FitAll()
    {
        if (_rows.Length == 0 || _columnWidths.Length == 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        var width = _columnOffsets[^1];
        var height = _rows.Length * BaseRowHeight;
        var zoom = Math.Min(
            (Bounds.Width - _rowHeaderWidth * 0.55) / Math.Max(1, width),
            (Bounds.Height - BaseHeaderHeight * 0.55) / Math.Max(1, height));
        SetView(Math.Clamp(zoom, MinZoom, 1), default);
    }

    /// <summary>Вписать по ширине: все столбцы видны, строки прокручиваются.</summary>
    public void FitWidth()
    {
        if (_columnWidths.Length == 0 || Bounds.Width <= 0)
        {
            return;
        }

        var zoom = (Bounds.Width - _rowHeaderWidth * 0.55) / Math.Max(1, _columnOffsets[^1]);
        SetView(Math.Clamp(zoom, MinZoom, 1), new Vector(0, _offset.Y));
    }

    public void ZoomBy(double factor, Point? around = null)
    {
        var anchor = around ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var oldZoom = _zoom;
        var newZoom = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        var local = new Vector(anchor.X - _rowHeaderWidth * oldZoom, anchor.Y - BaseHeaderHeight * HeaderZoom);
        var content = (_offset + local) / oldZoom;
        _zoom = newZoom;
        var newLocal = new Vector(anchor.X - _rowHeaderWidth * newZoom, anchor.Y - BaseHeaderHeight * HeaderZoom);
        SetView(newZoom, content * newZoom - newLocal);
    }

    // ------------------------------------------------------------------ данные

    private void Rebuild()
    {
        _lookup.Clear();
        _hover = null;
        var sheet = _sheet;
        if (sheet is null || sheet.Cells.Count == 0)
        {
            _rows = Array.Empty<int>();
            _columnWidths = Array.Empty<double>();
            _columnOffsets = new double[] { 0 };
            SetView(_zoom, default);
            return;
        }

        var minRow = int.MaxValue;
        var maxRow = 0;
        var minColumn = int.MaxValue;
        var maxColumn = 0;
        var changedRows = new HashSet<int>();
        foreach (var cell in sheet.Cells)
        {
            var column = CellSelectionModel.ColumnIndex(cell.Column);
            if (column <= 0 || cell.Row <= 0)
            {
                continue;
            }

            _lookup[KeyOf(column, cell.Row)] = cell;
            minRow = Math.Min(minRow, cell.Row);
            maxRow = Math.Max(maxRow, cell.Row);
            minColumn = Math.Min(minColumn, column);
            maxColumn = Math.Max(maxColumn, column);
            if (cell.Changed)
            {
                changedRows.Add(cell.Row);
            }
        }

        if (maxRow == 0)
        {
            _rows = Array.Empty<int>();
            _columnWidths = Array.Empty<double>();
            _columnOffsets = new double[] { 0 };
            SetView(_zoom, default);
            return;
        }

        // Лист показываем так же, как в Excel: со строки/столбца 1, если данные начинаются недалеко.
        var firstRow = minRow <= 60 ? 1 : minRow;
        _firstColumn = minColumn <= 12 ? 1 : minColumn;

        _rows = _onlyChangedRows
            ? changedRows.OrderBy(row => row).ToArray()
            : Enumerable.Range(firstRow, maxRow - firstRow + 1).ToArray();

        var columnCount = maxColumn - _firstColumn + 1;
        _columnWidths = new double[columnCount];
        for (var i = 0; i < columnCount; i++)
        {
            _columnWidths[i] = 72;
        }

        foreach (var cell in sheet.Cells)
        {
            var index = CellSelectionModel.ColumnIndex(cell.Column) - _firstColumn;
            if (index < 0 || index >= columnCount)
            {
                continue;
            }

            var length = Math.Max(VisibleLength(cell.Before), VisibleLength(cell.After));
            var width = Math.Clamp(22 + length * 7.0, 72, 320);
            if (width > _columnWidths[index])
            {
                _columnWidths[index] = width;
            }
        }

        _columnOffsets = new double[columnCount + 1];
        for (var i = 0; i < columnCount; i++)
        {
            _columnOffsets[i + 1] = _columnOffsets[i] + _columnWidths[i];
        }

        var digits = (_rows.Length == 0 ? 1 : _rows[^1]).ToString(CultureInfo.InvariantCulture).Length;
        _rowHeaderWidth = Math.Max(46, 22 + digits * 8.5);
        SetView(_zoom, _offset);
    }

    private static int VisibleLength(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var newline = text.IndexOfAny(new[] { '\r', '\n' });
        return newline >= 0 ? newline : text.Length;
    }

    private static long KeyOf(int column, int row) => ((long)row << 20) | (uint)column;

    private Vector ClampOffset(Vector offset)
    {
        var extent = ContentExtent;
        var viewport = ContentViewport;
        var maxX = Math.Max(0, extent.Width - viewport.Width);
        var maxY = Math.Max(0, extent.Height - viewport.Height);
        return new Vector(Math.Clamp(offset.X, 0, maxX), Math.Clamp(offset.Y, 0, maxY));
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        SetView(_zoom, _offset);
    }

    private void OnSelectionChanged(object? sender, EventArgs e) => InvalidateVisual();

    // ------------------------------------------------------------------ ввод

    private (int Column, int Row)? HitTest(Point point)
    {
        var headerH = BaseHeaderHeight * HeaderZoom;
        var rowHeaderW = _rowHeaderWidth * _zoom;
        if (point.X < rowHeaderW || point.Y < headerH || _rows.Length == 0)
        {
            return null;
        }

        var contentX = (point.X - rowHeaderW + _offset.X) / _zoom;
        var contentY = (point.Y - headerH + _offset.Y) / _zoom;
        var rowIndex = (int)Math.Floor(contentY / BaseRowHeight);
        if (rowIndex < 0 || rowIndex >= _rows.Length || contentX < 0 || contentX >= _columnOffsets[^1])
        {
            return null;
        }

        var columnIndex = ColumnAt(contentX);
        return columnIndex < 0 ? null : (columnIndex + _firstColumn, _rows[rowIndex]);
    }

    private int ColumnAt(double contentX)
    {
        var index = Array.BinarySearch(_columnOffsets, contentX);
        if (index < 0)
        {
            index = ~index - 1;
        }

        return index >= 0 && index < _columnWidths.Length ? index : -1;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        Focus();

        if (point.Properties.IsMiddleButtonPressed)
        {
            _panStart = point.Position;
            _panOffset = _offset;
            Cursor = new Cursor(StandardCursorType.SizeAll);
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        if (!point.Properties.IsLeftButtonPressed || !AllowSelection || _selection is null || _sheet is null)
        {
            return;
        }

        if (HitTest(point.Position) is { } hit)
        {
            _selection.Press(
                _sheet.Name,
                hit.Column,
                hit.Row,
                e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta));
            _selecting = true;
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);

        if (_panStart is { } start)
        {
            ScrollTo(_panOffset - (position - start));
            return;
        }

        var hit = HitTest(position);
        if (_selecting && hit is { } target && _selection is not null && _sheet is not null)
        {
            _selection.DragTo(_sheet.Name, target.Column, target.Row);
        }

        if (hit != _hover)
        {
            _hover = hit;
            InvalidateVisual();
            var cell = hit is { } h && _lookup.TryGetValue(KeyOf(h.Column, h.Row), out var found) ? found : null;
            if (cell is null && hit is { } empty)
            {
                var address = CellSelectionModel.ColumnName(empty.Column) + empty.Row;
                cell = new PreviewCell(address, empty.Row, CellSelectionModel.ColumnName(empty.Column), string.Empty, string.Empty, false);
            }

            HoverChanged?.Invoke(this, cell);
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_selecting)
        {
            _selection?.EndDrag();
        }

        _selecting = false;
        _panStart = null;
        Cursor = new Cursor(StandardCursorType.Arrow);
        e.Pointer.Capture(null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover is not null)
        {
            _hover = null;
            InvalidateVisual();
            HoverChanged?.Invoke(this, null);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            ZoomBy(e.Delta.Y > 0 ? 1.12 : 1 / 1.12, e.GetPosition(this));
            e.Handled = true;
            return;
        }

        var step = 3 * BaseRowHeight * _zoom;
        var delta = e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            ? new Vector(-e.Delta.Y * step * 2, 0)
            : new Vector(-e.Delta.X * step * 2, -e.Delta.Y * step);
        var before = _offset;
        ScrollTo(_offset + delta);

        // Если таблица упёрлась в край — даём прокрутиться внешней странице.
        e.Handled = _offset != before;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var page = ContentViewport.Height * 0.9;
        switch (e.Key)
        {
            case Key.PageDown:
                ScrollTo(_offset + new Vector(0, page));
                e.Handled = true;
                break;
            case Key.PageUp:
                ScrollTo(_offset - new Vector(0, page));
                e.Handled = true;
                break;
            case Key.Home:
                ScrollTo(default);
                e.Handled = true;
                break;
            case Key.End:
                ScrollTo(new Vector(_offset.X, double.MaxValue / 4));
                e.Handled = true;
                break;
        }
    }

    // ------------------------------------------------------------------ отрисовка

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return;
        }

        context.DrawRectangle(Background, null, new Rect(size));
        if (_sheet is null || _rows.Length == 0 || _columnWidths.Length == 0)
        {
            DrawCentered(context, size, _sheet is null ? "Откройте документ — здесь появится вся таблица" : "На листе нет данных");
            return;
        }

        var zoom = _zoom;
        var headerH = BaseHeaderHeight * HeaderZoom;
        var rowHeaderW = _rowHeaderWidth * zoom;
        var rowH = BaseRowHeight * zoom;
        var fontSize = BaseFontSize * zoom;
        var drawText = fontSize >= 6.5;
        var sheetName = _sheet.Name;

        var firstRow = Math.Max(0, (int)Math.Floor(_offset.Y / rowH));
        var lastRow = Math.Min(_rows.Length - 1, (int)Math.Ceiling((_offset.Y + size.Height - headerH) / rowH));
        var firstCol = Math.Max(0, ColumnAt(_offset.X / zoom));
        var lastCol = ColumnAt(Math.Min(_columnOffsets[^1] - 0.001, (_offset.X + size.Width - rowHeaderW) / zoom));
        if (lastCol < 0)
        {
            lastCol = _columnWidths.Length - 1;
        }

        var activeColumns = new HashSet<int>();
        var activeRows = new HashSet<int>();

        // Ячейки.
        using (context.PushClip(new Rect(rowHeaderW, headerH, Math.Max(0, size.Width - rowHeaderW), Math.Max(0, size.Height - headerH))))
        {
            for (var r = firstRow; r <= lastRow; r++)
            {
                var row = _rows[r];
                var y = headerH + r * rowH - _offset.Y;
                if (r % 2 == 1)
                {
                    context.DrawRectangle(Stripe, null, new Rect(rowHeaderW, y, size.Width - rowHeaderW, rowH));
                }

                for (var c = firstCol; c <= lastCol; c++)
                {
                    var column = c + _firstColumn;
                    var x = rowHeaderW + _columnOffsets[c] * zoom - _offset.X;
                    var w = _columnWidths[c] * zoom;
                    var rect = new Rect(x, y, w, rowH);
                    _lookup.TryGetValue(KeyOf(column, row), out var cell);
                    var address = CellSelectionModel.ColumnName(column) + row;
                    var selected = _selection is not null && _selection.Contains(sheetName, address);
                    var changed = cell?.Changed == true;

                    if (changed)
                    {
                        context.DrawRectangle(ChangedFill, null, rect);
                        context.DrawRectangle(ChangedMark, null, new Rect(x, y, Math.Max(1.5, 2.5 * zoom), rowH));
                    }
                    else if (!drawText && cell is not null && cell.Before.Length > 0)
                    {
                        context.DrawRectangle(FilledOverview, null, rect.Deflate(Math.Min(1, zoom)));
                    }

                    if (selected)
                    {
                        context.DrawRectangle(SelectedFill, null, rect);
                        activeColumns.Add(column);
                        activeRows.Add(row);
                    }

                    if (drawText && cell is not null)
                    {
                        var text = _mode == SheetViewMode.After ? cell.After : cell.Before;
                        if (!string.IsNullOrEmpty(text))
                        {
                            var brush = changed
                                ? _mode == SheetViewMode.After ? ChangedTextAfter : ChangedTextBefore
                                : PlainText;
                            DrawCellText(context, text, rect, fontSize, brush, IsNumeric(text));
                        }
                    }

                    if (zoom >= 0.35)
                    {
                        context.DrawLine(GridPen, new Point(x + w - 0.5, y), new Point(x + w - 0.5, y + rowH));
                    }
                }

                if (zoom >= 0.35)
                {
                    context.DrawLine(GridPen, new Point(rowHeaderW, y + rowH - 0.5), new Point(size.Width, y + rowH - 0.5));
                }
            }

            // Рамки выделения и наведения поверх сетки.
            if (_selection is not null && _selection.Count > 0)
            {
                for (var r = firstRow; r <= lastRow; r++)
                {
                    var row = _rows[r];
                    var y = headerH + r * rowH - _offset.Y;
                    for (var c = firstCol; c <= lastCol; c++)
                    {
                        var column = c + _firstColumn;
                        if (_selection.Contains(sheetName, CellSelectionModel.ColumnName(column) + row))
                        {
                            var x = rowHeaderW + _columnOffsets[c] * zoom - _offset.X;
                            context.DrawRectangle(null, SelectedPen, new Rect(x + 0.7, y + 0.7, _columnWidths[c] * zoom - 1.4, rowH - 1.4));
                        }
                    }
                }
            }

            if (_hover is { } hover)
            {
                var c = hover.Column - _firstColumn;
                var r = Array.BinarySearch(_rows, hover.Row);
                if (c >= 0 && c < _columnWidths.Length && r >= 0)
                {
                    var x = rowHeaderW + _columnOffsets[c] * zoom - _offset.X;
                    var y = headerH + r * rowH - _offset.Y;
                    context.DrawRectangle(null, HoverPen, new RoundedRect(new Rect(x + 0.6, y + 0.6, _columnWidths[c] * zoom - 1.2, rowH - 1.2), 3));
                }
            }
        }

        // Заголовки столбцов (закреплены сверху).
        context.DrawRectangle(HeaderBackground, null, new Rect(0, 0, size.Width, headerH));
        using (context.PushClip(new Rect(rowHeaderW, 0, Math.Max(0, size.Width - rowHeaderW), headerH)))
        {
            for (var c = firstCol; c <= lastCol; c++)
            {
                var column = c + _firstColumn;
                var x = rowHeaderW + _columnOffsets[c] * zoom - _offset.X;
                var w = _columnWidths[c] * zoom;
                var active = activeColumns.Contains(column) || _hover?.Column == column;
                if (active)
                {
                    context.DrawRectangle(HeaderActive, null, new Rect(x, 0, w, headerH));
                }

                if (w >= 14)
                {
                    DrawHeaderText(context, CellSelectionModel.ColumnName(column), new Rect(x, 0, w, headerH), active);
                }

                context.DrawLine(HeaderPen, new Point(x + w - 0.5, 4), new Point(x + w - 0.5, headerH - 4));
            }
        }

        // Номера строк (закреплены слева).
        context.DrawRectangle(HeaderBackground, null, new Rect(0, headerH, rowHeaderW, size.Height - headerH));
        using (context.PushClip(new Rect(0, headerH, rowHeaderW, Math.Max(0, size.Height - headerH))))
        {
            var every = rowH >= 11 ? 1 : (int)Math.Ceiling(11 / Math.Max(0.1, rowH));
            for (var r = firstRow; r <= lastRow; r++)
            {
                var row = _rows[r];
                var y = headerH + r * rowH - _offset.Y;
                var active = activeRows.Contains(row) || _hover?.Row == row;
                if (active)
                {
                    context.DrawRectangle(HeaderActive, null, new Rect(0, y, rowHeaderW, rowH));
                }

                if (r % every == 0)
                {
                    DrawHeaderText(context, row.ToString(CultureInfo.InvariantCulture), new Rect(0, y, rowHeaderW, Math.Max(rowH, 11)), active);
                }
            }
        }

        context.DrawLine(HeaderPen, new Point(0, headerH - 0.5), new Point(size.Width, headerH - 0.5));
        context.DrawLine(HeaderPen, new Point(rowHeaderW - 0.5, 0), new Point(rowHeaderW - 0.5, size.Height));
        context.DrawRectangle(HeaderBackground, null, new Rect(0, 0, rowHeaderW - 0.5, headerH - 0.5));
    }

    private static bool IsNumeric(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    private static void DrawCellText(DrawingContext context, string text, Rect rect, double fontSize, IBrush brush, bool alignRight)
    {
        var single = text.Length > 300 ? text[..300] : text;
        single = single.Replace("\r", " ").Replace('\n', ' ');
        var padding = Math.Max(2, 8 * fontSize / BaseFontSize);
        var formatted = new FormattedText(single, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, fontSize, brush)
        {
            MaxTextWidth = Math.Max(1, rect.Width - padding * 2),
            MaxTextHeight = rect.Height,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };

        var x = alignRight && formatted.Width < rect.Width - padding * 2
            ? rect.Right - padding - formatted.Width
            : rect.X + padding;
        context.DrawText(formatted, new Point(x, rect.Y + (rect.Height - formatted.Height) / 2));
    }

    private void DrawHeaderText(DrawingContext context, string text, Rect rect, bool active)
    {
        var fontSize = Math.Clamp(11.5 * HeaderZoom, 6.5, 13);
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, FontBold, fontSize,
            active ? HeaderTextActive : HeaderText)
        {
            MaxTextWidth = Math.Max(1, rect.Width - 4),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };
        context.DrawText(formatted, new Point(
            rect.X + Math.Max(2, (rect.Width - formatted.Width) / 2),
            rect.Y + (rect.Height - formatted.Height) / 2));
    }

    private static void DrawCentered(DrawingContext context, Size size, string text)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 14, HeaderText);
        context.DrawText(formatted, new Point((size.Width - formatted.Width) / 2, (size.Height - formatted.Height) / 2));
    }
}

/// <summary>Таблица предпросмотра с полосами прокрутки.</summary>
public sealed class SheetGridHost : Grid
{
    private readonly ScrollBar _vertical = new() { Orientation = Orientation.Vertical, AllowAutoHide = false, Margin = new Thickness(4, 0, 0, 0) };
    private readonly ScrollBar _horizontal = new() { Orientation = Orientation.Horizontal, AllowAutoHide = false, Margin = new Thickness(0, 4, 0, 0) };
    private bool _syncing;

    public SheetGridHost()
    {
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        RowDefinitions = new RowDefinitions("*,Auto");

        var frame = new Border
        {
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            BorderBrush = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = View
        };
        Children.Add(frame);

        SetColumn(_vertical, 1);
        Children.Add(_vertical);
        SetRow(_horizontal, 1);
        Children.Add(_horizontal);

        View.ViewChanged += (_, _) => SyncBars();
        _vertical.ValueChanged += (_, _) => OnBarChanged();
        _horizontal.ValueChanged += (_, _) => OnBarChanged();
    }

    public SheetGridView View { get; } = new();

    private void SyncBars()
    {
        _syncing = true;
        try
        {
            var extent = View.ContentExtent;
            var viewport = View.ContentViewport;
            _vertical.Maximum = Math.Max(0, extent.Height - viewport.Height);
            _vertical.ViewportSize = Math.Max(1, viewport.Height);
            _vertical.LargeChange = Math.Max(1, viewport.Height * 0.9);
            _vertical.SmallChange = 26;
            _vertical.Value = View.Offset.Y;
            _vertical.IsVisible = _vertical.Maximum > 0.5;

            _horizontal.Maximum = Math.Max(0, extent.Width - viewport.Width);
            _horizontal.ViewportSize = Math.Max(1, viewport.Width);
            _horizontal.LargeChange = Math.Max(1, viewport.Width * 0.9);
            _horizontal.SmallChange = 40;
            _horizontal.Value = View.Offset.X;
            _horizontal.IsVisible = _horizontal.Maximum > 0.5;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnBarChanged()
    {
        if (_syncing)
        {
            return;
        }

        View.ScrollTo(new Vector(_horizontal.Value, _vertical.Value));
    }
}
