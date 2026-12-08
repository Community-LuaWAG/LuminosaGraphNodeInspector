// =============================================================================
//  Lua/LuaApi.cs
//
//  P/Invoke 到 **自带的 lua51.dll**（LuaJIT 2.1，与引擎同一个解释器）。
//
//  【为什么只有这几个函数】"Lua 侧自举"：假 wag、绑定、扫描、序列化全在
//    Scripts/bootstrap.lua 里做；C# **不碰 Lua 表、不注册托管回调**。
//    ⇒ 不会出现"托管回调里抛异常穿过 Lua 栈"那类事故。
//
//  【调用约定】LuaJIT 的 C API 是 cdecl（LUA_API = extern "C"）。
// =============================================================================

using System;
using System.Runtime.InteropServices;

namespace LuminosaGraphNodeInspector.Lua;

internal static class LuaApi
{
    private const string Dll = "lua51.dll";
    private const CallingConvention Cdecl = CallingConvention.Cdecl;

    // ---- 状态 ----
    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern IntPtr luaL_newstate();

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern void luaL_openlibs(IntPtr L);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern void lua_close(IntPtr L);

    // ---- 加载与执行 ----
    [DllImport(Dll, CallingConvention = Cdecl, CharSet = CharSet.Ansi,
        BestFitMapping = false, ThrowOnUnmappableChar = true)]
    internal static extern int luaL_loadstring(IntPtr L, [MarshalAs(UnmanagedType.LPStr)] string s);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern int lua_pcall(IntPtr L, int nargs, int nresults, int errfunc);

    // ---- 栈与全局 ----
    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern void lua_settop(IntPtr L, int idx);

    /// <summary>
    /// Lua 5.1 的 `LUA_GLOBALSINDEX`（lua.h 里的宏常量）。
    /// </summary>
    internal const int LuaGlobalsIndex = -10002;

    /// <summary>
    /// 取全局表里的字段。
    /// </summary>
    /// <remarks>
    /// 【为什么不用 lua_getglobal】它在 Lua 5.1 的 lua.h 里是**宏**
    ///   （`#define lua_getglobal(L,s) lua_getfield(L, LUA_GLOBALSINDEX, s)`），
    ///   LuaJIT 的 DLL 里**没有这个导出符号** ⇒ DllImport 会抛 EntryPointNotFound。
    ///   所以这里直接用 `lua_getfield` + `LUA_GLOBALSINDEX`。
    /// </remarks>
    [DllImport(Dll, CallingConvention = Cdecl, CharSet = CharSet.Ansi,
        BestFitMapping = false, ThrowOnUnmappableChar = true)]
    internal static extern int lua_getfield(IntPtr L, int idx,
        [MarshalAs(UnmanagedType.LPStr)] string name);

    [DllImport(Dll, CallingConvention = Cdecl)]
    internal static extern IntPtr lua_tolstring(IntPtr L, int idx, out UIntPtr len);

    /// <summary>把栈顶的字符串取成 C# 字符串（不是字符串 ⇒ null）。</summary>
    internal static string ToStringAndPop(IntPtr L, int idx = -1)
    {
        var p = lua_tolstring(L, idx, out var len);
        if (p == IntPtr.Zero)
        {
            return null;
        }
        // LuaJIT 的字符串是字节序列；本工具的文本全为 UTF-8。
        var bytes = new byte[(int)len];
        Marshal.Copy(p, bytes, 0, bytes.Length);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }
}
