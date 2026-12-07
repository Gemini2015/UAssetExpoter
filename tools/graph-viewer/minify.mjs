/**
 * 蓝图 graph diff HTML 报告的可读源码 → 生产资源压缩脚本。
 *
 * 输入（可读源码，人工维护）：
 *   tools/graph-viewer/src/{structured.cjs, app.js, diff.js, styles.css, report-template.html}
 *   —— structured.cjs 是语义 diff 结构化双栏的核心（纯函数，node:test 可 require 测试），
 *      压缩时拼接到 app.js 资源前部（浏览器 window.UAStruct），不新增第 5 个内嵌资源。
 * 输出（构建产物，随程序集内嵌）：
 *   src/UAssetExporter/Resources/GraphViewer/{app.js, diff.js, styles.css, report-template.html}
 *
 * 用法（在仓库根目录）：
 *   cd tools/graph-viewer
 *   npm install        # 首次：安装 terser / csso
 *   node minify.mjs
 *
 * 说明：
 * - `UAssetExporter.csproj` 通过 `<EmbeddedResource Include="Resources\GraphViewer\**\*" />`
 *   把 Resources/GraphViewer 下的文件嵌入程序集，HTML 报告运行时读取；
 *   因此**只需改 tools/graph-viewer/src 并重新运行本脚本**，不要直接改 Resources 里的压缩产物。
 * - 模板中的 `{{...}}` 占位符必须保持完整（脚本会校验），否则 GraphHtmlReport 渲染会失败。
 * - terser 压缩关闭 `evaluate`，避免把拼接字符串折叠成 `http://` 字面量（测试会断言报告无外部链接）。
 */
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { minify as terserMinify } from 'terser';
import { minify as cssMinify } from 'csso';

const here = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(here, '..', '..');
const sourceDir = path.join(here, 'src');
const resourceDir = path.join(repoRoot, 'src', 'UAssetExporter', 'Resources', 'GraphViewer');

const files = ['app.js', 'diff.js', 'styles.css', 'report-template.html'];
// app.js 资源 = structured.cjs（结构化双栏核心，供 node:test 直接 require）+ app.js（UI）
const appSourceParts = ['structured.cjs', 'app.js'];
const requiredPlaceholders = [
  'DOC_TITLE',
  'SOURCE_BADGE',
  'HEADER_META',
  'INFO_PANEL',
  'STYLES',
  'DIFF_JS',
  'APP_JS',
  'DATA_JSON',
  'LEVEL2_NOTICE',
  'LEVEL3_NOTICE',
];

if (!fs.existsSync(resourceDir)) {
  console.error(`未找到资源输出目录: ${resourceDir}`);
  process.exit(1);
}

const originals = {};
for (const name of files) {
  const full = path.join(sourceDir, name);
  if (!fs.existsSync(full)) {
    console.error(`缺少可读源文件: ${full}`);
    process.exit(1);
  }
  if (name === 'app.js') {
    const parts = [];
    for (const part of appSourceParts) {
      const partPath = path.join(sourceDir, part);
      if (!fs.existsSync(partPath)) {
        console.error(`缺少可读源文件: ${partPath}`);
        process.exit(1);
      }
      parts.push(fs.readFileSync(partPath, 'utf8'));
    }
    originals[name] = parts.join('\n;\n');
  } else {
    originals[name] = fs.readFileSync(full, 'utf8');
  }
}

const missing = requiredPlaceholders.filter((p) => !originals['report-template.html'].includes('{{' + p + '}}'));
if (missing.length > 0) {
  console.error('模板缺少必要占位符:', missing.join(', '));
  process.exit(1);
}

function minifyHtml(html) {
  let out = html;
  out = out.replace(/<!--[\s\S]*?-->/g, '');
  out = out.replace(/>\s*\n\s*</g, '><');
  out = out.replace(/[ \t]+\n/g, '\n');
  out = out.replace(/\n{2,}/g, '\n');
  out = out.replace(/^\s+|\s+$/g, '');
  // HTML5 允许安全值省略属性引号：仅限非测试断言依赖的属性（id/class/data-tab/data-diff-mode 保留引号）。
  out = out.replace(/ (type|role|aria-selected|aria-pressed|autocomplete|data-view|data-mode|data-sem-view|data-filter)="([\w-]+)"/g, ' $1=$2');
  return out;
}

const results = [];
for (const name of files) {
  const original = originals[name];
  let minified;
  if (name.endsWith('.js')) {
    const result = await terserMinify(original, {
      // evaluate 关闭：避免把拼接字符串折叠成 http:// 字面量（报告静态检查断言无外链）。
      compress: { evaluate: false, passes: 3, drop_console: false, drop_debugger: true },
      mangle: { toplevel: true },
      format: { comments: false, ascii_only: false },
    });
    minified = result.code;
  } else if (name.endsWith('.css')) {
    minified = cssMinify(original).css;
  } else {
    minified = minifyHtml(original);
  }
  fs.writeFileSync(path.join(resourceDir, name), minified, 'utf8');
  results.push({ name, before: Buffer.byteLength(original, 'utf8'), after: Buffer.byteLength(minified, 'utf8') });
}

let before = 0;
let after = 0;
for (const r of results) {
  before += r.before;
  after += r.after;
  console.log(`${r.name.padEnd(22)} ${String(r.before).padStart(7)} -> ${String(r.after).padStart(7)} bytes`);
}
console.log(`TOTAL                  ${String(before).padStart(7)} -> ${String(after).padStart(7)} bytes`);
console.log('生成的 Resources 已更新；请运行 dotnet build / dotnet test 验证。');