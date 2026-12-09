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
    private readonly Dictionary<NodeRecord, Point> _manualPositions = new();
    private readonly Dictionary<NodeRecord, string> _nodeKeys = new();
    private readonly Stack<Dictionary<NodeRecord, Point>> _layoutUndo = new();
    private readonly Dictionary<string, Rect> _clusterRects = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collapsedClusters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NodeRecord> _byId = new(StringComparer.Ordinal);
    private HashSet<NodeRecord> _visible = new();
    private HashSet<NodeRecord> _neighbors = new();
    private readonly HashSet<NodeRecord> _focusSet = new();
    private bool _focusEnabled;
    private int _focusDepth = 2;
    private string _query = "";
    private string _kindFilter;
    private bool _fitVisible;
    private NodeRecord _selected;
    private double _zoom = 1.0;
    private Point _pan = new(0, 0);
    private bool _panning;
    private Point _panStart;
    private Point _panOrigin;
    private bool _needsFit;
    private NodeRecord _dragNode;
    private Point _dragStart;
    private Point _dragOrigin;
    private bool _dragMoved;
    private bool _layoutLocked;

    public GraphView()
    {
        Focusable = true;
        ClipToBounds = true;
        ThemeService.ThemeChanged += ApplyTheme;
    }

    public event Action<NodeRecord> NodeSelected;
    public event Action<NodeRecord> NodeActivated;
    public event Action<string, bool> ClusterStateChanged;
    public event Action LayoutChanged;

    public NodeRecord SelectedNode => _selected;

    public void SetDocument(GraphDocument document)
    {
        _document = document;
        _selected = null;
        _rects.Clear();
        _manualPositions.Clear();
        _nodeKeys.Clear();
        _layoutUndo.Clear();
        _clusterRects.Clear();
        _collapsedClusters.Clear();
        _byId.Clear();
        _visible.Clear();
        _neighbors.Clear();
        _focusSet.Clear();
        _dragNode = null;
        _zoom = 1.0;
        _pan = new Point(0, 0);
        _needsFit = true;
        _fitVisible = false;

        if (document != null)
        {
            foreach (var node in document.Nodes)
            {
                if (!_byId.ContainsKey(node.Id)) _byId[node.Id] = node;
            }
            BuildNodeKeys(document);
            Layout(document);
            RebuildVisibility();
            RebuildClusterRects();
        }

        InvalidateVisual();
    }

    public IReadOnlyDictionary<string, Point> ExportLayout()
    {
        var result = new Dictionary<string, Point>(StringComparer.Ordinal);
        foreach (var pair in _manualPositions)
        {
            if (_nodeKeys.TryGetValue(pair.Key, out var key)) result[key] = pair.Value;
        }
        return result;
    }

    public void ApplyLayout(IReadOnlyDictionary<string, Point> saved)
    {
        _manualPositions.Clear();
        if (saved == null || _document == null) return;
        foreach (var node in _document.Nodes)
        {
            if (_nodeKeys.TryGetValue(node, out var key) && saved.TryGetValue(key, out var point))
            {
                _manualPositions[node] = point;
            }
        }
        Layout(_document);
        RebuildClusterRects();
        _needsFit = true;
        InvalidateVisual();
    }

    public bool CanUndoLayout => _layoutUndo.Count > 0;

    public void SetLayoutLocked(bool locked)
    {
        _layoutLocked = locked;
        if (locked)
        {
            _dragNode = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
        }
    }

    public void UndoLayout()
    {
        if (_layoutUndo.Count == 0) return;
        var snapshot = _layoutUndo.Pop();
        _manualPositions.Clear();
        foreach (var pair in snapshot) _manualPositions[pair.Key] = pair.Value;
        if (_document != null) Layout(_document);
        RebuildClusterRects();
        _needsFit = true;
        InvalidateVisual();
        LayoutChanged?.Invoke();
    }

    private void PushUndo()
    {
        _layoutUndo.Push(new Dictionary<NodeRecord, Point>(_manualPositions));
    }

    private void BuildNodeKeys(GraphDocument document)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var node in document.Nodes)
        {
            var source = node.Source != null && node.Source.IsKnown
                ? node.Source.File + ":" + node.Source.Line
                : "?";
            var baseKey = source + "|" + node.Id;
            counts.TryGetValue(baseKey, out var occurrence);
            counts[baseKey] = occurrence + 1;
            _nodeKeys[node] = baseKey + "|" + occurrence;
        }
    }

    public void ResetLayout()
    {
        PushUndo();
        _manualPositions.Clear();
        if (_document != null)
        {
            Layout(_document);
            RebuildClusterRects();
        }
        _needsFit = true;
        _fitVisible = false;
        InvalidateVisual();
        LayoutChanged?.Invoke();
    }

    public void SetClusterCollapsed(string cluster, bool collapsed)
    {
        if (string.IsNullOrEmpty(cluster)) return;
        var changed = collapsed ? _collapsedClusters.Add(cluster) : _collapsedClusters.Remove(cluster);
        if (!changed) return;
        RebuildClusterRects();
        if (_selected != null && IsCollapsed(_selected))
        {
            _selected = null;
            NodeSelected?.Invoke(null);
        }
        _needsFit = true;
        _fitVisible = _visible.Count > 0;
        ClusterStateChanged?.Invoke(cluster, collapsed);
        InvalidateVisual();
    }

    public bool IsClusterCollapsed(string cluster) => _collapsedClusters.Contains(cluster);

    public void SetFilter(string query, string kind)
    {
        _query = query ?? "";
        _kindFilter = string.IsNullOrWhiteSpace(kind) || kind == "全部类型" ? null : kind;
        RebuildVisibility();
        RebuildClusterRects();
        if (_selected != null && !_visible.Contains(_selected))
        {
            _selected = null;
            NodeSelected?.Invoke(null);
        }
        RebuildNeighbors();
        _needsFit = true;
        _fitVisible = _visible.Count > 0;
        InvalidateVisual();
    }

    public void SelectNode(NodeRecord node)
    {
        SetSelection(node, notify: false);
        InvalidateVisual();
    }

    public void SetFocusEnabled(bool enabled)
    {
        _focusEnabled = enabled;
        RebuildFocus();
        RebuildVisibility();
        RebuildClusterRects();
        _needsFit = true;
        _fitVisible = _visible.Count > 0;
        InvalidateVisual();
    }

    public void SetFocusDepth(int depth)
    {
        _focusDepth = Math.Clamp(depth, 1, 4);
        if (!_focusEnabled) return;
        RebuildFocus();
        RebuildVisibility();
        RebuildClusterRects();
        _needsFit = true;
        _fitVisible = _visible.Count > 0;
        InvalidateVisual();
    }

    private void SetSelection(NodeRecord node, bool notify)
    {
        _selected = node;
        RebuildNeighbors();
        if (_focusEnabled)
        {
            RebuildFocus();
            RebuildVisibility();
            RebuildClusterRects();
            _needsFit = true;
            _fitVisible = _visible.Count > 0;
        }
        if (notify) NodeSelected?.Invoke(node);
        InvalidateVisual();
    }

    private void RebuildFocus()
    {
        _focusSet.Clear();
        if (!_focusEnabled || _selected == null || _document == null) return;

        var queue = new Queue<(NodeRecord Node, int Depth)>();
        _focusSet.Add(_selected);
        queue.Enqueue((_selected, 0));
        while (queue.Count > 0)
        {
            var (node, depth) = queue.Dequeue();
            if (depth >= _focusDepth) continue;

            foreach (var edge in node.Edges)
            {
                if (edge.Dynamic || edge.MissingTarget) continue;
                if (!_byId.TryGetValue(edge.ToId, out var target)) continue;
                if (_focusSet.Add(target)) queue.Enqueue((target, depth + 1));
            }
            foreach (var other in _document.Nodes)
            {
                if (ReferenceEquals(other, node)) continue;
                foreach (var edge in other.Edges)
                {
                    if (!edge.Dynamic && !edge.MissingTarget && edge.ToId == node.Id &&
                        _focusSet.Add(other))
                    {
                        queue.Enqueue((other, depth + 1));
                        break;
                    }
                }
            }
        }
    }

    private void RebuildVisibility()
    {
        _visible = new HashSet<NodeRecord>();
        if (_document == null) return;
        foreach (var node in _document.Nodes)
        {
            if (!Matches(node)) continue;
            if (_focusEnabled && _focusSet.Count > 0 && !_focusSet.Contains(node)) continue;
            _visible.Add(node);
        }
    }

    private bool Matches(NodeRecord node)
    {
        if (!string.IsNullOrEmpty(_kindFilter) &&
            !string.Equals(node.Kind ?? "", _kindFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(_query)) return true;
        var q = _query.Trim();
        return Contains(node.Id, q) || Contains(node.Kind, q) || Contains(node.Cluster, q);
    }

    private static bool Contains(string value, string query) =>
        !string.IsNullOrEmpty(value) &&
        value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

    private void RebuildNeighbors()
    {
        _neighbors.Clear();
        if (_document == null || _selected == null) return;

        _neighbors.Add(_selected);
        foreach (var edge in _selected.Edges)
        {
            if (!edge.Dynamic && !edge.MissingTarget &&
                _byId.TryGetValue(edge.ToId, out var target))
            {
                _neighbors.Add(target);
            }
        }
        foreach (var node in _document.Nodes)
        {
            if (ReferenceEquals(node, _selected)) continue;
            foreach (var edge in node.Edges)
            {
                if (!edge.Dynamic && !edge.MissingTarget && edge.ToId == _selected.Id)
                {
                    _neighbors.Add(node);
                    break;
                }
            }
        }
    }

    public void ApplyTheme()
    {
        InvalidateVisual();
    }

    private Dictionary<NodeRecord, int> ComputeSccLayers(GraphDocument document)
    {
        var index = 0;
        var indices = new Dictionary<NodeRecord, int>();
        var low = new Dictionary<NodeRecord, int>();
        var stack = new Stack<NodeRecord>();
        var onStack = new HashSet<NodeRecord>();
        var components = new List<List<NodeRecord>>();

        void StrongConnect(NodeRecord v)
        {
            indices[v] = index;
            low[v] = index;
            index++;
            stack.Push(v);
            onStack.Add(v);

            foreach (var edge in v.Edges)
            {
                if (edge.Dynamic || edge.MissingTarget) continue;
                if (!_byId.TryGetValue(edge.ToId, out var next) || ReferenceEquals(next, v)) continue;
                if (!indices.ContainsKey(next))
                {
                    StrongConnect(next);
                    low[v] = Math.Min(low[v], low[next]);
                }
                else if (onStack.Contains(next))
                {
                    low[v] = Math.Min(low[v], indices[next]);
                }
            }

            if (low[v] != indices[v]) return;
            var component = new List<NodeRecord>();
            NodeRecord w;
            do
            {
                w = stack.Pop();
                onStack.Remove(w);
                component.Add(w);
            } while (!ReferenceEquals(w, v));
            components.Add(component);
        }

        foreach (var node in document.Nodes)
        {
            if (!indices.ContainsKey(node)) StrongConnect(node);
        }

        // A single giant SCC (common when test projects add many back edges)
        // is better shown as a layered graph than as one vertical column.
        if (components.Count == 0 || components.Max(c => c.Count) > 12)
        {
            return ComputeBfsLayers(document);
        }

        var componentOf = new Dictionary<NodeRecord, int>();
        for (var i = 0; i < components.Count; i++)
        {
            foreach (var node in components[i]) componentOf[node] = i;
        }

        var outgoing = new List<HashSet<int>>();
        var indegree = new int[components.Count];
        for (var i = 0; i < components.Count; i++) outgoing.Add(new HashSet<int>());
        foreach (var node in document.Nodes)
        {
            var from = componentOf[node];
            foreach (var edge in node.Edges)
            {
                if (edge.Dynamic || edge.MissingTarget) continue;
                if (!_byId.TryGetValue(edge.ToId, out var target)) continue;
                var to = componentOf[target];
                if (to == from) continue;
                if (outgoing[from].Add(to)) indegree[to]++;
            }
        }

        var componentLayer = new int[components.Count];
        var queue = new Queue<int>();
        for (var i = 0; i < components.Count; i++)
        {
            if (indegree[i] == 0) queue.Enqueue(i);
        }
        while (queue.Count > 0)
        {
            var from = queue.Dequeue();
            foreach (var to in outgoing[from])
            {
                componentLayer[to] = Math.Max(componentLayer[to],
                    Math.Min(componentLayer[from] + 1, 12));
                if (--indegree[to] == 0) queue.Enqueue(to);
            }
        }

        var result = new Dictionary<NodeRecord, int>();
        for (var i = 0; i < components.Count; i++)
        {
            foreach (var node in components[i]) result[node] = componentLayer[i];
        }
        return result;
    }

    private Dictionary<NodeRecord, int> ComputeBfsLayers(GraphDocument document)
    {
        var layers = new Dictionary<NodeRecord, int>();
        foreach (var node in document.Nodes) layers[node] = 0;

        var queue = new Queue<NodeRecord>();
        var visited = new HashSet<NodeRecord>();
        foreach (var entry in document.Nodes.Where(n => n.Entry))
        {
            visited.Add(entry);
            queue.Enqueue(entry);
        }
        if (queue.Count == 0 && document.Nodes.Count > 0)
        {
            visited.Add(document.Nodes[0]);
            queue.Enqueue(document.Nodes[0]);
        }

        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            foreach (var edge in node.Edges)
            {
                if (edge.Dynamic || edge.MissingTarget) continue;
                if (!_byId.TryGetValue(edge.ToId, out var target)) continue;
                if (!visited.Add(target)) continue;
                layers[target] = Math.Min(layers[node] + 1, 12);
                queue.Enqueue(target);
            }
        }
        return layers;
    }

    private void Layout(GraphDocument document)
    {
        // Collapse strongly connected components before layering. A cycle is
        // one visual unit; its members must not be spread over many layers.
        var layers = ComputeSccLayers(document);

        // Layered layout with one barycenter pass. This is deliberately a
        // small heuristic, but it removes the worst orderings in dense DAGs.
        var layerLists = document.Nodes
            .GroupBy(n => layers[n])
            .OrderBy(g => g.Key)
            .Select(g => g
                .OrderByDescending(n => n.Entry)
                .ThenBy(n => n.Id, StringComparer.OrdinalIgnoreCase)
                .ToList())
            .ToList();

        var predecessors = new Dictionary<NodeRecord, List<NodeRecord>>();
        foreach (var node in document.Nodes) predecessors[node] = new List<NodeRecord>();
        foreach (var node in document.Nodes)
        {
            foreach (var edge in node.Edges)
            {
                if (edge.Dynamic || edge.MissingTarget) continue;
                if (_byId.TryGetValue(edge.ToId, out var target) && !ReferenceEquals(target, node))
                {
                    predecessors[target].Add(node);
                }
            }
        }

        for (var pass = 0; pass < 2; pass++)
        {
            for (var li = 0; li < layerLists.Count; li++)
            {
                var positions = new Dictionary<NodeRecord, int>();
                for (var i = 0; i < layerLists[li].Count; i++)
                {
                    positions[layerLists[li][i]] = i;
                }

                var ordered = layerLists[li]
                    .Select((node, index) =>
                    {
                        var scores = predecessors[node]
                            .Where(p => positions.ContainsKey(p))
                            .Select(p => (double)positions[p])
                            .ToList();
                        var score = node.Entry ? -1.0 :
                            (scores.Count == 0 ? double.MaxValue : scores.Average());
                        return (Node: node, Score: score, Index: index);
                    })
                    .OrderBy(x => x.Score)
                    .ThenBy(x => x.Index)
                    .Select(x => x.Node)
                    .ToList();
                layerLists[li] = ordered;
            }
        }

        for (var li = 0; li < layerLists.Count; li++)
        {
            var row = 0;
            foreach (var node in layerLists[li])
            {
                var x = MarginX + li * LayerGap;
                var y = MarginY + row * RowGap;
                if (_manualPositions.TryGetValue(node, out var manual))
                {
                    x = manual.X;
                    y = manual.Y;
                }
                _rects[node] = new Rect(x, y, NodeWidth, NodeHeight);
                row++;
            }
        }
    }

    private bool IsNodeVisible(NodeRecord node) =>
        _visible.Contains(node) && !IsCollapsed(node);

    private bool IsCollapsed(NodeRecord node) =>
        node != null && !string.IsNullOrEmpty(node.Cluster) &&
        _collapsedClusters.Contains(node.Cluster);

    private bool IsClusterVisible(string cluster) =>
        !string.IsNullOrEmpty(cluster) && _clusterRects.ContainsKey(cluster);

    private Rect? EndpointRect(NodeRecord node)
    {
        if (node == null) return null;
        if (IsCollapsed(node) && _clusterRects.TryGetValue(node.Cluster, out var clusterRect))
        {
            return clusterRect;
        }
        if (!_visible.Contains(node) || !_rects.TryGetValue(node, out var rect))
        {
            return null;
        }
        return rect;
    }

    private void RebuildClusterRects()
    {
        _clusterRects.Clear();
        if (_document == null) return;

        foreach (var group in _document.Nodes
                     .Where(n => IsCollapsed(n))
                     .GroupBy(n => n.Cluster))
        {
            var members = group.Where(n => _visible.Contains(n)).ToList();
            if (members.Count == 0) continue;

            var bounds = Rect.Empty;
            foreach (var member in members)
            {
                if (_rects.TryGetValue(member, out var rect)) bounds.Union(rect);
            }
            if (bounds.IsEmpty) continue;

            const double w = 190;
            const double h = 58;
            _clusterRects[group.Key] = new Rect(
                bounds.X + bounds.Width / 2 - w / 2,
                bounds.Y + bounds.Height / 2 - h / 2,
                w, h);
        }
    }

    private void DrawClusterCard(DrawingContext dc, ThemePalette palette, string cluster, Rect world)
    {
        var rect = ToScreen(world);
        var pen = new Pen(palette.Accent, 2.0);
        dc.DrawRoundedRectangle(palette.NodeFill, pen, rect, 6 * _zoom, 6 * _zoom);
        var count = _document?.Nodes.Count(n => n.Cluster == cluster) ?? 0;
        var title = Text($"{cluster}（{count}）", 13 * _zoom,
            FontWeights.SemiBold, palette.TextPrimary);
        title.MaxTextWidth = Math.Max(4, rect.Width - 20 * _zoom);
        title.Trimming = TextTrimming.CharacterEllipsis;
        dc.DrawText(title, new Point(rect.Left + 10 * _zoom, rect.Top + 8 * _zoom));
        if (_zoom >= 0.5)
        {
            var sub = Text("已折叠 · 双击展开", 9.5 * _zoom,
                FontWeights.Normal, palette.TextMuted);
            sub.MaxTextWidth = Math.Max(4, rect.Width - 20 * _zoom);
            sub.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(sub, new Point(rect.Left + 10 * _zoom, rect.Top + 30 * _zoom));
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

        if (_visible.Count == 0)
        {
            DrawCenteredText(dc, "没有匹配的结点", palette.TextMuted, 18);
            return;
        }

        var drawnEdges = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in _document.Nodes)
        {
            if (!_visible.Contains(node)) continue;
            foreach (var edge in node.Edges)
            {
                var endpoint = IsCollapsed(node) ? node.Cluster : node.Id;
                var key = endpoint + "->" + (edge.ToId ?? (edge.Dynamic ? "*dynamic*" : "*missing*"));
                if (!drawnEdges.Add(key)) continue;
                DrawEdge(dc, palette, node, edge);
            }
        }

        foreach (var node in _document.Nodes)
        {
            if (!IsNodeVisible(node)) continue;
            if (_rects.TryGetValue(node, out var world))
            {
                DrawNode(dc, palette, node, world);
            }
        }

        foreach (var pair in _clusterRects)
        {
            DrawClusterCard(dc, palette, pair.Key, pair.Value);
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
        var useVisible = _fitVisible && _visible.Count > 0;
        foreach (var pair in _rects)
        {
            if (useVisible && !_visible.Contains(pair.Key)) continue;
            if (IsCollapsed(pair.Key)) continue;
            bounds.Union(pair.Value);
        }
        foreach (var rect in _clusterRects.Values)
        {
            bounds.Union(rect);
        }
        if (bounds.IsEmpty) return;

        var availableW = Math.Max(100, ActualWidth - 80);
        var availableH = Math.Max(100, ActualHeight - 80);
        _zoom = Math.Clamp(Math.Min(availableW / bounds.Width, availableH / bounds.Height), 0.08, 1.15);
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
        var fromWorld = EndpointRect(from);
        if (!fromWorld.HasValue) return;
        if (!_visible.Contains(from)) return;

        var start = ToScreen(new Point(fromWorld.Value.Right,
            fromWorld.Value.Top + fromWorld.Value.Height / 2));
        Point end;
        NodeRecord target = null;
        var missing = edge.MissingTarget || edge.Dynamic;
        var color = edge.MissingTarget ? palette.EdgeMissing :
                    edge.Dynamic ? palette.EdgeDynamic : palette.Edge;

        if (edge.MissingTarget)
        {
            end = new Point(start.X + 70 * _zoom, start.Y);
        }
        else if (edge.Dynamic || !_byId.TryGetValue(edge.ToId, out target) ||
                 target == null)
        {
            end = new Point(start.X + 70 * _zoom, start.Y);
        }
        else
        {
            if (IsCollapsed(from) && IsCollapsed(target) && from.Cluster == target.Cluster)
            {
                return;
            }
            var targetWorld = EndpointRect(target);
            if (!targetWorld.HasValue) return;
            end = ToScreen(new Point(targetWorld.Value.Left,
                targetWorld.Value.Top + targetWorld.Value.Height / 2));
        }

        var incident = _selected != null &&
                       (ReferenceEquals(from, _selected) || ReferenceEquals(target, _selected));
        if (_selected != null && incident)
        {
            color = palette.Selected;
        }
        var dim = _selected != null && !incident;
        if (dim) dc.PushOpacity(0.18);

        var pen = new Pen(color, ((missing ? 1.4 : 1.2) + (incident ? 0.8 : 0)) * _zoom)
        {
            DashStyle = edge.Dynamic || edge.MissingTarget
                ? new DashStyle(new double[] { 5, 4 }, 0)
                : DashStyles.Solid,
        };
        dc.DrawLine(pen, start, end);
        DrawArrow(dc, color, start, end, _zoom);

        if (dim) dc.Pop();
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
        var selected = ReferenceEquals(node, _selected);
        var neighbor = _selected != null && _neighbors.Contains(node);
        var dim = _selected != null && !neighbor;
        if (dim) dc.PushOpacity(0.28);

        var rect = ToScreen(world);
        var border = selected ? palette.Selected :
                     neighbor ? palette.Accent :
                     node.Duplicate ? palette.Duplicate : palette.NodeBorder;
        var pen = new Pen(border, selected ? 2.6 : (neighbor ? 1.8 : 1.2));
        dc.DrawRoundedRectangle(palette.NodeFill, pen, rect, 6 * _zoom, 6 * _zoom);

        if (node.Entry)
        {
            dc.DrawEllipse(palette.Accent, null,
                new Point(rect.Left + 10 * _zoom, rect.Top + 10 * _zoom),
                4 * _zoom, 4 * _zoom);
        }
        if (node.Terminal)
        {
            dc.DrawRectangle(palette.Warning, null,
                new Rect(rect.Right - 14 * _zoom, rect.Top + 8 * _zoom,
                    7 * _zoom, 7 * _zoom));
        }

        var padX = 12 * _zoom;
        var padY = 6 * _zoom;
        var idText = Text(node.Id, 13 * _zoom, FontWeights.SemiBold, palette.TextPrimary);
        idText.MaxTextWidth = Math.Max(4, rect.Width - 24 * _zoom);
        idText.Trimming = TextTrimming.CharacterEllipsis;
        dc.DrawText(idText, new Point(rect.Left + padX, rect.Top + padY));

        if (_zoom >= 0.5 && !string.IsNullOrWhiteSpace(node.Subtitle))
        {
            var sub = Text(node.Subtitle, 10.5 * _zoom, FontWeights.Normal, palette.TextMuted);
            sub.MaxTextWidth = Math.Max(4, rect.Width - 24 * _zoom);
            sub.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(sub, new Point(rect.Left + padX, rect.Top + 30 * _zoom));
        }

        if (_zoom >= 0.5 && node.HasMissingTarget)
        {
            var warn = Text("missing target", 9 * _zoom, FontWeights.Normal, palette.Error);
            dc.DrawText(warn, new Point(rect.Left + padX, rect.Bottom - 15 * _zoom));
        }

        if (dim) dc.Pop();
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
            if (!IsNodeVisible(node)) continue;
            if (_rects.TryGetValue(node, out var world) && ToScreen(world).Contains(point))
            {
                return node;
            }
        }
        return null;
    }

    private string HitTestCluster(Point point)
    {
        foreach (var pair in _clusterRects)
        {
            if (ToScreen(pair.Value).Contains(point)) return pair.Key;
        }
        return null;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var pos = e.GetPosition(this);
        var before = new Point((pos.X - _pan.X) / _zoom, (pos.Y - _pan.Y) / _zoom);
        _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.12 : 1 / 1.12), 0.08, 3.0);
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
                _dragNode = null;
                ReleaseMouseCapture();
                SetSelection(activated, notify: true);
                NodeActivated?.Invoke(activated);
                e.Handled = true;
                return;
            }

            var cluster = HitTestCluster(pos);
            if (cluster != null)
            {
                _panning = false;
                ReleaseMouseCapture();
                SetClusterCollapsed(cluster, false);
                e.Handled = true;
                return;
            }
        }

        var hit = HitTestNode(pos);
        if (hit != null)
        {
            SetSelection(hit, notify: true);
            if (!_layoutLocked)
            {
                _dragNode = hit;
                _dragStart = pos;
                _dragOrigin = _rects[hit].TopLeft;
                _dragMoved = false;
                CaptureMouse();
            }
            e.Handled = true;
            return;
        }

        if (_selected != null)
        {
            SetSelection(null, notify: true);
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
        if (_dragNode != null)
        {
            var pos = e.GetPosition(this);
            var dx = pos.X - _dragStart.X;
            var dy = pos.Y - _dragStart.Y;
            if (!_dragMoved && Math.Abs(dx) + Math.Abs(dy) < 3) return;
            if (!_dragMoved) PushUndo();
            _dragMoved = true;
            var world = new Point(
                _dragOrigin.X + dx / _zoom,
                _dragOrigin.Y + dy / _zoom);
            _manualPositions[_dragNode] = world;
            _rects[_dragNode] = new Rect(world.X, world.Y, NodeWidth, NodeHeight);
            RebuildClusterRects();
            InvalidateVisual();
            return;
        }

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
        if (_dragNode != null)
        {
            var moved = _dragMoved;
            _dragNode = null;
            _dragMoved = false;
            ReleaseMouseCapture();
            if (moved) LayoutChanged?.Invoke();
            e.Handled = true;
            return;
        }
        if (_panning)
        {
            _panning = false;
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }
}
