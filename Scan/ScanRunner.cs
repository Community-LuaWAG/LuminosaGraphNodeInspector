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
//  【输出文件放哪】每次使用独立临时文件，避免安装目录只读和旧结果串用。
// =============================================================================

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace LuminosaGraphNodeInspector.Scan;

internal sealed class ScanOutcome
{
    public bool Started;
    public bool TimedOut;
    public bool Cancelled;
    public int ExitCode = -1;
    public long ElapsedMs;
    public string Json;      // 原始 JSON（可能为 null）
    public string Error;     // 工具层面的错误（不是图错误）
}

internal static class ScanRunner
{
    internal const int DefaultTimeoutMs = 60000;

    internal static ScanOutcome Run(string luminosaRoot, string nodeLua, string nodeModule,
                                    string scanRoot = null,
                                    int timeoutMs = DefaultTimeoutMs,
                                    CancellationToken cancellationToken = default,
                                    Action<string> onEvent = null)
    {
        var outcome = new ScanOutcome();
        var stopwatch = Stopwatch.StartNew();

        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
        {
            outcome.Error = "拿不到自己的 exe 路径";
            return outcome;
        }

        var outPath = Path.Combine(Path.GetTempPath(),
            "LuminosaGraphNodeInspector-" + Guid.NewGuid().ToString("N") + ".json");
        var eventPath = Path.Combine(Path.GetTempPath(),
            "LuminosaGraphNodeInspector-" + Guid.NewGuid().ToString("N") + ".events");
        var cleanupOutput = true;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--run");
            psi.ArgumentList.Add("--node");
            psi.ArgumentList.Add(nodeLua);
            psi.ArgumentList.Add("--module");
            psi.ArgumentList.Add(nodeModule);
            psi.ArgumentList.Add("--luminosa");
            psi.ArgumentList.Add(luminosaRoot);
            if (!string.IsNullOrWhiteSpace(scanRoot))
            {
                psi.ArgumentList.Add("--scan-root");
                psi.ArgumentList.Add(scanRoot);
            }
            psi.ArgumentList.Add("--events");
            psi.ArgumentList.Add(eventPath);
            psi.ArgumentList.Add("--out");
            psi.ArgumentList.Add(outPath);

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
                StreamReader eventReader = null;
                void DrainEvents()
                {
                    if (onEvent == null) return;
                    try
                    {
                        if (eventReader == null && File.Exists(eventPath))
                        {
                            var stream = new FileStream(eventPath, FileMode.Open,
                                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                            eventReader = new StreamReader(stream);
                        }
                        while (eventReader != null && eventReader.ReadLine() is { } line)
                        {
                            if (!string.IsNullOrWhiteSpace(line)) onEvent(line);
                        }
                    }
                    catch
                    {
                        // A partial/temporarily unavailable event file must not
                        // affect the scan result.
                    }
                }

                var deadline = Environment.TickCount64 + timeoutMs;
                while (!proc.WaitForExit(100))
                {
                    DrainEvents();
                    if (cancellationToken.IsCancellationRequested)
                    {
                        outcome.Cancelled = true;
                        TryKill(proc, ref cleanupOutput, outcome);
                        proc.WaitForExit();
                        DrainEvents();
                        outcome.Error = "扫描已取消";
                        return outcome;
                    }
                    if (Environment.TickCount64 >= deadline)
                    {
                        outcome.TimedOut = true;
                        TryKill(proc, ref cleanupOutput, outcome);
                        proc.WaitForExit();
                        DrainEvents();
                        outcome.Error = $"扫描超时（{timeoutMs} ms），已中止";
                        return outcome;
                    }
                }
                DrainEvents();
                eventReader?.Dispose();
                eventReader = null;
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
        finally
        {
            outcome.ElapsedMs = stopwatch.ElapsedMilliseconds;
            try
            {
                if (cleanupOutput && File.Exists(outPath)) { File.Delete(outPath); }
                if (cleanupOutput && File.Exists(eventPath)) { File.Delete(eventPath); }
            }
            catch
            {
                // Cleanup failure does not change the scan result.
            }
        }
    }

    private static void TryKill(Process proc, ref bool cleanupOutput, ScanOutcome outcome)
    {
        try
        {
            proc.Kill(true);
        }
        catch (InvalidOperationException)
        {
            // The child exited between the check and Kill.
        }
        catch (Exception ex)
        {
            cleanupOutput = false;
            outcome.Error = "无法中止子进程：" + ex.Message;
        }
    }
}
