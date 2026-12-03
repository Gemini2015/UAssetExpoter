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
│   ├── app.js                 # 概览/语义 diff/节点列表/Node Graph 交互
│   └── diff.js                # 图 diff 引擎（纯函数，浏览器 + Node 共用）
├── minify.mjs                 # 压缩脚本：src → Resources/GraphViewer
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
- 语义 diff 为 **Tortoise 风格左右两栏**（左 BASE / 右 MINE）：`Added` 仅右栏、`Removed` 仅左栏、
  `Changed` 两栏展示并对值做词级差异高亮（`ins.dl-ins` / `del.dl-del`）；行按对象 / 段落分组（`.dl-group`），
  单滚动容器承载两栏（天然同步滚动），列头固定；≤900px 退化为上下堆叠。
- **精简 / 完整模式**：顶部 `#diffModeToggle` 切换（`data-diff-mode="concise|full"`，默认精简，选择写 `localStorage`
  键 `uasset.diffMode`）。内嵌 JSON 一次包含两种模式数据（`semantic.changes` 全量 + `semantic.concise.changes` 精简投影），
  切换只重渲染前端、不重新生成报告；隐藏条数与分类明细见 `semantic.hidden`（概览页 + `#semModeNote` 展示）。
- 页面稳定标记（测试/自动化依赖）：`data-tab="overview|semantic|level2|level3"`、`#graph-diff-data`、
  `#diffModeToggle`、`#semDlHead`（两栏列头）、`#semModeNote`（模式说明条）、`.sem-row.dl-row` / `.dl-side`、
  上一处/下一处按钮、聚焦变更、节点搜索、复制路径等；改版时保持这些标记或同步更新测试。
- 交互快捷键：`1/2/3/4` 切 tab，`+/-` 缩放，`0` 全图，`F` 聚焦变更，`[`/`]` 上下一处，`Esc` 清除选中，`/` 搜索。
- 深链接（截图/自动化）：`#semantic[:kind][:concise|full][:query]`，如 `#semantic:changed:full`、
  `#semantic:binary`、`#semantic:all:full:Imports%5B116%5D`。
- 压缩后资源总体积目标 ≤130KB（当前约 117.5KB = app.js 63.7KB + diff.js 19.2KB + styles.css 27.7KB + 模板 6.9KB）。