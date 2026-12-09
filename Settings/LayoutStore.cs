using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace LuminosaGraphNodeInspector.Settings;

internal static class LayoutStore
{
    private static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LuminosaGraphNodeInspector",
        "layouts");

    private static string FilePath(string nodeLua)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(nodeLua)));
        return Path.Combine(DirectoryPath, Convert.ToHexString(bytes).ToLowerInvariant() + ".json");
    }

    internal static string PathForTests(string nodeLua) => FilePath(nodeLua);

    internal static IReadOnlyDictionary<string, Point> Load(string nodeLua)
    {
        try
        {
            var path = FilePath(nodeLua);
            if (!File.Exists(path)) return new Dictionary<string, Point>();
            var saved = JsonSerializer.Deserialize<Dictionary<string, SavedPoint>>(
                File.ReadAllText(path));
            var result = new Dictionary<string, Point>(StringComparer.Ordinal);
            if (saved == null) return result;
            foreach (var pair in saved)
            {
                result[pair.Key] = new Point(pair.Value.X, pair.Value.Y);
            }
            return result;
        }
        catch
        {
            return new Dictionary<string, Point>();
        }
    }

    internal static void Save(string nodeLua, IReadOnlyDictionary<string, Point> positions)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var data = new Dictionary<string, SavedPoint>(StringComparer.Ordinal);
            foreach (var pair in positions)
            {
                data[pair.Key] = new SavedPoint { X = pair.Value.X, Y = pair.Value.Y };
            }
            File.WriteAllText(FilePath(nodeLua),
                JsonSerializer.Serialize(data));
        }
        catch
        {
            // Layout persistence is a convenience; failure must not break the UI.
        }
    }

    private sealed class SavedPoint
    {
        public double X { get; set; }
        public double Y { get; set; }
    }
}
