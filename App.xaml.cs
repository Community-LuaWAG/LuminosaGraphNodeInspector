// =============================================================================
//  App.xaml.cs
//
//  **两种模式**：
//    · GUI（默认）：开窗口，作者手动绑定 + 扫描。
//    · `--run`（子进程）：不开窗口，跑一次提取，写 JSON，按退出码交代结果。
//
//  【为什么在 OnStartup 里分流】WPF 生成的 Main 会调 Run()；
//    在 OnStartup 里判 `--run` 并直接 Environment.Exit，窗口就不会创建。
// =============================================================================

using System;
using System.Windows;
using LuminosaGraphNodeInspector.Cli;

namespace LuminosaGraphNodeInspector;

public partial class App : Application
{
    /// <summary>
    /// 临时落地日志（阶段 1 排障用）。写在 exe 同目录的 run.log。
    /// 【为什么需要】WinExe 没有控制台；异常会变成 WER 弹窗，看起来很"挂住"。
    /// </summary>
    internal static void Log(string msg)
    {
        try
        {
            var path = System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(Environment.ProcessPath) ?? ".",
                "run.log");
            System.IO.File.AppendAllText(path,
                DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg + Environment.NewLine);
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        Log("OnStartup 进入，args=[" + string.Join("|", e.Args) + "]");
        try
        {
            StartCore(e);
        }
        catch (Exception ex)
        {
            Log("未处理异常：" + ex);
            Environment.Exit(2);
        }
    }

    private void StartCore(StartupEventArgs e)
    {
        if (RunMode.IsRun(e.Args))
        {
            Log("走 --run 分支");
            var code = RunMode.Execute(e.Args);
            Log("--run 完成，退出码 " + code);
            // 【为什么用 Environment.Exit】还没进消息循环，Shutdown 不会结束 Run()；
            //   而输出文件在 RunMode 里已经关闭落盘。
            Environment.Exit(code);
            return;
        }

        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        // 【便利选项】`--open <node.lua> [--scan-root <dir>]`：
        //   启动后直接绑定并扫描一次。扫描目录可选，便于对独立项目做端到端验证。
        string openPath = null;
        string scanRoot = null;
        for (var i = 0; i < e.Args.Length; ++i)
        {
            if (e.Args[i] == "--open" && i + 1 < e.Args.Length)
            {
                openPath = e.Args[++i];
            }
            else if (e.Args[i] == "--scan-root" && i + 1 < e.Args.Length)
            {
                scanRoot = e.Args[++i];
            }
        }
        if (openPath != null)
        {
            window.OpenProject(openPath, scanRoot);
        }
    }
}
