using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace AnonymizerPortable.Desktop;

/// <summary>
/// Живой фон: мягкое «северное сияние» и множество геометрических пучков разного размера,
/// равномерно разбросанных по всему окну (в том числе в полноэкранном режиме).
/// Каждый пучок сам по себе шевелится: точки дышат и вращаются вокруг центра,
/// связи изгибаются, как волокна. Рядом стоящие пучки перекликаются тонкими нитями,
/// курсор мягко притягивает и подсвечивает ближайшие. Не перехватывает события мыши.
/// </summary>
public sealed class ParticleField : Control
{
    /// <summary>Плотность пучков (1 — по умолчанию).</summary>
    public static readonly StyledProperty<double> DensityProperty =
        AvaloniaProperty.Register<ParticleField, double>(nameof(Density), 1.0);

    /// <summary>Общая яркость (1 — по умолчанию).</summary>
    public static readonly StyledProperty<double> IntensityProperty =
        AvaloniaProperty.Register<ParticleField, double>(nameof(Intensity), 1.0);

    /// <summary>Рисовать ли «северное сияние» под пучками.</summary>
    public static readonly StyledProperty<bool> ShowAuroraProperty =
        AvaloniaProperty.Register<ParticleField, bool>(nameof(ShowAurora), true);

    private static readonly Color[] Palette =
    {
        UiTheme.Cyan, UiTheme.Blue, UiTheme.Violet, UiTheme.Teal, UiTheme.Blue, UiTheme.Cyan, UiTheme.Pink
    };

    private const int AlphaLevels = 24;

    private sealed class Point3
    {
        public double Angle;
        public double Radius;
        public double Speed;
        public double Breath;
        public double BreathSpeed;
        public double Size;
        public double X;
        public double Y;
    }

    private sealed class Bundle
    {
        public double HomeX;
        public double HomeY;
        public double TargetX;
        public double TargetY;
        public double WanderX;
        public double WanderY;
        public double FreqX;
        public double FreqY;
        public double Phase;
        public double Scale;
        public double Spin;
        public double Glow;
        public double X;
        public double Y;
        public int ColorIndex;
        public readonly List<Point3> Points = new();
        public readonly List<(int A, int B)> Edges = new();
    }

    private sealed class Dust
    {
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double Size;
        public double Twinkle;
    }

    private readonly List<Bundle> _bundles = new();
    private readonly List<Dust> _dust = new();
    private readonly Random _random = new();
    private readonly IPen[,] _pens = new IPen[Palette.Length, AlphaLevels];
    private readonly IPen[,] _thinPens = new IPen[Palette.Length, AlphaLevels];
    private readonly IBrush[,] _dotBrushes = new IBrush[Palette.Length, AlphaLevels];
    private readonly IBrush[,] _haloBrushes = new IBrush[Palette.Length, AlphaLevels];
    private Point? _pointer;
    private Point _smoothPointer;
    private double _pointerPresence;
    private Size _size;
    private bool _running;
    private double _time;
    private TimeSpan? _lastFrame;

    public ParticleField()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;

