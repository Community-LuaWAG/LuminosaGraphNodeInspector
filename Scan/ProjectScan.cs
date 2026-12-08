// =============================================================================
//  Scan/ProjectScan.cs
//
//  扫描计划：**层序**（WagLib → Lumi → Nosa → Project）+ 层内按路径排序 + 去重。
//
//  【为什么 C# 做这件事、Lua 不做】Lua 侧被沙箱禁了 io/os（设计文档 §6.3），
//    而"列目录、判存在、排序、去重"是纯文件系统活 —— 交给 C# 更简单，也更可控。
//    Lua 只负责"按给定清单逐个加载"。
//
//  【为什么顺序必须与引擎一致】见设计文档 §6.4.2：乱序会造出假故障。
// =============================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LuminosaGraphNodeInspector.Scan;

internal sealed class LayerPlan
{
    public string Name;
    public string Dir;
    public bool Present;
    public List<string> Files = new();
}

internal static class ProjectScan
{
    /// <summary>四个层的固定顺序（引擎的装载顺序）。</summary>
    internal static readonly string[] LayerOrder = { "WagLib", "Lumi", "Nosa", "Project" };

    /// <summary>
    /// 生成扫描计划。
    /// </summary>
    /// <param name="projectRoot">项目根（`&lt;root&gt;/Luminosa/...` 的那个 root）</param>
    /// <param name="boundNodeLua">已绑定的 node.lua 的绝对路径（**必须跳过**）</param>
    internal static List<LayerPlan> Build(string projectRoot, string boundNodeLua)
    {
        var luminosa = Path.Combine(projectRoot, "Luminosa");
        var skip = boundNodeLua == null ? null : Path.GetFullPath(boundNodeLua);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plans = new List<LayerPlan>();

        foreach (var name in LayerOrder)
        {
            var plan = new LayerPlan { Name = name, Dir = Path.Combine(luminosa, name) };
            plan.Present = Directory.Exists(plan.Dir);

            if (plan.Present)
            {
                var files = Directory
                    .EnumerateFiles(plan.Dir, "*.lua", SearchOption.AllDirectories)
                    .Select(Path.GetFullPath)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

                foreach (var f in files)
                {
                    // ① 跳过已绑定的 node.lua（它已经加载过，再扫会建出第二份登记表）
                    if (skip != null && string.Equals(f, skip, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    // ② 同一真实路径只收一次（跨层出现时保序：先出现的那层拿到它）
                    if (!seen.Add(f))
                    {
                        continue;
                    }
                    plan.Files.Add(f);
                }
            }

            plans.Add(plan);
        }

        return plans;
    }
}
