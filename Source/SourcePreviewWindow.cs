using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using LuminosaGraphNodeInspector.Model;
using LuminosaGraphNodeInspector.Theme;

namespace LuminosaGraphNodeInspector.Source;

internal sealed class SourcePreviewWindow : Window
{
    private readonly RichTextBox _text = new();
    private readonly string _resolvedPath;
    private Paragraph _targetParagraph;
    private int _targetLine;
    private List<LuaLine> _syntaxLines;

    internal SourcePreviewWindow(SourceLocation location, string projectRoot)
    {
        Title = "源码预览";
        Width = 980;
        Height = 720;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _resolvedPath = Resolve(location?.File, projectRoot);

        var root = new DockPanel();
        Content = root;

        var header = new Border
        {
            Padding = new Thickness(10, 6, 10, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var headerPanel = new DockPanel();
        header.Child = headerPanel;

        var copyPath = new Button
        {
            Content = "复制路径",
            Padding = new Thickness(12, 3, 12, 3),
            Margin = new Thickness(8, 0, 0, 0),
            IsEnabled = !string.IsNullOrEmpty(_resolvedPath),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "只复制文件路径；可直接粘贴到资源管理器地址栏",
        };
        copyPath.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(_resolvedPath)) return;
            try
            {
                Clipboard.SetText(_resolvedPath);
            }
            catch
            {
                // Clipboard may be locked by another process.
            }
        };
        DockPanel.SetDock(copyPath, Dock.Right);
        headerPanel.Children.Add(copyPath);

        var pathText = new TextBlock
        {
            Text = string.IsNullOrEmpty(_resolvedPath)
                ? "（无源码位置）"
                : $"{_resolvedPath}  :  {Math.Max(1, location?.Line ?? 1)}",
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        headerPanel.Children.Add(pathText);

        _text.IsReadOnly = true;
        _text.IsReadOnlyCaretVisible = false;
        _text.FontFamily = new FontFamily("Consolas");
        _text.FontSize = 13;
        _text.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _text.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        _text.BorderThickness = new Thickness(0);
        _text.Padding = new Thickness(10);
        _text.ContextMenu = BuildContextMenu();
        root.Children.Add(_text);

        ThemeService.ThemeChanged += ApplyTheme;
        SourceInitialized += (_, _) => WindowTheme.Apply(this, ThemeService.Mode);
        Closed += (_, _) => ThemeService.ThemeChanged -= ApplyTheme;

        ApplyTheme();
        Load(location);
    }

    private static string Resolve(string file, string projectRoot)
    {
        if (string.IsNullOrWhiteSpace(file)) return null;
        if (Path.IsPathRooted(file)) return file;
        return string.IsNullOrEmpty(projectRoot)
            ? file
            : Path.GetFullPath(Path.Combine(projectRoot, file));
    }

    private void Load(SourceLocation location)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
        };
        _text.Document = doc;

        if (string.IsNullOrEmpty(_resolvedPath) || !File.Exists(_resolvedPath))
        {
            var p = new Paragraph(new Run("找不到源码文件：\n" + (_resolvedPath ?? "（无路径）")));
            doc.Blocks.Add(p);
            return;
        }

        string source;
        try
        {
            source = File.ReadAllText(_resolvedPath);
        }
        catch (Exception ex)
        {
            doc.Blocks.Add(new Paragraph(new Run("读取失败：" + ex.Message)));
            return;
        }

