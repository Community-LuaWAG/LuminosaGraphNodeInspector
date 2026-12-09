using System;
using System.IO;
using System.Text.Json;
using LuminosaGraphNodeInspector.Theme;

namespace LuminosaGraphNodeInspector.Settings;

internal static class AppSettings
{
    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LuminosaGraphNodeInspector",
        "settings.json");

    internal static ThemeMode LoadTheme()
    {
        try
        {
            if (!File.Exists(FilePath)) return ThemeMode.Dark;
            using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
            if (doc.RootElement.TryGetProperty("theme", out var theme) &&
                theme.ValueKind == JsonValueKind.String)
            {
                return string.Equals(theme.GetString(), "light", StringComparison.OrdinalIgnoreCase)
                    ? ThemeMode.Light
                    : ThemeMode.Dark;
            }
        }
        catch
        {
            // A corrupt or unreadable settings file must never block startup.
        }
        return ThemeMode.Dark;
    }

    internal static void SaveTheme(ThemeMode mode)
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(new
            {
                version = 1,
                theme = mode == ThemeMode.Light ? "light" : "dark",
            });
            File.WriteAllText(FilePath, json);
        }
        catch
        {
            // Settings are a convenience; failure must not break the tool.
        }
    }
}
