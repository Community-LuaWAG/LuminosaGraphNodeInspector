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
    public string Message;
    public List<ScanFile> Files = new();
    public List<ScanFile> Modules = new();
}

internal sealed class ScanFile
{
    public string Path;
    public string Module;
    public string Source;
    public bool Candidate;
}

internal readonly record struct LuaToken(string Value, char Kind);

internal static class ProjectScan
{
    /// <summary>四个层的固定顺序（引擎的装载顺序）。</summary>
    internal static readonly string[] LayerOrder = { "WagLib", "Lumi", "Nosa", "Project" };

    /// <summary>
    /// 生成扫描计划。
    /// </summary>
    /// <param name="luminosaRoot">包含 WagLib、Lumi、Nosa 的 Luminosa 目录</param>
    /// <param name="nodeModule">node.lua 的模块名，用于筛出声明该结点契约的脚本</param>
    /// <param name="scanRoot">可选的项目脚本扫描目录</param>
    /// <param name="boundNodeLua">已绑定的 node.lua 的绝对路径（**必须跳过**）</param>
    internal static List<LayerPlan> Build(string luminosaRoot, string nodeModule,
                                          string scanRoot, string boundNodeLua)
    {
        var skip = boundNodeLua == null ? null : Path.GetFullPath(boundNodeLua);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenModules = new Dictionary<string, string>(StringComparer.Ordinal);
        var plans = new List<LayerPlan>();

        foreach (var name in LayerOrder.Where(name => name != "Project"))
        {
            var plan = new LayerPlan { Name = name, Dir = Path.Combine(luminosaRoot, name) };
            plan.Present = Directory.Exists(plan.Dir);
            AddRoot(plan, plan.Dir, luminosaRoot, nodeModule, skip, seen, seenModules);
            plans.Add(plan);
        }

        var projectRoots = FindProjectRoots(luminosaRoot, scanRoot, out var projectMessage);
        var project = new LayerPlan
        {
            Name = "Project",
            Dir = projectRoots.FirstOrDefault() ?? Path.Combine(luminosaRoot, "Project"),
            Present = projectRoots.Count > 0,
            Message = projectMessage,
        };
        foreach (var root in projectRoots)
        {
            // The engine's Project layer is always named Project, regardless
            // of where the selected project directory happens to live.
            AddRoot(project, root, root, nodeModule, skip, seen, seenModules, "Project");
        }
        plans.Add(project);

        MarkCandidateClosure(plans, nodeModule);
        return plans;
    }

    private static void MarkCandidateClosure(List<LayerPlan> plans, string nodeModule)
    {
        var fileByPath = new Dictionary<string, ScanFile>(StringComparer.OrdinalIgnoreCase);
        var fileByModule = new Dictionary<string, ScanFile>(StringComparer.Ordinal);
        foreach (var plan in plans)
        {
            foreach (var file in plan.Files)
            {
                fileByPath[file.Path] = file;
            }
            foreach (var module in plan.Modules)
            {
                if (!fileByModule.ContainsKey(module.Module))
                {
                    fileByModule[module.Module] = module;
                }
            }
        }

        var queue = new Queue<ScanFile>();
        foreach (var plan in plans)
        {
            foreach (var file in plan.Files)
            {
                if (file.Candidate) queue.Enqueue(file);
            }
        }

        while (queue.Count > 0)
        {
            var file = queue.Dequeue();
            foreach (var required in ExtractRequires(file.Source))
            {
                if (!fileByModule.TryGetValue(required, out var module)) continue;
                if (!fileByPath.TryGetValue(module.Path, out var dependency)) continue;
                if (dependency.Candidate) continue;
                dependency.Candidate = true;
                queue.Enqueue(dependency);
            }
        }

        foreach (var plan in plans)
        {
            plan.Files.Sort((a, b) =>
            {
                var byCandidate = b.Candidate.CompareTo(a.Candidate);
                return byCandidate != 0
                    ? byCandidate
                    : string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
            });
        }
    }

