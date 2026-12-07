/**
 * diff.js 单元测试（node --test，零依赖）：蓝图图 diff 噪声治理 R1。
 * 运行：cd tools/graph-viewer && node --test
 *
 * 覆盖：exportName 仅展示（nameOnly 噪声）、引脚显示元数据归噪声、引脚值归一化、
 *       连线按“节点匹配对 + pin 匹配对”的逻辑身份比较（GUID 漂移不产生假增删）、
 *       位置-only / 标题-only 噪声分类、真实改动不被吞。
 */
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import vm from 'node:vm';

/** diff.js 是 UMD（package.json type=module 下不能直接 require）：
 *  用 vm 分别按 CommonJS 与浏览器（globalThis.BPDiff）两种宿主加载。 */
const SOURCE = fs.readFileSync(new URL('../src/diff.js', import.meta.url), 'utf8');

function loadCommonJs() {
  const sandbox = { module: { exports: {} }, exports: {}, console };
  vm.createContext(sandbox);
  vm.runInContext(SOURCE, sandbox, { filename: 'diff.js' });
  return sandbox.module.exports;
}

function loadBrowser() {
  const sandbox = { console };
  vm.createContext(sandbox);
  vm.runInContext(SOURCE, sandbox, { filename: 'diff.js' });
  return sandbox;
}

const D = loadCommonJs();

function pin(name, direction, extra) {
  return Object.assign({
    pinGuid: 'pg-' + direction + '-' + name,
    name,
    friendlyName: '',
    direction,
    category: 'int',
    subCategory: '',
    containerType: '',
    defaultValue: '',
    defaultObject: '',
    isHidden: false,
    isNotConnectable: false,
    links: []
  }, extra || {});
}

function node(guid, exportName, extra) {
  return Object.assign({
    nodeGuid: guid,
    exportName,
    className: 'K2Node_CallFunction',
    title: exportName,
    position: { x: 0, y: 0 },
    size: { w: 0, h: 0 },
    properties: {},
    pins: []
  }, extra || {});
}

function graph(name, nodes) {
  return { name, className: 'EdGraph', graphGuid: name, nodes };
}

function doc(graphs) {
  return { schemaVersion: 1, source: 'test', graphs };
}

function run(baseGraphs, mineGraphs) {
  return D.diffAssets(doc(baseGraphs), doc(mineGraphs), { label: 'test' });
}

function matchedEntry(result, index) {
  return result.graphs[0].entries.matched[index || 0];
}

/* ------------------------------------------------------------------ */
/* 0. UMD 双宿主加载                                                    */
/* ------------------------------------------------------------------ */

test('UMD 加载：浏览器全局 BPDiff 可用（app.js 依赖 window.BPDiff）', () => {
  const browser = loadBrowser();
  assert.equal(typeof browser.BPDiff.diffAssets, 'function');
  assert.equal(typeof browser.BPDiff.internals.normPinValue, 'function');
});

/* ------------------------------------------------------------------ */
/* 1. exportName：仅展示 / 匹配用，变化不构成真实改动                     */
/* ------------------------------------------------------------------ */

test('exportName 漂移不算 propertyChanged，归入 nameOnly 噪声', () => {
  const base = graph('EventGraph', [
    node('g1', 'K2Node_CallFunction_4', { title: 'Call Function', pins: [pin('Then', 'output')] })
  ]);
  const mine = graph('EventGraph', [
    node('g1', 'K2Node_CallFunction_7', { title: 'Call Function', pins: [pin('Then', 'output')] })
  ]);
  const result = run([base], [mine]);
  const entry = matchedEntry(result);
  assert.equal(entry.matchStrategy, 'nodeGuid');
  assert.equal(entry.changes.propertyChanged, false, 'exportName 不再计入 propertyChanged');
  assert.equal(entry.changes.nameChanged, true);
  assert.equal(entry.noise, true);
  assert.deepEqual([...entry.noiseReasons], ['nameOnly']);
  assert.deepEqual({ ...entry.nameDiff }, { base: 'K2Node_CallFunction_4', mine: 'K2Node_CallFunction_7' });
  assert.deepEqual([...entry.fieldDiffs], [], 'exportName 不再进入 fieldDiffs');
  const stats = result.graphs[0].stats;
  assert.equal(stats.nodesPropertyChanged, 0);
  assert.equal(stats.nodesChanged, 1);
  assert.equal(stats.nodesMeaningful, 0);
  assert.equal(stats.noise.nameOnly, 1);
  assert.equal(stats.noise.total, 1);
});

