using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LuminosaGraphNodeInspector.Model;
using LuminosaGraphNodeInspector.Theme;

namespace LuminosaGraphNodeInspector.Graph;

public sealed class GraphView : FrameworkElement
{
    private const double NodeWidth = 190;
    private const double NodeHeight = 58;
    private const double LayerGap = 250;
    private const double RowGap = 88;
    private const double MarginX = 60;
    private const double MarginY = 60;

    private GraphDocument _document;
    private readonly Dictionary<NodeRecord, Rect> _rects = new();
    private readonly Dictionary<string, NodeRecord> _byId = new(StringComparer.Ordinal);
    private NodeRecord _selected;
    private double _zoom = 1.0;
    private Point _pan = new(0, 0);
    private bool _panning;
    private Point _panStart;
    private Point _panOrigin;
    private bool _needsFit;

    public GraphView()
    {
        Focusable = true;
        ClipToBounds = true;
        ThemeService.ThemeChanged += ApplyTheme;
    }

    public event Action<NodeRecord> NodeSelected;
    public event Action<NodeRecord> NodeActivated;

    public NodeRecord SelectedNode => _selected;

    public void SetDocument(GraphDocument document)
    {
        _document = document;
        _selected = null;
        _rects.Clear();
        _byId.Clear();
        _zoom = 1.0;
        _pan = new Point(0, 0);
        _needsFit = true;

        if (document != null)
        {
            foreach (var node in document.Nodes)
            {
                if (!_byId.ContainsKey(node.Id)) _byId[node.Id] = node;
            }
            Layout(document);
        }

        InvalidateVisual();
    }

    public void SelectNode(NodeRecord node)
    {
        _selected = node;
        InvalidateVisual();
    }

    public void ApplyTheme()
    {
        InvalidateVisual();
    }

    private void Layout(GraphDocument document)
    {
        var layers = new Dictionary<NodeRecord, int>();

        foreach (var node in document.Nodes)
        {
            layers[node] = 0;
        }

        // Breadth-first layering from entries. Unlike longest-path layering,
        // a back edge cannot push a whole cycle to an absurd layer and make
        // the graph unreadable.
        var queue = new Queue<NodeRecord>();
        var visited = new HashSet<NodeRecord>();
        foreach (var entry in document.Nodes.Where(n => n.Entry))
        {
            visited.Add(entry);
            queue.Enqueue(entry);
        }
        if (queue.Count == 0)
        {
            foreach (var node in document.Nodes)
            {
                visited.Add(node);
                queue.Enqueue(node);
                break;
            }
        }

        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            foreach (var edge in node.Edges)
            {
                if (edge.Dynamic || edge.MissingTarget) continue;
                if (!_byId.TryGetValue(edge.ToId, out var target)) continue;
                if (!visited.Add(target)) continue;
                layers[target] = Math.Min(layers[node] + 1, 8);
                queue.Enqueue(target);
            }
        }

        // Unreachable nodes are roots too; keep them in the first layer.
        foreach (var node in document.Nodes)
        {
            if (!layers.ContainsKey(node)) layers[node] = 0;
        }

        var byLayer = document.Nodes
            .GroupBy(n => layers[n])
            .OrderBy(g => g.Key);

        foreach (var group in byLayer)
        {
            var row = 0;
            foreach (var node in group
                         .OrderByDescending(n => n.Entry)
                         .ThenBy(n => n.Id, StringComparer.OrdinalIgnoreCase))
            {
                var x = MarginX + group.Key * LayerGap;
                var y = MarginY + row * RowGap;
                _rects[node] = new Rect(x, y, NodeWidth, NodeHeight);
                row++;
            }
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        EnsureFit();

        var palette = ThemeService.Palette;
        dc.DrawRectangle(palette.GraphBackground, null, new Rect(RenderSize));

        DrawGrid(dc, palette);

        if (_document == null)
        {
            DrawCenteredText(dc, "绑定 node.lua 后扫描", palette.TextMuted, 18);
            return;
        }

        if (_document.Nodes.Count == 0)
        {
            DrawCenteredText(dc, "扫描完成，但没有结点", palette.TextMuted, 18);
            return;
        }

        foreach (var node in _document.Nodes)
        {
            foreach (var edge in node.Edges)
            {
                DrawEdge(dc, palette, node, edge);
            }
        }

        foreach (var node in _document.Nodes)
        {
            if (_rects.TryGetValue(node, out var world))
            {
                DrawNode(dc, palette, node, world);
            }
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_needsFit) InvalidateVisual();
    }

