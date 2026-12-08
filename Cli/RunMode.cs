// =============================================================================
//  Cli/RunMode.cs
//
//  `--run` 模式：不开窗口，绑定一次 Lumi.node，把结果写成 JSON，退出。
//
//  用法：
//      LuminosaGraphNodeInspector.exe --run --node <node.lua> --root <项目根> --out <json>
//
//  【为什么要有这个模式】GUI 每次"重新扫描"都会**再起一个自己**（子进程）：
//     · 超时可以直接杀进程（.NET 不能安全中止线程）
//     · Lua 段错误不会带走 UI
//     · 每次扫描天然是干净状态（正好就是"重新扫描"要的语义）
// =============================================================================

using System;
using System.IO;
using System.Text;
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
        string root = null;
        string output = null;

        for (var i = 1; i < args.Length; ++i)
        {
            switch (args[i])
            {
                case "--node" when i + 1 < args.Length: node = args[++i]; break;
                case "--root" when i + 1 < args.Length: root = args[++i]; break;
                case "--out" when i + 1 < args.Length: output = args[++i]; break;
                default:
                    return Fail($"无法识别的参数：{args[i]}");
            }
        }

        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(root))
        {
            return Fail("用法：--run --node <node.lua> --root <项目根> [--out <json>]");
        }
        if (!File.Exists(node))
        {
            return Fail($"绑定的 node.lua 不存在：{node}");
        }
        if (!Directory.Exists(root))
        {
            return Fail($"项目根不存在：{root}");
        }

        // 扫描计划（层序 + 排序 + 去重）在 C# 侧生成；Lua 只负责按清单加载
        var layers = Scan.ProjectScan.Build(Path.GetFullPath(root), Path.GetFullPath(node));
        var result = Bootstrap.Run(Path.GetFullPath(node), Path.GetFullPath(root), layers);

        var json = result.Ok ? result.RawJson : "{\"ok\":false,\"error\":"
            + JsonEscape(result.Error ?? "未知错误") + "}";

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
        else
        {
            // 没有 --out 就打到 stdout（GUI 模式下无控制台，但命令行调用可见）
            Console.Out.Write(json);
        }

        return result.Ok ? ExitOk : ExitToolMisuse;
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