test('className 变化仍是真实改动（不计入噪声）', () => {
  const base = graph('G', [node('g1', 'A', { className: 'K2Node_CallFunction' })]);
  const mine = graph('G', [node('g1', 'A', { className: 'K2Node_MacroInstance' })]);
  const result = run([base], [mine]);
  const entry = matchedEntry(result);
  assert.equal(entry.changes.propertyChanged, true);
  assert.equal(entry.noise, false);
  assert.equal(result.graphs[0].stats.noise.total, 0);
});

/* ------------------------------------------------------------------ */
/* 2. 引脚：语义字段 vs 显示元数据                                       */
/* ------------------------------------------------------------------ */

test('引脚显示元数据差异只归入 pinMetadataOnly 噪声', () => {
  const base = graph('G', [node('n1', 'A', {
    pins: [pin('Value', 'input', { friendlyName: 'Value', category: 'int', isHidden: false })]
  })]);
  const mine = graph('G', [node('n1', 'A', {
    pins: [pin('Value', 'input', { friendlyName: '数值', category: 'int', isHidden: true })]
  })]);
  const result = run([base], [mine]);
  const entry = matchedEntry(result);
  assert.equal(entry.changes.pinChanged, false, '显示元数据差异不算语义 pinChanged');
  assert.equal(entry.changes.metadataChanged, true);
  assert.equal(entry.pinDiffs.changed.length, 0);
  assert.equal(entry.pinDiffs.metadataCount, 1);
  assert.equal(entry.pinDiffs.metadata[0].changes.length, 2);
  assert.equal(entry.noise, true);
  assert.deepEqual([...entry.noiseReasons], ['pinMetadataOnly']);
  const stats = result.graphs[0].stats;
  assert.equal(stats.pinsChanged, 0);
  assert.equal(stats.noise.pinMetadataOnly, 1);
});

test('引脚类型 category/subCategory 变化是真实改动（不算噪声）', () => {
  const base = graph('G', [node('n1', 'A', {
    pins: [pin('Value', 'input', { friendlyName: 'Value', category: 'int', subCategory: '' })]
  })]);
  const mine = graph('G', [node('n1', 'A', {
    pins: [pin('Value', 'input', { friendlyName: 'Value', category: 'bool', subCategory: 'Advanced' })]
  })]);
  const result = run([base], [mine]);
  const entry = matchedEntry(result);
  assert.equal(entry.changes.pinChanged, true, 'pin 类型类别变化应算语义 pinChanged');
  assert.equal(entry.noise, false);
  const stats = result.graphs[0].stats;
  assert.equal(stats.pinsChanged, 1);
  assert.equal(stats.noise.pinMetadataOnly, 0);
});

test('引脚语义字段变化（direction/containerType/name）仍是真实改动', () => {
  const cases = [
    [{ name: 'Value' }, { name: 'Value2' }],
    [{ direction: 'input' }, { direction: 'output' }],
    [{ containerType: '' }, { containerType: 'Array' }]
  ];
  for (const [baseExtra, mineExtra] of cases) {
    const base = graph('G', [node('n1', 'A', { pins: [pin('Value', 'input', baseExtra)] })]);
    const mine = graph('G', [node('n1', 'A', { pins: [pin('Value2', 'input', mineExtra)] })]);
    const result = run([base], [mine]);
    const entry = matchedEntry(result);
    assert.equal(entry.noise, false, JSON.stringify([baseExtra, mineExtra]));
    assert.ok(entry.pinDiffs.added.length + entry.pinDiffs.removed.length + entry.pinDiffs.changed.length > 0);
  }
});

