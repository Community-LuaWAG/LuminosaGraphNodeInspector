// =============================================================================
//  Lua/LuaApi.cs
//
//  KopiLua's pure C# Lua 5.1 VM. The scan bootstrap remains in Lua; this class
//  only exposes the small VM surface the host needs.
// =============================================================================

using KopiLuaLua = KopiLua.Lua;
using System.Text;

namespace LuminosaGraphNodeInspector.Lua;

internal static class LuaApi
{
    internal static KopiLuaLua.lua_State luaL_newstate() => KopiLuaLua.lua_open();
    internal static void luaL_openlibs(KopiLuaLua.lua_State state) => KopiLuaLua.luaL_openlibs(state);
    internal static void lua_close(KopiLuaLua.lua_State state) => KopiLuaLua.lua_close(state);

    internal static int luaL_loadstring(KopiLuaLua.lua_State state, string source) =>
        KopiLuaLua.luaL_loadstring(state, new KopiLuaLua.CharPtr(source));

    internal static int lua_pcall(KopiLuaLua.lua_State state, int nargs, int nresults, int errfunc) =>
        KopiLuaLua.lua_pcall(state, nargs, nresults, errfunc);

    internal static void lua_settop(KopiLuaLua.lua_State state, int idx) => KopiLuaLua.lua_settop(state, idx);
    internal static void lua_getglobal(KopiLuaLua.lua_State state, string name) =>
        KopiLuaLua.lua_getglobal(state, new KopiLuaLua.CharPtr(name));

    internal static string ToStringAndPop(KopiLuaLua.lua_State state, int idx = -1)
    {
        var pointer = KopiLuaLua.lua_tolstring(state, idx, out _);
        if (pointer == null)
        {
            return null;
        }

        var value = pointer.ToString();
        value = new UTF8Encoding(false, true).GetString(Encoding.Latin1.GetBytes(value));
        KopiLuaLua.lua_settop(state, idx - 1);
        return value;
    }
}
