-- 测试固定件（fixture）：Project 层的结点定义
-- 故意包含：① 一个与 Nosa 层重名的 id（应进 duplicates）
--          ② 一条动态边（应在 summary.dynamic 计数）
local node = require("Lumi.Basic.node").node

node{
    id = "stage_1",              -- 与 Nosa 层重名（by_id 保留第一个）
    kind = "stage",
}

node{
    id = "gate中文",
    kind = "gate",
    cluster = "弹幕组",
    edges = { function(state) return "stage_1" end },
}
