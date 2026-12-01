using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace AnonymizerPortable.Desktop;

/// <summary>
/// Панель «жидкое стекло» в духе Apple: полупрозрачная тёмная подложка с инеем,
/// переливающийся радужный отлив, светящаяся кромка и блик, который следует за курсором.
/// При появлении панель мягко «всплывает». Всё рисуется вручную, без тяжёлых эффектов.
/// </summary>
public class GlassBorder : Decorator
{
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        AvaloniaProperty.Register<GlassBorder, CornerRadius>(nameof(CornerRadius), new CornerRadius(22));

    /// <summary>Плотность тёмной подложки (0 — прозрачное стекло, 1 — почти непрозрачное).</summary>
    public static readonly StyledProperty<double> TintProperty =
        AvaloniaProperty.Register<GlassBorder, double>(nameof(Tint), 0.62);

    /// <summary>Порядок появления: панели всплывают каскадом.</summary>
    public static readonly StyledProperty<int> AppearOrderProperty =
        AvaloniaProperty.Register<GlassBorder, int>(nameof(AppearOrder));

    /// <summary>Сила переливов и блика (0..1.5).</summary>
    public static readonly StyledProperty<double> ShineProperty =
        AvaloniaProperty.Register<GlassBorder, double>(nameof(Shine), 1.0);

    /// <summary>Отбрасывать тень (для вложенных панелей тень не нужна).</summary>
    public static readonly StyledProperty<bool> HasShadowProperty =
        AvaloniaProperty.Register<GlassBorder, bool>(nameof(HasShadow), true);

    private static readonly BoxShadows Shadow = BoxShadows.Parse("0 18 48 0 #73000000");
    private static readonly Random Seed = new();

    private readonly double _phase = Seed.NextDouble() * Math.PI * 2;
    private readonly Action<double> _tick;
    private Point? _pointer;
    private Point _smoothPointer;
    private double _hover;
    private double _time;
    private double _attachedAt = -1;
    private bool _appeared;

    static GlassBorder()
    {
        AffectsRender<GlassBorder>(CornerRadiusProperty, TintProperty, ShineProperty, HasShadowProperty);
    }

    public GlassBorder()
    {
        Padding = new Thickness(18);
        _tick = OnTick;
    }

    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public double Tint
    {
        get => GetValue(TintProperty);
        set => SetValue(TintProperty, value);
    }

    public int AppearOrder
    {
        get => GetValue(AppearOrderProperty);
        set => SetValue(AppearOrderProperty, value);
    }

    public double Shine
    {
        get => GetValue(ShineProperty);
        set => SetValue(ShineProperty, value);
    }

