using AnonymizerPortable.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace AnonymizerPortable.Desktop;

public sealed record ReviewResult(IReadOnlyCollection<string> KeepKeys);

/// <summary>Диалог для сомнительных совпадений: что обезличивать, а что оставить.</summary>
public sealed class ReviewWindow : Window
{
    private readonly List<(EntityRecord Record, string Key, CheckBox Box)> _items = new();

    public ReviewWindow(IReadOnlyList<EntityRecord> records)
    {
        Title = "Сомнительные совпадения";
        Width = 700;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#070B14"));

        var root = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 10
        };

        root.Children.Add(new TextBlock
        {
            Text = "Отметьте, что нужно обезличить. Снятая галочка сохранит значение и запомнит правило для следующих документов.",
            Foreground = new SolidColorBrush(Color.Parse("#8A96AD")),
            TextWrapping = TextWrapping.Wrap
        });

        var list = new StackPanel { Spacing = 6 };

        foreach (var record in records)
        {
            if (!Enum.TryParse<EntityType>(record.Type, true, out var type))
            {
                continue;
            }

            var key = EntityLinker.KeyOf(type, record.Value);
            var box = new CheckBox
            {
                Content = $"{EntityTypeNames.Of(type)}   {record.Value}   ({record.Confidence:P0})",
                IsChecked = true,
                Foreground = new SolidColorBrush(Color.Parse("#D6DEEE"))
            };

            _items.Add((record, key, box));
            list.Children.Add(box);
        }

        root.Children.Add(new ScrollViewer
        {
            Content = list,
            Height = 440,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var anonymizeAll = new Button { Content = "Обезличить всё", Padding = new Thickness(14, 9) };
        anonymizeAll.Click += (_, _) => Close(new ReviewResult(Array.Empty<string>()));

        var keepAll = new Button { Content = "Оставить всё", Padding = new Thickness(14, 9) };
        keepAll.Click += (_, _) => Close(new ReviewResult(_items.Select(item => item.Key).ToList()));

        var apply = new Button
        {
            Content = "Применить",
            Padding = new Thickness(18, 9),
            Background = new SolidColorBrush(Color.Parse("#4F7CFF")),
            Foreground = Brushes.White
        };
        apply.Click += (_, _) => Close(new ReviewResult(
            _items.Where(item => item.Box.IsChecked != true).Select(item => item.Key).ToList()));

        buttons.Children.Add(anonymizeAll);
        buttons.Children.Add(keepAll);
        buttons.Children.Add(apply);
        root.Children.Add(buttons);

        Content = root;
    }
}
