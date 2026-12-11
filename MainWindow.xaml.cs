// =============================================================================
//  MainWindow.xaml.cs —— 绑定 + 按层序扫描 + 拓扑图 + 源码预览 + 主题
//
//  流程：
//    ① 选 node.lua（校验文件名 + 反推项目根）
//    ② 起子进程扫描（--run）→ 拿 JSON
//    ③ 填层状态面板 / 统计 / 失败清单
// =============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using LuminosaGraphNodeInspector.Graph;
using LuminosaGraphNodeInspector.Lua;
using LuminosaGraphNodeInspector.Model;
using LuminosaGraphNodeInspector.Scan;
using LuminosaGraphNodeInspector.Settings;
using LuminosaGraphNodeInspector.Source;
using LuminosaGraphNodeInspector.Theme;
using Microsoft.Win32;

namespace LuminosaGraphNodeInspector;

public partial class MainWindow : Window
{
    private string _nodePath;
    private string _nodeModule;
    private string _luminosaRoot;
    private string _scanRoot;     // null = 自动查找邻近的 Project / Projects
    private string _pendingOpenPath;
    private string _pendingScanRoot;
    private bool _scanInProgress;
    private CancellationTokenSource _scanCts;
    private bool _syncingClusters;
    private bool _layoutLocked;
    private GraphDocument _document;
    private GraphDocument _provisional;
    private DispatcherTimer _provisionalTimer;
    private bool _provisionalDirty;
    private NodeRecord _selectedNode;
    private readonly Dictionary<string, LayerState> _layerStates = new(StringComparer.Ordinal);

    private sealed record LayerState(bool Present, int Files, int Loaded, int Failed, string Message);

    public MainWindow()
    {
        InitializeComponent();
        Graph.NodeSelected += OnNodeSelected;
        Graph.NodeActivated += OnNodeActivated;
        Graph.ClusterStateChanged += OnClusterStateChanged;
        Graph.LayoutChanged += OnLayoutChanged;
        _provisionalTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(120),
        };
        _provisionalTimer.Tick += (_, _) => RefreshProvisional();

