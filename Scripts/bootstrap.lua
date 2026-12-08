-- =============================================================================
--  Scripts/bootstrap.lua
--
--  **Lua 侧自举**：C# 只负责"建状态 → 跑这段 → 取 _GNI_RESULT"。
--  这里做全部脏活：装假 wag、绑定 Lumi.node、按层序加载、序列化 JSON。
--
--  【输入】全局 `_GNI`（由 C# 拼好的前置脚本设置）：
--      _GNI.node    绑定的 Lumi.node 路径（绝对路径）
--      _GNI.root    项目根（绝对路径）
--      _GNI.layers  扫描计划：[{ name="WagLib", present=true, files={"…"} }, …]
--                   **顺序即装载顺序**（C# 已按 WagLib→Lumi→Nosa→Project 排好）
--
--  【输出】全局 `_GNI_RESULT`：一个 JSON 字符串。
--
--  【纪律】本文件**不写磁盘**（C# 负责写 JSON）；错误一律折进 JSON 的 ok/error，
--    绝不把异常抛回 C#（那样只能拿到一句 "..." 没有上下文）。
-- =============================================================================

local cfg = _GNI or {}

-- -----------------------------------------------------------------------------
--  极小的 JSON 编码（只覆盖本工具要输出的形状）
-- -----------------------------------------------------------------------------
local function json_escape(s)
    s = tostring(s)
    s = s:gsub('[\\"]', function(c) return "\\" .. c end)
    s = s:gsub("\n", "\\n"):gsub("\r", "\\r"):gsub("\t", "\\t")
    s = s:gsub("[%z\1-\31]", function(c)
        return string.format("\\u%04X", string.byte(c))
    end)
    return s
end

local function is_array(t)
    local n = 0
    for k in pairs(t) do
        if type(k) ~= "number" then return false end
        n = n + 1
    end
    return n > 0 and n == #t
end

local function json_encode(v)
    local tv = type(v)
    if v == nil then
        return "null"
    elseif tv == "boolean" then
        return v and "true" or "false"
    elseif tv == "number" then
        return string.format("%.17g", v)
    elseif tv == "string" then
        return '"' .. json_escape(v) .. '"'
    elseif tv == "table" then
        if is_array(v) then
            local parts = {}
            for i = 1, #v do parts[i] = json_encode(v[i]) end
            return "[" .. table.concat(parts, ",") .. "]"
        end
        local keys = {}
        for k in pairs(v) do keys[#keys + 1] = k end
        table.sort(keys, function(a, b) return tostring(a) < tostring(b) end)
        local parts = {}
        for _, k in ipairs(keys) do
            parts[#parts + 1] = '"' .. json_escape(k) .. '":' .. json_encode(v[k])
        end
        return "{" .. table.concat(parts, ",") .. "}"
    end
    return "null"
end

-- -----------------------------------------------------------------------------
--  假 wag（沙箱的第一步，设计文档 §6.3）
-- -----------------------------------------------------------------------------
local function install_stub_wag()
    local level = { record = 1, warn = 2, raise = 3, terminate = 4 }
    wag = {
        log = {
            level = level,
            info = function() end,
            warn = function() end,
            record = function() end,
        },
        -- node.lua 只在出错时调它；这里抛错让外层 pcall 记下位置
        fail = function(t)
            error(tostring(t and t.where or "wag.fail"), 0)
        end,
    }
end

-- -----------------------------------------------------------------------------
--  绑定 Lumi.node（§6.4.1）
-- -----------------------------------------------------------------------------
local function bind_node(path)
    local chunk, err = loadfile(path)
    if not chunk then
        error("loadfile 失败: " .. tostring(err), 0)
    end
    local M = chunk()
    if type(M) ~= "table" then
        error("node.lua 没有返回模块表（got " .. type(M) .. "）", 0)
    end
    -- 三项缺一即失败（契约见设计文档 §6.4.1）
    if type(M.node) ~= "function" then error("node.lua 缺少 node()", 0) end
    if type(M.registry) ~= "table" then error("node.lua 缺少 registry", 0) end
    if type(M.edges_of) ~= "function" then error("node.lua 缺少 edges_of()", 0) end

    -- 让项目脚本 require("Lumi.node") 拿到**同一个**登记表
    package.loaded["Lumi.node"] = M
    return M
end

-- -----------------------------------------------------------------------------
--  主流程
-- -----------------------------------------------------------------------------
local result = {
    ok = false,
    stage = 2,
    node_module = false,
    layers = {},
    failures = {},
    nodes = {},
    duplicates = {},
    summary = { nodes = 0, edges = 0, dynamic = 0, failed_files = 0 },
}

local ok, err = pcall(function()
    if cfg.node == nil or cfg.node == "" then
        error("没有绑定 node.lua", 0)
    end
    if cfg.root == nil or cfg.root == "" then
        error("没有项目根", 0)
    end

    install_stub_wag()
    lumi = lumi or {}

    -- package.path：项目根 + Luminosa（与引擎的装载根一致）
    package.path = cfg.root .. "/?.lua;"
        .. cfg.root .. "/Luminosa/?.lua;"
        .. package.path

    bind_node(cfg.node)
    result.node_module = true

    -- ---- 按层序加载（C# 已经排好顺序；这里只执行）----
    local seq = cfg.layers or {}
    for li = 1, #seq do
        local layer = seq[li]
        local entry = {
            name = layer.name,
            present = layer.present and true or false,
            files = 0,
            loaded = 0,
            failed = 0,
        }
        local files = layer.files or {}
        entry.files = #files

        for fi = 1, #files do
            local path = files[fi]
            local okf, ferr = pcall(function()
                local chunk, e = loadfile(path)
                if not chunk then
                    error(tostring(e), 0)
                end
                chunk()
            end)
            if okf then
                entry.loaded = entry.loaded + 1
            else
                entry.failed = entry.failed + 1
                result.failures[#result.failures + 1] = {
                    file = path,
                    error = tostring(ferr),
                }
            end
        end

        result.layers[#result.layers + 1] = entry
    end

    -- ---- 读登记表 → 图数据 ----
    local M = package.loaded["Lumi.node"]
    local nodes = result.nodes
    for i = 1, #M.registry do
        local spec = M.registry[i]
        local n = {
            id = tostring(spec.id),
            entry = spec.entry and true or false,
            terminal = spec.terminal and true or false,
            edges = {},
        }
        if type(spec.kind) == "string" then n.kind = spec.kind end
        if type(spec.cluster) == "string" then n.cluster = spec.cluster end

        local es = M.edges_of(spec)
        for j = 1, #es do
            local e = es[j]
            if e.to ~= nil then
                n.edges[#n.edges + 1] = { to = tostring(e.to) }
                result.summary.edges = result.summary.edges + 1
            elseif e.dynamic then
                n.edges[#n.edges + 1] = { dynamic = true }
                result.summary.dynamic = result.summary.dynamic + 1
            end
        end
        nodes[#nodes + 1] = n
    end

    for i = 1, #M.duplicates do
        result.duplicates[#result.duplicates + 1] = tostring(M.duplicates[i].id)
    end

    result.summary.nodes = #nodes
    result.summary.failed_files = #result.failures
    result.ok = true
end)

if not ok then
    result.error = tostring(err)
end

_GNI_RESULT = json_encode(result)
