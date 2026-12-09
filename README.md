# LuminosaGraphNodeInspector

LuminosaGraphNodeInspector 是 [LuaWAG](https://github.com/Community-LuaWAG/LuaWAG) 游戏引擎脚本库 Luminosa 的只读结点图检查器。它绑定基础增强库（Luminosa/Lumi/Basic/）里的 `node.lua`，读取脚本侧的结点登记表，把结点和边画成拓扑图，并在双击结点时打开对应源码。它不启动游戏、不修改脚本、不编辑结点，也不替代编辑器；它只回答三个问题：项目里有哪些结点、它们之间有哪些边、每个结点定义在哪个文件的哪一行。

这个工具面对的是实际项目，不是演示图。扫描器需要处理真实布局的 `Lumi/Basic/node.lua`、按层装载的 `WagLib` / `Lumi` / `Nosa` / `Project`、通过 helper 间接登记的结点，以及数量可能很大的 Project 文件。当前版本已经能在发行版项目上把扫描从三十多秒压到几十毫秒，并且保留了找不到结点时回退全量扫描的路径。

---

## 界面

主窗口分成四块：顶部工具栏、左侧层状态、中间拓扑图、右侧结点详情。工具栏负责绑定 `node.lua`、选择扫描目录、重新扫描、取消扫描、视图适配和布局控制；左侧显示每一层的加载结果和失败/警告清单；中间是自绘的结点图；右侧显示选中结点的属性、源码位置和出边。

| 操作 | 行为 |
|---|---|
| 单击结点 | 选中结点，右侧显示详情 |
| 拖动结点 | 只改变视图位置，不修改 `NodeRecord.Edges` 或图数据 |
| 拖动空白 | 平移画布 |
| 滚轮 | 以鼠标位置为中心缩放 |
| 双击结点 | 打开只读源码预览 |
| 双击折叠的簇卡片 | 展开该簇 |

顶栏另外提供搜索、kind 过滤和聚焦模式。搜索按 `id` / `kind` / `cluster` 匹配；聚焦只显示选中结点的 1~4 跳邻居；搜索结果和聚焦结果都会自动适配视图。结点可以拖动，但拖动不会改变拓扑；拖乱之后可以用“重置布局”恢复自动分层，也可以用“撤销布局”退回上一次位置，或者用“锁定布局”禁止继续拖动。

右侧的簇列表用复选框控制折叠。折叠后的簇在图上显示为一张卡片，跨簇边聚合到卡片；结点详情会列出静态边、动态边和缺失目标。源码预览支持行号、Lua 语法高亮、目标行高亮，以及“复制路径”、复制 `路径:行`、在资源管理器中显示和用默认编辑器打开。

---

## 扫描策略

扫描慢通常不是因为“读文件”，而是因为执行了与结点图无关的模块。Project 层如果无差别加载 `app.lua`、`main.lua`、`settings*.lua`，这些文件在初始化时会拉起重型运行库，结点图却完全用不到它们。因此扫描器先做候选分类，再做依赖闭包，最后才决定要不要加载剩余文件。

候选分类是一次轻量词法扫描：源码里出现 `node {`、`node(`、`.node` 调用，或者直接 `require` 结点模块，就认为这个文件可能登记结点。Project / Nosa 文件按候选优先执行；候选文件依赖的字面量 `require` 也会被加入候选集合。候选阶段拿到结点之后，无关文件会被跳过，并写入一条 `scan-scope` warning；如果候选阶段一个结点都没有，扫描器回退到全量 Project 扫描。这个策略明显偏向“先让图出来”，而不是“先加载整个游戏”。

扫描仍然需要保证图不是假的。结点位置、边、源码行来自 `node()` 登记表，不是正则猜出来的；候选分类只决定先加载谁，不替代登记表。代价是它仍然是启发式：深层 helper、动态拼接的 `require`、或者候选阶段已有结点但其他文件也登记结点时，可能漏掉一部分图。遇到这种情况，`scan-scope` warning 会提示“跳过了无关文件”，用户可以重新执行全量扫描确认。

扫描过程中会输出 NDJSON 事件，包括 `file_start`、`file_done`、`node` 和 `done`。GUI 收到 `node` 后先画 provisional 卡片，每 120ms 合并刷新一次，最终 JSON 到达后整体替换。这样大项目不会一直停在“扫描中”三个字上；代价是临时图的边可能还没到齐，而且刷新会重置当前 pan / zoom。

扫描结果会缓存到应用根目录下的 `cache\`。缓存 key 包含 `node.lua` 路径、模块名、Luminosa 根、所有扫描文件源码、所有模块源码和缓存版本；源码不变时直接复用结果，不再执行 Lua。当前缓存是整次扫描缓存，不是逐文件缓存。`settings.json`、`layouts\` 和 `cache\` 都写在应用根目录，不会写入用户目录；因此应用应放在可写目录中运行，不要放在只读的 `Program Files` 下。

---

## 环境与构建

需要 Windows 10 / 11、.NET SDK 8 和 WPF。项目目标框架是 `net8.0-windows`，Lua 虚拟机使用 NuGet 包 `KopiLua 1.0.6752.15716`；该包只发布了 `net461` 目标，因此 csproj 中按已知兼容性抑制了 `NU1701` 警告。

```powershell
dotnet build .\LuminosaGraphNodeInspector.csproj -c Debug
```

Debug 产物在 `debug\bin\LuminosaGraphNodeInspector.exe`，Release 产物在 `release\bin\LuminosaGraphNodeInspector.exe`。构建后的程序不依赖引擎安装目录，但扫描时需要指向真实的 `Luminosa` 目录和 Project。

---

## 运行

直接启动程序后，点击“绑定 node.lua”，选择 `<引擎根>\Luminosa\Lumi\Basic\node.lua`。默认扫描 `<引擎根>\Luminosa\Project`；如果项目在 `Projects` 卡带架里，或者想扫描别的 Project，点击“选择扫描目录”指定。

也可以从命令行直接打开 GUI：

```powershell
.\debug\bin\LuminosaGraphNodeInspector.exe `
  --open "C:\...\Luminosa\Lumi\Basic\node.lua" `
  --scan-root "C:\...\Luminosa\Project"
```

`--scan-root` 可选。CLI 的纯扫描模式如下：

```powershell
.\debug\bin\LuminosaGraphNodeInspector.exe `
  --run `
  --node "C:\...\Luminosa\Lumi\Basic\node.lua" `
  --module "Lumi.Basic.node" `
  --luminosa "C:\...\Luminosa" `
  --scan-root "C:\...\Luminosa\Project" `
  --events "$env:TEMP\scan.events" `
  --out "$env:TEMP\scan.json"
```

`--module` 由路径推导，当前真实布局是 `Lumi.Basic.node`；`--scan-root` 和 `--events` 可选；`--out` 必需。退出码 `0` 表示扫描成功（允许 warning），`1` 表示图错误或没有结点，`2` 表示工具误用或输出失败。

---

## 测试

```powershell
dotnet test .\tests\LuminosaGraphNodeInspector.Tests\LuminosaGraphNodeInspector.Tests.csproj
```

测试项目使用 xUnit，当前共有 13 项通过，覆盖图数据解析、真实扫描链、流式事件、布局持久化、Lua 语法高亮和缓存 key。UI 的拖拽、主题、源码窗口视觉验收还没有进入自动化测试套件。

---

## 目录结构

```text
App.xaml / App.xaml.cs      WPF 入口，--run / GUI 分流
MainWindow.xaml / .cs       主窗口、扫描、详情、主题
Graph/GraphView.cs          自绘拓扑图
Model/GraphModel.cs         结点 / 边 / 图文档
Scan/ProjectScan.cs         扫描计划、候选打分、依赖闭包
Scan/ScanRunner.cs          子进程 + 流式事件读取
Settings/ScanCache.cs       结果缓存
Lua/Bootstrap.cs            Lua 状态与自举
Scripts/bootstrap.lua       扫描主脚本
Source/LuaHighlighter.cs    Lua 词法高亮
Source/SourcePreviewWindow.cs 源码预览窗口
Theme/                      主题色与原生标题栏
tests/                      自动化测试
```

---

## 已知限制

候选打分和依赖闭包都是启发式，深层 helper、动态 `require`、字符串拼接依赖都可能漏检；候选阶段已有结点时不会自动全量扫描，只写 warning。流式卡片是临时图，边目标可能尚未到齐，刷新也会重置当前视图。布局持久化按源码位置和同名序号保存，源码位置变化后旧布局不一定能匹配。撤销只有单步栈，没有 redo。聚焦是 1~4 跳无向邻域，不区分上下游。超大 SCC 会回退 BFS 分层。源码高亮是词法级，不做语义分析。

---

## 非目标

结点编辑、拖拽连线、运行时调试、热重载、游戏启动器和完整 IDE 都不在这个工具的范围内。

---

## License

Apache License 2.0。见 [LICENSE](LICENSE)。
