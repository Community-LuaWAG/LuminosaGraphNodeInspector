using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using LuminosaGraphNodeInspector.Scan;

namespace LuminosaGraphNodeInspector.Settings;

internal static class ScanCache
{
    private const int CacheVersion = 3;

    private static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LuminosaGraphNodeInspector",
        "cache");

    internal static bool TryLoad(string nodeLua, string nodeModule, string luminosaRoot,
                                 IReadOnlyList<LayerPlan> layers, out string json)
    {
        json = null;
        try
        {
            var key = Key(nodeLua, nodeModule, luminosaRoot, layers);
            var path = Path.Combine(DirectoryPath, key + ".json");
            if (!File.Exists(path)) return false;
            json = File.ReadAllText(path);
            return !string.IsNullOrWhiteSpace(json);
        }
        catch
        {
            return false;
        }
    }

    internal static void Store(string nodeLua, string nodeModule, string luminosaRoot,
                               IReadOnlyList<LayerPlan> layers, string json)
    {
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var key = Key(nodeLua, nodeModule, luminosaRoot, layers);
            File.WriteAllText(Path.Combine(DirectoryPath, key + ".json"), json);
        }
        catch
        {
            // Cache failure must not affect a successful scan.
        }
    }

    internal static string Key(string nodeLua, string nodeModule, string luminosaRoot,
                               IReadOnlyList<LayerPlan> layers)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string value)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(value ?? ""));
            hash.AppendData(new byte[] { 0 });
        }

        Add("v" + CacheVersion);
        Add(Path.GetFullPath(nodeLua));
        Add(nodeModule ?? "");
        Add(Path.GetFullPath(luminosaRoot));
        foreach (var layer in layers)
        {
            Add(layer.Name);
            Add(layer.Message ?? "");
            foreach (var file in layer.Files)
            {
                Add(file.Path);
                Add(file.Source ?? "");
            }
            foreach (var module in layer.Modules)
            {
                Add(module.Path);
                Add(module.Source ?? "");
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}
