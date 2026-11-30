using AnonymizerPortable.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace AnonymizerPortable.Desktop;

/// <summary>Диалог первого запуска: спрашивает имя пользователя (RU/EN).</summary>
public sealed class NameWindow : Window
{
    private readonly TextBox _input;
    private readonly TextBlock _error;

    public NameWindow(string? currentName)
    {
        Title = "Как вас зовут?";
        Width = 430;
        Height = 270;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#0B1120"));

        _input = new TextBox
        {
            Text = currentName ?? string.Empty,
            Watermark = "Например, Никита / Nikita",
            FontSize = 16,
            Margin = new Thickness(0, 14, 0, 0)
        };

        _error = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.Parse("#FF7B7B")),
            FontSize = 12,
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        };

        var accept = new Button
        {
            Content = "Продолжить",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 18, 0, 0),
            Padding = new Thickness(16, 10),
            Background = new SolidColorBrush(Color.Parse("#4F7CFF")),
            Foreground = Brushes.White,
            CornerRadius = new CornerRadius(10)
        };
        accept.Click += (_, _) => Accept();

        var content = new StackPanel { Margin = new Thickness(26), Spacing = 6 };
        content.Children.Add(new TextBlock
        {
            Text = "Добро пожаловать!",
            FontSize = 22,
            FontWeight = FontWeight.Bold,
            Foreground = Brushes.White
        });
        content.Children.Add(new TextBlock
        {
            Text = "Как вас зовут?",
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.Parse("#93A0B8")),
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(_input);
        content.Children.Add(_error);
        content.Children.Add(accept);
        Content = content;

        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Accept();
            }
        };
        Opened += (_, _) => _input.Focus();
    }

    public static Task<string?> AskAsync(Window owner, string? currentName) =>
        new NameWindow(currentName).ShowDialog<string?>(owner);

    private void Accept()
    {
        var name = UserProfileStore.NormalizeName(_input.Text);
        if (name.Length < 2 || name.Length > 60)
        {
            ShowError("Введите имя (от 2 до 60 символов).");
            return;
        }

        if (!name.Any(char.IsLetter))
        {
            ShowError("Имя должно содержать буквы.");
            return;
        }

        Close(name);
    }

    private void ShowError(string message)
    {
        _error.Text = message;
        _error.IsVisible = true;
    }
}
