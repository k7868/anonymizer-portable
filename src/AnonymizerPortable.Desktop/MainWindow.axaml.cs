using System.Collections.ObjectModel;
using System.Globalization;
using AnonymizerPortable.Core;
using AnonymizerPortable.Documents;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace AnonymizerPortable.Desktop;

public partial class MainWindow : Window
{
    private static readonly FilePickerFileType SupportedFiles = new("Все поддерживаемые")
    {
        Patterns = new[]
        {
            "*.txt", "*.md", "*.csv", "*.tsv", "*.json", "*.xml", "*.html", "*.htm", "*.log",
            "*.docx", "*.xlsx", "*.xlsm", "*.xls", "*.xlsb", "*.ods", "*.pdf"
        }
    };

    private static readonly IBrush ChangedBackground = new SolidColorBrush(Color.Parse("#3B2F10"));
    private static readonly IBrush ChangedBorder = new SolidColorBrush(Color.Parse("#7A5C14"));
    private static readonly IBrush SelectedBackground = new SolidColorBrush(Color.Parse("#14294A"));
    private static readonly IBrush SelectedBorder = new SolidColorBrush(Color.Parse("#3F6FE0"));
    private static readonly IBrush HeaderBackground = new SolidColorBrush(Color.Parse("#131E33"));
    private static readonly IBrush CellBorder = new SolidColorBrush(Color.Parse("#1B2740"));
    private static readonly IBrush MutedForeground = new SolidColorBrush(Color.Parse("#8A96AD"));

    private static readonly CultureInfo RussianCulture = new("ru-RU");

    private readonly DocumentService _service = new();
    private readonly ObservableCollection<string> _entityLines = new();
    private readonly ObservableCollection<string> _journalLines = new();
    private readonly UpdateSettings _updateSettings = UpdateSettings.Load();
    private IReadOnlyList<SheetPreview> _previews = Array.Empty<SheetPreview>();
    private HashSet<string> _keepKeys = new();
    private readonly HashSet<string> _selectedCells = new(StringComparer.OrdinalIgnoreCase);
    private (string Sheet, string Column, int Row)? _anchorCell;
    private string? _currentPath;
    private UpdateManifest? _pendingUpdate;
    private bool _updating;
    private UserProfile _profile = new();
    private DispatcherTimer? _clockTimer;
    private DateTime _calendarMonth;

    public MainWindow()
    {
        InitializeComponent();
        EntitiesList.ItemsSource = _entityLines;
        JournalList.ItemsSource = _journalLines;

        try
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://AnonymizerPortable/Assets/app.ico")));
        }
        catch
        {
            // Иконка окна не критична для работы приложения.
        }

