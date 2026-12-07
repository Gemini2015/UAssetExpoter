# graph-viewer（HTML 报告前端源码）

`src/UAssetExporter/Resources/GraphViewer/` 下的 4 个文件是 **terser/csso 压缩后的产物**，由
`UAssetExporter.csproj` 作为 `EmbeddedResource` 嵌入程序集，`diff --format=html` / `diff --tortoise`
生成单文件报告时读取。

本目录保存**可读源码**与压缩脚本，修改 UI 时改这里，不要直接改 Resources 的压缩产物：

```
tools/graph-viewer/
├── src/
│   ├── report-template.html   # 单文件报告骨架（含 {{...}} 占位符）
│   ├── styles.css             # 报告样式（深色主题/响应式）
│   ├── app.js                 # 概览/结构化双栏/平铺两栏/节点列表/Node Graph 交互与渲染
│   ├── structured.cjs         # 结构化双栏纯函数（path 解析/树构建/快照解码/友好值，浏览器+Node 共用）
│   └── diff.js                # 图 diff 引擎（纯函数，浏览器 + Node 共用）
├── test/structured.test.mjs   # 前端纯函数单测（node --test）
├── minify.mjs                 # 压缩脚本：src → Resources/GraphViewer（structured.cjs 拼接到 app.js 前部）
└── package.json               # terser 5.51.4 / csso 5.0.5
```

## 工作流

```powershell
cd tools/graph-viewer
npm install          # 首次安装 terser / csso
node minify.mjs      # 从 src/ 生成 src/UAssetExporter/Resources/GraphViewer/*
cd ../..
dotnet build src/UAssetExporter/UAssetExporter.csproj -c Release
dotnet test tests/UAssetExporter.Tests -c Release
```

脚本会：
- 校验模板占位符齐全：`DOC_TITLE / SOURCE_BADGE / HEADER_META / INFO_PANEL / STYLES / DIFF_JS / APP_JS / DATA_JSON`；
- JS 用 terser（关闭 `evaluate` 常量折叠，避免生成 `http://` 字面量，测试断言报告无外链）；
- CSS 用 csso，模板做空白压缩。

## 约定

- 报告为**单文件自包含**：不得引入外部 http(s) 资源/CDN；数据通过 `<script id="graph-diff-data" type="application/json">` 内嵌。
- 语义 diff **默认 = 结构化双栏**：左 BASE / 右 MINE 同构结构化树逐行对齐（section → 对象/图/节点 → 属性 →
  列表项/值），缩进/折叠、`+` 仅右 / `−` 仅左 / `~` 两侧值 + 词级高亮、派生折叠（`.st-row` / `t-entity` /
  `data-entity-key` / `data-raw-ref`）；实体头「展开完整对象」消费 `presentation.snapshots`（gzip+base64，
  `DecompressionStream` 解压，缺失/不支持时降级为纯 S0 结构化变更树）。
- **平铺两栏**保留为高级模式（`#semViewToggle`；v4 的 `.dl-row/.dl-side/.dl-group` 扁平行视图，
  `Added` 仅右、`Removed` 仅左、`Changed` 两栏 + `ins.dl-ins`/`del.dl-del`）；≤900px 时退化为上下堆叠。
- 打开报告默认落在 `data-tab="semantic"` 的结构化双栏（无语义差异时回退 overview）。
- **精简 / 完整模式**：顶部 `#diffModeToggle` 切换（`data-diff-mode="concise|full"`，默认精简，选择写 `localStorage`
  键 `uasset.diffMode`）。内嵌 JSON 一次包含两种模式数据（`semantic.changes` 全量 + `semantic.concise.changes` 精简投影），
  切换只重渲染前端、不重新生成报告；隐藏条数与分类明细见 `semantic.hidden`（概览页 + `#semModeNote` 展示）。
- 页面稳定标记（测试/自动化依赖）：`data-tab="overview|semantic|level2|level3"`、`#graph-diff-data`、
  `#diffModeToggle`、`#semDlHead`（两栏列头）、`#semModeNote`（模式说明条）、`.sem-row.dl-row` / `.dl-side`、
  上一处/下一处按钮、聚焦变更、节点搜索、复制路径等；改版时保持这些标记或同步更新测试。
- 交互快捷键：`1/2/3/4` 切 tab，`+/-` 缩放，`0` 全图，`F` 聚焦变更，`[`/`]` 上下一处，`Esc` 清除选中，`/` 搜索。
- 深链接（截图/自动化）：`#semantic[:kind][:concise|full][:query]`（如 `#semantic:changed:full`、`#semantic:binary`、
  `#semantic:all:full:Imports%5B116%5D`）；结构化视图专属：`#semantic:struct`、`#semantic:flat`、
  `#semantic:struct:entity:<urlencoded entityKey>`（自动展开该实体快照）。
- 前端纯函数单测：`cd tools/graph-viewer && node --test`（diff/structured 全部用例，当前 48 个）。
- 压缩后资源体积**不设硬上限**（用户确认）：`npm run minify` 后记录四个文件实测大小即可
  （当前约 172KB = app.js 111.6KB + diff.js 21.6KB + styles.css 30.9KB + 模板 8.0KB）。