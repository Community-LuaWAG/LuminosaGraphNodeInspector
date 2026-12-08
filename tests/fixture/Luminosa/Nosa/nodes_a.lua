-- 测试固定件（fixture）：Nosa 层的结点定义
local node = require("Lumi.Basic.node").node

node{
    id = "menu",
    entry = true,
    kind = "menu",
    edges = { "stage_1" },
}

node{
    id = "stage_1",
    kind = "stage",
    cluster = "Normal",
    edges = { "stage_1_boss", "menu" },
}

node{
    id = "ending",
    kind = "ed",
    terminal = true,
}