test('引脚增删仍是真实改动（ABP ControlRig 新增引脚场景）', () => {
  const base = graph('AnimGraph', [node('n1', 'ControlRig', { pins: [pin('Execute', 'input')] })]);
  const mine = graph('AnimGraph', [node('n1', 'ControlRig', {
    pins: [pin('Execute', 'input'), pin('ShoulderLOffset', 'output', { pinGuid: 'new-1' })]
  })]);
  const result = run([base], [mine]);
  const entry = matchedEntry(result);
  assert.equal(entry.changes.pinChanged, true);
  assert.equal(entry.pinDiffs.added.length, 1);
  assert.equal(entry.pinDiffs.added[0].name, 'ShoulderLOffset');
  assert.equal(entry.noise, false);
});

/* ------------------------------------------------------------------ */
/* 3. 引脚值归一化                                                       */
/* ------------------------------------------------------------------ */

test('引脚值归一化：""/"None"、数值文本等价后不产生差异', () => {
  const cases = [
    ['', 'None'],
    ['None', ''],
    ['0', '0.000000'],
    ['1.0', '1'],
    ['-0', '0'],
    ['+1', '1.000000']
  ];
  for (const [baseValue, mineValue] of cases) {
    const base = graph('G', [node('n1', 'A', { pins: [pin('Value', 'input', { defaultValue: baseValue })] })]);
    const mine = graph('G', [node('n1', 'A', { pins: [pin('Value', 'input', { defaultValue: mineValue })] })]);
    const result = run([base], [mine]);
    const entry = matchedEntry(result);
    assert.equal(entry.changes.pinChanged, false, `${baseValue} vs ${mineValue}`);
    assert.equal(entry.noise, false, `${baseValue} vs ${mineValue} 等价后不应产生任何噪声`);
    assert.equal(result.graphs[0].stats.noise.total, 0);
  }
});

test('引脚值真实变化（25 → 10）仍被报告为语义 pinChanged', () => {
  const base = graph('G', [node('n1', 'A', { pins: [pin('Value', 'input', { defaultValue: '25' })] })]);
  const mine = graph('G', [node('n1', 'A', { pins: [pin('Value', 'input', { defaultValue: '10' })] })]);
  const result = run([base], [mine]);
  const entry = matchedEntry(result);
  assert.equal(entry.changes.pinChanged, true);
  assert.equal(entry.noise, false);
  assert.equal(entry.pinDiffs.changed[0].changes.length, 1);
  assert.equal(entry.pinDiffs.changed[0].changes[0].field, 'defaultValue');
  assert.equal(entry.pinDiffs.changed[0].changes[0].base, '25');
  assert.equal(entry.pinDiffs.changed[0].changes[0].mine, '10');
  assert.equal(result.graphs[0].stats.noise.total, 0);
});

test('defaultObject 同样做 ""/"None" 与数值归一化', () => {
  const mk = (value) => graph('G', [node('n1', 'A', { pins: [pin('Target', 'input', { defaultObject: value })] })]);
  assert.equal(run([mk('')], [mk('None')]).graphs[0].stats.nodesPinChanged, 0);
  assert.equal(run([mk('/Game/X.X')], [mk('/Game/Y.Y')]).graphs[0].entries.matched[0].changes.pinChanged, true);
});

/* ------------------------------------------------------------------ */
/* 4. 连线：逻辑身份（节点匹配对 + pin 匹配对）                           */
/* ------------------------------------------------------------------ */

/** A(Then output) → B(Execute input)。 */
function chainDocs(suffix) {
  const guid = (name) => name + '-' + suffix;
  const aOut = 'p-' + suffix + '-a-then';
  const bIn = 'p-' + suffix + '-b-exec';
  const bOut = 'p-' + suffix + '-b-then';
  const a = node(guid('n-a'), 'K2Node_CallFunction_A', {
    pins: [pin('Then', 'output', { pinGuid: aOut, links: [{ nodeGuid: guid('n-b'), pinGuid: bIn }] })]
  });
  const b = node(guid('n-b'), 'K2Node_CallFunction_B', {
    pins: [
      pin('Execute', 'input', { pinGuid: bIn }),
      pin('Then', 'output', { pinGuid: bOut })
    ]
  });
  return graph('EventGraph', [a, b]);
}

