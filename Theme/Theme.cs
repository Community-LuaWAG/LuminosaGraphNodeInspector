using System;
using System.Windows;
using System.Windows.Media;

namespace LuminosaGraphNodeInspector.Theme;

internal enum ThemeMode
{
    Light,
    Dark,
}

internal sealed class ThemePalette
{
    public Brush AppBackground;
    public Brush PanelBackground;
    public Brush PanelBorder;
    public Brush TextPrimary;
    public Brush TextMuted;
    public Brush Accent;

    public Brush GraphBackground;
    public Brush GraphGrid;
    public Brush NodeFill;
    public Brush NodeBorder;
    public Brush Edge;
    public Brush EdgeDynamic;
    public Brush EdgeMissing;
    public Brush Selected;
    public Brush Duplicate;
    public Brush Error;
    public Brush Warning;

    public Brush SyntaxComment;
    public Brush SyntaxString;
    public Brush SyntaxNumber;
    public Brush SyntaxKeyword;
    public Brush SyntaxOperator;
    public Brush LineNumber;

    public static ThemePalette Create(ThemeMode mode)
    {
        if (mode == ThemeMode.Dark)
        {
            return new ThemePalette
            {
                AppBackground = Brush("#1E1E1E"),
                PanelBackground = Brush("#252526"),
                PanelBorder = Brush("#3F3F46"),
                TextPrimary = Brush("#F1F1F1"),
                TextMuted = Brush("#A0A0A0"),
                Accent = Brush("#4FC3F7"),
                GraphBackground = Brush("#181818"),
                GraphGrid = Brush("#2A2A2A"),
                NodeFill = Brush("#2D2D30"),
                NodeBorder = Brush("#5A5A60"),
                Edge = Brush("#8A8A90"),
                EdgeDynamic = Brush("#B39DDB"),
                EdgeMissing = Brush("#EF5350"),
                Selected = Brush("#FFD54F"),
                Duplicate = Brush("#FF6B6B"),
                Error = Brush("#EF5350"),
                Warning = Brush("#FFB74D"),
                SyntaxComment = Brush("#6A9955"),
                SyntaxString = Brush("#CE9178"),
                SyntaxNumber = Brush("#B5CEA8"),
                SyntaxKeyword = Brush("#569CD6"),
                SyntaxOperator = Brush("#D4D4D4"),
                LineNumber = Brush("#858585"),
            };
        }

        return new ThemePalette
        {
            AppBackground = Brush("#FAFAFA"),
            PanelBackground = Brush("#F0F0F0"),
            PanelBorder = Brush("#D0D0D0"),
            TextPrimary = Brush("#1E1E1E"),
            TextMuted = Brush("#666666"),
            Accent = Brush("#0277BD"),
            GraphBackground = Brush("#FFFFFF"),
            GraphGrid = Brush("#E8E8E8"),
            NodeFill = Brush("#FFFFFF"),
            NodeBorder = Brush("#B0B0B0"),
            Edge = Brush("#707070"),
            EdgeDynamic = Brush("#7E57C2"),
            EdgeMissing = Brush("#D32F2F"),
            Selected = Brush("#F9A825"),
            Duplicate = Brush("#C62828"),
            Error = Brush("#D32F2F"),
            Warning = Brush("#EF6C00"),
            SyntaxComment = Brush("#008000"),
            SyntaxString = Brush("#A31515"),
            SyntaxNumber = Brush("#098658"),
            SyntaxKeyword = Brush("#0000FF"),
            SyntaxOperator = Brush("#333333"),
            LineNumber = Brush("#999999"),
        };
    }

    private static Brush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}

internal static class ThemeService
{
    internal static ThemeMode Mode { get; private set; } = ThemeMode.Dark;
    internal static ThemePalette Palette { get; private set; } = ThemePalette.Create(ThemeMode.Dark);

    internal static event Action ThemeChanged;

    internal static void Apply(ThemeMode mode)
    {
        Mode = mode;
        Palette = ThemePalette.Create(mode);
        ThemeChanged?.Invoke();
    }

    internal static void Toggle()
    {
        Apply(Mode == ThemeMode.Dark ? ThemeMode.Light : ThemeMode.Dark);
    }
}
