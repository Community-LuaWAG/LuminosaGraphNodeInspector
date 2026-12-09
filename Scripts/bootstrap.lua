-- =============================================================================
--  Scripts/bootstrap.lua
--
-- Standalone Lua 5.1 scan bootstrap. C# supplies paths and UTF-8 module sources.
--
-- Input: _GNI.node, _GNI.module, _GNI.luminosa, and ordered _GNI.layers.
--
-- Output: _GNI_RESULT, a JSON string.
--
-- This file does not write to disk. Errors are returned in the JSON result.
-- =============================================================================

local cfg = _GNI or {}
local compile_lua = loadstring
local clock = os and os.clock
-- Keep a private reference: source capture needs it, project code must not
-- get a usable debug library.
local debug_lib = debug
local source_of = setmetatable({}, { __mode = "k" })

io = nil
os = nil
debug = nil
load = nil
loadfile = nil
dofile = nil
loadstring = nil

-- -----------------------------------------------------------------------------
-- Minimal JSON encoder for the result shape.
-- -----------------------------------------------------------------------------
local json_escapes = {
    ["\\"] = "\\\\",
    ["\""] = "\\\"",
}
for i = 0, 31 do
    json_escapes[string.char(i)] = string.format("\\u%04X", i)
end

local function json_escape(s)
    s = tostring(s)
    local out = {}
    for i = 1, #s do
        local c = s:sub(i, i)
        out[i] = json_escapes[c] or c
    end
    return table.concat(out)
end

local function is_array(t)
    local n = 0
    for k in pairs(t) do
        if type(k) ~= "number" or k < 1 or k % 1 ~= 0 then return false end
        n = n + 1
    end
    return n == #t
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
-- Minimal wag stub required by node.lua.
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
        -- node.lua calls this only on invalid input.
        fail = function(t)
            error(tostring(t and t.where or "wag.fail"), 0)
        end,
    }
end

-- -----------------------------------------------------------------------------
-- Bind the contract module by its path-derived module name.
-- -----------------------------------------------------------------------------
local function bind_node(path, module_name)
    local ok, M = pcall(require, module_name)
    if not ok then
        error("Unable to load " .. module_name .. " (" .. path .. "): " .. tostring(M), 0)
    end
    if type(M) ~= "table" then
        error("node.lua did not return a module table (got " .. type(M) .. ")", 0)
    end
    if type(M.node) ~= "function" then error("node.lua is missing node()", 0) end
    if type(M.registry) ~= "table" then error("node.lua is missing registry", 0) end
    if type(M.edges_of) ~= "function" then error("node.lua is missing edges_of()", 0) end

    package.loaded[module_name] = M

    -- Capture the source line of node{...} without changing node.lua's
    -- contract or adding fields to user-visible specs.
    local original_node = M.node
    M.node = function(spec)
        -- Node declarations can live in tail calls (story.lua -> helper ->
        -- node()); level 2 alone then says "=(tail call)". Walk outward until
        -- a real source frame is found.
        local info = nil
        if debug_lib then
            for level = 2, 20 do
                local candidate = debug_lib.getinfo(level, "Sl")
                if candidate == nil then break end
                if candidate.what ~= "tail call" and
                   candidate.what ~= "C" and
                   candidate.source ~= nil and
                   candidate.source ~= "" and
                   candidate.source:sub(1, 1) == "@" and
                   (candidate.currentline or 0) > 0 then
                    info = candidate
                    break
                end
            end
        end

        local n = original_node(spec)
        if info then
            local file = info.source or ""
            if file:sub(1, 1) == "@" then
                file = file:sub(2)
            end
            source_of[n] = {
                file = file,
                line = info.currentline or 0,
            }
        end
        return n
    end

    return M
end

