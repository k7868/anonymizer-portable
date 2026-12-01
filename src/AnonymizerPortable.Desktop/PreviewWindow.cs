using AnonymizerPortable.Documents;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace AnonymizerPortable.Desktop;

/// <summary>
/// Отдельное окно предпросмотра «до и после» на весь экран: две синхронные таблицы рядом
/// (или одна — по выбору), вкладки листов, масштаб, «вписать всё», фильтр изменённых строк.
/// Выделение ячеек общее с главным окном.
/// </summary>
public sealed class PreviewWindow : Window
{
    private readonly CellSelectionModel _selection;
    private readonly Func<Task>? _refresh;
    private readonly SheetGridHost _before = new();
    private readonly SheetGridHost _after = new();
    private readonly GlassBorder _beforePanel;
    private readonly GlassBorder _afterPanel;
    private readonly Grid _tables = new() { ColumnDefinitions = new ColumnDefinitions("*,14,*") };
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly TextBlock _fileText = new() { Classes = { "muted" } };
    private readonly TextBlock _statsText = new() { Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _hoverText = new()
    {
        Foreground = UiTheme.Text,
        FontSize = 13,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _zoomText = new() { Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center, Width = 46, TextAlignment = TextAlignment.Center };
    private readonly ToggleButton _sideBySide = new() { Content = "До | После", Classes = { "segment" }, IsChecked = true };
    private readonly ToggleButton _afterOnly = new() { Content = "Только «После»", Classes = { "segment" } };
    private readonly ToggleButton _beforeOnly = new() { Content = "Только «До»", Classes = { "segment" } };
    private readonly CheckBox _onlyChanged = new() { Content = "Только строки с изменениями", VerticalAlignment = VerticalAlignment.Center };
    private IReadOnlyList<SheetPreview> _previews;
    private int _sheetIndex;
    private bool _syncing;

    public PreviewWindow(
        IReadOnlyList<SheetPreview> previews,
        CellSelectionModel selection,
        string fileName,
        int sheetIndex,
        Func<Task>? refresh)
    {
        _previews = previews;
        _selection = selection;
        _refresh = refresh;
        _sheetIndex = Math.Clamp(sheetIndex, 0, Math.Max(0, previews.Count - 1));

        Title = "Предпросмотр «до и после» — " + fileName;
        Width = 1400;
        Height = 900;
        MinWidth = 900;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowState = WindowState.Maximized;
        Background = UiTheme.WindowBackground;
        _fileText.Text = fileName;

        _before.View.Mode = SheetViewMode.Before;
        _after.View.Mode = SheetViewMode.After;
        _before.View.Selection = selection;
        _after.View.Selection = selection;

        _beforePanel = Panel("ДО — исходные данные", "#FFB3B3", _before, 2);
        _afterPanel = Panel("ПОСЛЕ — что получится", "#FFE2A3", _after, 3);
        Grid.SetColumn(_afterPanel, 2);
        _tables.Children.Add(_beforePanel);
        _tables.Children.Add(_afterPanel);

        // Синхронная прокрутка и масштаб обеих таблиц.
        _before.View.ViewChanged += (_, _) => Sync(_before.View, _after.View);
        _after.View.ViewChanged += (_, _) => Sync(_after.View, _before.View);
        _before.View.HoverChanged += (_, cell) => ShowHover(cell);
        _after.View.HoverChanged += (_, cell) => ShowHover(cell);
        _selection.Changed += OnSelectionChanged;

        _sideBySide.Click += (_, _) => SetLayout(0);
        _afterOnly.Click += (_, _) => SetLayout(1);
        _beforeOnly.Click += (_, _) => SetLayout(2);
        _onlyChanged.IsCheckedChanged += (_, _) =>
        {
            _before.View.OnlyChangedRows = _onlyChanged.IsChecked == true;
            _after.View.OnlyChangedRows = _onlyChanged.IsChecked == true;
        };

        var root = new Grid();
        root.Children.Add(new ParticleField { Density = 0.55, Intensity = 0.75 });

        var layout = new DockPanel { Margin = new Thickness(18) };
        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);

        var footer = BuildFooter();
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);

        _tables.Margin = new Thickness(0, 14);
        layout.Children.Add(_tables);
        root.Children.Add(layout);
        Content = root;

        KeyDown += OnKeyDown;
        Opened += (_, _) =>
        {
            ShowSheet(_sheetIndex);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _after.View.FitWidth(), Avalonia.Threading.DispatcherPriority.Background);
        };
        Closed += (_, _) => _selection.Changed -= OnSelectionChanged;
    }

    /// <summary>Обновить данные после повторного анализа (выделение или настройки изменились).</summary>
    public void UpdatePreviews(IReadOnlyList<SheetPreview> previews)
    {
        var zoom = _after.View.Zoom;
        var offset = _after.View.Offset;
        _previews = previews;
        BuildTabs();
        if (_sheetIndex >= previews.Count)
        {
            _sheetIndex = 0;
        }

        ApplySheet();
        _after.View.SetView(zoom, offset);
    }

    public int SheetIndex => _sheetIndex;

    private Control BuildHeader()
    {
        var title = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock { Text = "Предпросмотр «до и после»", Classes = { "h2" } });
        title.Children.Add(_fileText);

        var segments = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        segments.Children.Add(_sideBySide);
        segments.Children.Add(_afterOnly);
        segments.Children.Add(_beforeOnly);

        var zoomOut = new Button { Content = "−", Classes = { "ghost", "icon" } };
        zoomOut.Click += (_, _) => _after.View.ZoomBy(1 / 1.2);
        var zoomIn = new Button { Content = "+", Classes = { "ghost", "icon" } };
        zoomIn.Click += (_, _) => _after.View.ZoomBy(1.2);
        var fitAll = new Button { Content = "Вписать всё", Classes = { "ghost" } };
        fitAll.Click += (_, _) => _after.View.FitAll();
        var fitWidth = new Button { Content = "По ширине", Classes = { "ghost" } };
        fitWidth.Click += (_, _) => _after.View.FitWidth();
        var actual = new Button { Content = "100%", Classes = { "ghost" } };
        actual.Click += (_, _) => _after.View.SetView(1, _after.View.Offset);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        tools.Children.Add(zoomOut);
        tools.Children.Add(_zoomText);
        tools.Children.Add(zoomIn);
        tools.Children.Add(actual);
        tools.Children.Add(fitWidth);
        tools.Children.Add(fitAll);

        if (_refresh is not null)
        {
            var refresh = new Button { Content = "Обновить", Classes = { "ghost" } };
            refresh.Click += async (_, _) => await _refresh();
            tools.Children.Add(refresh);
        }

        var fullscreen = new Button { Content = "⛶  F11", Classes = { "ghost" } };
        ToolTip.SetTip(fullscreen, "Во весь экран (F11)");
        fullscreen.Click += (_, _) => ToggleFullScreen();
        tools.Children.Add(fullscreen);

        var close = new Button { Content = "Закрыть", Classes = { "accent" } };
        close.Click += (_, _) => Close();
        tools.Children.Add(close);

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        top.Children.Add(title);
        Grid.SetColumn(segments, 1);
        segments.HorizontalAlignment = HorizontalAlignment.Center;
        top.Children.Add(segments);
        Grid.SetColumn(tools, 2);
        top.Children.Add(tools);

        var tabsScroll = new ScrollViewer
        {
            Content = _tabs,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        var second = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 12, 0, 0) };
        second.Children.Add(tabsScroll);
        Grid.SetColumn(_onlyChanged, 1);
        second.Children.Add(_onlyChanged);

        var stack = new StackPanel();
        stack.Children.Add(top);
        stack.Children.Add(second);

        BuildTabs();
        return new GlassBorder { Child = stack, Padding = new Thickness(18, 14), AppearOrder = 0 };
    }

    private Control BuildFooter()
    {
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Center };
        legend.Children.Add(Legend("#F5C24B", "будет заменено"));
        legend.Children.Add(Legend("#5B8CFF", "выбрано вручную"));
        legend.Children.Add(new TextBlock
        {
            Text = "Клик — выбрать · Shift — диапазон · Ctrl — добавить · протянуть мышью · Ctrl+колесо — масштаб · средняя кнопка — двигать",
            Classes = { "muted" },
            VerticalAlignment = VerticalAlignment.Center
        });

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        grid.Children.Add(_hoverText);
        Grid.SetColumn(_statsText, 1);
        grid.Children.Add(_statsText);
        Grid.SetRow(legend, 1);
        Grid.SetColumnSpan(legend, 2);
        legend.Margin = new Thickness(0, 8, 0, 0);
        grid.Children.Add(legend);

        return new GlassBorder { Child = grid, Padding = new Thickness(18, 12), AppearOrder = 4 };
    }

    private static Control Legend(string color, string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Color.Parse(color), 0.55),
            BorderBrush = new SolidColorBrush(Color.Parse(color)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center
        });
        panel.Children.Add(new TextBlock { Text = text, Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private static GlassBorder Panel(string title, string color, SheetGridHost host, int order)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var caption = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(2, 0, 0, 10) };
        caption.Children.Add(new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Color.Parse(color)),
            VerticalAlignment = VerticalAlignment.Center
        });
        caption.Children.Add(new TextBlock { Text = title, Classes = { "cardTitle" } });
        grid.Children.Add(caption);
        Grid.SetRow(host, 1);
        grid.Children.Add(host);
        return new GlassBorder { Child = grid, Padding = new Thickness(14), AppearOrder = order };
    }

    private void BuildTabs()
    {
        _tabs.Children.Clear();
        for (var i = 0; i < _previews.Count; i++)
        {
            var index = i;
            var preview = _previews[i];
            var changed = preview.Cells.Count(cell => cell.Changed);
            var tab = new ToggleButton
            {
                Content = changed > 0 ? $"{preview.Name}  ·  {changed:N0}" : preview.Name,
                Classes = { "segment" },
                IsChecked = i == _sheetIndex
            };
            tab.Click += (_, _) => ShowSheet(index);
            _tabs.Children.Add(tab);
        }
    }

    private void ShowSheet(int index)
    {
        if (_previews.Count == 0)
        {
            return;
        }

        _sheetIndex = Math.Clamp(index, 0, _previews.Count - 1);
        for (var i = 0; i < _tabs.Children.Count; i++)
        {
            if (_tabs.Children[i] is ToggleButton tab)
            {
                tab.IsChecked = i == _sheetIndex;
            }
        }

        ApplySheet();
        _after.View.SetView(_after.View.Zoom, default);
    }

    private void ApplySheet()
    {
        var preview = _previews.Count > 0 ? _previews[_sheetIndex] : null;
        _before.View.Sheet = preview;
        _after.View.Sheet = preview;
        UpdateStats();
    }

    private void UpdateStats()
    {
        var preview = _previews.Count > 0 ? _previews[Math.Min(_sheetIndex, _previews.Count - 1)] : null;
        if (preview is null)
        {
            _statsText.Text = string.Empty;
            return;
        }

        var changed = preview.Cells.Count(cell => cell.Changed);
        var selected = _selection.CountOnSheet(preview.Name);
        _statsText.Text =
            $"Строк: {_after.View.RowCount:N0} · столбцов: {_after.View.ColumnCount:N0} · заполнено: {preview.Cells.Count:N0} · изменится: {changed:N0} · выбрано: {selected:N0}";
        _zoomText.Text = $"{_after.View.Zoom:P0}";
    }

    private void SetLayout(int mode)
    {
        _sideBySide.IsChecked = mode == 0;
        _afterOnly.IsChecked = mode == 1;
        _beforeOnly.IsChecked = mode == 2;

        _tables.ColumnDefinitions = mode == 0
            ? new ColumnDefinitions("*,14,*")
            : mode == 1
                ? new ColumnDefinitions("0,0,*")
                : new ColumnDefinitions("*,0,0");
        _beforePanel.IsVisible = mode != 1;
        _afterPanel.IsVisible = mode != 2;
    }

    private void Sync(SheetGridView source, SheetGridView target)
    {
        _zoomText.Text = $"{source.Zoom:P0}";
        if (_syncing)
        {
            return;
        }

        _syncing = true;
        try
        {
            target.SetView(source.Zoom, source.Offset);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ShowHover(PreviewCell? cell)
    {
        if (cell is null)
        {
            _hoverText.Text = "Наведите на ячейку, чтобы увидеть значение до и после.";
            return;
        }

        if (cell.Before.Length == 0 && cell.After.Length == 0)
        {
            _hoverText.Text = $"{cell.Address} · пусто";
            return;
        }

        _hoverText.Text = cell.Changed
            ? $"{cell.Address} · было: «{Short(cell.Before)}»  →  станет: «{Short(cell.After)}»"
            : $"{cell.Address} · без изменений: «{Short(cell.Before)}»";
    }

    private static string Short(string text)
    {
        var single = text.Replace("\r", " ").Replace('\n', ' ');
        return single.Length <= 160 ? single : single[..160] + "…";
    }

    private void OnSelectionChanged(object? sender, EventArgs e) => UpdateStats();

    private void ToggleFullScreen() =>
        WindowState = WindowState == WindowState.FullScreen ? WindowState.Maximized : WindowState.FullScreen;

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            ToggleFullScreen();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && WindowState == WindowState.FullScreen)
        {
            WindowState = WindowState.Maximized;
            e.Handled = true;
        }
        else if (e.Key == Key.D0 && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            _after.View.FitAll();
            e.Handled = true;
        }
        else if (e.Key == Key.W && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            Close();
            e.Handled = true;
        }
    }
}