test('节点/引脚 GUID 全漂移但拓扑不变：不产生假 linksAdded/Removed', () => {
  const base = chainDocs('base');
  const mine = chainDocs('mine');
  const result = run([base], [mine]);
  const graphDiff = result.graphs[0];
  assert.equal(graphDiff.stats.linksAdded, 0, 'GUID 漂移不应误报新增连线');
  assert.equal(graphDiff.stats.linksRemoved, 0, 'GUID 漂移不应误报删除连线');
  assert.equal(graphDiff.stats.linksUnchanged, 1);
  assert.equal(graphDiff.stats.linksBase, 1);
  assert.equal(graphDiff.stats.linksMine, 1);
  assert.equal(graphDiff.stats.nodesLinkChanged, 0);
  for (const entry of graphDiff.entries.matched) {
    assert.equal(entry.changes.linkChanged, false);
    assert.equal(entry.noise, false);
  }
  // 节点匹配落到 exportName 兜底（GUID 已漂移）
  assert.equal(result.stats.matchStrategies.exportName, 2);
  // 边明细仍解析出真实端点（供 Node Graph 画线）
  assert.equal(graphDiff.edges.unchanged.length, 1);
  assert.equal(graphDiff.edges.unchanged[0].a.nodeKey.startsWith('m:'), true);
});

test('真实连线新增/删除仍被报告（不能被逻辑身份吞掉）', () => {
  const base = chainDocs('base');
  const mine = chainDocs('mine');
  // mine 侧新增第三个节点 C，并从 B.Then 连到 C.Execute
  mine.nodes.push(node('n-c', 'K2Node_CallFunction_C', {
    pins: [
      pin('Execute', 'input', { pinGuid: 'p-c-exec' }),
      pin('Then', 'output', { pinGuid: 'p-c-then' })
    ]
  }));
  mine.nodes[1].pins[1].links.push({ nodeGuid: 'n-c', pinGuid: 'p-c-exec' });
  const result = run([base], [mine]);
  const graphDiff = result.graphs[0];
  assert.equal(graphDiff.stats.nodesAdded, 1);
  assert.equal(graphDiff.stats.linksAdded, 1);
  assert.equal(graphDiff.stats.linksRemoved, 0);
  assert.ok(graphDiff.entries.added.length === 1);
  assert.equal(graphDiff.entries.added[0].noise, false);
});

test('真实连线删除仍被报告', () => {
  const base = chainDocs('base');
  const mine = chainDocs('mine');
  mine.nodes[0].pins[0].links = [];
  mine.nodes.pop();
  const result = run([base], [mine]);
  const graphDiff = result.graphs[0];
  assert.equal(graphDiff.stats.nodesRemoved, 1);
  assert.equal(graphDiff.stats.linksRemoved, 1);
  assert.equal(graphDiff.stats.linksAdded, 0);
});

/* ------------------------------------------------------------------ */
/* 5. 噪声分类：positionOnly / titleOnly / 混合                          */
/* ------------------------------------------------------------------ */

test('仅位置变化：moved=true 但归入 positionOnly 噪声', () => {
  const base = graph('G', [node('n1', 'A')]);
  const mine = graph('G', [node('n1', 'A', { position: { x: 40, y: -10 } })]);
  const result = run([base], [mine]);
  const entry = matchedEntry(result);
  assert.equal(entry.changes.moved, true);
  assert.equal(entry.noise, true);
  assert.deepEqual([...entry.noiseReasons], ['positionOnly']);
  const stats = result.graphs[0].stats;
  assert.equal(stats.nodesMoved, 1);
  assert.equal(stats.nodesMeaningful, 0);
  assert.equal(stats.noise.positionOnly, 1);
});

test('仅 title 启发式变化：titleOnly 噪声，不计入真实改动', () => {
  const base = graph('G', [node('n1', 'A', { title: 'Call Function' })]);
  const mine = graph('G', [node('n1', 'A', { title: 'Call Function (new)' })]);
  const result = run([base], [mine]);
  const entry = matchedEntry(result);
  assert.equal(entry.heuristicDiffs.length, 1);
  assert.equal(entry.noise, true);
  assert.deepEqual([...entry.noiseReasons], ['titleOnly']);
  assert.equal(result.graphs[0].stats.noise.titleOnly, 1);
  assert.equal(result.graphs[0].stats.nodesMeaningful, 0);
});

