using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace AnonymizerPortable.Desktop;

/// <summary>
/// Ненавязчивый фон: медленно дрейфующие точки и тонкие линии,
/// которые слегка тянутся к курсору. Не перехватывает события мыши.
/// </summary>
public sealed class ParticleField : Control
{
    private sealed class Node
    {
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
    }

    private const double ConnectionDistance = 132;
    private const double PointerDistance = 176;

    private readonly List<Node> _nodes = new();
    private readonly Random _random = new();
    private readonly DispatcherTimer _timer;
    private readonly Pen _linePen = new(new SolidColorBrush(Color.FromArgb(34, 130, 170, 255)), 1);
    private readonly Pen _pointerPen = new(new SolidColorBrush(Color.FromArgb(66, 150, 190, 255)), 1.1);
    private readonly IBrush _dotBrush = new SolidColorBrush(Color.FromArgb(105, 160, 190, 255));
    private Point? _pointer;
    private Size _size;

    public ParticleField()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        _timer.Tick += (_, _) => Step();
    }

    public void SetPointer(Point? point)
    {
        _pointer = point;
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _size = e.NewSize;
        EnsureNodes();
    }

    private void EnsureNodes()
    {
        if (_size.Width <= 0 || _size.Height <= 0)
        {
            return;
        }

        var target = (int)Math.Clamp(_size.Width * _size.Height / 95000.0, 22, 80);
        while (_nodes.Count < target)
        {
            _nodes.Add(CreateNode());
        }

        while (_nodes.Count > target)
        {
            _nodes.RemoveAt(_nodes.Count - 1);
        }
    }

    private Node CreateNode() => new()
    {
        X = _random.NextDouble() * Math.Max(1, _size.Width),
        Y = _random.NextDouble() * Math.Max(1, _size.Height),
        Vx = (_random.NextDouble() - 0.5) * 0.32,
        Vy = (_random.NextDouble() - 0.5) * 0.32
    };

    private void Step()
    {
        if (_size.Width <= 0 || _size.Height <= 0)
        {
            return;
        }

        foreach (var node in _nodes)
        {
            node.X += node.Vx;
            node.Y += node.Vy;
            if (node.X < 0 || node.X > _size.Width)
            {
                node.Vx = -node.Vx;
                node.X = Math.Clamp(node.X, 0, _size.Width);
            }

            if (node.Y < 0 || node.Y > _size.Height)
            {
                node.Vy = -node.Vy;
                node.Y = Math.Clamp(node.Y, 0, _size.Height);
            }
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_nodes.Count == 0)
        {
            return;
        }

        for (var i = 0; i < _nodes.Count; i++)
        {
            var a = _nodes[i];
            for (var j = i + 1; j < _nodes.Count; j++)
            {
                var b = _nodes[j];
                var dx = a.X - b.X;
                var dy = a.Y - b.Y;
                if (dx * dx + dy * dy <= ConnectionDistance * ConnectionDistance)
                {
                    context.DrawLine(_linePen, new Point(a.X, a.Y), new Point(b.X, b.Y));
                }
            }

            if (_pointer is { } pointer)
            {
                var dx = a.X - pointer.X;
                var dy = a.Y - pointer.Y;
                if (dx * dx + dy * dy <= PointerDistance * PointerDistance)
                {
                    context.DrawLine(_pointerPen, new Point(a.X, a.Y), pointer);
                }
            }
        }

        foreach (var node in _nodes)
        {
            context.DrawEllipse(_dotBrush, null, new Point(node.X, node.Y), 1.6, 1.6);
        }
    }
}
