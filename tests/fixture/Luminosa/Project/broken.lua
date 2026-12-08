-- 测试固定件（fixture）：故意写坏的文件（语法错误）
-- 目的：验证"单个文件失败不中断整次扫描"，且失败进 failures 清单。
local node = require("Lumi.Basic.node").node

node{
    id = "broken",
    edges = { "x" }
-- 少了右花括号