test('位置 + 标题混合噪声：只计入 title 无关的 positionOnly', () => {
  const base = graph('G', [node('n1', 'A', { title: 'old' })]);
  const mine = graph('G', [node('n1', 'A', { title: 'new', position: { x: 8, y: 8 } })]);
  const result = run([base], [mine]);
  const entry = matchedEntry(result);
  assert.deepEqual([...entry.noiseReasons], ['positionOnly', 'titleOnly']);
  assert.equal(entry.noise, true);
  const noise = result.graphs[0].stats.noise;
  assert.equal(noise.positionOnly, 1);
  assert.equal(noise.titleOnly, 0);
});

test('移动 + 属性真实变化：整体不是噪声（真实改动优先）', () => {
  const base = graph('G', [node('n1', 'A', { properties: { Energy: 25 } })]);
  const mine = graph('G', [node('n1', 'A', {
    properties: { Energy: 10 },
    position: { x: 12, y: 6 }
  })]);
  const result = run([base], [mine]);
  const entry = matchedEntry(result);
  assert.equal(entry.changes.moved, true);
  assert.equal(entry.changes.propertyChanged, true);
  assert.equal(entry.noise, false);
  assert.equal(result.graphs[0].stats.nodesMeaningful, 1);
  assert.equal(result.graphs[0].stats.noise.total, 0);
});

test('exportName 噪声 + 真实引脚变化：整体不是噪声', () => {
  const base = graph('G', [node('n1', 'K2Node_CallFunction_4', {
    title: 'Call Function',
    pins: [pin('Value', 'input')]
  })]);
  const mine = graph('G', [node('n1', 'K2Node_CallFunction_7', {
    title: 'Call Function',
    pins: [pin('Value', 'input', { defaultValue: '3' })]
  })]);
  const result = run([base], [mine]);
  const entry = matchedEntry(result);
  assert.equal(entry.changes.nameChanged, true);
  assert.equal(entry.changes.pinChanged, true);
  assert.equal(entry.noise, false);
  assert.deepEqual([...entry.noiseReasons], ['nameOnly']);
});

/* ------------------------------------------------------------------ */
/* 6. 全图新增 / 删除、空图与统计聚合                                     */
/* ------------------------------------------------------------------ */

test('整图新增：节点全部为 added，不算噪声', () => {
  const result = run([], [graph('NewGraph', [node('n1', 'A'), node('n2', 'B')])]);
  assert.equal(result.stats.graphsAdded, 1);
  assert.equal(result.stats.nodesAdded, 2);
  assert.equal(result.stats.noise.total, 0);
  const graphDiff = result.graphs[0];
  assert.equal(graphDiff.entries.added.length, 2);
  assert.ok(graphDiff.entries.added.every((entry) => entry.noise === false));
});

test('相同文档：0 差异、噪声计数全 0', () => {
  const base = chainDocs('same');
  const result = run([base], [JSON.parse(JSON.stringify(base))]);
  assert.equal(result.graphs[0].stats.nodesChanged, 0);
  assert.equal(result.graphs[0].stats.linksAdded + result.graphs[0].stats.linksRemoved, 0);
  assert.deepEqual({ ...result.stats.noise }, { positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0, titleOnly: 0, total: 0 });
  assert.equal(result.stats.nodesNoise, 0);
});

test('多图噪声计数聚合到顶层 stats', () => {
  const base = [
    graph('G1', [node('n1', 'A')]),
    graph('G2', [node('n2', 'B')])
  ];
  const mine = [
    graph('G1', [node('n1', 'A', { position: { x: 5, y: 5 } })]),
    graph('G2', [node('n2', 'B2')]) // exportName-only
  ];
  const result = run(base, mine);
  assert.equal(result.stats.noise.positionOnly, 1);
  assert.equal(result.stats.noise.nameOnly, 1);
  assert.equal(result.stats.noise.total, 2);
  assert.equal(result.stats.nodesNoise, 2);
});