    private static bool LooksLikeNodeDeclaration(string source, string nodeModule)
    {
        if (ReferencesNodeModule(source, nodeModule)) return true;
        var tokens = Tokenize(source);
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != 'i' || tokens[i].Value != "node") continue;

            var next = i + 1;
            if (next < tokens.Count && (tokens[next].Value == "{" || tokens[next].Value == "("))
            {
                return true;
            }
            if (i > 0 && tokens[i - 1].Value == "." &&
                next < tokens.Count && (tokens[next].Value == "{" || tokens[next].Value == "("))
            {
                return true;
            }
        }
        return false;
    }

    private static IEnumerable<string> ExtractRequires(string source)
    {
        var tokens = Tokenize(source);
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Kind != 'i' || tokens[i].Value != "require") continue;
            var next = i + 1;
            if (next < tokens.Count && tokens[next].Value == "(") next++;
            if (next < tokens.Count && tokens[next].Kind == 's')
            {
                yield return tokens[next].Value;
            }
        }
    }

    internal static bool TryResolveNode(string nodeLua, out string luminosaRoot, out string module)
    {
        luminosaRoot = null;
        module = null;
        if (!string.Equals(Path.GetFileName(nodeLua), "node.lua", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var current = Path.GetDirectoryName(Path.GetFullPath(nodeLua));
        while (!string.IsNullOrEmpty(current))
        {
            if (string.Equals(Path.GetFileName(current), "Luminosa", StringComparison.OrdinalIgnoreCase))
            {
                var relative = Path.GetRelativePath(current, Path.GetFullPath(nodeLua));
                if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                {
                    return false;
                }

                module = WithoutExtension(relative)
                    .Replace(Path.DirectorySeparatorChar, '.')
                    .Replace(Path.AltDirectorySeparatorChar, '.');
                luminosaRoot = current;
                return module.Length > 0;
            }
            current = Path.GetDirectoryName(current);
        }
        return false;
    }

    private static List<string> FindProjectRoots(string luminosaRoot, string scanRoot,
                                                 out string message)
    {
        message = null;
        if (!string.IsNullOrWhiteSpace(scanRoot))
        {
            var selected = Path.GetFullPath(scanRoot);
            return ResolveProjectSelection(selected, out message);
        }

        var engineRoot = Directory.GetParent(Path.GetFullPath(luminosaRoot));
        if (engineRoot == null)
        {
            return new List<string>();
        }

        var activeProjectRoots = new[]
        {
            Path.Combine(luminosaRoot, "Project"),
            Path.Combine(engineRoot.FullName, "Project"),
        };
        var activeProject = activeProjectRoots.FirstOrDefault(Directory.Exists);
        if (activeProject != null)
        {
            return new List<string> { activeProject };
        }

        var shelves = new List<string>
        {
            Path.Combine(luminosaRoot, "Projects"),
            Path.Combine(engineRoot.FullName, "Projects"),
        };
        if (string.Equals(engineRoot.Name, "runtime", StringComparison.OrdinalIgnoreCase) &&
            engineRoot.Parent != null)
        {
            shelves.Add(Path.Combine(engineRoot.Parent.FullName, "Projects"));
        }

        var shelf = shelves.FirstOrDefault(Directory.Exists);
        return shelf == null ? new List<string>() : ResolveProjectSelection(shelf, out message);
    }

    private static List<string> ResolveProjectSelection(string selected, out string message)
    {
        message = null;
        if (!Directory.Exists(selected))
        {
            return new List<string>();
        }
        var activeProject = Path.Combine(selected, "Project");
        if (Directory.Exists(activeProject))
        {
            return new List<string> { activeProject };
        }
        var nestedShelf = Path.Combine(selected, "Projects");
        if (Directory.Exists(nestedShelf))
        {
            return ResolveProjectSelection(nestedShelf, out message);
        }
        if (!string.Equals(Path.GetFileName(selected), "Projects", StringComparison.OrdinalIgnoreCase))
        {
            return new List<string> { selected };
        }

        var directLua = Directory.EnumerateFiles(selected, "*.lua", SearchOption.TopDirectoryOnly).Any();
        var projects = Directory.EnumerateDirectories(selected)
            .Where(path => Directory.EnumerateFiles(path, "*.lua", SearchOption.AllDirectories).Any())
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (projects.Count == 1)
        {
            var roots = new List<string>();
            if (directLua) { roots.Add(selected); }
            roots.Add(projects[0]);
            return roots;
        }
        if (projects.Count > 1)
        {
            message = "Projects 是包含多个项目的卡带架；请选择其中一个项目目录。";
            return new List<string>();
        }
        return directLua ? new List<string> { selected } : new List<string>();
    }

    private static void AddRoot(LayerPlan plan, string directory, string moduleRoot,
                                string nodeModule, string skip, HashSet<string> seen,
                                Dictionary<string, string> seenModules,
                                string modulePrefix = null)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        plan.Present = true;
        var files = Directory
            .EnumerateFiles(directory, "*.lua", SearchOption.AllDirectories)
            .Select(Path.GetFullPath)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            if (!seen.Add(file))
            {
                continue;
            }

            var relative = WithoutExtension(Path.GetRelativePath(moduleRoot, file));
            var baseModule = relative.Replace(Path.DirectorySeparatorChar, '.')
                .Replace(Path.AltDirectorySeparatorChar, '.');
            var module = string.IsNullOrEmpty(modulePrefix)
                ? baseModule
                : modulePrefix + "." + baseModule;
            var source = File.ReadAllText(file);
            var moduleAdded = AddModule(plan, module, file, source, seenModules);
            if (string.Equals(Path.GetFileNameWithoutExtension(file), "init", StringComparison.OrdinalIgnoreCase))
            {
                var aliasBase = Path.GetDirectoryName(relative)?
                    .Replace(Path.DirectorySeparatorChar, '.')
                    .Replace(Path.AltDirectorySeparatorChar, '.');
                if (!string.IsNullOrEmpty(aliasBase))
                {
                    var alias = string.IsNullOrEmpty(modulePrefix)
                        ? aliasBase
                        : modulePrefix + "." + aliasBase;
                    AddModule(plan, alias, file, source, seenModules);
                }
            }
            if (skip != null && string.Equals(file, skip, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Project / Nosa files may register nodes through a helper, so a
            // direct require("...node") is not a reliable admission filter.
            // Engine layers keep the cheap filter; project layers load all.
            var requireReference = plan.Name == "WagLib" || plan.Name == "Lumi";
            if (!moduleAdded || (requireReference && !ReferencesNodeModule(source, nodeModule)))
            {
                continue;
            }

            plan.Files.Add(new ScanFile
            {
                Path = file,
                Module = module,
                Source = source,
                Candidate = requireReference || LooksLikeNodeDeclaration(source, nodeModule),
            });
        }
    }

    private static bool AddModule(LayerPlan plan, string module, string file, string source,
                                  Dictionary<string, string> seenModules)
    {
        if (seenModules.TryGetValue(module, out var firstPath))
        {
            if (!string.Equals(firstPath, file, StringComparison.OrdinalIgnoreCase))
            {
                var message = $"模块名冲突：{module}（{firstPath}；{file}）";
                plan.Message = plan.Message == null ? message : plan.Message + Environment.NewLine + message;
            }
            return false;
        }

        seenModules.Add(module, file);
        plan.Modules.Add(new ScanFile { Path = file, Module = module, Source = source });
        return true;
    }

    private static bool ReferencesNodeModule(string source, string module)
    {
        var tokens = Tokenize(source);
        for (var i = 0; i < tokens.Count; ++i)
        {
            if (tokens[i].Kind != 'i' || tokens[i].Value != "require" ||
                (i > 0 && (tokens[i - 1].Value == "." || tokens[i - 1].Value == ":")))
            {
                continue;
            }

            var wrappedRequire = 0;
            for (var before = i - 1; before >= 0 && tokens[before].Value == "("; --before)
            {
                ++wrappedRequire;
            }
            var next = i + 1;
            while (wrappedRequire > 0 && next < tokens.Count && tokens[next].Value == ")")
            {
                ++next;
                --wrappedRequire;
            }

            if (next < tokens.Count && tokens[next].Kind == 's' && tokens[next].Value == module)
            {
                return true;
            }
            if (next >= tokens.Count || tokens[next].Value != "(") { continue; }

            var open = 1;
            ++next;
            while (next < tokens.Count && tokens[next].Value == "(")
            {
                ++open;
                ++next;
            }
            if (next >= tokens.Count || tokens[next].Kind != 's' || tokens[next].Value != module)
            {
                continue;
            }
            ++next;
            while (open > 0 && next < tokens.Count && tokens[next].Value == ")")
            {
                --open;
                ++next;
            }
            if (open == 0)
            {
                return true;
            }
        }
        return false;
    }

    private static List<LuaToken> Tokenize(string source)
    {
        var tokens = new List<LuaToken>();
        for (var i = 0; i < source.Length;)
        {
            var c = source[i];
            if (char.IsWhiteSpace(c)) { ++i; continue; }
            if (c == '-' && i + 1 < source.Length && source[i + 1] == '-')
            {
                i += 2;
                if (TryLongBracket(source, i, out var bodyStart, out var close))
                {
                    var end = source.IndexOf(close, bodyStart, StringComparison.Ordinal);
                    i = end < 0 ? source.Length : end + close.Length;
                }
                else
                {
                    var end = source.IndexOfAny(new[] { '\r', '\n' }, i);
                    i = end < 0 ? source.Length : end;
                }
                continue;
            }
            if (c == '\'' || c == '"')
            {
                i = ReadQuoted(source, i, out var value);
                tokens.Add(new LuaToken(value, 's'));
                continue;
            }
            if (c == '[' && TryLongBracket(source, i, out var longBody, out var longClose))
            {
                var end = source.IndexOf(longClose, longBody, StringComparison.Ordinal);
                var value = end < 0 ? source.Substring(longBody) : source.Substring(longBody, end - longBody);
                tokens.Add(new LuaToken(value, 's'));
                i = end < 0 ? source.Length : end + longClose.Length;
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                var start = i++;
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_')) { ++i; }
                tokens.Add(new LuaToken(source.Substring(start, i - start), 'i'));
                continue;
            }
            tokens.Add(new LuaToken(c.ToString(), 'p'));
            ++i;
        }
        return tokens;
    }

    private static int ReadQuoted(string source, int start, out string value)
    {
        var quote = source[start];
        var builder = new System.Text.StringBuilder();
        var i = start + 1;
        while (i < source.Length)
        {
            var c = source[i++];
            if (c == quote)
            {
                value = builder.ToString();
                return i;
            }
            if (c == '\\' && i < source.Length)
            {
                var escaped = source[i++];
                if (char.IsDigit(escaped))
                {
                    var startDigit = i - 1;
                    while (i < source.Length && i - startDigit < 3 && char.IsDigit(source[i])) { ++i; }
                    if (int.TryParse(source.Substring(startDigit, i - startDigit), out var codePoint) &&
                        codePoint <= char.MaxValue)
                    {
                        builder.Append((char)codePoint);
                    }
                }
                else
                {
                    builder.Append(escaped switch
                    {
                        'a' => '\a',
                        'b' => '\b',
                        'f' => '\f',
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        'v' => '\v',
                        _ => escaped,
                    });
                }
                continue;
            }
            builder.Append(c);
        }
        value = null;
        return i;
    }

    private static bool TryLongBracket(string source, int start, out int bodyStart, out string close)
    {
        bodyStart = start;
        close = null;
        if (start >= source.Length || source[start] != '[') { return false; }
        var i = start + 1;
        while (i < source.Length && source[i] == '=') { ++i; }
        if (i >= source.Length || source[i] != '[') { return false; }
        close = "]" + new string('=', i - start - 1) + "]";
        bodyStart = i + 1;
        return true;
    }

    private static string WithoutExtension(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Length == 0 ? path : path.Substring(0, path.Length - extension.Length);
    }
}
