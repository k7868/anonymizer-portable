using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace AnonymizerPortable.Desktop;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow
            {
                // «Открыть с помощью…» / перетаскивание файла на exe: первый существующий файл из аргументов.
                StartupFile = desktop.Args?.FirstOrDefault(File.Exists)
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