local function install_sources()
    for _, layer in ipairs(cfg.layers or {}) do
        for module_name, module in pairs(layer.modules or {}) do
            local name = module_name
            local source = module.source
            local path = module.path
            package.preload[name] = function()
                local chunk, err = compile_lua(source, "@" .. path)
                if not chunk then
                    error(err, 0)
                end
                return chunk(name)
            end
        end
    end
end

-- -----------------------------------------------------------------------------
-- Main scan flow.
-- -----------------------------------------------------------------------------
local result = {
    ok = false,
    stage = 2,
    node_module = false,
    node_module_name = cfg.module,
    layers = {},
    failures = {},
    warnings = {},
    nodes = {},
    duplicates = {},
    scope_error = nil,
    summary = { nodes = 0, edges = 0, dynamic = 0, failed_files = 0, warning_files = 0, declaration_files = 0 },
}

local ok, err = pcall(function()
    local scan_started = clock and clock() or 0
    if cfg.node == nil or cfg.node == "" then
        error("node.lua is not bound", 0)
    end
    if cfg.module == nil or cfg.module == "" then
        error("Cannot derive a module name from the node.lua path", 0)
    end
    if cfg.luminosa == nil or cfg.luminosa == "" then
        error("Luminosa directory is missing", 0)
    end

    install_stub_wag()
    lumi = lumi or {}

    package.cpath = ""
    package.loadlib = nil
    package.loaders[3] = nil
    package.loaders[4] = nil
    package.loaded.io = nil
    package.loaded.os = nil
    package.loaded.debug = nil

    install_sources()
    package.loaders = { package.loaders[1] }
    bind_node(cfg.node, cfg.module)
    result.node_module = true

    -- Load the ordered declaration files.
    local seq = cfg.layers or {}
    for li = 1, #seq do
        local layer = seq[li]
        local entry = {
            name = layer.name,
            present = layer.present and true or false,
            message = layer.message ~= "" and layer.message or nil,
            files = 0,
            loaded = 0,
            failed = 0,
            ms = 0,
        }
        if entry.message ~= nil then
            result.scope_error = result.scope_error and (result.scope_error .. "\n" .. entry.message)
                or entry.message
        end
        local files = layer.files or {}
        entry.files = #files
        local layer_started = clock and clock() or 0
        result.summary.declaration_files = result.summary.declaration_files + entry.files

        for fi = 1, #files do
            local file = files[fi]
            local path = file.path
            local okf, ferr = pcall(function()
                require(file.module)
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

        if clock then
            entry.ms = math.floor((clock() - layer_started) * 1000 + 0.5)
        end
        result.layers[#result.layers + 1] = entry
    end

    -- Read the registry into graph data.
    local M = package.loaded[cfg.module]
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

        local source = source_of[spec]
        if source then
            n.source = { file = source.file, line = source.line }
        end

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

    -- Project layer is loaded broadly to catch nodes registered through
    -- helpers. Failures from files that did not produce a node are runtime
    -- dependency noise, not graph failures: keep them as warnings.
    local node_files = {}
    for i = 1, #M.registry do
        local src = source_of[M.registry[i]]
        if src and src.file then
            node_files[src.file] = true
        end
    end

    if #nodes > 0 then
        local real_failures = {}
        for i = 1, #result.failures do
            local f = result.failures[i]
            if node_files[f.file] then
                real_failures[#real_failures + 1] = f
            else
                result.warnings[#result.warnings + 1] = f
            end
        end
        result.failures = real_failures
    end

    result.summary.nodes = #nodes
    result.summary.failed_files = #result.failures
    result.summary.warning_files = #result.warnings
    result.empty = #nodes == 0
    result.partial = #result.warnings > 0
    if clock then
        result.timings = { total_ms = math.floor((clock() - scan_started) * 1000 + 0.5) }
    end
    result.ok = #nodes > 0
        and #result.failures == 0
        and #result.duplicates == 0
        and result.scope_error == nil
end)

if not ok then
    result.error = tostring(err)
end

_GNI_RESULT = json_encode(result)