test('旧报告数据形状兼容：缺失可选字段不抛异常且噪声为 0', () => {
  const legacyNode = { nodeGuid: 'n1', exportName: 'A', className: 'K2Node', properties: {} };
  const legacyGraph = { name: 'G', nodes: [legacyNode] };
  const result = run([legacyGraph], [{ name: 'G', nodes: [{ nodeGuid: 'n1', exportName: 'A', className: 'K2Node', properties: {} }] }]);
  assert.equal(result.graphs[0].stats.noise.total, 0);
  assert.equal(result.stats.noise.total, 0);
  // GUI/概览消费的既有字段仍在
  for (const key of ['graphsAdded', 'nodesAdded', 'nodesChanged', 'pinsChanged', 'linksAdded']) {
    assert.equal(typeof result.stats[key], 'number');
  }
});

/* ------------------------------------------------------------------ */
/* 6. Node Graph「函数图」列表过滤：graphAnyChangeCount /                  */
/*    graphMeaningfulChangeCount / visibleGraphIndices                 */
/* ------------------------------------------------------------------ */

const FILTER_DIFF = loadCommonJs();

test('图变更计数：只看变更含噪声，只看真实改动排除噪声', () => {
  const noiseOnly = { nodesChanged: 1, nodesMeaningful: 0, noise: { positionOnly: 1, total: 1 } };
  assert.equal(FILTER_DIFF.graphAnyChangeCount(noiseOnly, 'matched'), 1);
  assert.equal(FILTER_DIFF.graphMeaningfulChangeCount(noiseOnly, 'matched'), 0);

  const realOnly = { nodesAdded: 1, nodesMeaningful: 2, pinsAdded: 1, linksRemoved: 1 };
  assert.ok(FILTER_DIFF.graphAnyChangeCount(realOnly, 'matched') > 0);
  assert.ok(FILTER_DIFF.graphMeaningfulChangeCount(realOnly, 'matched') > 0);
  assert.equal(FILTER_DIFF.graphMeaningfulChangeCount(realOnly, 'matched'), 5);
});

test('整图新增/删除即使 0 节点也算变化（图级事件不被隐藏）', () => {
  assert.ok(FILTER_DIFF.graphAnyChangeCount({}, 'added') >= 1);
  assert.ok(FILTER_DIFF.graphMeaningfulChangeCount({}, 'removed') >= 1);
});

test('缺失 stats / status 时防御为 0', () => {
  assert.equal(FILTER_DIFF.graphAnyChangeCount(undefined, undefined), 0);
  assert.equal(FILTER_DIFF.graphMeaningfulChangeCount(null, null), 0);
});

test('visibleGraphIndices：四种开关组合的可见图与隐藏数', () => {
  const graphs = [
    { status: 'matched', stats: { nodesChanged: 1, nodesMeaningful: 0 } }, // 仅噪声
    { status: 'matched', stats: { nodesAdded: 1, nodesMeaningful: 2 } },   // 真实改动
    { status: 'added', stats: {} }                                         // 整图新增（0 节点）
  ];

  const none = FILTER_DIFF.visibleGraphIndices(graphs, { onlyReal: false, onlyChanged: false });
  assert.deepEqual(Array.from(none.indices), [0, 1, 2]);
  assert.equal(none.hidden, 0);

  const onlyReal = FILTER_DIFF.visibleGraphIndices(graphs, { onlyReal: true, onlyChanged: false });
  assert.deepEqual(Array.from(onlyReal.indices), [1, 2]);
  assert.equal(onlyReal.hidden, 1);

  const onlyChanged = FILTER_DIFF.visibleGraphIndices(graphs, { onlyReal: false, onlyChanged: true });
  assert.deepEqual(Array.from(onlyChanged.indices), [0, 1, 2]);
  assert.equal(onlyChanged.hidden, 0);

  const both = FILTER_DIFF.visibleGraphIndices(graphs, { onlyReal: true, onlyChanged: true });
  assert.deepEqual(Array.from(both.indices), [1, 2]);
  assert.equal(both.hidden, 1);
});

test('图列表过滤辅助函数在 internals 与模块顶层均可访问', () => {
  for (const fn of ['graphAnyChangeCount', 'graphMeaningfulChangeCount', 'visibleGraphIndices']) {
    assert.equal(typeof FILTER_DIFF[fn], 'function');
    assert.equal(typeof FILTER_DIFF.internals[fn], 'function');
  }
});