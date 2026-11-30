using AnonymizerPortable.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AnonymizerPortable.Desktop;

/// <summary>Диалог подтверждения установки обновления.</summary>
public sealed class UpdateWindow : Window
{
    public UpdateWindow(string currentVersion, UpdateManifest manifest)
    {
        Title = "Доступно обновление";
        Width = 560;
        Height = 360;
        MinWidth = 460;
        MinHeight = 300;
        Background = new SolidColorBrush(Color.Parse("#070B14"));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;

        var notes = string.IsNullOrWhiteSpace(manifest.Notes)
            ? "Описание изменений не указано."
            : manifest.Notes;

        var layout = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 12
        };

        layout.Children.Add(new TextBlock
        {
            Text = $"Доступна версия {manifest.Version}",
            FontSize = 20,
            FontWeight = FontWeight.Bold,
            Foreground = Brushes.White
        });

        layout.Children.Add(new TextBlock
        {
            Text = $"Установлена версия {currentVersion}. Приложение скачает обновление, проверит контрольную сумму, закроется и запустится заново.",
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.Parse("#C9D3E6")),
            TextWrapping = TextWrapping.Wrap
        });

        layout.Children.Add(new TextBlock
        {
            Text = "Что нового:",
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 6, 0, 0)
        });

        layout.Children.Add(new TextBox
        {
            Text = notes,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 120,
            Background = new SolidColorBrush(Color.Parse("#0A1220")),
            Foreground = new SolidColorBrush(Color.Parse("#E6EDFA")),
            BorderBrush = new SolidColorBrush(Color.Parse("#1B2740"))
        });

        if (manifest.Mandatory)
        {
            layout.Children.Add(new TextBlock
            {
                Text = "Это обязательное обновление.",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#FFB86B"))
            });
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Margin = new Thickness(0, 8, 0, 0)
        };

        var later = new Button { Content = "Позже", Padding = new Thickness(16, 9) };
        later.Click += (_, _) => Close(false);

        var install = new Button
        {
            Content = "Установить",
            Padding = new Thickness(16, 9),
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.Parse("#4F7CFF"))
        };
        install.Click += (_, _) => Close(true);

        buttons.Children.Add(later);
        buttons.Children.Add(install);
        layout.Children.Add(buttons);

        Content = new ScrollViewer { Content = layout };
    }
}