    public bool HasShadow
    {
        get => GetValue(HasShadowProperty);
        set => SetValue(HasShadowProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attachedAt = AnimationClock.Now;
        _appeared = false;
        Opacity = 0;
        AnimationClock.Subscribe(_tick);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        AnimationClock.Unsubscribe(_tick);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _pointer = e.GetPosition(this);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointer = null;
    }

    private void OnTick(double now)
    {
        _time = now;

        if (!_appeared)
        {
            var delay = Math.Min(AppearOrder, 12) * 0.07;
            var progress = Math.Clamp((now - _attachedAt - delay) / 0.6, 0, 1);
            var eased = 1 - Math.Pow(1 - progress, 3);
            Opacity = eased;
            RenderTransform = progress < 1 ? new TranslateTransform(0, 16 * (1 - eased)) : null;
            _appeared = progress >= 1;
        }

        var target = _pointer is null ? 0 : 1;
        _hover += (target - _hover) * 0.12;
        var size = Bounds.Size;
        var idle = new Point(
            size.Width * (0.5 + 0.42 * Math.Sin(now * 0.13 + _phase)),
            size.Height * (0.12 + 0.1 * Math.Cos(now * 0.17 + _phase)));
        var goal = _pointer ?? idle;
        _smoothPointer = new Point(
            _smoothPointer.X + (goal.X - _smoothPointer.X) * 0.14,
            _smoothPointer.Y + (goal.Y - _smoothPointer.Y) * 0.14);

        if (IsEffectivelyVisible && size.Width > 0 && size.Height > 0)
        {
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width < 2 || size.Height < 2)
        {
            return;
        }

        var bounds = new Rect(size);
        var radius = CornerRadius;
        var rounded = new RoundedRect(bounds, radius);
        var tint = Math.Clamp(Tint, 0, 1);
        var shine = Math.Clamp(Shine, 0, 1.5);
        var t = _time;

        // 1. Тёмная подложка + тень.
        var baseBrush = Linear(
            new RelativePoint(0, 0, RelativeUnit.Relative),
            new RelativePoint(0, 1, RelativeUnit.Relative),
            (0, UiTheme.WithAlpha(Color.Parse("#16203A"), 0.55 + tint * 0.35)),
            (1, UiTheme.WithAlpha(Color.Parse("#0A0F20"), 0.6 + tint * 0.35)));
        context.DrawRectangle(baseBrush, null, rounded, HasShadow ? Shadow : default);

        // 2. Иней: светлее сверху, к низу почти прозрачно.
        var frost = Linear(
            new RelativePoint(0, 0, RelativeUnit.Relative),
            new RelativePoint(0, 1, RelativeUnit.Relative),
            (0, Color.FromArgb(30, 255, 255, 255)),
            (0.45, Color.FromArgb(9, 255, 255, 255)),
            (1, Color.FromArgb(14, 200, 215, 255)));
        context.DrawRectangle(frost, null, rounded);

        // 3. Радужный отлив: градиент медленно вращается и «переливается».
        var angle = t * 0.11 + _phase;
        var shift = 0.08 * Math.Sin(t * 0.37 + _phase);
        var start = new RelativePoint(0.5 - 0.6 * Math.Cos(angle), 0.5 - 0.6 * Math.Sin(angle), RelativeUnit.Relative);
        var end = new RelativePoint(0.5 + 0.6 * Math.Cos(angle), 0.5 + 0.6 * Math.Sin(angle), RelativeUnit.Relative);
        var a = 0.10 * shine;
        var iridescent = Linear(start, end,
            (0, UiTheme.WithAlpha(UiTheme.Cyan, a)),
            (0.28 + shift, Colors.Transparent),
            (0.5 + shift, UiTheme.WithAlpha(UiTheme.Violet, a * 0.95)),
            (0.72 + shift, Colors.Transparent),
            (1, UiTheme.WithAlpha(UiTheme.Pink, a * 0.7)));
        context.DrawRectangle(iridescent, null, rounded);

        // 4. Блик: мягкое пятно света, тянется за курсором.
        var spotRadius = Math.Max(size.Width, size.Height) * (0.55 + 0.1 * _hover);
        var spot = new ImmutableRadialGradientBrush(
            new[]
            {
                new ImmutableGradientStop(0, Color.FromArgb((byte)((22 + 26 * _hover) * shine), 255, 255, 255)),
                new ImmutableGradientStop(0.45, Color.FromArgb((byte)((8 + 8 * _hover) * shine), 200, 220, 255)),
                new ImmutableGradientStop(1, Colors.Transparent)
            },
            1,
            null,
            null,
            GradientSpreadMethod.Pad,
            new RelativePoint(_smoothPointer.X, _smoothPointer.Y, RelativeUnit.Absolute),
            new RelativePoint(_smoothPointer.X, _smoothPointer.Y, RelativeUnit.Absolute),
            spotRadius / Math.Max(1, size.Width));
        context.DrawRectangle(spot, null, rounded);

        // 5. Светящаяся кромка: ярче сверху-слева, с холодным отливом снизу-справа.
        var rimShift = 0.5 + 0.5 * Math.Sin(t * 0.5 + _phase);
        var rim = Linear(
            new RelativePoint(0, 0, RelativeUnit.Relative),
            new RelativePoint(1, 1, RelativeUnit.Relative),
            (0, Color.FromArgb((byte)(120 + 50 * _hover), 255, 255, 255)),
            (0.35, Color.FromArgb(26, 255, 255, 255)),
            (0.7, UiTheme.WithAlpha(UiTheme.Mix(UiTheme.Cyan, UiTheme.Violet, rimShift), 0.22 + 0.12 * _hover)),
            (1, UiTheme.WithAlpha(UiTheme.Mix(UiTheme.Violet, UiTheme.Cyan, rimShift), 0.42)));
        context.DrawRectangle(null, new ImmutablePen(rim, 1.1), rounded.Deflate(0.55, 0.55));

        // 6. Верхний блик-«глянец»: тонкая светлая линия вдоль верхнего края.
        var inset = Math.Max(radius.TopLeft, 10);
        if (size.Width > inset * 2 + 8)
        {
            var center = Math.Clamp(_smoothPointer.X / size.Width, 0.15, 0.85);
            var glint = Linear(
                new RelativePoint(0, 0, RelativeUnit.Relative),
                new RelativePoint(1, 0, RelativeUnit.Relative),
                (0, Colors.Transparent),
                (center, Color.FromArgb((byte)(95 + 60 * _hover), 255, 255, 255)),
                (1, Colors.Transparent));
            context.DrawLine(new ImmutablePen(glint, 1.2), new Point(inset, 1.6), new Point(size.Width - inset, 1.6));
        }
    }

    private static IImmutableBrush Linear(RelativePoint start, RelativePoint end, params (double Offset, Color Color)[] stops) =>
        new ImmutableLinearGradientBrush(
            stops.Select(stop => new ImmutableGradientStop(Math.Clamp(stop.Offset, 0, 1), stop.Color)).ToArray(),
            1,
            null,
            null,
            GradientSpreadMethod.Pad,
            start,
            end);
}
