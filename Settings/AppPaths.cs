using System;
using System.IO;

namespace LuminosaGraphNodeInspector.Settings;

internal static class AppPaths
{
    internal static string Root => AppContext.BaseDirectory;

    internal static string Combine(params string[] parts)
    {
        var path = Root;
        foreach (var part in parts)
        {
            path = Path.Combine(path, part);
        }
        return path;
    }
}
