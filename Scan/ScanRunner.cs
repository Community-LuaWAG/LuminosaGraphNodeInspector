// =============================================================================
//  Scan/ScanRunner.cs
//
//  起一个**自己**（`--run` 子进程）做扫描，父进程只等结果。
//
//  【为什么要子进程】设计文档 §6.2.3：
//     · 超时可以直接杀进程（.NET 不能安全中止线程）
//     · Lua 段错误不会带走 UI
//     · 每次扫描天然是干净状态（正好就是"重新扫描"要的语义）
//
//  【输出文件放哪】放**本程序自己的目录**（`<exe dir>/scan.json`）。
//    不放 %TEMP%：本环境的子进程对工作区外没有写权限（实测被拒），
//    而且"扫描产物在自己目录"本来也更好找。
// =============================================================================

using System;
using System.Diagnostics;
using System.IO;

namespace LuminosaGraphNodeInspector.Scan;

internal sealed class ScanOutcome
{
    public bool Started;
    public bool TimedOut;
    public int ExitCode = -1;
    public string Json;      // 原始 JSON（可能为 null）
    public string Error;     // 工具层面的错误（不是图错误）
}

internal static class ScanRunner
{
    internal const int DefaultTimeoutMs = 8000;

    internal static ScanOutcome Run(string projectRoot, string nodeLua,
                                    int timeoutMs = DefaultTimeoutMs)
    {
        var outcome = new ScanOutcome();

        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            outcome.Error = "拿不到自己的 exe 路径";
            return outcome;
        }

        var outPath = Path.Combine(AppContext.BaseDirectory, "scan.json");
        try
        {
            if (File.Exists(outPath)) { File.Delete(outPath); }
        }
        catch
        {
            // 删不掉也无妨：子进程会覆盖
        }

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = "--run --node \"" + nodeLua + "\" --root \"" + projectRoot +
                        "\" --out \"" + outPath + "\"",
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        Process proc;
        try
        {
            proc = Process.Start(psi);
        }
        catch (Exception ex)
        {
            outcome.Error = "启动子进程失败：" + ex.Message;
            return outcome;
        }
        if (proc == null)
        {
            outcome.Error = "启动子进程失败（Process.Start 返回 null）";
            return outcome;
        }

        outcome.Started = true;
        using (proc)
        {
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(true); } catch { /* 已被杀 */ }
                outcome.TimedOut = true;
                outcome.Error = $"扫描超时（{timeoutMs} ms），已中止";
                return outcome;
            }
            outcome.ExitCode = proc.ExitCode;
        }

        try
        {
            if (File.Exists(outPath))
            {
                outcome.Json = File.ReadAllText(outPath);
            }
            else
            {
                outcome.Error = "子进程没有产出 scan.json";
            }
        }
        catch (Exception ex)
        {
            outcome.Error = "读 scan.json 失败：" + ex.Message;
        }

        return outcome;
    }
}