        OpenButton.Click += async (_, _) => await OpenAsync();
        DetectButton.Click += async (_, _) => await AnalyzeAsync(true);
        AnonymizeButton.Click += async (_, _) => await AnonymizeAsync();
        RestoreButton.Click += async (_, _) => await RestoreAsync();
        RefreshPreviewButton.Click += async (_, _) => await AnalyzeAsync(false);
        ClearSelectionButton.Click += (_, _) => ClearSelection();
        EditNameButton.Click += async (_, _) => await EditNameAsync();
        UpdateButton.Click += async (_, _) => await UpdateButtonAsync();
        SheetBox.SelectionChanged += (_, _) =>
        {
            RenderPreview();
            UpdateSelectionText();
        };
        Opened += async (_, _) => await OnOpenedAsync();
        PointerMoved += (_, e) => Particles.SetPointer(e.GetPosition(Particles));
        PointerExited += (_, _) => Particles.SetPointer(null);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                ClearSelection();
            }
        };

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();
        UpdateClock();
        BuildCalendar(DateTime.Today);

        VersionText.Text = $"v{UpdateService.CurrentVersion} · .NET 8 · Avalonia";
        AutoUpdateCheck.IsChecked = _updateSettings.AutoCheck;
        AutoUpdateCheck.IsCheckedChanged += (_, _) =>
        {
            _updateSettings.AutoCheck = AutoUpdateCheck.IsChecked == true;
            _updateSettings.Save();
        };

        if (string.IsNullOrWhiteSpace(_updateSettings.ManifestUrl))
        {
            UpdateButton.IsVisible = false;
            AutoUpdateCheck.IsVisible = false;
        }

        DetectButton.IsEnabled = false;
        AnonymizeButton.IsEnabled = false;
        UpdateRulesText();
    }

    private async Task OnOpenedAsync()
    {
        UpdateClock();
        BuildCalendar(DateTime.Today);
        await InitializeProfileAsync();
        await AutoCheckUpdatesAsync();
    }

    private async Task InitializeProfileAsync()
    {
        _profile = UserProfileStore.Load();
        if (string.IsNullOrWhiteSpace(_profile.Name))
        {
            var name = await NameWindow.AskAsync(this, null);
            if (!string.IsNullOrWhiteSpace(name))
            {
                _profile = new UserProfile { Name = name };
                UserProfileStore.Save(_profile);
            }
        }

        UpdateGreeting();
    }

    private async Task EditNameAsync()
    {
        var name = await NameWindow.AskAsync(this, _profile.Name);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        _profile.Name = name;
        if (_profile.CreatedUtc == default)
        {
            _profile.CreatedUtc = DateTime.UtcNow;
        }

        UserProfileStore.Save(_profile);
        UpdateGreeting();
    }

    private void UpdateGreeting()
    {
        if (GreetingText is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_profile.Name))
        {
            GreetingText.Text = string.Empty;
            return;
        }

        var hour = DateTime.Now.Hour;
        var greeting = hour switch
        {
            >= 5 and < 12 => "Доброе утро",
            >= 12 and < 18 => "Добрый день",
            >= 18 and < 23 => "Добрый вечер",
            _ => "Доброй ночи"
        };

        GreetingText.Text = $"{greeting}, {_profile.Name}";
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        if (ClockText is not null)
        {
            ClockText.Text = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }

        if (DateText is not null)
        {
            DateText.Text = now.ToString("dddd, d MMMM yyyy", RussianCulture);
        }

        if (_calendarMonth.Year != now.Year || _calendarMonth.Month != now.Month)
        {
            BuildCalendar(now);
        }

        UpdateGreeting();
    }

    private void BuildCalendar(DateTime month)
    {
        if (CalendarGrid is null)
        {
            return;
        }

        _calendarMonth = new DateTime(month.Year, month.Month, 1);
        if (CalendarTitle is not null)
        {
            CalendarTitle.Text = _calendarMonth.ToString("MMMM yyyy", RussianCulture);
        }

        CalendarGrid.Children.Clear();
        CalendarGrid.ColumnDefinitions.Clear();
        CalendarGrid.RowDefinitions.Clear();
        for (var i = 0; i < 7; i++)
        {
            CalendarGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        }

        CalendarGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        CalendarGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        var headers = new[] { "Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс" };
        for (var i = 0; i < headers.Length; i++)
        {
            AddCalendarCell(headers[i], 0, i, isHeader: true, isToday: false);
        }

        // Понедельник — первый день недели.
        var offset = ((int)_calendarMonth.DayOfWeek + 6) % 7;
        var days = DateTime.DaysInMonth(_calendarMonth.Year, _calendarMonth.Month);
        var row = 1;
        var column = offset;
        var today = DateTime.Today;

        for (var day = 1; day <= days; day++)
        {
            if (column == 7)
            {
                column = 0;
                row++;
                CalendarGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            }

            var date = new DateTime(_calendarMonth.Year, _calendarMonth.Month, day);
            AddCalendarCell(day.ToString(CultureInfo.InvariantCulture), row, column,
                isHeader: false, isToday: date == today);
            column++;
        }
    }

    private void AddCalendarCell(string text, int row, int column, bool isHeader, bool isToday)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = isHeader
                ? new SolidColorBrush(Color.Parse("#5C6A84"))
                : isToday ? Brushes.White : new SolidColorBrush(Color.Parse("#B9C4D8"))
        };

        Control cell = label;
        if (isToday)
        {
            cell = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#4F7CFF")),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(0, 2),
                Child = label
            };
        }

        cell.Margin = new Thickness(1);
        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, column);
        CalendarGrid.Children.Add(cell);
    }

    private async Task AutoCheckUpdatesAsync()
    {
        if (string.IsNullOrWhiteSpace(_updateSettings.ManifestUrl) || !_updateSettings.AutoCheck)
        {
            return;
        }

        if (_updateSettings.LastCheckUtc is { } last && DateTime.UtcNow - last < TimeSpan.FromHours(12))
        {
            return;
        }

        await CheckForUpdatesAsync(silent: true);
    }

    private async Task CheckForUpdatesAsync(bool silent)
    {
        if (_updating)
        {
            return;
        }

        try
        {
            if (!silent)
            {
                StatusText.Text = "Проверка обновлений…";
            }

            var result = await UpdateService.CheckAsync(_updateSettings.ManifestUrl!);
            _updateSettings.LastCheckUtc = DateTime.UtcNow;
            _updateSettings.Save();

            if (!result.Available)
            {
                _pendingUpdate = null;
                UpdateButton.Content = "Проверить обновления";
                if (!silent)
                {
                    StatusText.Text = result.Message;
                }

                return;
            }

            _pendingUpdate = result.Manifest;
            UpdateButton.Content = $"Обновить до {result.Manifest!.Version}";
            UpdateJournal($"Доступно обновление {result.Manifest.Version}");

            if (!silent)
            {
                await OfferUpdateAsync(result.Manifest);
            }
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                StatusText.Text = "Ошибка проверки обновлений: " + ex.Message;
            }
        }
    }

    private async Task UpdateButtonAsync()
    {
        if (_pendingUpdate is not null)
        {
            await OfferUpdateAsync(_pendingUpdate);
            return;
        }

        await CheckForUpdatesAsync(silent: false);
        if (_pendingUpdate is not null)
        {
            await OfferUpdateAsync(_pendingUpdate);
        }
    }

    private async Task OfferUpdateAsync(UpdateManifest manifest)
    {
        if (_updating)
        {
            return;
        }

        var dialog = new UpdateWindow(UpdateService.CurrentVersion, manifest);
        var confirmed = await dialog.ShowDialog<bool>(this);
        if (!confirmed)
        {
            return;
        }

        await InstallUpdateAsync(manifest);
    }

    private async Task InstallUpdateAsync(UpdateManifest manifest)
    {
        _updating = true;
        UpdateButton.IsEnabled = false;

        try
        {
            StatusText.Text = $"Загрузка обновления {manifest.Version}…";
            Progress.Value = 0;

            var progress = new Progress<double>(value =>
            {
                Progress.Value = Math.Clamp(value * 100, 0, 100);
                StatusText.Text = $"Загрузка обновления {manifest.Version}: {value:P0}";
            });

            var downloaded = await UpdateService.DownloadAsync(manifest, progress);
            Progress.Value = 100;
            StatusText.Text = "Обновление проверено. Приложение закроется и запустится заново.";
            UpdateJournal($"Установка обновления {manifest.Version}");

            await Task.Delay(600);
            UpdateService.ApplyUpdate(downloaded, UpdateService.ExecutablePath, Environment.ProcessId);
            Close();
        }
        catch (Exception ex)
        {
            _updating = false;
            UpdateButton.IsEnabled = true;
            Progress.Value = 0;
            StatusText.Text = "Не удалось установить обновление: " + ex.Message;
        }
    }

    private AnonymizationSettings BuildSettings()
    {
        var types = new HashSet<EntityType>();

        void Include(bool? selected, params EntityType[] values)
        {
            if (selected != true)
            {
                return;
            }

            foreach (var value in values)
            {
                types.Add(value);
            }
        }

        Include(PersonCheck.IsChecked, EntityType.Person);
        Include(PhoneCheck.IsChecked, EntityType.Phone);
        Include(EmailCheck.IsChecked, EntityType.Email);
        Include(AddressCheck.IsChecked, EntityType.Address);
        Include(PassportCheck.IsChecked, EntityType.Passport);
        Include(InnCheck.IsChecked, EntityType.Inn);
        Include(OrganizationCheck.IsChecked, EntityType.Organization);
        Include(BankCheck.IsChecked,
            EntityType.BankCard, EntityType.BankAccount, EntityType.Bik, EntityType.Iban, EntityType.Snils);
        Include(DatesCheckBox.IsChecked, EntityType.Date);

        return new AnonymizationSettings
        {
            Mode = ModeBox.SelectedIndex switch
            {
                1 => AnonymizationMode.Mask,
                2 => AnonymizationMode.Hash,
                3 => AnonymizationMode.Redact,
                _ => AnonymizationMode.Pseudonym
            },
            AskOnDoubt = ReviewBox.SelectedIndex == 1,
            DoubtThreshold = 0.6,
            EnabledTypes = types,
            KeepKeys = new HashSet<string>(_keepKeys),
            Manual = BuildManualSelection()
        };
    }

    private ManualSelection? BuildManualSelection()
    {
        var columns = ColumnsBox.Text?.Trim();
        var rows = RowsBox.Text?.Trim();
        var cells = CellsBox.Text?.Trim();
        var hasRanges = !string.IsNullOrWhiteSpace(columns)
            || !string.IsNullOrWhiteSpace(rows)
            || !string.IsNullOrWhiteSpace(cells);
        var onlySelected = ScopeBox.SelectedIndex == 1;

        if (!hasRanges && _selectedCells.Count == 0 && !onlySelected)
        {
            return null;
        }

        var manual = new ManualSelection
        {
            OnlySelected = onlySelected,
            Force = true,
            ExplicitCells = new HashSet<string>(_selectedCells, StringComparer.OrdinalIgnoreCase)
        };

        if (hasRanges)
        {
            manual.Ranges.Add(new ManualRange
            {
                Columns = string.IsNullOrWhiteSpace(columns) ? null : columns,
                Rows = string.IsNullOrWhiteSpace(rows) ? null : rows,
                Cells = string.IsNullOrWhiteSpace(cells) ? null : cells
            });
        }

        return manual;
    }

    private async Task OpenAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Выберите документ",
            AllowMultiple = false,
            FileTypeFilter = new[] { SupportedFiles }
        });

        if (files.Count == 0)
        {
            return;
        }

        _currentPath = files[0].Path.LocalPath;
        _keepKeys.Clear();
        _selectedCells.Clear();
        _anchorCell = null;
        _previews = Array.Empty<SheetPreview>();
        SheetBox.ItemsSource = null;
        PreviewGrid.Children.Clear();
        UpdateSelectionText();

        FileNameText.Text = Path.GetFileName(_currentPath);
        StatusText.Text = _currentPath;
        Progress.Value = 0;
        EntitiesCountText.Text = "0";
        ReplacementsCountText.Text = "0";
        _entityLines.Clear();
        UpdateJournal($"Открыт: {Path.GetFileName(_currentPath)}");

        DetectButton.IsEnabled = true;
        AnonymizeButton.IsEnabled = true;

        await AnalyzeAsync(true);
    }

    private async Task AnalyzeAsync(bool allowReview)
    {
        if (_currentPath is null)
        {
            return;
        }

        var path = _currentPath;
        var settings = BuildSettings();

        if (settings.EnabledTypes.Count == 0)
        {
            StatusText.Text = "Выберите хотя бы одну категорию для обезличивания.";
            return;
        }

        try
        {
            StatusText.Text = "Анализ документа…";
            Progress.Value = 20;

            var entities = await Task.Run(() => _service.Detect(path, settings));
            var previews = await Task.Run(() => _service.Preview(path, settings));

            _entityLines.Clear();
            foreach (var entity in entities.Take(2000))
            {
                _entityLines.Add($"{EntityTypeNames.Of(entity.Type),-10} {entity.Confidence,4:P0}  {entity.Value}");
            }

            _previews = previews;
            SheetBox.ItemsSource = previews.Select(preview => preview.Name).ToList();
            SheetBox.SelectedIndex = previews.Count > 0 ? 0 : -1;
            RenderPreview();

            EntitiesCountText.Text = entities.Count.ToString("N0");
            ReplacementsCountText.Text = "0";
            Progress.Value = 45;
            StatusText.Text = $"Файл: {path} | найдено сущностей: {entities.Count:N0}";

            if (allowReview && await ReviewIfNeededAsync(entities))
            {
                await AnalyzeAsync(false);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "Ошибка анализа: " + ex.Message;
            Progress.Value = 0;
        }
    }

    private async Task<bool> ReviewIfNeededAsync(IReadOnlyList<EntityRecord> entities)
    {
        var settings = BuildSettings();
        if (!settings.AskOnDoubt)
        {
            return false;
        }

        var doubtful = entities
            .Where(entity => entity.Confidence < settings.DoubtThreshold)
            .GroupBy(KeyOfRecord)
            .Select(group => group.First())
            .Take(100)
            .ToList();

        if (doubtful.Count == 0)
        {
            return false;
        }

        var dialog = new ReviewWindow(doubtful);
        var result = await dialog.ShowDialog<ReviewResult>(this);
        if (result is null)
        {
            return false;
        }

        _keepKeys = new HashSet<string>(result.KeepKeys);

        foreach (var record in doubtful)
        {
            var type = ParseType(record.Type);
            if (_keepKeys.Contains(EntityLinker.KeyOf(type, record.Value)))
            {
                _service.Rules.Keep(type, record.Value);
            }
            else
            {
                _service.Rules.Anonymize(type, record.Value);
            }
        }

        _service.Rules.Save();
        UpdateRulesText();
        return true;
    }

    private void RenderPreview()
    {
        PreviewGrid.Children.Clear();
        PreviewGrid.ColumnDefinitions.Clear();
        PreviewGrid.RowDefinitions.Clear();

        var index = SheetBox.SelectedIndex;
        if (index < 0 || index >= _previews.Count)
        {
            return;
        }

        var preview = _previews[index];
        if (preview.Notes is { Count: > 0 })
        {
            PreviewNoteText.Text = string.Join("\n", preview.Notes);
            PreviewNoteText.IsVisible = true;
        }
        else
        {
            PreviewNoteText.Text = string.Empty;
            PreviewNoteText.IsVisible = false;
        }

        if (preview.Cells.Count == 0)
        {
            return;
        }

        var columns = preview.Columns
            .Where(column => !string.IsNullOrWhiteSpace(column))
            .Take(18)
            .ToList();

        if (columns.Count == 0)
        {
            columns = preview.Cells
                .Select(cell => cell.Column)
                .Where(column => !string.IsNullOrWhiteSpace(column))
                .Distinct(StringComparer.Ordinal)
                .Take(18)
                .ToList();
        }

        var rows = preview.Cells
            .Select(cell => cell.Row)
            .Distinct()
            .OrderBy(row => row)
            .Take(80)
            .ToList();

        var lookup = preview.Cells
            .GroupBy(cell => (cell.Row, cell.Column))
            .ToDictionary(group => group.Key, group => group.First());

        PreviewGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        foreach (var _ in columns)
        {
            PreviewGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(160)));
        }

        var sheetName = preview.Name;

        PreviewGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        AddPreviewCell(0, 0, "Строка", isHeader: true, isChanged: false);
        for (var i = 0; i < columns.Count; i++)
        {
            AddPreviewCell(0, i + 1, columns[i], isHeader: true, isChanged: false);
        }

        var gridRow = 1;
        foreach (var row in rows)
        {
            PreviewGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            AddPreviewCell(gridRow, 0, row.ToString(), isHeader: true, isChanged: false);

            for (var i = 0; i < columns.Count; i++)
            {
                lookup.TryGetValue((row, columns[i]), out var cell);
                var after = cell?.After ?? string.Empty;
                var before = cell?.Before ?? string.Empty;
                var changed = cell?.Changed ?? false;

                var text = after;
                if (changed && !string.IsNullOrEmpty(before) && !string.Equals(before, after, StringComparison.Ordinal))
                {
                    text = $"{Trim(after)}\nбыло: {Trim(before)}";
                }

                var address = columns[i] + row;
                var selected = _selectedCells.Contains(ManualSelection.CellKey(sheetName, address));
                AddPreviewCell(gridRow, i + 1, text, isHeader: false, isChanged: changed,
                    sheetName: sheetName, address: address, isSelected: selected);
            }

            gridRow++;
        }

        var totalRows = preview.Cells.Select(cell => cell.Row).Distinct().Count();
        if (totalRows > rows.Count)
        {
            PreviewGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            AddPreviewCell(gridRow, 0, "…", isHeader: false, isChanged: false);
            AddPreviewCell(gridRow, 1, $"показаны первые {rows.Count} из {totalRows} строк", isHeader: false, isChanged: false);
        }
    }

    private void AddPreviewCell(
        int row,
        int column,
        string text,
        bool isHeader,
        bool isChanged,
        string? sheetName = null,
        string? address = null,
        bool isSelected = false)
    {
        var textBlock = new TextBlock
        {
            Text = Trim(text),
            FontSize = 12,
            Foreground = isHeader ? Brushes.White : new SolidColorBrush(Color.Parse("#E6EDFA")),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 230
        };

        if (!isHeader && !isChanged)
        {
            textBlock.Foreground = MutedForeground;
        }

        var border = new Border
        {
            Child = textBlock,
            Padding = new Thickness(6, 4),
            BorderBrush = CellBorder,
            BorderThickness = new Thickness(1),
            Background = isHeader
                ? HeaderBackground
                : isSelected ? SelectedBackground : isChanged ? ChangedBackground : Brushes.Transparent
        };

        if (isSelected)
        {
            border.BorderBrush = SelectedBorder;
            border.BorderThickness = new Thickness(2);
        }
        else if (isChanged)
        {
            border.BorderBrush = ChangedBorder;
        }

        if (isHeader)
        {
            textBlock.FontWeight = FontWeight.SemiBold;
        }

        if (!isHeader && sheetName is not null && address is not null)
        {
            var cellSheet = sheetName;
            var cellAddress = address;
            border.Cursor = new Cursor(StandardCursorType.Hand);
            border.PointerPressed += (_, e) => OnCellPointerPressed(e, cellSheet, cellAddress);
        }

        Grid.SetRow(border, row);
        Grid.SetColumn(border, column);
        PreviewGrid.Children.Add(border);
    }

    private void OnCellPointerPressed(PointerPressedEventArgs e, string sheetName, string address)
    {
        var key = ManualSelection.CellKey(sheetName, address);
        var column = new string(address.Where(char.IsLetter).ToArray());
        var rowText = new string(address.Where(char.IsDigit).ToArray());
        if (column.Length == 0 || !int.TryParse(rowText, out var row))
        {
            return;
        }

        var modifiers = e.KeyModifiers;
        if (modifiers.HasFlag(KeyModifiers.Shift)
            && _anchorCell is { } anchor
            && string.Equals(anchor.Sheet, sheetName, StringComparison.OrdinalIgnoreCase))
        {
            var fromColumn = ColumnIndex(anchor.Column);
            var toColumn = ColumnIndex(column);
            if (fromColumn > 0 && toColumn > 0)
            {
                var minColumn = Math.Min(fromColumn, toColumn);
                var maxColumn = Math.Max(fromColumn, toColumn);
                var minRow = Math.Min(anchor.Row, row);
                var maxRow = Math.Max(anchor.Row, row);
                for (var c = minColumn; c <= maxColumn; c++)
                {
                    var name = ColumnName(c);
                    for (var r = minRow; r <= maxRow; r++)
                    {
                        _selectedCells.Add(ManualSelection.CellKey(sheetName, name + r));
                    }
                }
            }
        }
        else if (modifiers.HasFlag(KeyModifiers.Control))
        {
            if (!_selectedCells.Remove(key))
            {
                _selectedCells.Add(key);
            }

            _anchorCell = (sheetName, column, row);
        }
        else
        {
            // Обычный клик меняет выделение только текущего листа.
            var sheetKeys = _selectedCells
                .Where(item => item.StartsWith(sheetName + "|", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (sheetKeys.Count == 1 && sheetKeys[0].Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                _selectedCells.Remove(key);
            }
            else
            {
                foreach (var item in sheetKeys)
                {
                    _selectedCells.Remove(item);
                }

                _selectedCells.Add(key);
            }

            _anchorCell = (sheetName, column, row);
        }

        e.Handled = true;
        UpdateSelectionText();
        RenderPreview();
    }

    private void ClearSelection()
    {
        var sheetName = CurrentSheetName();
        if (!string.IsNullOrEmpty(sheetName))
        {
            var keys = _selectedCells
                .Where(item => item.StartsWith(sheetName + "|", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (keys.Count == 0)
            {
                return;
            }

            foreach (var key in keys)
            {
                _selectedCells.Remove(key);
            }
        }
        else
        {
            if (_selectedCells.Count == 0)
            {
                return;
            }

            _selectedCells.Clear();
        }

        _anchorCell = null;
        UpdateSelectionText();
        RenderPreview();
    }

    private void UpdateSelectionText()
    {
        if (SelectionText is null)
        {
            return;
        }

        var sheetName = CurrentSheetName();
        var sheetCount = string.IsNullOrEmpty(sheetName)
            ? 0
            : _selectedCells.Count(item =>
                item.StartsWith(sheetName + "|", StringComparison.OrdinalIgnoreCase));

        SelectionText.Text = _selectedCells.Count == 0
            ? "Выбрано ячеек: 0. У каждого листа своё выделение, оно сохраняется при переключении."
            : $"На этом листе выбрано: {sheetCount:N0}; всего по книге: {_selectedCells.Count:N0}.";
    }

    private string? CurrentSheetName()
    {
        var index = SheetBox.SelectedIndex;
        return index >= 0 && index < _previews.Count ? _previews[index].Name : null;
    }

    private static int ColumnIndex(string letters)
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

    private static string ColumnName(int index)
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

    private static string Trim(string text)
    {
        var normalized = text.Replace("\r", " ").Replace("\n", " ");
        return normalized.Length <= 140 ? normalized : normalized[..140] + "…";
    }

    private async Task AnonymizeAsync()
    {
        if (_currentPath is null)
        {
            StatusText.Text = "Сначала выберите файл.";
            return;
        }

        var settings = BuildSettings();
        if (settings.EnabledTypes.Count == 0)
        {
            StatusText.Text = "Выберите хотя бы одну категорию для обезличивания.";
            return;
        }

        if (ScopeBox.SelectedIndex == 1
            && _selectedCells.Count == 0
            && string.IsNullOrWhiteSpace(ColumnsBox.Text)
            && string.IsNullOrWhiteSpace(RowsBox.Text)
            && string.IsNullOrWhiteSpace(CellsBox.Text))
        {
            StatusText.Text = "Режим «только выбранные»: выберите ячейки в предпросмотре.";
            return;
        }

        var source = _currentPath;
        var extension = Path.GetExtension(source);
        var suggested = Path.GetFileNameWithoutExtension(source) + ".anonymized" + extension;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Сохранить анонимизированную копию",
            SuggestedFileName = suggested,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = new[] { SupportedFiles }
        });

        if (file is null)
        {
            return;
        }

        var output = file.Path.LocalPath;

        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = "Нельзя сохранять поверх исходного файла. Выберите другое имя.";
            return;
        }

        try
        {
            StatusText.Text = "Анонимизация…";
            Progress.Value = 70;

            var result = await Task.Run(() =>
                _service.AnonymizeFile(source, output, settings, rememberOriginal: true));

            try
            {
                DocumentService.SaveRestoreMap(result);
            }
            catch
            {
                // Карта уже сохранена в сессии; файл рядом — дополнительная страховка.
            }

            MapText.Text = result.SessionId is not null
                ? "Сессия сохранена. Верните изменённый файл — данные восстановятся автоматически."
                : "Карта замен: " + RestoreMap.PathFor(result.OutputPath);

            var project = new AnonymizationProject
            {
                SourcePath = source,
                Mapping = new Dictionary<string, string>(result.Mapping),
                Entities = result.Entities.ToList()
            };
            project.ApplySettings(settings);

            try
            {
                project.Save(result.OutputPath + ".project.json");
            }
            catch
            {
                // Словарь замен — вспомогательный файл; ошибка записи не должна ломать результат.
            }

            ReplacementsCountText.Text = result.Mapping.Count.ToString("N0");
            EntitiesCountText.Text = result.Entities.Count.ToString("N0");
            Progress.Value = 100;
            StatusText.Text = $"Готово: {result.OutputPath} | уникальных замен: {result.Mapping.Count:N0}";
            UpdateJournal($"Готово: {Path.GetFileName(result.OutputPath)}");
        }
        catch (Exception ex)
        {
            StatusText.Text = "Ошибка анонимизации: " + ex.Message;
            Progress.Value = 0;
        }
    }

    private async Task RestoreAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Выберите изменённую копию документа",
            AllowMultiple = false,
            FileTypeFilter = new[] { SupportedFiles }
        });

        if (files.Count == 0)
        {
            return;
        }

        var input = files[0].Path.LocalPath;
        var map = _service.FindRestoreMap(input, out var mapSource);

        if (map is null)
        {
            var maps = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Карта замен не найдена в сессии. Выберите *.anonmap.json",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Карта замен") { Patterns = new[] { "*.anonmap.json", "*.json" } }
                }
            });

            if (maps.Count == 0)
            {
                StatusText.Text = "Карта замен не найдена. Без неё восстановление невозможно.";
                return;
            }

            map = RestoreMap.Load(maps[0].Path.LocalPath);
            mapSource = maps[0].Path.LocalPath;
        }

        var extension = Path.GetExtension(input);
        var suggested = Path.GetFileNameWithoutExtension(input) + ".restored" + extension;

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Сохранить восстановленную копию",
            SuggestedFileName = suggested,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = new[] { SupportedFiles }
        });

        if (file is null)
        {
            return;
        }

        var output = file.Path.LocalPath;
        if (string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
        {
            StatusText.Text = "Нельзя сохранять поверх изменённого файла. Выберите другое имя.";
            return;
        }

        try
        {
            StatusText.Text = "Восстановление исходных значений…";
            Progress.Value = 60;

            var restoreMap = map!;
            await Task.Run(() => _service.RestoreFile(input, output, restoreMap));

            Progress.Value = 100;
            StatusText.Text = $"Исходные данные восстановлены: {output} | замен: {restoreMap.Replacements.Count:N0} | карта: {mapSource}";
            UpdateJournal($"Восстановлено: {Path.GetFileName(output)}");
        }
        catch (Exception ex)
        {
            StatusText.Text = "Ошибка восстановления: " + ex.Message;
            Progress.Value = 0;
        }
    }

    private void UpdateJournal(string message)
    {
        _journalLines.Insert(0, $"{DateTime.Now:HH:mm} — {message}");
        while (_journalLines.Count > 30)
        {
            _journalLines.RemoveAt(_journalLines.Count - 1);
        }
    }

    private void UpdateRulesText()
    {
        var count = _service.Rules.KeepValues.Count
            + _service.Rules.AnonymizeValues.Count
            + _service.Rules.KeepTypes.Count;

        RulesText.Text = $"Правил: {count}\nОставить: {_service.Rules.KeepValues.Count}\nОбезличить: {_service.Rules.AnonymizeValues.Count}";
    }

    private static string KeyOfRecord(EntityRecord record) =>
        EntityLinker.KeyOf(ParseType(record.Type), record.Value);

    private static EntityType ParseType(string type) =>
        Enum.TryParse<EntityType>(type, true, out var parsed) ? parsed : EntityType.Custom;
}
