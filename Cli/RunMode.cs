// =============================================================================
//  Cli/RunMode.cs
//
//  `--run` 模式：不开窗口，绑定一次 node.lua，把结果写成 JSON，退出。
//
//  用法：
//      LuminosaGraphNodeInspector.exe --run --node <node.lua> --module <模块名>
//          --luminosa <Luminosa目录> [--scan-root <项目脚本目录>] --out <json>
//
//  【为什么要有这个模式】GUI 每次"重新扫描"都会**再起一个自己**（子进程）：
//     · 超时可以直接杀进程（.NET 不能安全中止线程）
//     · Lua 段错误不会带走 UI
//     · 每次扫描天然是干净状态（正好就是"重新扫描"要的语义）
// =============================================================================

using System;
using System.IO;
using System.Text;
using System.Text.Json;
using LuminosaGraphNodeInspector.Lua;

namespace LuminosaGraphNodeInspector.Cli;

internal static class RunMode
{
    internal const int ExitOk = 0;
    internal const int ExitGraphError = 1;
    internal const int ExitToolMisuse = 2;

    /// <summary>是否是 `--run` 调用。</summary>
    internal static bool IsRun(string[] args)
    {
        return args.Length > 0 && args[0] == "--run";
    }

    /// <summary>执行一次提取。返回进程退出码。</summary>
    internal static int Execute(string[] args)
    {
        string node = null;
        string nodeModule = null;
        string luminosaRoot = null;
        string scanRoot = null;
        string events = null;
        string output = null;

        for (var i = 1; i < args.Length; ++i)
        {
            switch (args[i])
            {
                case "--node" when i + 1 < args.Length: node = args[++i]; break;
                case "--module" when i + 1 < args.Length: nodeModule = args[++i]; break;
                case "--luminosa" when i + 1 < args.Length: luminosaRoot = args[++i]; break;
                case "--scan-root" when i + 1 < args.Length: scanRoot = args[++i]; break;
                case "--events" when i + 1 < args.Length: events = args[++i]; break;
                case "--out" when i + 1 < args.Length: output = args[++i]; break;
                default:
                    return Fail($"无法识别的参数：{args[i]}");
            }
        }

        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(luminosaRoot) ||
            string.IsNullOrEmpty(nodeModule) || string.IsNullOrEmpty(output))
        {
            return Fail("用法：--run --node <node.lua> --module <模块名> --luminosa <Luminosa目录> [--scan-root <项目脚本目录>] --out <json>");
        }
        if (!File.Exists(node))
        {
            return Fail($"绑定的 node.lua 不存在：{node}");
        }
        if (!Directory.Exists(luminosaRoot))
        {
            return Fail($"Luminosa 目录不存在：{luminosaRoot}");
        }

        // 扫描计划（层序 + 排序 + 去重）在 C# 侧生成；Lua 只负责按清单加载
        if (!Scan.ProjectScan.TryResolveNode(node, out var actualLuminosa, out var actualModule) ||
            !string.Equals(Path.GetFullPath(actualLuminosa), Path.GetFullPath(luminosaRoot), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(actualModule, nodeModule, StringComparison.Ordinal))
        {
            return Fail("node.lua、模块名与 Luminosa 目录不匹配");
        }
        if (!string.IsNullOrWhiteSpace(scanRoot) && !Directory.Exists(scanRoot))
        {
            return Fail($"扫描目录不存在：{scanRoot}");
        }

        BootstrapResult result = null;
        var toolError = false;
        string json = null;
        try
        {
            var layers = Scan.ProjectScan.Build(Path.GetFullPath(luminosaRoot), nodeModule,
                string.IsNullOrWhiteSpace(scanRoot) ? null : Path.GetFullPath(scanRoot),
                Path.GetFullPath(node));
            if (Settings.ScanCache.TryLoad(Path.GetFullPath(node), nodeModule,
                    Path.GetFullPath(luminosaRoot), layers, out var cached))
            {
                json = cached;
            }
            else
            {
                result = Bootstrap.Run(Path.GetFullPath(node), nodeModule,
                    Path.GetFullPath(luminosaRoot), layers, events);
                if (result.Ok && !string.IsNullOrEmpty(result.RawJson))
                {
                    Settings.ScanCache.Store(Path.GetFullPath(node), nodeModule,
                        Path.GetFullPath(luminosaRoot), layers, result.RawJson);
                }
            }
        }
        catch (Exception ex)
        {
            toolError = true;
            result = new BootstrapResult { Ok = false, Error = ex.Message };
        }

        if (json == null)
        {
            json = result != null && result.Ok ? result.RawJson : "{\"ok\":false,\"tool_error\":"
                + (toolError ? "true" : "false") + ",\"error\":"
                + JsonEscape(result?.Error ?? "未知错误") + "}";
        }

        if (!string.IsNullOrEmpty(output))
        {
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(output));
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(output, json, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                return Fail($"写输出文件失败：{ex.Message}");
            }
        }
        if (result != null && !result.Ok)
        {
            return ExitToolMisuse;
        }
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("ok", out var graphOk) &&
               graphOk.ValueKind == JsonValueKind.True
            ? ExitOk
            : ExitGraphError;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return ExitToolMisuse;
    }

    private static string JsonEscape(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) { sb.Append("\\u").Append(((int)c).ToString("X4")); }
                    else { sb.Append(c); }
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
