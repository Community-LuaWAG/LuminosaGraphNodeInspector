// =============================================================================
//  Lua/Bootstrap.cs
//
//  建 LuaJIT 状态 → 拼"前置脚本 + 自举脚本" → 跑 → 取 _GNI_RESULT。
//
//  【为什么把两段脚本拼成一个字符串】自举脚本是嵌入资源，没有磁盘路径；
//    而前置脚本只是三行赋值 —— 拼起来一次 luaL_loadstring 就能跑完，
//    不需要"写临时文件"这种会污染工作目录的做法。
// =============================================================================

using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace LuminosaGraphNodeInspector.Lua;

internal sealed class BootstrapResult
{
    public bool Ok;
    public string RawJson;
    public string Error;
}

internal static class Bootstrap
{
    private static string _scriptText;

    /// <summary>读嵌入的 Scripts/bootstrap.lua（只读一次）。</summary>
    internal static string ScriptText
    {
        get
        {
            if (_scriptText != null)
            {
                return _scriptText;
            }
            var asm = Assembly.GetExecutingAssembly();
            // 资源名 = 默认命名空间 + 路径（. 分隔）
            using var stream = asm.GetManifestResourceStream(
                "LuminosaGraphNodeInspector.Scripts.bootstrap.lua");
            if (stream == null)
            {
                throw new InvalidOperationException(
                    "嵌入资源 bootstrap.lua 未找到（检查 csproj 的 EmbeddedResource）");
            }
            using var reader = new StreamReader(stream, Encoding.UTF8);
            _scriptText = reader.ReadToEnd();
            return _scriptText;
        }
    }

    /// <summary>把 C# 字符串安全地写进 Lua 源码（双引号 + 反斜杠转义）。</summary>
    private static string LuaQuote(string s)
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
                default: sb.Append(c); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>
    /// 跑一遍自举，返回 `_GNI_RESULT`（JSON 字符串）。
    /// </summary>
    /// <param name="nodeLuaPath">绑定的 Lumi.node 绝对路径</param>
    /// <param name="projectRoot">项目根绝对路径</param>
    /// <param name="layers">扫描计划（顺序即装载顺序）</param>
    internal static BootstrapResult Run(string nodeLuaPath, string projectRoot,
                                        System.Collections.Generic.IReadOnlyList<Scan.LayerPlan> layers)
    {
        var sb = new StringBuilder();
        sb.Append("_GNI = { node = ").Append(LuaQuote(nodeLuaPath))
          .Append(", root = ").Append(LuaQuote(projectRoot))
          .Append(", layers = {");

        foreach (var layer in layers)
        {
            sb.Append("{ name=").Append(LuaQuote(layer.Name))
              .Append(", present=").Append(layer.Present ? "true" : "false")
              .Append(", files={");
            for (var i = 0; i < layer.Files.Count; ++i)
            {
                if (i > 0) { sb.Append(','); }
                sb.Append(LuaQuote(layer.Files[i]));
            }
            sb.Append("}},");
        }
        sb.Append("} }\n");

        var prelude = sb.ToString();

        var source = prelude + ScriptText;

        var L = LuaApi.luaL_newstate();
        if (L == IntPtr.Zero)
        {
            return new BootstrapResult
            {
                Ok = false,
                Error = "luaL_newstate 失败（lua51.dll 是否在输出目录？）",
            };
        }

        try
        {
            LuaApi.luaL_openlibs(L);

            var rc = LuaApi.luaL_loadstring(L, source);
            if (rc != 0)
            {
                var msg = LuaApi.ToStringAndPop(L);
                return new BootstrapResult { Ok = false, Error = "编译自举脚本失败: " + msg };
            }

            rc = LuaApi.lua_pcall(L, 0, 0, 0);
            if (rc != 0)
            {
                // 自举自己应该已经 pcall 掉了所有错误；走到这里说明连它都炸了
                var msg = LuaApi.ToStringAndPop(L);
                return new BootstrapResult { Ok = false, Error = "运行自举脚本失败: " + msg };
            }

            LuaApi.lua_settop(L, 0);
            LuaApi.lua_getfield(L, LuaApi.LuaGlobalsIndex, "_GNI_RESULT");
            var json = LuaApi.ToStringAndPop(L);
            if (string.IsNullOrEmpty(json))
            {
                return new BootstrapResult { Ok = false, Error = "自举没有产出 _GNI_RESULT" };
            }
            return new BootstrapResult { Ok = true, RawJson = json };
        }
        finally
        {
            LuaApi.lua_close(L);
        }
    }
}