        for (var c = 0; c < Palette.Length; c++)
        {
            for (var a = 0; a < AlphaLevels; a++)
            {
                var alpha = (a + 1) / (double)AlphaLevels;
                var color = UiTheme.WithAlpha(Palette[c], alpha);
                var brush = new ImmutableSolidColorBrush(color);
                _pens[c, a] = new ImmutablePen(brush, 1.05, lineCap: PenLineCap.Round);
                _thinPens[c, a] = new ImmutablePen(brush, 0.7, lineCap: PenLineCap.Round);
                _dotBrushes[c, a] = brush;
                _haloBrushes[c, a] = new ImmutableRadialGradientBrush(
                    new[]
                    {
                        new ImmutableGradientStop(0, UiTheme.WithAlpha(Palette[c], alpha * 0.55)),
                        new ImmutableGradientStop(1, Colors.Transparent)
                    },
                    1,
                    null,
                    null,
                    GradientSpreadMethod.Pad,
                    null,
                    null,
                    0.5);
            }
        }
    }

    public double Density
    {
        get => GetValue(DensityProperty);
        set => SetValue(DensityProperty, value);
    }

    public double Intensity
    {
        get => GetValue(IntensityProperty);
        set => SetValue(IntensityProperty, value);
    }

    public bool ShowAurora
    {
        get => GetValue(ShowAuroraProperty);
        set => SetValue(ShowAuroraProperty, value);
    }

    /// <summary>Количество пучков сейчас (для тестов и диагностики).</summary>
    public int BundleCount => _bundles.Count;

    public void SetPointer(Point? point) => _pointer = point;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _running = true;
        _lastFrame = null;
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _running = false;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _size = e.NewSize;
        Layout(initial: _bundles.Count == 0);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DensityProperty && _size.Width > 0)
        {
            Layout(initial: false);
        }
    }

    /// <summary>Продвигает анимацию вручную (используется в тестах и снимках экрана).</summary>
    public void Advance(double seconds)
    {
        Step(seconds);
        InvalidateVisual();
    }

    private void RequestFrame()
    {
        if (!_running)
        {
            return;
        }

        var top = TopLevel.GetTopLevel(this);
        if (top is null)
        {
            return;
        }

        top.RequestAnimationFrame(time =>
        {
            if (!_running)
            {
                return;
            }

            var dt = _lastFrame is { } last ? (time - last).TotalSeconds : 1 / 60.0;
            _lastFrame = time;
            Step(Math.Clamp(dt, 0, 0.1));
            InvalidateVisual();
            RequestFrame();
        });
    }

    // ------------------------------------------------------------------ раскладка

    /// <summary>
    /// Раскладывает «дома» пучков по сетке с дрожанием на всю площадь окна.
    /// При изменении размера пучки плавно переплывают к новым местам, а не появляются скачком.
    /// </summary>
    private void Layout(bool initial)
    {
        if (_size.Width <= 0 || _size.Height <= 0)
        {
            return;
        }

        var area = _size.Width * _size.Height;
        var target = (int)Math.Clamp(area / 24000.0 * Math.Max(0.2, Density), 14, 140);

        while (_bundles.Count < target)
        {
            _bundles.Add(CreateBundle());
        }

        while (_bundles.Count > target)
        {
            _bundles.RemoveAt(_bundles.Count - 1);
        }

        var columns = Math.Max(1, (int)Math.Round(Math.Sqrt(target * _size.Width / _size.Height)));
        var rows = Math.Max(1, (int)Math.Ceiling(target / (double)columns));
        var cellW = _size.Width / columns;
        var cellH = _size.Height / rows;

        // Перемешиваем ячейки, чтобы крупные и мелкие пучки чередовались по всему окну.
        var cells = Enumerable.Range(0, columns * rows).OrderBy(_ => _random.Next()).Take(target).ToList();
        for (var i = 0; i < _bundles.Count; i++)
        {
            var bundle = _bundles[i];
            var cell = cells[i % cells.Count];
            var cx = (cell % columns + 0.5) * cellW;
            var cy = (cell / columns + 0.5) * cellH;
            bundle.TargetX = cx + (_random.NextDouble() - 0.5) * cellW * 0.55;
            bundle.TargetY = cy + (_random.NextDouble() - 0.5) * cellH * 0.55;
            bundle.WanderX = cellW * (0.18 + _random.NextDouble() * 0.22);
            bundle.WanderY = cellH * (0.18 + _random.NextDouble() * 0.22);
            if (initial || bundle.HomeX == 0 && bundle.HomeY == 0)
            {
                bundle.HomeX = bundle.TargetX;
                bundle.HomeY = bundle.TargetY;
            }
        }

        var dustTarget = (int)Math.Clamp(area / 9000.0 * Math.Max(0.2, Density), 30, 320);
        while (_dust.Count < dustTarget)
        {
            _dust.Add(new Dust
            {
                X = _random.NextDouble() * _size.Width,
                Y = _random.NextDouble() * _size.Height,
                Vx = (_random.NextDouble() - 0.5) * 9,
                Vy = (_random.NextDouble() - 0.5) * 9,
                Size = 0.6 + _random.NextDouble() * 1.1,
                Twinkle = _random.NextDouble() * Math.PI * 2
            });
        }

        while (_dust.Count > dustTarget)
        {
            _dust.RemoveAt(_dust.Count - 1);
        }

        foreach (var dust in _dust)
        {
            if (dust.X > _size.Width || dust.Y > _size.Height)
            {
                dust.X = _random.NextDouble() * _size.Width;
                dust.Y = _random.NextDouble() * _size.Height;
            }
        }
    }

    private Bundle CreateBundle()
    {
        // 55% мелких, 33% средних, 12% крупных пучков.
        var roll = _random.NextDouble();
        var (minR, maxR, minN, maxN) = roll < 0.55
            ? (10.0, 24.0, 4, 6)
            : roll < 0.88
                ? (22.0, 40.0, 6, 9)
                : (36.0, 58.0, 8, 12);

        var bundle = new Bundle
        {
            FreqX = 0.05 + _random.NextDouble() * 0.09,
            FreqY = 0.05 + _random.NextDouble() * 0.09,
            Phase = _random.NextDouble() * Math.PI * 2,
            Scale = minR + _random.NextDouble() * (maxR - minR),
            Spin = (_random.NextDouble() < 0.5 ? -1 : 1) * (0.06 + _random.NextDouble() * 0.22),
            Glow = 0.55 + _random.NextDouble() * 0.45,
            ColorIndex = _random.Next(Palette.Length)
        };

        var count = _random.Next(minN, maxN + 1);
        for (var i = 0; i < count; i++)
        {
            bundle.Points.Add(new Point3
            {
                Angle = Math.PI * 2 * i / count + (_random.NextDouble() - 0.5) * 0.9,
                Radius = 0.35 + _random.NextDouble() * 0.65,
                Speed = (_random.NextDouble() - 0.5) * 0.5,
                Breath = 0.12 + _random.NextDouble() * 0.22,
                BreathSpeed = 0.4 + _random.NextDouble() * 1.1,
                Size = 1.1 + _random.NextDouble() * 1.4
            });
        }

        // Связи: каждая точка с центром, с соседями по кругу и с одной «через одну» —
        // получается плотный пучок, а не одиночные линии.
        for (var i = 0; i < count; i++)
        {
            bundle.Edges.Add((i, (i + 1) % count));
            if (count > 4)
            {
                bundle.Edges.Add((i, (i + 2) % count));
            }

            if (count > 7 && i % 2 == 0)
            {
                bundle.Edges.Add((i, (i + count / 2) % count));
            }
        }

        return bundle;
    }

    // ------------------------------------------------------------------ анимация

    private void Step(double dt)
    {
        if (_size.Width <= 0 || _size.Height <= 0)
        {
            return;
        }

        _time += dt;
        var t = _time;

        var presenceTarget = _pointer is null ? 0 : 1;
        _pointerPresence += (presenceTarget - _pointerPresence) * Math.Min(1, dt * 4);
        if (_pointer is { } p)
        {
            _smoothPointer = new Point(
                _smoothPointer.X + (p.X - _smoothPointer.X) * Math.Min(1, dt * 6),
                _smoothPointer.Y + (p.Y - _smoothPointer.Y) * Math.Min(1, dt * 6));
        }

        foreach (var bundle in _bundles)
        {
            // Дом плавно переплывает к новой позиции после изменения размера окна.
            var ease = Math.Min(1, dt * 0.8);
            bundle.HomeX += (bundle.TargetX - bundle.HomeX) * ease;
            bundle.HomeY += (bundle.TargetY - bundle.HomeY) * ease;

            var x = bundle.HomeX + Math.Sin(t * bundle.FreqX * Math.PI * 2 + bundle.Phase) * bundle.WanderX
                                 + Math.Sin(t * 0.31 + bundle.Phase * 2) * 6;
            var y = bundle.HomeY + Math.Cos(t * bundle.FreqY * Math.PI * 2 + bundle.Phase * 1.3) * bundle.WanderY
                                 + Math.Cos(t * 0.27 + bundle.Phase) * 6;

            if (_pointerPresence > 0.01)
            {
                var dx = _smoothPointer.X - x;
                var dy = _smoothPointer.Y - y;
                var dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist < 220 && dist > 1)
                {
                    var pull = (1 - dist / 220) * 18 * _pointerPresence;
                    x += dx / dist * pull;
                    y += dy / dist * pull;
                }
            }

            bundle.X = x;
            bundle.Y = y;

            foreach (var point in bundle.Points)
            {
                point.Angle += (bundle.Spin + point.Speed) * dt;
                var r = bundle.Scale * point.Radius * (1 + point.Breath * Math.Sin(t * point.BreathSpeed + point.Angle * 1.7));
                point.X = x + Math.Cos(point.Angle) * r;
                point.Y = y + Math.Sin(point.Angle) * r * 0.92;
            }
        }

        foreach (var dust in _dust)
        {
            dust.X += dust.Vx * dt;
            dust.Y += dust.Vy * dt;
            if (dust.X < -4) dust.X = _size.Width + 4;
            if (dust.X > _size.Width + 4) dust.X = -4;
            if (dust.Y < -4) dust.Y = _size.Height + 4;
            if (dust.Y > _size.Height + 4) dust.Y = -4;
        }
    }

    // ------------------------------------------------------------------ отрисовка

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_size.Width <= 0 || _size.Height <= 0)
        {
            return;
        }

        var intensity = Math.Clamp(Intensity, 0, 2);
        var t = _time;

        if (ShowAurora)
        {
            DrawAurora(context, t, intensity);
        }

        // Пыль — мельчайшие мерцающие точки по всему полю.
        foreach (var dust in _dust)
        {
            var twinkle = 0.5 + 0.5 * Math.Sin(t * 1.3 + dust.Twinkle);
            context.DrawEllipse(_dotBrushes[0, Level(0.18 + 0.25 * twinkle, intensity)], null,
                new Point(dust.X, dust.Y), dust.Size * 0.6, dust.Size * 0.6);
        }

        // Нити между соседними пучками.
        const double linkDistance = 170;
        for (var i = 0; i < _bundles.Count; i++)
        {
            var a = _bundles[i];
            for (var j = i + 1; j < _bundles.Count; j++)
            {
                var b = _bundles[j];
                var dx = a.X - b.X;
                var dy = a.Y - b.Y;
                var d2 = dx * dx + dy * dy;
                if (d2 > linkDistance * linkDistance)
                {
                    continue;
                }

                var strength = 1 - Math.Sqrt(d2) / linkDistance;
                var pa = a.Points[(int)((t * 0.2 + i) % a.Points.Count)];
                var pb = b.Points[(int)((t * 0.2 + j) % b.Points.Count)];
                context.DrawLine(_thinPens[a.ColorIndex, Level(0.1 + 0.22 * strength, intensity)],
                    new Point(pa.X, pa.Y), new Point(pb.X, pb.Y));
            }
        }

        foreach (var bundle in _bundles)
        {
            DrawBundle(context, bundle, t, intensity);
        }
    }

    private void DrawAurora(DrawingContext context, double t, double intensity)
    {
        var w = _size.Width;
        var h = _size.Height;
        var blobs = new (Color Color, double X, double Y, double R, double A)[]
        {
            (Color.Parse("#3D5BFF"), 0.18 + 0.10 * Math.Sin(t * 0.045), 0.22 + 0.08 * Math.Cos(t * 0.05), 0.55, 0.16),
            (Color.Parse("#8B5CF6"), 0.82 + 0.08 * Math.Cos(t * 0.04), 0.30 + 0.12 * Math.Sin(t * 0.035), 0.50, 0.14),
            (Color.Parse("#14B8C4"), 0.62 + 0.14 * Math.Sin(t * 0.03 + 1), 0.86 + 0.06 * Math.Cos(t * 0.05), 0.55, 0.10),
            (Color.Parse("#C0479A"), 0.30 + 0.12 * Math.Cos(t * 0.038 + 2), 0.78 + 0.08 * Math.Sin(t * 0.042), 0.40, 0.07)
        };

        var bounds = new Rect(_size);
        foreach (var blob in blobs)
        {
            var center = new RelativePoint(blob.X * w, blob.Y * h, RelativeUnit.Absolute);
            var brush = new ImmutableRadialGradientBrush(
                new[]
                {
                    new ImmutableGradientStop(0, UiTheme.WithAlpha(blob.Color, blob.A * intensity)),
                    new ImmutableGradientStop(0.55, UiTheme.WithAlpha(blob.Color, blob.A * 0.35 * intensity)),
                    new ImmutableGradientStop(1, Colors.Transparent)
                },
                1,
                null,
                null,
                GradientSpreadMethod.Pad,
                center,
                center,
                blob.R * Math.Max(w, h) / Math.Max(1, w));
            context.DrawRectangle(brush, null, bounds);
        }
    }

    private void DrawBundle(DrawingContext context, Bundle bundle, double t, double intensity)
    {
        var color = bundle.ColorIndex;
        var pulse = 0.82 + 0.18 * Math.Sin(t * 0.9 + bundle.Phase);
        var near = 0.0;
        if (_pointerPresence > 0.01)
        {
            var dx = _smoothPointer.X - bundle.X;
            var dy = _smoothPointer.Y - bundle.Y;
            near = Math.Max(0, 1 - Math.Sqrt(dx * dx + dy * dy) / 240) * _pointerPresence;
        }

        var glow = bundle.Glow * pulse + near * 0.5;
        var center = new Point(bundle.X, bundle.Y);
        var points = bundle.Points;

        // Основные волокна: изогнутые связи внутри пучка (каждое — пара кривых).
        var geometry = new StreamGeometry();
        var strands = new StreamGeometry();
        using (var main = geometry.Open())
        using (var fine = strands.Open())
        {
            foreach (var (ia, ib) in bundle.Edges)
            {
                var a = points[ia];
                var b = points[ib];
                var mx = (a.X + b.X) / 2;
                var my = (a.Y + b.Y) / 2;
                var nx = -(b.Y - a.Y);
                var ny = b.X - a.X;
                var len = Math.Sqrt(nx * nx + ny * ny);
                if (len < 0.5)
                {
                    continue;
                }

                nx /= len;
                ny /= len;
                var bend = Math.Sin(t * 1.1 + ia * 0.9 + bundle.Phase) * Math.Min(7, len * 0.18);

                main.BeginFigure(new Point(a.X, a.Y), false);
                main.QuadraticBezierTo(new Point(mx + nx * bend, my + ny * bend), new Point(b.X, b.Y));
                main.EndFigure(false);

                fine.BeginFigure(new Point(a.X, a.Y), false);
                fine.QuadraticBezierTo(new Point(mx - nx * bend * 1.6, my - ny * bend * 1.6), new Point(b.X, b.Y));
                fine.EndFigure(false);
            }

            // Спицы к центру — придают форму «пучка».
            foreach (var point in points)
            {
                var sway = Math.Sin(t * 0.8 + point.Angle * 2) * 3;
                fine.BeginFigure(center, false);
                fine.QuadraticBezierTo(
                    new Point((center.X + point.X) / 2 + sway, (center.Y + point.Y) / 2 - sway),
                    new Point(point.X, point.Y));
                fine.EndFigure(false);
            }
        }

        context.DrawGeometry(null, _pens[color, Level(0.30 * glow, intensity)], geometry);
        context.DrawGeometry(null, _thinPens[color, Level(0.20 * glow, intensity)], strands);

        // Точки с мягким ореолом.
        foreach (var point in points)
        {
            var at = new Point(point.X, point.Y);
            var size = point.Size * (0.9 + 0.2 * Math.Sin(t * point.BreathSpeed * 1.3 + point.Angle));
            context.DrawEllipse(_haloBrushes[color, Level(0.55 * glow, intensity)], null, at, size * 3.2, size * 3.2);
            context.DrawEllipse(_dotBrushes[color, Level(0.78 * glow, intensity)], null, at, size, size);
        }

        // Ядро пучка.
        context.DrawEllipse(_haloBrushes[color, Level(0.7 * glow, intensity)], null, center, 7, 7);
        context.DrawEllipse(_dotBrushes[color, Level(0.9 * glow, intensity)], null, center, 1.7, 1.7);
    }

    private static int Level(double alpha, double intensity) =>
        Math.Clamp((int)Math.Round(alpha * intensity * AlphaLevels) - 1, 0, AlphaLevels - 1);
}