    public void FitToView()
    {
        _needsFit = true;
        InvalidateVisual();
    }

    private void EnsureFit()
    {
        if (!_needsFit || _document == null || _rects.Count == 0 ||
            ActualWidth < 20 || ActualHeight < 20)
        {
            return;
        }

        _needsFit = false;
        var bounds = Rect.Empty;
        foreach (var r in _rects.Values)
        {
            bounds.Union(r);
        }
        if (bounds.IsEmpty) return;

        var availableW = Math.Max(100, ActualWidth - 80);
        var availableH = Math.Max(100, ActualHeight - 80);
        _zoom = Math.Clamp(Math.Min(availableW / bounds.Width, availableH / bounds.Height), 0.35, 1.15);
        _pan = new Point(
            (ActualWidth - bounds.Width * _zoom) / 2 - bounds.X * _zoom,
            (ActualHeight - bounds.Height * _zoom) / 2 - bounds.Y * _zoom);
    }

    private void DrawGrid(DrawingContext dc, ThemePalette palette)
    {
        var step = 48.0 * _zoom;
        if (step < 18) return;

        var pen = new Pen(palette.GraphGrid, 1.0);
        for (var x = _pan.X % step; x < ActualWidth; x += step)
        {
            dc.DrawLine(pen, new Point(x, 0), new Point(x, ActualHeight));
        }
        for (var y = _pan.Y % step; y < ActualHeight; y += step)
        {
            dc.DrawLine(pen, new Point(0, y), new Point(ActualWidth, y));
        }
    }

    private void DrawEdge(DrawingContext dc, ThemePalette palette, NodeRecord from, EdgeRecord edge)
    {
        if (!_rects.TryGetValue(from, out var fromRect)) return;

        var start = ToScreen(new Point(fromRect.Right, fromRect.Top + fromRect.Height / 2));
        Point end;
        var missing = edge.MissingTarget || edge.Dynamic;
        var color = edge.MissingTarget ? palette.EdgeMissing :
                    edge.Dynamic ? palette.EdgeDynamic : palette.Edge;

        if (edge.MissingTarget)
        {
            end = new Point(start.X + 70 * _zoom, start.Y);
        }
        else if (edge.Dynamic || !_byId.TryGetValue(edge.ToId, out var target) ||
                 !_rects.TryGetValue(target, out var targetRect))
        {
            end = new Point(start.X + 70 * _zoom, start.Y);
        }
        else
        {
            end = ToScreen(new Point(targetRect.Left, targetRect.Top + targetRect.Height / 2));
        }

        var pen = new Pen(color, (missing ? 1.4 : 1.2) * _zoom)
        {
            DashStyle = edge.Dynamic || edge.MissingTarget
                ? new DashStyle(new double[] { 5, 4 }, 0)
                : DashStyles.Solid,
        };
        dc.DrawLine(pen, start, end);
        DrawArrow(dc, color, start, end, _zoom);
    }