        _syntaxLines = LuaHighlighter.Highlight(source);
        _targetLine = Math.Clamp(location?.Line ?? 1, 1,
            Math.Max(1, _syntaxLines.Count));
        RenderDocument();
    }

    private void RenderDocument()
    {
        if (_syntaxLines == null) return;

        var p = ThemeService.Palette;
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
        };
        _targetParagraph = null;

        for (var i = 0; i < _syntaxLines.Count; i++)
        {
            var paragraph = new Paragraph
            {
                Margin = new Thickness(0),
                Padding = new Thickness(2, 0, 2, 0),
            };
            paragraph.Inlines.Add(new Run($"{i + 1,5}  ") { Foreground = p.LineNumber });

            foreach (var token in _syntaxLines[i].Tokens)
            {
                paragraph.Inlines.Add(new Run(token.Text)
                {
                    Foreground = ColorFor(token.Kind, p),
                });
            }

            if (i + 1 == _targetLine)
            {
                paragraph.Background = p.Selected;
                _targetParagraph = paragraph;
            }
            doc.Blocks.Add(paragraph);
        }

        _text.Document = doc;
        ScrollToTarget();
    }

    private static Brush ColorFor(LuaTokenKind kind, ThemePalette p) => kind switch
    {
        LuaTokenKind.Keyword => p.SyntaxKeyword,
        LuaTokenKind.String => p.SyntaxString,
        LuaTokenKind.Comment => p.SyntaxComment,
        LuaTokenKind.Number => p.SyntaxNumber,
        LuaTokenKind.Operator => p.SyntaxOperator,
        _ => p.TextPrimary,
    };

    private void ScrollToTarget()
    {
        var target = _targetLine;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                _text.ScrollToVerticalOffset(Math.Max(0, (target - 6) * 16.0));
            }
            catch
            {
                // 滚动失败不影响阅读。
            }
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();

        var copy = new MenuItem { Header = "复制路径:行" };
        copy.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(_resolvedPath)) return;
            try
            {
                Clipboard.SetText(_resolvedPath + ":" + Math.Max(1, _targetLine));
            }
            catch
            {
                // Clipboard may be locked by another process.
            }
        };
        menu.Items.Add(copy);

        var reveal = new MenuItem { Header = "在资源管理器中显示" };
        reveal.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(_resolvedPath) || !File.Exists(_resolvedPath)) return;
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe",
                    "/select,\"" + _resolvedPath + "\"") { UseShellExecute = true });
            }
            catch
            {
                // Explorer is optional.
            }
        };
        menu.Items.Add(reveal);

        var open = new MenuItem { Header = "用默认编辑器打开" };
        open.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(_resolvedPath) || !File.Exists(_resolvedPath)) return;
            try
            {
                Process.Start(new ProcessStartInfo(_resolvedPath) { UseShellExecute = true });
            }
            catch
            {
                // No default editor is a valid environment.
            }
        };
        menu.Items.Add(open);

        return menu;
    }

    private void ApplyTheme()
    {
        var p = ThemeService.Palette;
        Background = p.AppBackground;
        Foreground = p.TextPrimary;
        WindowTheme.Apply(this, ThemeService.Mode);

        if (_targetParagraph != null)
        {
            _targetParagraph.Background = p.Selected;
            _targetParagraph.Foreground = Brushes.Black;
        }
        if (_text.ContextMenu != null)
        {
            _text.ContextMenu.Background = p.PanelBackground;
            _text.ContextMenu.Foreground = p.TextPrimary;
            foreach (var item in _text.ContextMenu.Items)
            {
                if (item is MenuItem menuItem)
                {
                    menuItem.Background = p.PanelBackground;
                    menuItem.Foreground = p.TextPrimary;
                }
            }
        }

        if (Content is DockPanel dock)
        {
            foreach (var child in dock.Children)
            {
                if (child is Border border)
                {
                    border.Background = p.PanelBackground;
                    border.BorderBrush = p.PanelBorder;
                    if (border.Child is DockPanel header)
                    {
                        foreach (var item in header.Children)
                        {
                            if (item is TextBlock text) text.Foreground = p.TextPrimary;
                            if (item is Button button)
                            {
                                button.Background = p.PanelBackground;
                                button.Foreground = p.TextPrimary;
                                button.BorderBrush = p.PanelBorder;
                            }
                        }
                    }
                }
            }
        }

        _text.Background = p.GraphBackground;
        _text.Foreground = p.TextPrimary;
        if (_syntaxLines != null)
        {
            RenderDocument();
        }
    }
}
