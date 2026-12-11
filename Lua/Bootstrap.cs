// =============================================================================
//  Lua/Bootstrap.cs
//
//  建 Lua 5.1 状态 → 拼 ASCII 前置脚本 + 自举脚本 → 跑 → 取 _GNI_RESULT。
//
//  【为什么把两段脚本拼成一个字符串】自举脚本是嵌入资源，没有磁盘路径；
//    而前置脚本只是三行赋值 —— 拼起来一次 luaL_loadstring 就能跑完，
//    不需要"写临时文件"这种会污染工作目录的做法。
// =============================================================================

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

    /// <summary>读嵌入的 ASCII bootstrap.lua（只读一次）。</summary>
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
            using var reader = new StreamReader(stream,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                detectEncodingFromByteOrderMarks: false);
            _scriptText = reader.ReadToEnd();
            return _scriptText;
        }
    }

    /// <summary>把 C# 字符串安全地写进 Lua 源码（双引号 + 反斜杠转义）。</summary>
    private static string LuaQuote(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        var sb = new StringBuilder(bytes.Length + 8);
        sb.Append('"');
        foreach (var b in bytes)
        {
            switch (b)
            {
                case (byte)'\\': sb.Append("\\\\"); break;
                case (byte)'"': sb.Append("\\\""); break;
                case (byte)'\n': sb.Append("\\n"); break;
                case (byte)'\r': sb.Append("\\r"); break;
                case (byte)'\t': sb.Append("\\t"); break;
                default:
                    if (b < 0x20 || b >= 0x7F)
                    {
                        sb.Append((char)92).Append(b.ToString("D3"));
                    }
                    else
                    {
                        sb.Append((char)b);
                    }
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>
    /// 跑一遍自举，返回 `_GNI_RESULT`（JSON 字符串）。
    /// </summary>
    /// <param name="nodeLuaPath">绑定的 node.lua 绝对路径</param>
    /// <param name="nodeModule">由 Luminosa 相对路径推导的模块名</param>
    /// <param name="luminosaRoot">包含 WagLib、Lumi、Nosa 的目录</param>
    /// <param name="layers">扫描计划（顺序即装载顺序）</param>
    internal static BootstrapResult Run(string nodeLuaPath, string nodeModule, string luminosaRoot,
                                        System.Collections.Generic.IReadOnlyList<Scan.LayerPlan> layers,
                                        string eventsPath = null)
    {
        var sb = new StringBuilder();
        sb.Append("_GNI = { node = ").Append(LuaQuote(nodeLuaPath))
          .Append(", module = ").Append(LuaQuote(nodeModule))
          .Append(", luminosa = ").Append(LuaQuote(luminosaRoot));
        if (!string.IsNullOrEmpty(eventsPath))
        {
            sb.Append(", events = ").Append(LuaQuote(eventsPath));
        }
        sb.Append(", layers = {");

        foreach (var layer in layers)
        {
            sb.Append("{ name=").Append(LuaQuote(layer.Name))
              .Append(", present=").Append(layer.Present ? "true" : "false")
              .Append(", message=").Append(LuaQuote(layer.Message ?? ""))
              .Append(", modules={");
            for (var i = 0; i < layer.Modules.Count; ++i)
            {
                if (i > 0) { sb.Append(','); }
                var module = layer.Modules[i];
                sb.Append('[').Append(LuaQuote(module.Module)).Append("]={ path=")
                  .Append(LuaQuote(module.Path)).Append(", source=")
                  .Append(LuaQuote(module.Source)).Append('}');
            }
            sb.Append("}, files={");
            for (var i = 0; i < layer.Files.Count; ++i)
            {
                if (i > 0) { sb.Append(','); }
                sb.Append("{ path=").Append(LuaQuote(layer.Files[i].Path))
                  .Append(", module=").Append(LuaQuote(layer.Files[i].Module))
                  .Append(", candidate=").Append(layer.Files[i].Candidate ? "true" : "false")
                  .Append('}');
            }
            sb.Append("}},");
        }
        sb.Append("} }\n");

        var prelude = sb.ToString();

        var source = prelude + ScriptText;

        var L = LuaApi.luaL_newstate();
        if (L == null)
        {
            return new BootstrapResult
            {
                Ok = false,
                Error = "创建 Lua 5.1 状态失败",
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
            LuaApi.lua_getglobal(L, "_GNI_RESULT");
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