    private static void DrawArrow(DrawingContext dc, Brush brush, Point start, Point end, double zoom)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 12) return;

        var ux = dx / length;
        var uy = dy / length;
        var size = 8.0 * zoom;
        var baseX = end.X - ux * size;
        var baseY = end.Y - uy * size;
        var px = -uy;
        var py = ux;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(end, true, true);
            ctx.LineTo(new Point(baseX + px * size * 0.6, baseY + py * size * 0.6), true, false);
            ctx.LineTo(new Point(baseX - px * size * 0.6, baseY - py * size * 0.6), true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(brush, null, geometry);
    }

    private void DrawNode(DrawingContext dc, ThemePalette palette, NodeRecord node, Rect world)
    {
        var rect = ToScreen(world);
        var selected = ReferenceEquals(node, _selected);
        var border = selected ? palette.Selected :
                     node.Duplicate ? palette.Duplicate : palette.NodeBorder;
        var pen = new Pen(border, selected ? 2.6 : 1.2);
        dc.DrawRoundedRectangle(palette.NodeFill, pen, rect, 6, 6);

        if (node.Entry)
        {
            dc.DrawEllipse(palette.Accent, null,
                new Point(rect.Left + 10, rect.Top + 10), 4, 4);
        }
        if (node.Terminal)
        {
            dc.DrawRectangle(palette.Warning, null,
                new Rect(rect.Right - 14, rect.Top + 8, 7, 7));
        }

        var idText = Text(node.Id, 13, FontWeights.SemiBold, palette.TextPrimary);
        idText.MaxTextWidth = Math.Max(20, rect.Width - 24);
        idText.Trimming = TextTrimming.CharacterEllipsis;
        dc.DrawText(idText, new Point(rect.Left + 12, rect.Top + 6));

        if (!string.IsNullOrWhiteSpace(node.Subtitle))
        {
            var sub = Text(node.Subtitle, 10.5, FontWeights.Normal, palette.TextMuted);
            sub.MaxTextWidth = Math.Max(20, rect.Width - 24);
            sub.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(sub, new Point(rect.Left + 12, rect.Top + 30));
        }

        if (node.HasMissingTarget)
        {
            var warn = Text("missing target", 9, FontWeights.Normal, palette.Error);
            dc.DrawText(warn, new Point(rect.Left + 12, rect.Bottom - 15));
        }
    }

    private FormattedText Text(string text, double size, FontWeight weight, Brush brush)
    {
        return new FormattedText(
            text ?? "",
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, weight, FontStretches.Normal),
            size,
            brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    private void DrawCenteredText(DrawingContext dc, string text, Brush brush, double size)
    {
        var formatted = Text(text, size, FontWeights.Normal, brush);
        dc.DrawText(formatted,
            new Point((ActualWidth - formatted.Width) / 2, (ActualHeight - formatted.Height) / 2));
    }

    private Point ToScreen(Point world) =>
        new(world.X * _zoom + _pan.X, world.Y * _zoom + _pan.Y);

    private Rect ToScreen(Rect world) =>
        new(world.X * _zoom + _pan.X, world.Y * _zoom + _pan.Y,
            world.Width * _zoom, world.Height * _zoom);

    private NodeRecord HitTestNode(Point point)
    {
        if (_document == null) return null;
        for (var i = _document.Nodes.Count - 1; i >= 0; --i)
        {
            var node = _document.Nodes[i];
            if (_rects.TryGetValue(node, out var world) && ToScreen(world).Contains(point))
            {
                return node;
            }
        }
        return null;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var pos = e.GetPosition(this);
        var before = new Point((pos.X - _pan.X) / _zoom, (pos.Y - _pan.Y) / _zoom);
        _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.12 : 1 / 1.12), 0.35, 3.0);
        _pan = new Point(pos.X - before.X * _zoom, pos.Y - before.Y * _zoom);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var pos = e.GetPosition(this);

        if (e.ClickCount >= 2)
        {
            var activated = HitTestNode(pos);
            if (activated != null)
            {
                _selected = activated;
                NodeSelected?.Invoke(activated);
                InvalidateVisual();
                NodeActivated?.Invoke(activated);
                e.Handled = true;
                return;
            }
        }

        var hit = HitTestNode(pos);
        if (hit != null)
        {
            _selected = hit;
            NodeSelected?.Invoke(hit);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        _panning = true;
        _panStart = pos;
        _panOrigin = _pan;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_panning)
        {
            var pos = e.GetPosition(this);
            _pan = new Point(_panOrigin.X + pos.X - _panStart.X,
                             _panOrigin.Y + pos.Y - _panStart.Y);
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_panning)
        {
            _panning = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }
}
