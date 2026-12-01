using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;

namespace AnonymizerPortable.Desktop;

/// <summary>
/// Палитра и общие кисти интерфейса. Тёмная «ночная» гамма: глубокий индиго-синий фон,
/// мягкие циан/фиолетовые акценты. Яркость умеренная — интерфейс не должен утомлять глаза.
/// </summary>
public static class UiTheme
{
    public static readonly Color Cyan = Color.Parse("#6FD3FF");
    public static readonly Color Blue = Color.Parse("#7C9CFF");
    public static readonly Color Violet = Color.Parse("#A78BFA");
    public static readonly Color Teal = Color.Parse("#5EEAD4");
    public static readonly Color Pink = Color.Parse("#F0ABFC");

    public static readonly Color Changed = Color.Parse("#F5C24B");
    public static readonly Color Selected = Color.Parse("#5B8CFF");

    public static IBrush WindowBackground { get; } = new ImmutableLinearGradientBrush(
        new[]
        {
            new ImmutableGradientStop(0, Color.Parse("#060914")),
            new ImmutableGradientStop(0.45, Color.Parse("#0A1026")),
            new ImmutableGradientStop(1, Color.Parse("#110B26"))
        },
        1,
        null,
        null,
        GradientSpreadMethod.Pad,
        new RelativePoint(0, 0, RelativeUnit.Relative),
        new RelativePoint(1, 1, RelativeUnit.Relative));

    public static IBrush Text { get; } = new ImmutableSolidColorBrush(Color.Parse("#E9EEFB"));

    public static IBrush Muted { get; } = new ImmutableSolidColorBrush(Color.Parse("#8E9AB3"));

    public static IBrush AccentGradient { get; } = new ImmutableLinearGradientBrush(
        new[]
        {
            new ImmutableGradientStop(0, Color.Parse("#4F8CFF")),
            new ImmutableGradientStop(0.55, Color.Parse("#7A6BFF")),
            new ImmutableGradientStop(1, Color.Parse("#B26BFF"))
        },
        1,
        null,
        null,
        GradientSpreadMethod.Pad,
        new RelativePoint(0, 0, RelativeUnit.Relative),
        new RelativePoint(1, 1, RelativeUnit.Relative));

    public static Color WithAlpha(Color color, double alpha) =>
        Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), color.R, color.G, color.B);

    public static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(
            (byte)(a.A + (b.A - a.A) * t),
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));
    }
}

/// <summary>
/// Общие «часы» анимаций интерфейса (~40 кадров/с). Подписчики получают время в секундах.
/// Таймер работает, только пока есть подписчики.
/// </summary>
public static class AnimationClock
{
    private static readonly DispatcherTimer Timer = new(DispatcherPriority.Render)
    {
        Interval = TimeSpan.FromMilliseconds(25)
    };

    private static readonly System.Diagnostics.Stopwatch Watch = System.Diagnostics.Stopwatch.StartNew();
    private static event Action<double>? TickHandlers;
    private static int _subscribers;

    static AnimationClock()
    {
        Timer.Tick += (_, _) => TickHandlers?.Invoke(Now);
    }

    public static double Now => Watch.Elapsed.TotalSeconds;

    public static void Subscribe(Action<double> handler)
    {
        TickHandlers += handler;
        if (++_subscribers == 1)
        {
            Timer.Start();
        }
    }

    public static void Unsubscribe(Action<double> handler)
    {
        TickHandlers -= handler;
        if (--_subscribers <= 0)
        {
            _subscribers = 0;
            Timer.Stop();
        }
    }
}