        // Restore before subscribing; ApplyTheme is called explicitly once.
        ThemeService.Apply(AppSettings.LoadTheme());
        ThemeService.ThemeChanged += ApplyTheme;
        SourceInitialized += (_, _) => WindowTheme.Apply(this, ThemeService.Mode);
        Loaded += (_, _) => ApplyTheme();
        ApplyTheme();
    }

    private void OnToggleTheme(object sender, RoutedEventArgs e)
    {
        ThemeService.Toggle();
        AppSettings.SaveTheme(ThemeService.Mode);
    }

    private void OnFitGraph(object sender, RoutedEventArgs e)
    {
        Graph.FitToView();
    }

    private void OnResetLayout(object sender, RoutedEventArgs e)
    {
        Graph.ResetLayout();
        UndoLayoutButton.IsEnabled = Graph.CanUndoLayout;
    }

    private void OnUndoLayout(object sender, RoutedEventArgs e)
    {
        Graph.UndoLayout();
        UndoLayoutButton.IsEnabled = Graph.CanUndoLayout;
    }

    private void OnToggleLayoutLock(object sender, RoutedEventArgs e)
    {
        _layoutLocked = !_layoutLocked;
        Graph.SetLayoutLocked(_layoutLocked);
        LockLayoutButton.Content = _layoutLocked ? "解锁布局" : "锁定布局";
    }

    private void OnLayoutChanged()
    {
        if (!string.IsNullOrEmpty(_nodePath))
        {
            LayoutStore.Save(_nodePath, Graph.ExportLayout());
        }
        UndoLayoutButton.IsEnabled = Graph.CanUndoLayout;
    }

    private void OnClusterStateChanged(string cluster, bool collapsed)
    {
        if (_syncingClusters) return;
        foreach (var child in ClustersPanel.Children)
        {
            if (child is CheckBox cb && (string)cb.Tag == cluster)
            {
                _syncingClusters = true;
                cb.IsChecked = !collapsed;
                _syncingClusters = false;
                return;
            }
        }
    }

    private void OnFilterChanged(object sender, EventArgs e)
    {
        if (Graph == null) return;
        var kind = (KindFilter.SelectedItem as ComboBoxItem)?.Content as string;
        Graph.SetFilter(SearchBox.Text, kind);
        Dispatcher.BeginInvoke(new Action(() => Graph.FitToView()),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnFocusChanged(object sender, EventArgs e)
    {
        if (Graph == null) return;
        var depthText = (FocusDepthFilter.SelectedItem as ComboBoxItem)?.Content as string;
        if (int.TryParse(depthText, out var depth)) Graph.SetFocusDepth(depth);
        Graph.SetFocusEnabled(FocusCheckBox.IsChecked == true);
    }

    private void PopulateKinds(GraphDocument document)
    {
        KindFilter.Items.Clear();
        KindFilter.Items.Add(new ComboBoxItem { Content = "全部类型", IsSelected = true });
        var kinds = new List<string>();
        foreach (var node in document.Nodes)
        {
            if (!string.IsNullOrWhiteSpace(node.Kind) && !kinds.Contains(node.Kind))
            {
                kinds.Add(node.Kind);
            }
        }
        kinds.Sort(StringComparer.OrdinalIgnoreCase);
        foreach (var kind in kinds)
        {
            KindFilter.Items.Add(new ComboBoxItem { Content = kind });
        }
        KindFilter.SelectedIndex = 0;
    }

    private void PopulateClusters(GraphDocument document)
    {
        ClustersPanel.Children.Clear();
        var clusters = new List<string>();
        foreach (var node in document.Nodes)
        {
            if (!string.IsNullOrWhiteSpace(node.Cluster) && !clusters.Contains(node.Cluster))
            {
                clusters.Add(node.Cluster);
            }
        }
        clusters.Sort(StringComparer.OrdinalIgnoreCase);

        foreach (var cluster in clusters)
        {
            var count = document.Nodes.Count(n => n.Cluster == cluster);
            var cb = new CheckBox
            {
                Content = $"{cluster}（{count}）",
                IsChecked = true,
                Tag = cluster,
                Margin = new Thickness(0, 2, 0, 2),
                Foreground = ThemeService.Palette.TextPrimary,
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            var captured = cluster;
            cb.Checked += (_, _) =>
            {
                if (!_syncingClusters) Graph.SetClusterCollapsed(captured, false);
            };
            cb.Unchecked += (_, _) =>
            {
                if (!_syncingClusters) Graph.SetClusterCollapsed(captured, true);
            };
            ClustersPanel.Children.Add(cb);
        }
    }

    private void OnNodeSelected(NodeRecord node)
    {
        _selectedNode = node;
        if (node == null)
        {
            SelectedIdText.Text = "未选中";
            SelectedMetaText.Text = "";
            DuplicateText.Text = "";
            SelectedSourceText.Text = "";
            EdgesCountText.Text = "0 条";
            EdgesList.ItemsSource = null;
            OpenSourceButton.IsEnabled = false;
            return;
        }

        SelectedIdText.Text = node.Id;
        var flags = new List<string>();
        if (node.Entry) flags.Add("entry");
        if (node.Terminal) flags.Add("terminal");
        if (node.Duplicate) flags.Add("duplicate");
        if (node.HasDynamicEdge) flags.Add("dynamic edge");
        if (node.HasMissingTarget) flags.Add("missing target");

        SelectedMetaText.Text = (node.Subtitle ?? "") +
                                (flags.Count > 0 ? "\n" + string.Join(" · ", flags) : "");

        var sameId = _document?.Nodes.Where(n => n.Id == node.Id).ToList() ?? new List<NodeRecord>();
        if (sameId.Count > 1)
        {
            var lines = new List<string> { "同名结点：" };
            foreach (var duplicate in sameId)
            {
                var where = duplicate.Source != null && duplicate.Source.IsKnown
                    ? duplicate.Source.File + ":" + duplicate.Source.Line
                    : "无源码位置";
                lines.Add("• " + where);
            }
            DuplicateText.Text = string.Join("\n", lines);
        }
        else
        {
            DuplicateText.Text = "";
        }

        SelectedSourceText.Text = node.Source != null && node.Source.IsKnown
            ? $"源码：{node.Source.File}:{node.Source.Line}"
            : "源码：无位置";
        OpenSourceButton.IsEnabled = node.Source != null && node.Source.IsKnown;

        var edges = new List<string>();
        foreach (var edge in node.Edges)
        {
            if (edge.Dynamic)
            {
                edges.Add("→ 动态边（运行时决定）");
            }
            else if (edge.MissingTarget)
            {
                edges.Add("→ " + (edge.ToId ?? "?") + "（目标缺失）");
            }
            else
            {
                edges.Add("→ " + edge.ToId);
            }
        }
        EdgesList.ItemsSource = edges;
        EdgesCountText.Text = edges.Count + " 条";
    }

    private void OnNodeActivated(NodeRecord node)
    {
        if (node?.Source == null || !node.Source.IsKnown)
        {
            MessageBox.Show(this, "这个结点没有可用的源码位置。", "没有源码位置",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var window = new SourcePreviewWindow(node.Source, _luminosaRoot) { Owner = this };
        window.ShowDialog();
    }

    private void OnOpenSelectedSource(object sender, RoutedEventArgs e)
    {
        OnNodeActivated(_selectedNode);
    }

    // -------------------------------------------------------------------------
    //  绑定 + 扫描（§6.4.1 / §6.4.2）
    // -------------------------------------------------------------------------
    private void OnBindNode(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择结点契约 node.lua",
            Filter = "node.lua|node.lua|Lua 文件 (*.lua)|*.lua|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var path = Path.GetFullPath(dialog.FileName);
        if (!string.Equals(Path.GetFileName(path), "node.lua", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this,
                "选中的文件不叫 node.lua。",
                "绑定的不是 node.lua", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!ProjectScan.TryResolveNode(path, out var luminosaRoot, out var nodeModule))
        {
            MessageBox.Show(this,
                "无法从路径反推出 Luminosa 目录和模块名。\n\n结点契约文件必须位于名为 Luminosa 的目录中。",
                "路径不符约定", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _nodePath = path;
        _nodeModule = nodeModule;
        _luminosaRoot = luminosaRoot;
        _scanRoot = null;
        SetBindingText(path);
        ScanRootButton.IsEnabled = true;
        DoScan();
    }

    private void OnPickScanRoot(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择要扫描的项目脚本目录（默认自动查找 Project / Projects）",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }
        _scanRoot = Path.GetFullPath(dialog.FolderName);
        StatusText.Text = "扫描目录：" + _scanRoot;
        DoScan();
    }

    private void OnRescan(object sender, RoutedEventArgs e) => DoScan();

    private void OnCancelScan(object sender, RoutedEventArgs e)
    {
        _scanCts?.Cancel();
        StatusText.Text = "正在取消扫描…";
    }

    /// <summary>
    /// 外部入口（`--open`）：直接绑定给定的 node.lua 并扫描一次。
    /// 校验规则与手动点按钮**完全相同**（同一条路径，不搞第二套）。
    /// </summary>
    public void OpenProject(string nodeLuaPath, string scanRoot = null)
    {
        if (_scanInProgress)
        {
            _pendingOpenPath = nodeLuaPath;
            _pendingScanRoot = scanRoot;
            return;
        }

        try
        {
            var path = Path.GetFullPath(nodeLuaPath);
            if (!string.Equals(Path.GetFileName(path), "node.lua", StringComparison.OrdinalIgnoreCase))
            {
                StatusText.Text = "--open 的文件不叫 node.lua：" + path;
                return;
            }
            if (!ProjectScan.TryResolveNode(path, out var luminosaRoot, out var nodeModule))
            {
                StatusText.Text = "--open 的路径不符约定：" + path;
                return;
            }
            if (!string.IsNullOrWhiteSpace(scanRoot) && !Directory.Exists(scanRoot))
            {
                StatusText.Text = "--scan-root 目录不存在：" + scanRoot;
                return;
            }

            _nodePath = path;
            _nodeModule = nodeModule;
            _luminosaRoot = luminosaRoot;
            _scanRoot = string.IsNullOrWhiteSpace(scanRoot) ? null : Path.GetFullPath(scanRoot);
            SetBindingText(path);
            ScanRootButton.IsEnabled = true;
            DoScan();
        }
        catch (Exception ex)
        {
            StatusText.Text = "--open 失败：" + ex.Message;
        }
    }

    // -------------------------------------------------------------------------
    //  扫描（子进程）
    // -------------------------------------------------------------------------
    private async void DoScan()
    {
        if (_nodePath == null || _scanInProgress)
        {
            return;
        }

        _scanInProgress = true;
        _scanCts = new CancellationTokenSource();
        var token = _scanCts.Token;
        _provisional = new GraphDocument
        {
            ProjectRoot = _luminosaRoot,
            NodeModulePath = _nodePath,
            NodeModuleName = _nodeModule,
        };
        _provisionalDirty = false;
        _provisionalTimer.Stop();
        RescanButton.IsEnabled = false;
        BindButton.IsEnabled = false;
        ScanRootButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        ScanProgress.Visibility = Visibility.Visible;
        StatusText.Text = "扫描中…";
        try
        {
            var luminosaRoot = _luminosaRoot;
            var nodePath = _nodePath;
            var nodeModule = _nodeModule;
            var scanRoot = _scanRoot;
            var outcome = await Task.Run(() =>
                ScanRunner.Run(luminosaRoot, nodePath, nodeModule, scanRoot,
                    ScanRunner.DefaultTimeoutMs, token,
                    ev => Dispatcher.BeginInvoke(new Action(() => OnScanEvent(ev)))));
            ApplyOutcome(outcome);
        }
        catch (Exception ex)
        {
            StatusText.Text = "扫描失败：" + ex.Message;
        }
        finally
        {
            _scanInProgress = false;
            _provisionalTimer.Stop();
            _scanCts?.Dispose();
            _scanCts = null;
            ScanProgress.Visibility = Visibility.Collapsed;
            CancelButton.IsEnabled = false;
            BindButton.IsEnabled = true;
            RescanButton.IsEnabled = true;
            ScanRootButton.IsEnabled = true;
            var pendingPath = _pendingOpenPath;
            var pendingRoot = _pendingScanRoot;
            _pendingOpenPath = null;
            _pendingScanRoot = null;
            if (pendingPath != null)
            {
                OpenProject(pendingPath, pendingRoot);
            }
        }
    }

    private void OnScanEvent(string raw)
    {
        if (_provisional == null) return;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var e = doc.RootElement;
            if (!e.TryGetProperty("type", out var type) || type.GetString() != "node") return;

            var node = new NodeRecord
            {
                Id = e.TryGetProperty("id", out var id) ? id.GetString() : "(no id)",
                Kind = e.TryGetProperty("kind", out var kind) ? kind.GetString() : null,
                Cluster = e.TryGetProperty("cluster", out var cluster) ? cluster.GetString() : null,
                Entry = e.TryGetProperty("entry", out var entry) && entry.ValueKind == JsonValueKind.True,
                Terminal = e.TryGetProperty("terminal", out var terminal) && terminal.ValueKind == JsonValueKind.True,
            };
            if (e.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.Object)
            {
                node.Source = new SourceLocation
                {
                    File = source.TryGetProperty("file", out var file) ? file.GetString() : null,
                    Line = source.TryGetProperty("line", out var line) && line.TryGetInt32(out var n) ? n : 0,
                };
            }
            if (e.TryGetProperty("edges", out var edges) && edges.ValueKind == JsonValueKind.Array)
            {
                foreach (var edgeElement in edges.EnumerateArray())
                {
                    var edge = new EdgeRecord
                    {
                        FromId = node.Id,
                        ToId = edgeElement.TryGetProperty("to", out var to) ? to.GetString() : null,
                        Dynamic = edgeElement.TryGetProperty("dynamic", out var dyn) &&
                                  dyn.ValueKind == JsonValueKind.True,
                    };
                    node.Edges.Add(edge);
                }
            }
            _provisional.Nodes.Add(node);
            _provisionalDirty = true;
            StatusText.Text = $"扫描中… 已发现 {_provisional.Nodes.Count} 个结点";
            if (!_provisionalTimer.IsEnabled) _provisionalTimer.Start();
        }
        catch
        {
            // A malformed streaming event is ignored; the final JSON remains authoritative.
        }
    }

    private void RefreshProvisional()
    {
        _provisionalTimer.Stop();
        if (!_provisionalDirty || _provisional == null) return;
        _provisionalDirty = false;
        Graph.SetDocument(_provisional);
        Graph.SetFilter(SearchBox.Text, (KindFilter.SelectedItem as ComboBoxItem)?.Content as string);
        OnNodeSelected(null);
    }

    private void ApplyOutcome(ScanOutcome outcome)
    {
        _provisionalTimer.Stop();
        _provisional = null;
        if (outcome.Cancelled)
        {
            StatusText.Text = "扫描已取消（保留上一次结果）";
            return;
        }

        if (!outcome.Started || outcome.Json == null)
        {
            // 失败 ⇒ 保留旧界面，只报原因（设计文档 §6.6.3）
            StatusText.Text = "扫描失败：" + (outcome.Error ?? "未知原因");
            FailuresCountText.Text = "扫描未完成";
            return;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(outcome.Json);
        }
        catch (Exception ex)
        {
            StatusText.Text = "扫描返回的不是合法 JSON：" + ex.Message;
            return;
        }

        using (doc)
        {
            var r = doc.RootElement;

            var graphOk = r.TryGetProperty("ok", out var okElement) &&
                          okElement.ValueKind == JsonValueKind.True;

            // ---- 绑定是否成功 ----
            var nodeModule = r.TryGetProperty("node_module", out var nm) && nm.ValueKind == JsonValueKind.True;
            if (!nodeModule)
            {
                var err = r.TryGetProperty("error", out var e) ? e.GetString() : "（没有错误信息）";
                var toolError = r.TryGetProperty("tool_error", out var toolErrorElement) &&
                                toolErrorElement.ValueKind == JsonValueKind.True;
                var title = toolError ? "扫描失败" : "绑定失败";
                StatusText.Text = title + "：" + err;
                FailuresCountText.Text = "未进入扫描";
                MessageBox.Show(this, title + "：\n" + err, title,
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            ResetLayers();

            // ---- 层状态 ----
            if (r.TryGetProperty("layers", out var layers) && layers.ValueKind == JsonValueKind.Array)
            {
                foreach (var layer in layers.EnumerateArray())
                {
                    var name = layer.TryGetProperty("name", out var n) ? n.GetString() : "?";
                    var present = layer.TryGetProperty("present", out var p) && p.ValueKind == JsonValueKind.True;
                    var files = layer.TryGetProperty("files", out var f) ? f.GetInt32() : 0;
                    var loaded = layer.TryGetProperty("loaded", out var l) ? l.GetInt32() : 0;
                    var failed = layer.TryGetProperty("failed", out var fd) ? fd.GetInt32() : 0;
                    var message = layer.TryGetProperty("message", out var mp) ? mp.GetString() : null;
                    SetLayer(textFor(name), name, present, files, loaded, failed, message);
                }
            }

            // ---- 统计 ----
            var nodes = 0;
            var edges = 0;
            var dynamic = 0;
            if (r.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.Object)
            {
                if (s.TryGetProperty("nodes", out var n2)) { nodes = n2.GetInt32(); }
                if (s.TryGetProperty("edges", out var e2)) { edges = e2.GetInt32(); }
                if (s.TryGetProperty("dynamic", out var d2)) { dynamic = d2.GetInt32(); }
            }
            SummaryText.Text = $"结点 {nodes} ／ 边 {edges} ／ 动态 {dynamic}";

            // ---- 失败清单 ----
            var failures = new List<string>();
            if (r.TryGetProperty("failures", out var fs) && fs.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in fs.EnumerateArray())
                {
                    var file = f.TryGetProperty("file", out var fp) ? Path.GetFileName(fp.GetString()) : "?";
                    var error = f.TryGetProperty("error", out var ep) ? ep.GetString() : "";
                    failures.Add(file + "：" + Trim(error, 120));
                }
            }
            FailuresList.ItemsSource = failures;
            FailuresCountText.Text = failures.Count == 0 ? "无" : (failures.Count + " 个");

            var document = GraphDocument.FromJson(r, _luminosaRoot, _nodePath, _nodeModule);
            document.Failures.AddRange(failures);
            document.Partial = document.Partial || failures.Count > 0;
            _document = document;
            WarningsList.ItemsSource = document.Warnings;
            WarningsCountText.Text = document.Warnings.Count == 0
                ? "无"
                : (document.Warnings.Count + " 个");
            PopulateKinds(document);
            PopulateClusters(document);
            SearchBox.Text = "";
            Graph.SetDocument(document);
            Graph.ApplyLayout(LayoutStore.Load(_nodePath));
            Graph.SetFilter("", null);
            Graph.SelectNode(null);
            UndoLayoutButton.IsEnabled = false;
            Dispatcher.BeginInvoke(new Action(() => Graph.FitToView()),
                System.Windows.Threading.DispatcherPriority.Loaded);
            OnNodeSelected(null);

            var warningText = document.Warnings.Count == 0
                ? ""
                : $"（{document.Warnings.Count} 个警告）";
            var scopeError = document.ScopeError;
            StatusText.Text = (document.GraphOk ? "扫描完成" + warningText :
                               document.Partial ? "扫描部分完成" : "扫描发现契约错误") +
                              (string.IsNullOrEmpty(scopeError) ? "" : "：" + scopeError) +
                              $"（退出码 {outcome.ExitCode}）：{nodes} 结点 ／ {edges} 边" +
                              (outcome.TimedOut ? "　超时" : "") +
                              $"　扫描耗时 {outcome.ElapsedMs} ms";
        }
    }

    private void ApplyTheme()
    {
        var p = ThemeService.Palette;
        WindowTheme.Apply(this, ThemeService.Mode);
        RootDock.Background = p.AppBackground;
        TopBar.Background = p.PanelBackground;
        TopBar.BorderBrush = p.PanelBorder;
        StatusBar.Background = p.PanelBackground;
        StatusBar.BorderBrush = p.PanelBorder;
        SideBar.Background = p.PanelBackground;
        SideBar.BorderBrush = p.PanelBorder;
        DetailBar.Background = p.PanelBackground;
        DetailBar.BorderBrush = p.PanelBorder;

        foreach (var text in FindVisualChildren<TextBlock>(this))
        {
            text.Foreground = p.TextPrimary;
        }

        StatusText.Foreground = p.TextPrimary;
        BindingText.Foreground = p.TextMuted;
        SummaryText.Foreground = p.TextPrimary;
        FailuresCountText.Foreground = p.TextMuted;
        WarningsCountText.Foreground = p.TextMuted;
        SelectedIdText.Foreground = p.TextPrimary;
        SelectedMetaText.Foreground = p.TextMuted;
        SelectedSourceText.Foreground = p.TextMuted;

        foreach (var button in new[] { BindButton, ScanRootButton, RescanButton, CancelButton, FitButton, ResetLayoutButton, UndoLayoutButton, LockLayoutButton, ThemeButton, OpenSourceButton })
        {
            button.Background = p.PanelBackground;
            button.Foreground = p.TextPrimary;
            button.BorderBrush = p.PanelBorder;
        }

        foreach (var list in new[] { FailuresList, WarningsList, EdgesList })
        {
            list.Background = p.GraphBackground;
            list.Foreground = p.TextPrimary;
            list.BorderBrush = p.PanelBorder;
        }

        Resources["InspectorTextPrimary"] = p.TextPrimary;
        Resources["InspectorScrollBackground"] = p.PanelBackground;
        Resources["InspectorScrollThumb"] = p.TextMuted;
        SearchBox.Background = p.GraphBackground;
        SearchBox.Foreground = p.TextPrimary;
        SearchBox.BorderBrush = p.PanelBorder;
        SearchBox.CaretBrush = p.TextPrimary;
        KindFilter.Background = p.GraphBackground;
        KindFilter.Foreground = p.TextPrimary;
        KindFilter.BorderBrush = p.PanelBorder;

        foreach (var child in ClustersPanel.Children)
        {
            if (child is CheckBox cb) cb.Foreground = p.TextPrimary;
        }
        FocusCheckBox.Foreground = p.TextPrimary;
        FocusDepthFilter.Background = p.GraphBackground;
        FocusDepthFilter.Foreground = p.TextPrimary;
        FocusDepthFilter.BorderBrush = p.PanelBorder;

        Graph.ApplyTheme();
        RenderLayerStates();
    }

    private void RenderLayerStates()
    {
        foreach (var name in new[] { "WagLib", "Lumi", "Nosa", "Project" })
        {
            RenderLayer(name);
        }
    }

    private void RenderLayer(string name)
    {
        var target = LayerText(name);
        if (target == null) return;

        var palette = ThemeService.Palette;
        if (!_layerStates.TryGetValue(name, out var state))
        {
            target.Text = name.PadRight(8) + "未扫描";
            target.Foreground = palette.TextMuted;
            return;
        }

        if (!string.IsNullOrEmpty(state.Message))
        {
            target.Text = name.PadRight(8) + state.Message;
            target.Foreground = palette.Warning;
            return;
        }

        if (!state.Present)
        {
            target.Text = name.PadRight(8) + "缺失";
            target.Foreground = palette.TextMuted;
            return;
        }

        if (state.Files == 0)
        {
            target.Text = name.PadRight(8) + "未发现结点声明";
            target.Foreground = palette.TextMuted;
            return;
        }

        var label = state.Failed == 0 ? "全部成功" :
                    (state.Failed == state.Files ? "全部失败" : "部分失败");
        target.Text = name.PadRight(8) + label +
                      $"（加载 {state.Loaded}/{state.Files}，失败 {state.Failed}）";
        target.Foreground = state.Failed == 0
            ? palette.Accent
            : (state.Failed == state.Files ? palette.Error : palette.Warning);
    }

    private TextBlock LayerText(string name) => name switch
    {
        "WagLib" => LayerWagLib,
        "Lumi" => LayerLumi,
        "Nosa" => LayerNosa,
        "Project" => LayerProject,
        _ => null,
    };

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent == null) yield break;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) yield return typed;
            foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }

    // -------------------------------------------------------------------------
    //  工具函数
    // -------------------------------------------------------------------------

    private static string textFor(string layerName) => layerName switch
    {
        "WagLib" => "WagLib",
        "Lumi" => "Lumi",
        "Nosa" => "Nosa",
        "Project" => "Project",
        _ => layerName,
    };

    /// <summary>
    /// 写一行的层状态。
    ///
    /// 【为什么用文字 + 颜色，而不是 ✅/⚠️/⬜/❌】实测：WPF 默认字体对这几个埃莫吉
    ///   字形覆盖不全，会渲染成方框。文字状态表意更稳，且对 CJK 字体友好。
    /// </summary>
    private void SetLayer(string tag, string name, bool present, int files, int loaded, int failed,
                          string message)
    {
        _layerStates[name] = new LayerState(present, files, loaded, failed, message);
        RenderLayer(name);
    }

    /// <summary>绑定行的显示：短路径 + 完整路径进 ToolTip（窗口装不下长路径）。</summary>
    private void SetBindingText(string path)
    {
        var parts = path.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);
        var shortName = parts.Length <= 4
            ? path
            : "…" + Path.DirectorySeparatorChar + string.Join(Path.DirectorySeparatorChar, parts[^4..]);
        BindingText.Text = "已绑定：" + shortName;
        BindingText.ToolTip = path;
    }

    private void ResetLayers()
    {
        _layerStates.Clear();
        LayerWagLib.Text = "WagLib   未扫描";
        LayerLumi.Text = "Lumi     未扫描";
        LayerNosa.Text = "Nosa     未扫描";
        LayerProject.Text = "Project  未扫描";
        SummaryText.Text = "结点 0 ／ 边 0 ／ 动态 0";
        FailuresCountText.Text = "无";
        FailuresList.ItemsSource = null;
        WarningsCountText.Text = "无";
        WarningsList.ItemsSource = null;
        ClustersPanel.Children.Clear();
        RenderLayerStates();
        _document = null;
        _selectedNode = null;
        OnNodeSelected(null);
        Graph.SetDocument(null);
    }

    private static string Trim(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) { return ""; }
        return s.Length <= max ? s : s.Substring(0, max) + "…";
    }
}
