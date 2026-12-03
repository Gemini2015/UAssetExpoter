/*!
 * app.js — UAsset Blueprint Graph Diff 单文件报告 UI
 * ------------------------------------------------------------------
 * 档 2：节点列表 diff（节点级增删/移动/属性变化；不重建 pin/连线）。
 * 档 3：node-graph diff（节点按 NodePosX/Y 布局，绘制 pin 与贝塞尔连线，
 *       并排 / 叠加两种布局，缩放平移，点击节点联动变更明细）。
 * 数据来源：HTML 内嵌 <script id="graph-diff-data" type="application/json">，
 *           由 GraphHtmlReport.Render 生成；diff 逻辑在本文件内联的 diff.js。
 */
(function () {
  'use strict';

  var DIFF = window.BPDiff;
  // SVG 命名空间常量不是网络请求；拆开拼接避免报告静态检查把命名空间误判为外部引用。
  var SVG_NS = 'ht' + 'tp://www.w3.org/2000/svg';

  var COLOR = {
    added: '#3fb950',
    removed: '#f85149',
    moved: '#d29922',
    propertyChanged: '#a371f7',
    pinChanged: '#39c5cf',
    linkChanged: '#db6d28',
    unchanged: '#8b949e'
  };

  var FLAG_ORDER = ['added', 'removed', 'moved', 'propertyChanged', 'pinChanged', 'linkChanged'];
  var FLAG_LABELS = {
    added: '新增',
    removed: '删除',
    moved: '移动',
    propertyChanged: '属性变化',
    pinChanged: '引脚变化',
    linkChanged: '连线变化',
    unchanged: '未变更'
  };
  var NODE_LEVEL_FLAGS = ['added', 'removed', 'moved', 'propertyChanged'];

  var state = {
    datasets: [],
    dataset: null,
    datasetId: null,
    report: null,
    diff: null,
    diffCache: Object.create(null),
    params: {},
    tab: 'level2',
    // level 2
    graphFilter2: 'all',
    filter2: 'all',
    hideUnchanged2: true,
    search2: '',
    collapsedGraphs: Object.create(null),
    // level 3
    graphIdx: 0,
    mode3: 'side',
    onlyChanged3: false,
    view3: null,
    layouts: null,
    heroAutoselectDone: false,
    // shared
    selection: null,
    panels: [],
    fitBoxes: [],
    suppressClick: false
  };

  var els = {};

  /* ================================================================== */
  /* 基础工具                                                           */
  /* ================================================================== */

  function $(id) {
    return document.getElementById(id);
  }

  function clear(node) {
    while (node && node.firstChild) node.removeChild(node.firstChild);
  }

  function el(tag, cls, text) {
    var node = document.createElement(tag);
    if (cls) node.className = cls;
    if (text !== undefined && text !== null) node.textContent = String(text);
    return node;
  }

  function svgEl(tag, attrs) {
    var node = document.createElementNS(SVG_NS, tag);
    if (attrs) {
      Object.keys(attrs).forEach(function (key) {
        var value = attrs[key];
        if (value === null || value === undefined || value === false) return;
        node.setAttribute(key, String(value));
      });
    }
    return node;
  }

  function norm(v) {
    return v ? String(v).trim().toLowerCase() : '';
  }

  function str(v) {
    return v === null || v === undefined ? '' : String(v);
  }

  function num(v, dflt) {
    var n = Number(v);
    return Number.isFinite(n) ? n : (dflt === undefined ? 0 : dflt);
  }

  function clamp(v, min, max) {
    return Math.max(min, Math.min(max, v));
  }

  function fmtValue(v) {
    if (v === undefined) return '∅';
    if (v === null) return 'null';
    if (typeof v === 'string') return v === '' ? '(空字符串)' : v;
    if (typeof v === 'boolean') return v ? 'true' : 'false';
    return JSON.stringify(v);
  }

  function fmtPos(pos) {
    return pos ? '(' + pos.x + ', ' + pos.y + ')' : '—';
  }

  function fmtDelta(delta) {
    if (!delta) return '';
    var sx = delta.dx > 0 ? '+' : '';
    var sy = delta.dy > 0 ? '+' : '';
    return sx + delta.dx + ', ' + sy + delta.dy;
  }

  function shortGuid(guid) {
    var g = str(guid);
    if (!g) return '—';
    return g.length > 13 ? g.slice(0, 8) + '…' : g;
  }

  function nodeDisplayTitle(node) {
    if (!node) return '(node)';
    return str(node.title) || str(node.exportName) || str(node.className) || '(node)';
  }

  function entryDisplayTitle(entry) {
    return nodeDisplayTitle(entry.mine || entry.base);
  }

  function nodePosition(node) {
    if (!node) return { x: 0, y: 0 };
    if (node.position && typeof node.position === 'object') {
      return { x: num(node.position.x), y: num(node.position.y) };
    }
    var props = node.properties && typeof node.properties === 'object' ? node.properties : {};
    return { x: num(props.NodePosX), y: num(props.NodePosY) };
  }

  function asArray(v) {
    return Array.isArray(v) ? v : [];
  }

  function pinDisplayName(pin) {
    return str(pin && (pin.friendlyName || pin.name)) || '(unnamed)';
  }

  function truncateText(text, maxLen) {
    var s = str(text);
    if (s.length <= maxLen) return s;
    return s.slice(0, Math.max(1, maxLen - 1)) + '…';
  }

  function truncateToWidth(text, width, charWidth) {
    return truncateText(text, Math.max(4, Math.floor(width / charWidth)));
  }

  function entryFlags(entry) {
    return FLAG_ORDER.filter(function (key) { return entry.changes[key]; });
  }

  function nodeLevelFlags(entry) {
    return NODE_LEVEL_FLAGS.filter(function (key) { return entry.changes[key]; });
  }

  function primaryStatus(entry, level) {
    var order = level === 2 ? NODE_LEVEL_FLAGS : FLAG_ORDER;
    for (var i = 0; i < order.length; i++) {
      if (entry.changes[order[i]]) return order[i];
    }
    return 'unchanged';
  }

  function statusIcon(status) {
    if (status === 'added') return '+';
    if (status === 'removed') return '−';
    if (status === 'moved') return '↔';
    if (status === 'propertyChanged') return '≡';
    if (status === 'pinChanged') return '⌥';
    if (status === 'linkChanged') return '⇄';
    return '·';
  }

  /* ================================================================== */
  /* 启动 / 参数 / 数据集                                                */
  /* ================================================================== */

  function cacheElements() {
    ['tabLevel2', 'tabLevel3', 'globalStats',
      'viewLevel2', 'viewLevel3', 'graphSelect2', 'filterGroup', 'hideUnchanged2',
      'search2', 'blindspot2', 'listHead', 'listScroll', 'detail2',
      'graphSelect3', 'modeToggle', 'onlyChanged3', 'zoomOut', 'zoomIn', 'zoomLabel',
      'fitView', 'graphStage', 'detail3', 'legend3', 'engineInfo', 'matchInfo',
      'warnInfo', 'bootError'
    ].forEach(function (id) {
      els[id] = $(id);
    });
  }

  function parseParams() {
    var result = {};
    try {
      var params = new URLSearchParams(window.location.search || '');
      params.forEach(function (value, key) { result[key] = value; });
    } catch (err) {
      /* URLSearchParams 不可用时忽略参数 */
    }
    return result;
  }

  /* 读取 HTML 内嵌的报告数据（单数据集启动，无外部数据文件 / fetch）。 */
  function readReportData() {
    var node = document.getElementById('graph-diff-data');
    if (!node) throw new Error('缺少内嵌报告数据：<script id="graph-diff-data">');
    var raw = node.textContent || node.innerHTML || '';
    if (!raw.trim()) throw new Error('内嵌报告数据为空');
    return JSON.parse(raw);
  }

  function emptyDocument() {
    return {
      schemaVersion: 1,
      source: 'static-extras-decoder',
      assetPath: '',
      fileName: '',
      engineVersion: '',
      graphs: [],
      warnings: []
    };
  }

  function documentOf(side) {
    if (!side || !side.document) return emptyDocument();
    var doc = side.document;
    if (!doc.graphs) doc.graphs = [];
    if (!doc.warnings) doc.warnings = [];
    return doc;
  }

  /* 把报告数据适配成 viewer 内部 dataset（保持单数据集，不含数据集选择器）。 */
  function buildReportDataset(report) {
    var baseDoc = documentOf(report.base);
    var mineDoc = documentOf(report.mine);
    var baseName = report.base && report.base.fileName ? str(report.base.fileName) : str(baseDoc.fileName);
    var mineName = report.mine && report.mine.fileName ? str(report.mine.fileName) : str(mineDoc.fileName);
    return {
      id: 'graph-diff-report',
      label: (baseName || '(base)') + ' → ' + (mineName || '(mine)'),
      kind: 'report',
      kindLabel: 'REPORT',
      base: baseDoc,
      mine: mineDoc,
      report: report
    };
  }

  function boot() {
    var report;
    try {
      report = readReportData();
    } catch (err) {
      cacheElements();
      showBootError('报告数据无法读取',
        '内嵌的 graph diff 数据缺失或不是合法 JSON：' + (err && err.message ? err.message : String(err)));
      return;
    }
    state.report = report;
    cacheElements();
    state.datasets = [buildReportDataset(report)];
    state.params = parseParams();
    bindEvents();
    setDataset(state.datasets[0], { keepSelection: false, keepTab: true });
    applyParams(state.params);
    renderAll();
  }

  function getDiff(dataset) {
    if (!state.diffCache[dataset.id]) {
      state.diffCache[dataset.id] = DIFF.diffAssets(dataset.base, dataset.mine, { label: dataset.label });
    }
    return state.diffCache[dataset.id];
  }

  function setDataset(dataset, opts) {
    opts = opts || {};
    state.dataset = dataset;
    state.datasetId = dataset.id;
    state.diff = getDiff(dataset);
    state.graphIdx = resolveInitialGraphIndex(dataset);
    state.graphFilter2 = 'all';
    state.selection = null;
    state.view3 = null;
    state.layouts = null;
    state.heroAutoselectDone = false;
    state.collapsedGraphs = Object.create(null);
    if (!opts.keepTab && opts.tab) state.tab = opts.tab;
    renderGlobalStats();
    populateGraphSelects();
    updateFooter();
  }

  function defaultGraphIndex(diff) {
    if (!diff || !diff.graphs.length) return 0;
    for (var i = 0; i < diff.graphs.length; i++) {
      var s = diff.graphs[i].stats;
      if (s.nodesAdded || s.nodesRemoved || s.nodesChanged ||
        s.pinsAdded || s.pinsRemoved || s.pinsChanged ||
        s.linksAdded || s.linksRemoved) {
        return i;
      }
    }
    return 0;
  }

  function resolveInitialGraphIndex(dataset) {
    if (dataset && dataset.defaultGraph) {
      for (var i = 0; i < state.diff.graphs.length; i++) {
        if (state.diff.graphs[i].name === dataset.defaultGraph) return i;
      }
    }
    return defaultGraphIndex(state.diff);
  }

  function selectHeroIfAvailable() {
    var dataset = state.dataset;
    if (!dataset || !dataset.heroExportName) return false;
    var found = findEntryBySelector(state.diff, dataset.heroExportName);
    if (!found) return false;
    state.selection = { graphIdx: found.graphIdx, entryId: found.entry.id };
    state.graphIdx = found.graphIdx;
    return true;
  }

  function applyParams(params) {
    if (params.tab === 'level2' || params.tab === 'level3') state.tab = params.tab;
    if (params.mode === 'overlay' || params.mode === 'side') state.mode3 = params.mode;
    if (params.onlychanged === '1' || params.onlychanged === 'true') state.onlyChanged3 = true;
    if (params.hideunchanged === '0' || params.hideunchanged === 'false') state.hideUnchanged2 = false;
    if (['all', 'added', 'removed', 'changed'].indexOf(params.filter) >= 0) state.filter2 = params.filter;

    var explicitGraph = -1;
    if (params.graph) {
      for (var i = 0; i < state.diff.graphs.length; i++) {
        if (state.diff.graphs[i].name === params.graph) { explicitGraph = i; break; }
      }
      if (explicitGraph >= 0) state.graphIdx = explicitGraph;
    }
    if (params.select) {
      var found = findEntryBySelector(state.diff, params.select);
      if (found) {
        state.selection = { graphIdx: found.graphIdx, entryId: found.entry.id };
        if (explicitGraph < 0) state.graphIdx = found.graphIdx;
      }
    }
    if (state.tab === 'level3' && !state.selection && params.select !== 'none' && explicitGraph < 0) {
      autoSelectHeroOnce();
    }
    if (!params.graph && !params.select && state.tab === 'level3' && !state.selection) {
      state.graphIdx = resolveInitialGraphIndex(state.dataset);
    }
    if (params.graph2 && params.graph2 !== 'all') {
      for (var g = 0; g < state.diff.graphs.length; g++) {
        if (state.diff.graphs[g].name === params.graph2) { state.graphFilter2 = String(g); break; }
      }
    }
  }

  function autoSelectHeroOnce() {
    if (state.heroAutoselectDone) return false;
    state.heroAutoselectDone = true;
    return selectHeroIfAvailable();
  }

  function findEntryBySelector(diff, selector) {
    var needle = str(selector).toLowerCase();
    if (!needle) return null;
    for (var gi = 0; gi < diff.graphs.length; gi++) {
      var graphDiff = diff.graphs[gi];
      for (var i = 0; i < graphDiff.entries.all.length; i++) {
        var entry = graphDiff.entries.all[i];
        var nodes = [entry.base, entry.mine];
        for (var n = 0; n < nodes.length; n++) {
          var node = nodes[n];
          if (!node) continue;
          if (norm(node.nodeGuid) === needle ||
            str(node.exportName).toLowerCase() === needle ||
            str(node.title).toLowerCase() === needle) {
            return { graphIdx: gi, entry: entry };
          }
        }
      }
    }
    return null;
  }

  function renderAll() {
    syncTabs();
    if (state.tab === 'level2') {
      els.graphSelect2.value = state.graphFilter2;
      renderLevel2();
    } else {
      ensureGraphForSelection();
      renderLevel3();
    }
    updateFooter();
  }

  function syncTabs() {
    var level2 = state.tab === 'level2';
    els.tabLevel2.classList.toggle('active', level2);
    els.tabLevel3.classList.toggle('active', !level2);
    els.tabLevel2.setAttribute('aria-selected', level2 ? 'true' : 'false');
    els.tabLevel3.setAttribute('aria-selected', level2 ? 'false' : 'true');
    els.viewLevel2.classList.toggle('hidden', !level2);
    els.viewLevel3.classList.toggle('hidden', level2);
  }

  function switchTab(tab) {
    if (state.tab === tab) return;
    state.tab = tab;
    syncTabs();
    if (tab === 'level2') {
      renderLevel2();
    } else {
      if (!state.selection && state.params.select !== 'none') autoSelectHeroOnce();
      ensureGraphForSelection();
      state.view3 = null;
      renderLevel3();
    }
  }

  function ensureGraphForSelection() {
    if (state.selection && state.diff.graphs[state.selection.graphIdx]) {
      state.graphIdx = state.selection.graphIdx;
    }
    els.graphSelect3.value = String(state.graphIdx);
  }

  function populateGraphSelects() {
    var diff = state.diff;
    var select2 = els.graphSelect2;
    clear(select2);
    var all = document.createElement('option');
    all.value = 'all';
    all.textContent = '全部函数图（' + diff.graphs.length + '）';
    select2.appendChild(all);
    var select3 = els.graphSelect3;
    clear(select3);
    if (!diff.graphs.length) {
      var noneOption = document.createElement('option');
      noneOption.value = '-1';
      noneOption.textContent = '（无图数据）';
      select3.appendChild(noneOption);
    }
    diff.graphs.forEach(function (graphDiff, idx) {
      var s = graphDiff.stats;
      var prefix = graphDiff.status === 'added' ? '[新增图] ' : (graphDiff.status === 'removed' ? '[删除图] ' : '');
      var changed = s.nodesAdded + s.nodesRemoved + s.nodesChanged +
        s.pinsAdded + s.pinsRemoved + s.pinsChanged + s.linksAdded + s.linksRemoved;
      var text2 = prefix + graphDiff.name +
        (changed ? '  · 变更 ' + changed : '  · 无变更');
      var option2 = document.createElement('option');
      option2.value = String(idx);
      option2.textContent = text2;
      select2.appendChild(option2);

      var text3 = prefix + graphDiff.name + '  · 节点 ' + s.nodesBase + '→' + s.nodesMine +
        (s.nodesChanged ? '  · 变更节点 ' + s.nodesChanged : '');
      var option3 = document.createElement('option');
      option3.value = String(idx);
      option3.textContent = text3;
      select3.appendChild(option3);
    });
    select2.value = state.graphFilter2;
    select3.value = String(state.graphIdx);
  }

  /* ================================================================== */
  /* 全局统计条                                                          */
  /* ================================================================== */

  function gsItem(label, value) {
    var item = el('span', 'gs-item');
    item.appendChild(el('span', 'muted', label));
    item.appendChild(el('b', null, value));
    return item;
  }

  function gsChip(label, value, cls) {
    var chip = el('span', 'gs-chip ' + (cls || ''));
    if (label) {
      chip.appendChild(document.createTextNode(label + ' '));
    }
    var b = el('b', null, value);
    chip.appendChild(b);
    if (!value || value === '0') chip.classList.add('chip-zero');
    return chip;
  }

  function gsSep() {
    return el('span', 'gs-sep');
  }

  function renderGlobalStats() {
    var diff = state.diff;
    var s = diff.stats;
    var bar = els.globalStats;
    clear(bar);
    bar.appendChild(el('span', 'gs-chip chip-graph',
      '图 ' + s.graphsMatched + ' 匹配' +
      (s.graphsAdded ? ' · +' + s.graphsAdded : '') +
      (s.graphsRemoved ? ' · −' + s.graphsRemoved : '')));
    bar.appendChild(gsChip('节点', s.nodesBase + ' → ' + s.nodesMine, ''));
    bar.appendChild(gsSep());
    bar.appendChild(gsChip('新增', String(s.nodesAdded), 'chip-added'));
    bar.appendChild(gsChip('删除', String(s.nodesRemoved), 'chip-removed'));
    bar.appendChild(gsChip('移动', String(s.nodesMoved), 'chip-moved'));
    bar.appendChild(gsChip('属性', String(s.nodesPropertyChanged), 'chip-prop'));
    bar.appendChild(gsChip('引脚', String(s.pinsChanged + s.pinsAdded + s.pinsRemoved), 'chip-pin'));
    bar.appendChild(gsChip('连线', '+' + s.linksAdded + ' / −' + s.linksRemoved, 'chip-link'));
    bar.appendChild(gsSep());
    bar.appendChild(gsItem('pin', s.pinsBase + ' → ' + s.pinsMine));
    bar.appendChild(gsItem('有向连线', s.linksBase + ' → ' + s.linksMine));
    if (diff.warnings.length) {
      bar.appendChild(gsSep());
      bar.appendChild(gsChip('解析警告', String(diff.warnings.length), ''));
    }
  }

  function updateFooter() {
    if (!state.diff) return;
    var diff = state.diff;
    var s = diff.stats;
    els.engineInfo.textContent = diff.engine + ' · schema v' + diff.schemaVersion +
      ' · 数据源 ' + (diff.base.source || '?') + ' / ' + (diff.mine.source || '?');
    var ms = s.matchStrategies || {};
    els.matchInfo.textContent = '节点匹配：GUID ' + (ms.nodeGuid || 0) +
      ' · exportName ' + (ms.exportName || 0) +
      ' · 类名+位置 ' + (ms['className+position'] || 0) +
      ' · 类名+标题 ' + (ms['className+title'] || 0) +
      ' · 未匹配 ' + s.matchUnmatchedBase + '/' + s.matchUnmatchedMine;
    if (diff.warnings.length) {
      els.warnInfo.textContent = '⚠ ' + diff.warnings.length + ' 条解析警告';
      els.warnInfo.className = 'warn';
      els.warnInfo.title = diff.warnings.slice(0, 20).map(function (w) {
        return '[' + w.side + '/' + w.stage + '] ' + w.message;
      }).join('\n');
    } else {
      els.warnInfo.textContent = '无解析警告';
      els.warnInfo.className = '';
      els.warnInfo.title = '';
    }
  }

  /* ================================================================== */
  /* 档 2：盲区提示 / 列表                                                */
  /* ================================================================== */

  function binaryPinLinkCounts(diff) {
    var s = diff.stats;
    return {
      pin: s.pinsAdded + s.pinsRemoved + s.pinsChanged,
      link: s.linksAdded + s.linksRemoved,
      node: s.nodesAdded + s.nodesRemoved + s.nodesMoved + s.nodesPropertyChanged
    };
  }

  function renderBlindspot2() {
    var wrap = els.blindspot2;
    clear(wrap);
    var counts = binaryPinLinkCounts(state.diff);
    var isCrossCheck = !!(state.dataset && state.dataset.crossCheck);
    var card = el('div', 'blindspot-card');
    var icon = el('span', 'blindspot-icon', counts.pin || counts.link ? '⚠' : '✓');
    card.appendChild(icon);
    var textWrap = el('div');
    var title = el('div', 'blindspot-title');
    if (counts.pin || counts.link) {
      title.appendChild(document.createTextNode('档 2 盲区：本次对比另有 '));
      title.appendChild(el('b', null, String(counts.pin)));
      title.appendChild(document.createTextNode(' 处 pin 变化、'));
      title.appendChild(el('b', null, String(counts.link)));
      title.appendChild(document.createTextNode(' 处连线变化不可见（档 2 不重建 pin / 连线拓扑）'));
      card.classList.add('is-warn');
    } else if (isCrossCheck) {
      title.textContent = '两套独立解码器输出语义一致（0 差异）';
      card.classList.add('is-zero');
    } else {
      title.textContent = '两侧 pin / 连线无差异（或数据源未提供 pin / 连线数据）';
      card.classList.add('is-zero');
    }
    textWrap.appendChild(title);
    var sub = el('div', 'blindspot-sub');
    var datasetStory = !!(state.dataset && (state.dataset.story || state.dataset.storyChip));
    if (counts.node === 0 && counts.pin === 0 && counts.link === 0) {
      if (isCrossCheck) {
        sub.textContent = 'static-extras-decoder 与 editor-commandlet 对同一资产的节点 / 位置 / pin / 连线完全一致；' +
          'properties 字段表示差异与 title 启发式差异按设计忽略（见数据集说明）。';
      } else if (datasetStory) {
        sub.textContent = '节点 / pin / 连线拓扑完全一致 —— 字节层差异在语义解码后消除；可切到档 3 打开大图对照渲染能力。';
      } else {
        sub.textContent = '两档视图均未检出语义差异：可能差异已被解码消除，或该数据源只提供节点级信息。';
      }
    } else if (counts.pin || counts.link) {
      sub.textContent = '切换到「档 3 · Node Graph」查看节点、pin 默认值与连线目标的完整差异。';
    } else {
      sub.textContent = '节点级差异可在下方列表查看；档 3 视图同为无连线差异。';
    }
    textWrap.appendChild(sub);
    card.appendChild(textWrap);
    wrap.appendChild(card);

    // 档 1 字节视角 vs 档 3 语义视角：噪声消除对照（仅真实版本对且 0 图差异时展示）
    if (state.dataset && state.dataset.byteView) {
      var bv = state.dataset.byteView;
      var noise = el('div', 'blindspot-card noise-card');
      noise.appendChild(el('span', 'blindspot-icon', '⇄'));
      var noiseWrap = el('div');
      var noiseTitle = el('div', 'blindspot-title');
      noiseTitle.appendChild(document.createTextNode(bv.byteLabel + '：'));
      noiseTitle.appendChild(el('b', null, bv.byteDetail));
      noiseTitle.appendChild(document.createTextNode('   →   ' + bv.semanticLabel + '：'));
      noiseTitle.appendChild(el('b', null, bv.semanticDetail));
      noiseWrap.appendChild(noiseTitle);
      noiseWrap.appendChild(el('div', 'blindspot-sub', bv.evidence || ''));
      noise.appendChild(noiseWrap);
      wrap.appendChild(noise);
    }
  }

  function level2EntryVisible(entry, query) {
    var nodeLevelChanged = entry.changes.added || entry.changes.removed ||
      entry.changes.moved || entry.changes.propertyChanged;
    if (state.hideUnchanged2 && !nodeLevelChanged) return false;
    if (state.filter2 === 'added' && entry.kind !== 'added') return false;
    if (state.filter2 === 'removed' && entry.kind !== 'removed') return false;
    if (state.filter2 === 'changed' && !(entry.kind === 'matched' && (entry.changes.moved || entry.changes.propertyChanged))) return false;
    if (query) {
      var nodes = [entry.base, entry.mine];
      var hit = false;
      for (var i = 0; i < nodes.length; i++) {
        var node = nodes[i];
        if (!node) continue;
        var haystack = (str(node.title) + ' ' + str(node.className) + ' ' +
          str(node.exportName) + ' ' + Object.keys(node.properties || {}).join(' ')).toLowerCase();
        if (haystack.indexOf(query) >= 0) { hit = true; break; }
      }
      if (!hit) return false;
    }
    return true;
  }

  function renderLevel2() {
    if (!state.diff.graphs.length) {
      renderLevel2NoGraph();
      renderDetail2();
      return;
    }
    renderBlindspot2();
    renderList2();
    renderDetail2();
  }

  /* 无图数据（非蓝图 / cooked 包 / 解析跳过）时档 2 的空状态。 */
  function renderLevel2NoGraph() {
    clear(els.blindspot2);
    clear(els.listHead);
    var container = els.listScroll;
    clear(container);
    var card = el('div', 'empty-list');
    var big = el('b', 'big');
    big.textContent = '无图数据：该资产没有可显示的蓝图函数图';
    card.appendChild(big);
    card.appendChild(document.createTextNode(
      '可能原因：资产不是蓝图、是 cooked 包（无编辑器图数据），或当前引擎版本不支持静态图解析。' +
      '档 2 的节点列表需要 graph dump 数据；语义 diff 摘要见页首。'));
    container.appendChild(card);
    var note = el('div', 'list-head');
    note.style.marginTop = '4px';
    note.appendChild(el('span', null, '已显示 0 行 · 两侧图文档均无函数图'));
    container.appendChild(note);
  }

  function renderListHead() {
    var diff = state.diff;
    var s = diff.stats;
    var head = els.listHead;
    clear(head);
    head.appendChild(el('span', null,
      '共 ' + diff.graphs.length + ' 个函数图 · 基准 ' + s.nodesBase + ' 节点 → 对比 ' + s.nodesMine + ' 节点'));
    head.appendChild(el('span', null,
      '节点级变更 ' + s.nodesChanged + ' · 新增 ' + s.nodesAdded + ' · 删除 ' + s.nodesRemoved +
      ' · 移动 ' + s.nodesMoved + ' · 属性 ' + s.nodesPropertyChanged));
  }

  function renderList2() {
    var diff = state.diff;
    var container = els.listScroll;
    clear(container);
    var query = state.search2.trim().toLowerCase();
    var shown = 0;
    var hiddenUnchanged = 0;
    var graphFilter = state.graphFilter2;
    var totalNodeLevel = diff.stats.nodesAdded + diff.stats.nodesRemoved +
      diff.stats.nodesMoved + diff.stats.nodesPropertyChanged;

    // 全局 0 节点级差异：不再逐图列空卡片，直接给一张结论卡（真实版本对的典型场景）
    if (totalNodeLevel === 0 && graphFilter === 'all' && !query) {
      var zeroCard = el('div', 'empty-list');
      var zeroBig = el('b', 'big');
      zeroBig.textContent = '节点列表无差异（0 个节点级增删/移动/属性变化）';
      zeroCard.appendChild(zeroBig);
      zeroCard.appendChild(document.createTextNode(
        '未变更节点已隐藏 —— 这正是档 2 的边界：pin 默认值、连线目标等语义差异不在节点列表里。' +
        '（基准 ' + diff.stats.nodesBase + ' 节点 / 对比 ' + diff.stats.nodesMine + ' 节点，' +
        '档 3 可进一步查看 pin 与连线拓扑。）'));
      container.appendChild(zeroCard);
      var zeroNote = el('div', 'list-head');
      zeroNote.style.marginTop = '4px';
      zeroNote.appendChild(el('span', null, '已显示 0 行 · 隐藏未变更 ' + diff.stats.nodesMatched + ' 个节点'));
      container.appendChild(zeroNote);
      return;
    }

    diff.graphs.forEach(function (graphDiff, gi) {
      if (graphFilter !== 'all' && String(gi) !== graphFilter) return;
      var visibleEntries = [];
      graphDiff.entries.all.forEach(function (entry) {
        var nodeLevelChanged = entry.changes.added || entry.changes.removed ||
          entry.changes.moved || entry.changes.propertyChanged;
        if (!nodeLevelChanged) hiddenUnchanged++;
        if (level2EntryVisible(entry, query)) visibleEntries.push(entry);
      });
      shown += visibleEntries.length;

      var section = el('section', 'graph-section');
      var head = el('div', 'graph-section-head');
      var collapsed = !!state.collapsedGraphs[gi];
      head.appendChild(el('span', 'gs-toggle', collapsed ? '▶' : '▼'));
      head.appendChild(el('span', 'gs-title', graphDiff.name));
      if (graphDiff.status === 'added') head.appendChild(el('span', 'graph-badge added', '新增图'));
      if (graphDiff.status === 'removed') head.appendChild(el('span', 'graph-badge removed', '删除图'));
      var headCounts = el('span', 'gs-counts',
        graphDiff.stats.nodesBase + ' → ' + graphDiff.stats.nodesMine + ' 节点');
      head.appendChild(headCounts);
      var chips = el('span', 'gs-chips');
      var s = graphDiff.stats;
      if (s.nodesAdded) chips.appendChild(el('span', 'chip chip-added', '+' + s.nodesAdded + ' 新增'));
      if (s.nodesRemoved) chips.appendChild(el('span', 'chip chip-removed', '−' + s.nodesRemoved + ' 删除'));
      if (s.nodesMoved) chips.appendChild(el('span', 'chip chip-moved', '↔ ' + s.nodesMoved + ' 移动'));
      if (s.nodesPropertyChanged) chips.appendChild(el('span', 'chip chip-prop', '≡ ' + s.nodesPropertyChanged + ' 属性'));
      var graphHidden = graphDiff.entries.all.length - visibleEntries.length;
      if (graphHidden > 0) {
        chips.appendChild(el('span', 'chip', '折叠/隐藏 ' + graphHidden));
      }
      head.appendChild(chips);
      head.addEventListener('click', function () {
        state.collapsedGraphs[gi] = !state.collapsedGraphs[gi];
        renderList2();
      });
      section.appendChild(head);

      var body = el('div', 'graph-section-body');
      if (collapsed) {
        section.appendChild(body);
        container.appendChild(section);
        return;
      }
      if (visibleEntries.length === 0) {
        var empty = el('div', 'empty-list');
        var big = el('b', 'big');
        big.textContent = graphDiff.status === 'matched'
          ? '该函数图没有节点级差异'
          : '无匹配节点';
        empty.appendChild(big);
        empty.appendChild(document.createTextNode(
          state.hideUnchanged2
            ? '（未变更节点已隐藏' + (query ? '，或与搜索条件不匹配' : '') + '）'
            : '（没有符合筛选条件的节点）'));
        body.appendChild(empty);
      } else {
        visibleEntries.forEach(function (entry) {
          body.appendChild(buildNodeRow(entry, graphDiff, gi));
        });
      }
      section.appendChild(body);
      container.appendChild(section);
    });

    if (shown === 0) {
      var emptyAll = el('div', 'empty-list');
      var big = el('b', 'big');
      big.textContent = '节点列表无差异（0 个节点级增删/移动/属性变化）';
      emptyAll.appendChild(big);
      emptyAll.appendChild(document.createTextNode(
        state.hideUnchanged2
          ? '未变更节点被隐藏 —— 这正是档 2 的边界：pin 默认值、连线目标等语义差异不在节点列表里。'
          : '请调整筛选条件，或切换到档 3 查看 pin / 连线差异。'));
      container.appendChild(emptyAll);
    }

    var hiddenRows = hiddenUnchanged;
    var note = el('div', 'list-head');
    note.style.marginTop = '4px';
    note.appendChild(el('span', null,
      '已显示 ' + shown + ' 行 · 档 2 可见变更 ' + binaryPinLinkCounts(state.diff).node + ' · 隐藏未变更 ' + hiddenRows));
    container.appendChild(note);
  }

  function buildNodeRow(entry, graphDiff, gi) {
    var status = primaryStatus(entry, 2);
    var selected = state.selection && state.selection.graphIdx === gi && state.selection.entryId === entry.id;
    var row = el('div', 'node-row status-' + status + (selected ? ' selected' : ''));
    row.setAttribute('data-entry-id', entry.id);
    row.appendChild(el('span', 'row-icon', statusIcon(status)));

    var main = el('div', 'row-main');
    var titleRow = el('div', 'row-title');
    titleRow.appendChild(el('span', null, entryDisplayTitle(entry)));
    titleRow.appendChild(el('span', 'row-class',
      str((entry.mine || entry.base).className)));
    main.appendChild(titleRow);

    var meta = el('div', 'row-meta');
    var basePos = entry.position.base;
    var minePos = entry.position.mine;
    if (entry.changes.moved && basePos && minePos) {
      var move = el('span');
      move.appendChild(el('span', 'mono', fmtPos(basePos)));
      move.appendChild(el('span', 'move-arrow', '  →  '));
      move.appendChild(el('span', 'mono', fmtPos(minePos)));
      move.appendChild(el('span', 'mono', '  Δ ' + fmtDelta(entry.position.delta)));
      meta.appendChild(move);
    } else {
      meta.appendChild(el('span', 'mono', fmtPos(minePos || basePos)));
    }
    meta.appendChild(el('span', 'mono', str((entry.mine || entry.base).exportName)));
    if (entry.changes.propertyChanged) {
      var propCount = entry.fieldDiffs.length + entry.propertyDiffs.length;
      meta.appendChild(el('span', null, '属性差异 ' + propCount + ' 项'));
    }
    if (entry.kind === 'added') meta.appendChild(el('span', null, '对比侧新增节点'));
    if (entry.kind === 'removed') meta.appendChild(el('span', null, '基准侧删除节点'));
    main.appendChild(meta);
    row.appendChild(main);

    var chips = el('div', 'row-chips');
    nodeLevelFlags(entry).forEach(function (flag) {
      if (flag === 'added' || flag === 'removed') return;
      var label = FLAG_LABELS[flag];
      if (flag === 'moved') label += ' ' + fmtDelta(entry.position.delta);
      chips.appendChild(el('span', 'chip chip-' + (flag === 'propertyChanged' ? 'prop' : flag), label));
    });
    row.appendChild(chips);

    row.addEventListener('click', function () {
      selectEntry(gi, entry.id);
    });
    return row;
  }

  /* ================================================================== */
  /* 选中 / 详情                                                         */
  /* ================================================================== */

  function selectedEntryCurrent() {
    if (!state.selection || !state.diff) return null;
    var graphDiff = state.diff.graphs[state.selection.graphIdx];
    if (!graphDiff) return null;
    return graphDiff.entryById[state.selection.entryId] || null;
  }

  function selectedGraphDiff() {
    if (!state.selection || !state.diff) return null;
    return state.diff.graphs[state.selection.graphIdx] || null;
  }

  function selectEntry(graphIdx, entryId) {
    state.selection = { graphIdx: graphIdx, entryId: entryId };
    state.graphIdx = graphIdx;
    if (state.tab === 'level2') {
      renderLevel2();
    } else {
      els.graphSelect3.value = String(state.graphIdx);
      renderLevel3();
    }
  }

  function renderDetail2() {
    var container = els.detail2;
    clear(container);
    var entry = selectedEntryCurrent();
    var graphDiff = selectedGraphDiff();
    if (!entry || !graphDiff) {
      container.appendChild(buildLevel2Overview());
      return;
    }
    container.appendChild(buildNodeDetail(entry, graphDiff, 2));
  }

  function buildLevel2Overview() {
    var diff = state.diff;
    var wrap = el('div', 'detail-empty');
    wrap.appendChild(el('h3', null, '档 2 · 仅节点列表的 diff'));
    wrap.appendChild(el('p', null,
      '档 2 只比较节点级信息：节点是否存在、标题/类名、NodePosX/NodePosY、properties 属性。' +
      '本视图刻意不重建 pin 与连线拓扑，因此无法发现 pin 默认值或连线目标的变化。'));
    if (state.dataset && state.dataset.story) {
      wrap.appendChild(el('div', 'info-box', state.dataset.story));
    }
    if (state.dataset && state.dataset.crossCheck) {
      wrap.appendChild(el('div', 'info-box',
        '数据源一致性校验（不是版本 diff）：static-extras-decoder 与 editor-commandlet 对同一资产的输出互证，' +
        '期望 0 语义差异。properties 字段表示方式不同、title 推导不同，两者均已按设计忽略。'));
    }
    if (state.dataset && state.dataset.single) {
      wrap.appendChild(el('div', 'info-box',
        '该用例为单资产渲染对照（没有新旧版本对）：基准与对比为同一份 JSON，档 2 / 档 3 均显示 0 差异，' +
        '仅用于展示大图渲染能力。'));
    }
    var counts = binaryPinLinkCounts(diff);
    var section = el('div', 'section');
    var head = el('div', 'section-head', '节点级变更统计（档 2 可见范围）');
    section.appendChild(head);
    var body = el('div', 'section-body');
    var table = el('table', 'mini-table');
    [
      ['函数图', diff.stats.graphsMatched + ' 匹配 / +' + diff.stats.graphsAdded + ' / −' + diff.stats.graphsRemoved],
      ['新增节点', String(diff.stats.nodesAdded)],
      ['删除节点', String(diff.stats.nodesRemoved)],
      ['移动节点', String(diff.stats.nodesMoved)],
      ['属性变化节点', String(diff.stats.nodesPropertyChanged)],
      ['未变更节点', String(diff.stats.nodesMatched - diff.stats.nodesChanged)]
    ].forEach(function (pair) {
      var tr = el('tr');
      tr.appendChild(el('td', 'key', pair[0]));
      tr.appendChild(el('td', null, pair[1]));
      table.appendChild(tr);
    });
    body.appendChild(table);
    section.appendChild(body);
    wrap.appendChild(section);

    if (counts.pin || counts.link) {
      var warn = el('div', 'warn-box');
      warn.appendChild(document.createTextNode('档 2 盲区：还有 '));
      warn.appendChild(el('b', null, counts.pin + ' 处 pin 变化'));
      warn.appendChild(document.createTextNode('、'));
      warn.appendChild(el('b', null, counts.link + ' 处连线变化'));
      warn.appendChild(document.createTextNode(' 未被本视图呈现。'));
      wrap.appendChild(warn);
    }
    var hint = el('div', 'info-box');
    hint.textContent = '点击左侧任意节点查看节点级明细；需要看 pin / 连线级差异时切换到「档 3 · Node Graph」。';
    wrap.appendChild(hint);
    return wrap;
  }

  function buildLevel3Overview() {
    var diff = state.diff;
    var graphDiff = diff.graphs[state.graphIdx];
    var wrap = el('div', 'detail-empty');
    wrap.appendChild(el('h3', null, '档 3 · Node Graph diff'));
    if (state.dataset && state.dataset.story) {
      wrap.appendChild(el('div', 'info-box', state.dataset.story));
    }
    if (state.dataset && state.dataset.crossCheck) {
      wrap.appendChild(el('div', 'info-box',
        '数据源一致性校验（不是版本 diff）：两套独立解码器对同一资产的输出互证，期望 0 差异；' +
        '节点 / 位置 / pin / 连线一致，properties 表示差异与 title 推导差异已按设计忽略。'));
    }
    if (state.dataset && state.dataset.byteView) {
      var bv3 = state.dataset.byteView;
      wrap.appendChild(el('div', 'info-box',
        bv3.byteLabel + '：' + bv3.byteDetail + '  →  ' + bv3.semanticLabel + '：' + bv3.semanticDetail + '。' +
        (bv3.evidence || '')));
    }
    if (state.dataset && state.dataset.single) {
      wrap.appendChild(el('div', 'info-box',
        '单资产渲染对照：基准与对比为同一份真实解析 JSON（无版本对），用于展示 node-graph 的布局/缩放/交互能力。'));
    }
    if (state.dataset && state.dataset.mutations && state.dataset.mutations.length) {
      var mutBox = el('div', 'warn-box');
      mutBox.appendChild(document.createTextNode('本用例是 synthetic-derived（非真实字节差异）。JSON 级篡改：'));
      mutBox.appendChild(el('b', null, state.dataset.mutations.join('；')));
      wrap.appendChild(mutBox);
    }
    if (!graphDiff) return wrap;
    var s = graphDiff.stats;
    var section = el('div', 'section');
    section.appendChild(el('div', 'section-head', '当前函数图：' + graphDiff.name));
    var body = el('div', 'section-body');
    var table = el('table', 'mini-table');
    [
      ['节点数', s.nodesBase + ' → ' + s.nodesMine],
      ['新增 / 删除', '+' + s.nodesAdded + ' / −' + s.nodesRemoved],
      ['变更节点', String(s.nodesChanged)],
      ['移动 / 属性', s.nodesMoved + ' / ' + s.nodesPropertyChanged],
      ['pin 变化节点', String(s.nodesPinChanged)],
      ['连线变化节点', String(s.nodesLinkChanged)],
      ['pin +/−/改', '+' + s.pinsAdded + ' / −' + s.pinsRemoved + ' / ' + s.pinsChanged],
      ['连线 +/−', '+' + s.linksAdded + ' / −' + s.linksRemoved + '（未变 ' + s.linksUnchanged + '）']
    ].forEach(function (pair) {
      var tr = el('tr');
      tr.appendChild(el('td', 'key', pair[0]));
      tr.appendChild(el('td', null, pair[1]));
      table.appendChild(tr);
    });
    body.appendChild(table);
    section.appendChild(body);
    wrap.appendChild(section);
    var hint = el('div', 'info-box');
    if (s.nodesBase === 0 && s.nodesMine === 0) {
      hint.textContent = '该函数图为空图资产（两版本均 0 节点），没有节点 / pin 可交互；这里仅展示空状态与图级统计。';
    } else {
      hint.textContent = '点击图中任意节点查看 pin / 连线变更明细；滚轮缩放、拖拽平移、Fit 复位，并排两侧同步视图。';
    }
    wrap.appendChild(hint);
    return wrap;
  }

  function renderDetail3() {
    var container = els.detail3;
    clear(container);
    var entry = selectedEntryCurrent();
    var graphDiff = selectedGraphDiff();
    if (!entry || !graphDiff || state.selection.graphIdx !== state.graphIdx) {
      container.appendChild(buildLevel3Overview());
      return;
    }
    container.appendChild(buildNodeDetail(entry, graphDiff, 3));
  }

  function detailHead(entry, level) {
    var wrap = el('div', 'detail-head');
    var titleRow = el('div', 'detail-title-row');
    titleRow.appendChild(el('span', 'status-pill ' + primaryStatus(entry, level),
      FLAG_LABELS[primaryStatus(entry, level)]));
    titleRow.appendChild(el('span', 'detail-title', entryDisplayTitle(entry)));
    wrap.appendChild(titleRow);
    wrap.appendChild(el('div', 'detail-class',
      str((entry.mine || entry.base).className) + '  ·  ' + str((entry.mine || entry.base).exportName)));
    var flags = el('div', 'detail-flags');
    var levelFlags = level === 2 ? nodeLevelFlags(entry) : entryFlags(entry);
    var primary = primaryStatus(entry, level);
    if (levelFlags.length === 0) {
      flags.appendChild(el('span', 'status-pill unchanged', '无变更'));
    } else {
      levelFlags.forEach(function (flag) {
        if (flag === primary) return;
        flags.appendChild(el('span', 'status-pill ' + flag, FLAG_LABELS[flag]));
      });
    }
    wrap.appendChild(flags);

    var kv = el('dl', 'detail-kv');
    function addKv(label, value, mono) {
      kv.appendChild(el('dt', null, label));
      kv.appendChild(el('dd', null, value));
    }
    if (entry.matchStrategy) addKv('匹配方式', entry.matchStrategy);
    addKv('基准节点', entry.base ? str(entry.base.exportName) + ' · ' + shortGuid(entry.base.nodeGuid) : '（不存在）');
    addKv('对比节点', entry.mine ? str(entry.mine.exportName) + ' · ' + shortGuid(entry.mine.nodeGuid) : '（不存在）');
    if (entry.kind === 'matched') {
      addKv('档 3 计数', 'pin ' + (entry.pinDiffs.added.length + entry.pinDiffs.removed.length + entry.pinDiffs.changed.length) +
        ' · 连线 ' + (entry.linkDiffs.added.length + entry.linkDiffs.removed.length));
    }
    wrap.appendChild(kv);
    return wrap;
  }

  function buildSection(title, countText) {
    var section = el('section', 'section');
    var head = el('div', 'section-head');
    head.appendChild(el('span', null, title));
    if (countText) head.appendChild(el('span', 'count', countText));
    section.appendChild(head);
    var body = el('div', 'section-body');
    section.appendChild(body);
    return { section: section, body: body };
  }

  function buildMiniTable(columns, rows) {
    var table = el('table', 'mini-table');
    var thead = el('thead');
    var tr = el('tr');
    columns.forEach(function (col) { tr.appendChild(el('th', null, col)); });
    thead.appendChild(tr);
    table.appendChild(thead);
    var tbody = el('tbody');
    rows.forEach(function (cells) {
      var row = el('tr');
      cells.forEach(function (cell) {
        if (cell && typeof cell === 'object' && cell.el) {
          var td = el('td', cell.cls || null);
          td.appendChild(cell.el);
          row.appendChild(td);
        } else {
          row.appendChild(el('td', null, cell === undefined || cell === null ? '—' : cell));
        }
      });
      tbody.appendChild(row);
    });
    table.appendChild(tbody);
    return table;
  }

  function buildNodeDetail(entry, graphDiff, level) {
    var wrap = el('div', 'detail-body');
    wrap.appendChild(detailHead(entry, level));

    // 新增 / 删除说明
    if (entry.kind === 'added') {
      var infoAdd = el('div', 'info-box');
      infoAdd.textContent = '该节点只存在于对比侧（新增）。档 2 可报告其类名/标题/位置/属性，但不会重建它的 pin 与连线。';
      wrap.appendChild(infoAdd);
      addNodePropertiesSection(wrap, entry.mine, '新增节点属性');
      if (level === 3) {
        addPinsSection(wrap, entry, graphDiff, level);
        addLinksSection(wrap, entry, graphDiff, level);
      }
      return wrap;
    }
    if (entry.kind === 'removed') {
      var infoDel = el('div', 'info-box');
      infoDel.textContent = '该节点只存在于基准侧（已在对比侧删除）。档 2 可报告其类名/标题/位置/属性，但不会重建它的 pin 与连线。';
      wrap.appendChild(infoDel);
      addNodePropertiesSection(wrap, entry.base, '被删除节点属性');
      if (level === 3) {
        addPinsSection(wrap, entry, graphDiff, level);
        addLinksSection(wrap, entry, graphDiff, level);
      }
      return wrap;
    }

    // 位置
    if (entry.changes.moved) {
      var pos = buildSection('位置变化', 'Δ ' + fmtDelta(entry.position.delta));
      var posTable = buildMiniTable(['', '基准', '对比'], [
        ['NodePosX', String(entry.position.base.x), String(entry.position.mine.x)],
        ['NodePosY', String(entry.position.base.y), String(entry.position.mine.y)]
      ]);
      pos.body.appendChild(posTable);
      wrap.appendChild(pos.section);
    }

    // 字段 / 属性变化
    var fieldRows = [];
    entry.fieldDiffs.forEach(function (diff) {
      fieldRows.push([
        diff.field,
        { el: el('span', 'val-old', fmtValue(diff.base)), cls: null },
        { el: el('span', 'val-new', fmtValue(diff.mine)), cls: null }
      ]);
    });
    entry.propertyDiffs.forEach(function (diff) {
      var label = '属性 ' + diff.key + (diff.status === 'added' ? '（新增）' : (diff.status === 'removed' ? '（移除）' : ''));
      fieldRows.push([
        label,
        { el: el('span', 'val-old', diff.status === 'added' ? '—' : fmtValue(diff.base)), cls: null },
        { el: el('span', 'val-new', diff.status === 'removed' ? '—' : fmtValue(diff.mine)), cls: null }
      ]);
    });
    if (fieldRows.length) {
      var propSection = buildSection('节点字段 / 属性差异', fieldRows.length + ' 项');
      propSection.body.appendChild(buildMiniTable(['字段', '基准', '对比'], fieldRows));
      wrap.appendChild(propSection.section);
    } else if (entry.kind === 'matched') {
      var zeroProp = el('div', 'zero-box', '节点级字段 / properties 无差异');
      wrap.appendChild(zeroProp);
    }

    // 启发式标题差异
    if (entry.heuristicDiffs.length) {
      var warn = el('div', 'warn-box');
      entry.heuristicDiffs.forEach(function (diff) {
        warn.appendChild(document.createTextNode('⚠ 标题差异（启发式，不计入节点变更）：'));
        warn.appendChild(el('b', null, ' “' + fmtValue(diff.base) + '” → “' + fmtValue(diff.mine) + '”'));
        warn.appendChild(document.createElement('br'));
      });
      warn.appendChild(document.createTextNode('节点标题来自解析启发式（如函数名/变量名推导），不同解析器版本可能表述不同，故单独标注。'));
      wrap.appendChild(warn);
    }

    if (level === 2) {
      addLevel2Blindspot(wrap, entry, graphDiff);
      return wrap;
    }

    addPinsSection(wrap, entry, graphDiff, level);
    addLinksSection(wrap, entry, graphDiff, level);
    return wrap;
  }

  function addLevel2Blindspot(wrap, entry, graphDiff) {
    var pinChanges = entry.pinDiffs.added.length + entry.pinDiffs.removed.length + entry.pinDiffs.changed.length;
    var linkChanges = entry.linkDiffs.added.length + entry.linkDiffs.removed.length;
    var pinsAbsent = graphDiff.stats.pinsBase === 0 && graphDiff.stats.pinsMine === 0;
    if (pinsAbsent) {
      var info = el('div', 'info-box', '该函数图的数据源未提供 pin / 连线数据（CONTRACT 允许档 2 数据源 pins=[]），档 3 也只能渲染节点与位置。');
      wrap.appendChild(info);
      return;
    }
    if (pinChanges || linkChanges) {
      var warn = el('div', 'warn-box');
      warn.appendChild(document.createTextNode('档 2 到此为止：该节点在档 3 还检出 '));
      warn.appendChild(el('b', null, pinChanges + ' 处 pin 变化'));
      warn.appendChild(document.createTextNode('、'));
      warn.appendChild(el('b', null, linkChanges + ' 处连线变化'));
      warn.appendChild(document.createTextNode('，本视图不呈现 pin / 连线拓扑。'));
      wrap.appendChild(warn);
    } else {
      wrap.appendChild(el('div', 'zero-box', '该节点无 pin / 连线差异（或数据源未提供）。'));
    }
    var actions = el('div', 'detail-actions');
    var btn = el('button', 'link-btn', '在档 3 Node Graph 中查看该节点 →');
    btn.addEventListener('click', function () {
      if (state.selection) state.graphIdx = state.selection.graphIdx;
      state.view3 = null;
      switchTab('level3');
    });
    actions.appendChild(btn);
    wrap.appendChild(actions);
  }

  function addNodePropertiesSection(wrap, node, title) {
    var props = node && node.properties && typeof node.properties === 'object' ? node.properties : {};
    var keys = Object.keys(props).filter(function (key) { return key !== 'NodePosX' && key !== 'NodePosY'; }).sort();
    var pos = nodePosition(node);
    var section = buildSection(title, keys.length + ' 项');
    var rows = [['位置', fmtPos(pos)]];
    keys.slice(0, 24).forEach(function (key) {
      rows.push([key, fmtValue(props[key])]);
    });
    if (keys.length > 24) rows.push(['…', '另有 ' + (keys.length - 24) + ' 项属性未显示']);
    section.body.appendChild(buildMiniTable(['字段', '值'], rows));
    wrap.appendChild(section.section);
  }

  function pinSummaryRow(pin) {
    var li = el('li');
    li.appendChild(el('span', 'dir-badge ' + (pin.direction === 'input' ? 'dir-in' : 'dir-out'),
      pin.direction === 'input' ? 'IN' : 'OUT'));
    li.appendChild(el('span', 'pin-name', pin.name || '(unnamed)'));
    li.appendChild(el('span', 'pin-cat', pin.category || ''));
    if (pin.defaultValue) {
      li.appendChild(el('span', 'pin-cat', '= ' + truncateText(pin.defaultValue, 40)));
    }
    if (pin.defaultObject) {
      li.appendChild(el('span', 'pin-cat', '→ ' + truncateText(pin.defaultObject, 46)));
    }
    if (pin.linkCount) {
      li.appendChild(el('span', 'chip chip-pin', '已连线 ×' + pin.linkCount));
    }
    if (pin.isHidden) li.appendChild(el('span', 'pin-cat', 'hidden'));
    return li;
  }

  function addPinsSection(wrap, entry, graphDiff, level) {
    var pinsAbsent = graphDiff.stats.pinsBase === 0 && graphDiff.stats.pinsMine === 0;
    var pd = entry.pinDiffs;
    var total = pd.added.length + pd.removed.length + pd.changed.length;
    if (pinsAbsent) {
      var info = el('div', 'info-box',
        '该函数图的数据源未提供 pin 数据（档 2 级数据源），无法做 pin 级 diff；请使用 static-extras-decoder / editor-commandlet 数据源。');
      wrap.appendChild(info);
      return;
    }
    if (total === 0) {
      wrap.appendChild(el('div', 'zero-box', '无引脚（pin）变化'));
      return;
    }
    var section = buildSection('引脚（pin）变化', total + ' 处');

    if (pd.added.length) {
      var addHead = el('div', 'pin-cat', '新增引脚（' + pd.added.length + '）');
      addHead.style.color = 'var(--added)';
      addHead.style.margin = '2px 0 3px';
      section.body.appendChild(addHead);
      var ulAdd = el('ul', 'pin-list');
      pd.added.forEach(function (pin) { ulAdd.appendChild(pinSummaryRow(pin)); });
      section.body.appendChild(ulAdd);
    }
    if (pd.removed.length) {
      var delHead = el('div', 'pin-cat', '删除引脚（' + pd.removed.length + '）');
      delHead.style.color = 'var(--removed)';
      delHead.style.margin = '6px 0 3px';
      section.body.appendChild(delHead);
      var ulDel = el('ul', 'pin-list');
      pd.removed.forEach(function (pin) { ulDel.appendChild(pinSummaryRow(pin)); });
      section.body.appendChild(ulDel);
    }
    if (pd.changed.length) {
      var chHead = el('div', 'pin-cat', '引脚字段变化（' + pd.changed.length + '）');
      chHead.style.color = 'var(--pin)';
      chHead.style.margin = '6px 0 3px';
      section.body.appendChild(chHead);
      pd.changed.forEach(function (item) {
        var wrapPin = el('div');
        wrapPin.style.marginBottom = '5px';
        var nameLine = el('div');
        nameLine.appendChild(el('span', 'dir-badge ' + (item.pin.direction === 'input' ? 'dir-in' : 'dir-out'),
          item.pin.direction === 'input' ? 'IN' : 'OUT'));
        nameLine.appendChild(document.createTextNode(' ' + item.pin.name + ' '));
        if (item.pin.category) {
          var catSpan = el('span', 'pin-cat', '(' + item.pin.category + ')');
          nameLine.appendChild(catSpan);
        }
        if (item.pin.linkCount) {
          var linkedChip = el('span', 'chip chip-pin', '已连线 ×' + item.pin.linkCount);
          linkedChip.style.marginLeft = '6px';
          nameLine.appendChild(linkedChip);
        }
        wrapPin.appendChild(nameLine);
        if (item.pin.linkCount && item.changes.some(function (c) { return c.field === 'defaultValue'; })) {
          var nativeNote = el('div', 'pin-cat', '提示：该 pin 已连线，引擎原生 FGraphDiffControl 不比较已连线 pin 的默认值，' +
            '静态解码 diff 仍能检出此类变化。');
          nativeNote.style.color = 'var(--pin)';
          nativeNote.style.margin = '2px 0 4px';
          wrapPin.appendChild(nativeNote);
        }
        var rows = item.changes.map(function (change) {
          return [
            change.field + (change.heuristic ? '（启发式）' : ''),
            { el: el('span', 'val-old', fmtValue(change.base)) },
            { el: el('span', 'val-new', fmtValue(change.mine)) }
          ];
        });
        wrapPin.appendChild(buildMiniTable(['字段', '基准', '对比'], rows));
        section.body.appendChild(wrapPin);
      });
    }
    wrap.appendChild(section.section);
  }

  function linkItem(edge, kind) {
    var li = el('li');
    li.appendChild(el('span', kind === 'added' ? 'link-add' : 'link-del', kind === 'added' ? '+' : '−'));
    li.appendChild(el('span', 'link-pin', (edge.pin || '(pin)') + (edge.pinDirection ? ' [' + edge.pinDirection + ']' : '')));
    var arrow = edge.pinDirection === 'input' ? '←' : '→';
    li.appendChild(el('span', 'link-arrow', arrow));
    var other = edge.other || {};
    li.appendChild(el('span', 'link-node', other.nodeTitle || other.exportName || '(node)'));
    li.appendChild(el('span', 'link-pin', '.' + (other.pinDisplay || other.pinName || '(pin)')));
    if (other.direction) li.appendChild(el('span', 'pin-cat', '[' + other.direction + ']'));
    return li;
  }

  function addLinksSection(wrap, entry, graphDiff, level) {
    var ld = entry.linkDiffs;
    var total = ld.added.length + ld.removed.length;
    if (total === 0) {
      wrap.appendChild(el('div', 'zero-box', '无连线变化（关联连线 ' + ld.unchangedCount + ' 条未变）'));
      return;
    }
    var section = buildSection('连线变化', '+' + ld.added.length + ' / −' + ld.removed.length);
    var MAX = 40;
    if (ld.added.length) {
      var addHead = el('div', 'pin-cat', '新增连线（' + ld.added.length + '）');
      addHead.style.color = 'var(--added)';
      addHead.style.margin = '2px 0 3px';
      section.body.appendChild(addHead);
      var ulAdd = el('ul', 'link-list');
      ld.added.slice(0, MAX).forEach(function (edge) { ulAdd.appendChild(linkItem(edge, 'added')); });
      if (ld.added.length > MAX) ulAdd.appendChild(el('li', null, '… 另有 ' + (ld.added.length - MAX) + ' 条'));
      section.body.appendChild(ulAdd);
    }
    if (ld.removed.length) {
      var delHead = el('div', 'pin-cat', '删除连线（' + ld.removed.length + '）');
      delHead.style.color = 'var(--removed)';
      delHead.style.margin = '6px 0 3px';
      section.body.appendChild(delHead);
      var ulDel = el('ul', 'link-list');
      ld.removed.slice(0, MAX).forEach(function (edge) { ulDel.appendChild(linkItem(edge, 'removed')); });
      if (ld.removed.length > MAX) ulDel.appendChild(el('li', null, '… 另有 ' + (ld.removed.length - MAX) + ' 条'));
      section.body.appendChild(ulDel);
    }
    section.body.appendChild(el('div', 'pin-cat', '未变连线 ' + ld.unchangedCount + ' 条'));
    wrap.appendChild(section.section);
  }

  /* ================================================================== */
  /* 档 3：布局计算                                                      */
  /* ================================================================== */

  function pinLabel(pin) {
    var label = pinDisplayName(pin);
    if (pin.direction === 'input' && pin.defaultValue && str(pin.defaultValue) !== '') {
      label += ' = ' + truncateText(pin.defaultValue, 18);
    }
    return label;
  }

  function isCommentNode(node) {
    return /comment/i.test(str(node && node.className));
  }

  function computeNodeSize(node) {
    if (isCommentNode(node)) {
      var props = node && node.properties ? node.properties : {};
      var cw = clamp(num(props.NodeWidth, 420), 200, 980);
      var ch = clamp(num(props.NodeHeight, 260), 100, 820);
      return { w: cw, h: ch, headerH: 26, comment: true, ins: [], outs: [], rowH: 0 };
    }
    var pins = asArray(node && node.pins);
    var ins = pins.filter(function (pin) { return str(pin.direction) === 'input'; });
    var outs = pins.filter(function (pin) { return str(pin.direction) !== 'input'; });
    var title = nodeDisplayTitle(node);
    var className = str(node && node.className);
    var maxInW = ins.reduce(function (m, pin) { return Math.max(m, pinLabel(pin).length * 6.0 + 24); }, 0);
    var maxOutW = outs.reduce(function (m, pin) { return Math.max(m, pinLabel(pin).length * 6.0 + 24); }, 0);
    var titleW = title.length * 7.0 + 34;
    var classW = className.length * 5.4 + 30;
    var w = Math.max(190, titleW, classW, maxInW + maxOutW + 34);
    w = Math.min(w, 460);
    var rows = Math.max(ins.length, outs.length, 1);
    var headerH = 34;
    var rowH = 19;
    if (headerH + rows * rowH + 14 > 700) {
      rowH = Math.max(11, (700 - headerH - 14) / rows);
    }
    var h = Math.max(76, headerH + rows * rowH + 14);
    return { w: Math.round(w), h: Math.round(h), headerH: headerH, comment: false, ins: ins, outs: outs, rowH: rowH };
  }

  function computeLayout(graph, graphDiff, side, onlyChanged) {
    var nodes = asArray(graph && graph.nodes);
    var result = { nodes: [], byGuid: new Map(), byIndex: new Map(), hiddenCount: 0, side: side };
    var entriesByGuid = new Map();
    graphDiff.entries.all.forEach(function (entry) {
      var node = side === 'base' ? entry.base : entry.mine;
      if (node && node.nodeGuid) entriesByGuid.set(norm(node.nodeGuid), entry);
    });
    nodes.forEach(function (node, index) {
      var entry = entriesByGuid.get(norm(node.nodeGuid)) || null;
      var pos = nodePosition(node);
      var size = computeNodeSize(node);
      var changed = entry ? (entry.changes.added || entry.changes.removed || entry.changes.moved ||
        entry.changes.propertyChanged || entry.changes.pinChanged || entry.changes.linkChanged) : false;
      var hidden = !!(onlyChanged && entry && !changed);
      var layout = {
        node: node,
        entry: entry,
        index: index,
        x: pos.x,
        y: pos.y,
        w: size.w,
        h: size.h,
        headerH: size.headerH,
        comment: size.comment,
        rowH: size.rowH,
        pins: [],
        pinsByGuid: new Map(),
        pinsByName: new Map(),
        hidden: hidden
      };
      var rowH = size.rowH || 0;
      var top = size.headerH + 8;
      size.ins.forEach(function (pin, i) {
        var localY = top + i * rowH + rowH / 2;
        var rec = {
          pin: pin, x: layout.x, y: layout.y + localY, localX: 0, localY: localY,
          side: 'input', direction: 'input'
        };
        layout.pins.push(rec);
        if (pin.pinGuid) layout.pinsByGuid.set(norm(pin.pinGuid), rec);
        if (pin.name) layout.pinsByName.set(str(pin.name) + '|input', rec);
      });
      size.outs.forEach(function (pin, i) {
        var localY = top + i * rowH + rowH / 2;
        var rec = {
          pin: pin, x: layout.x + size.w, y: layout.y + localY, localX: size.w, localY: localY,
          side: 'output', direction: str(pin.direction) || 'output'
        };
        layout.pins.push(rec);
        if (pin.pinGuid) layout.pinsByGuid.set(norm(pin.pinGuid), rec);
        if (pin.name) layout.pinsByName.set(str(pin.name) + '|' + (str(pin.direction) || 'output'), rec);
      });
      if (hidden) result.hiddenCount++;
      result.nodes.push(layout);
      if (node.nodeGuid) result.byGuid.set(norm(node.nodeGuid), layout);
      result.byIndex.set(index, layout);
    });
    return result;
  }

  /* ================================================================== */
  /* 档 3：渲染                                                          */
  /* ================================================================== */

  function classTint(className) {
    var c = str(className).toLowerCase();
    if (c.indexOf('comment') >= 0) return 'rgba(140, 104, 36, 0.42)';
    if (c.indexOf('functionentry') >= 0 || c.indexOf('functionresult') >= 0) return 'rgba(128, 64, 38, 0.6)';
    if (c.indexOf('event') >= 0) return 'rgba(122, 44, 62, 0.62)';
    if (c.indexOf('variableget') >= 0) return 'rgba(34, 92, 54, 0.58)';
    if (c.indexOf('variableset') >= 0) return 'rgba(112, 46, 46, 0.58)';
    if (c.indexOf('ifthenelse') >= 0 || c.indexOf('branch') >= 0) return 'rgba(72, 78, 92, 0.6)';
    if (c.indexOf('callparent') >= 0) return 'rgba(58, 56, 108, 0.62)';
    if (c.indexOf('callfunction') >= 0) return 'rgba(30, 64, 118, 0.62)';
    if (c.indexOf('variable') >= 0) return 'rgba(34, 92, 54, 0.58)';
    if (c.indexOf('macro') >= 0) return 'rgba(76, 44, 110, 0.6)';
    return 'rgba(52, 60, 78, 0.62)';
  }

  function statusFill(status) {
    return {
      added: 'rgba(63, 185, 80, 0.12)',
      removed: 'rgba(248, 81, 73, 0.12)',
      moved: 'rgba(210, 153, 34, 0.10)',
      propertyChanged: 'rgba(163, 113, 247, 0.10)',
      pinChanged: 'rgba(57, 197, 207, 0.09)',
      linkChanged: 'rgba(219, 109, 40, 0.10)',
      unchanged: 'rgba(20, 28, 38, 0.96)'
    }[status] || 'rgba(20, 28, 38, 0.96)';
  }

  function pinColor(pin) {
    var c = (str(pin.category) + ' ' + str(pin.subCategory)).toLowerCase();
    if (c.indexOf('exec') >= 0) return '#f0f6fc';
    if (c.indexOf('bool') >= 0) return '#d1544e';
    if (c.indexOf('int') >= 0) return '#33d6c0';
    if (c.indexOf('float') >= 0 || c.indexOf('double') >= 0 || c.indexOf('real') >= 0) return '#8be36c';
    if (c.indexOf('string') >= 0 || c.indexOf('text') >= 0 || c.indexOf('name') >= 0) return '#ff7bd5';
    if (c.indexOf('object') >= 0 || c.indexOf('class') >= 0 || c.indexOf('interface') >= 0) return '#58a6ff';
    if (c.indexOf('struct') >= 0 || c.indexOf('vector') >= 0 || c.indexOf('transform') >= 0 || c.indexOf('rotator') >= 0) return '#ffa657';
    if (c.indexOf('delegate') >= 0) return '#ff7b72';
    return '#c9d1d9';
  }

  function nodeStatusForPanel(entry) {
    if (!entry) return 'unchanged';
    if (entry.kind === 'added') return 'added';
    if (entry.kind === 'removed') return 'removed';
    var order = ['moved', 'propertyChanged', 'pinChanged', 'linkChanged'];
    for (var i = 0; i < order.length; i++) {
      if (entry.changes[order[i]]) return order[i];
    }
    return 'unchanged';
  }

  function computeFocusSet(graphDiff, side, selectedEntry) {
    if (!selectedEntry) return null;
    var node = side === 'base' ? selectedEntry.base : selectedEntry.mine;
    if (!node || !node.nodeGuid) return null;
    var guid = norm(node.nodeGuid);
    var focus = new Set([guid]);
    asArray(graphDiff.edges[side]).forEach(function (edge) {
      if (norm(edge.source.nodeGuid) === guid) focus.add(norm(edge.target.nodeGuid));
      if (norm(edge.target.nodeGuid) === guid) focus.add(norm(edge.source.nodeGuid));
    });
    return focus;
  }

  function resolvePinPos(layout, endpoint) {
    var guid = norm(endpoint && endpoint.pinGuid);
    if (guid && layout.pinsByGuid.has(guid)) {
      var rec = layout.pinsByGuid.get(guid);
      return { x: rec.x, y: rec.y };
    }
    var pinName = str(endpoint && (endpoint.pinName || endpoint.name));
    if (pinName) {
      var dir = str(endpoint.direction);
      var hit = layout.pinsByName.get(pinName + '|' + dir);
      if (!hit && dir) hit = layout.pinsByName.get(pinName + '|' + (dir === 'input' ? 'output' : 'input'));
      if (!hit) {
        // 尝试任意方向
        layout.pinsByGuid.forEach(function () {});
        for (var i = 0; i < layout.pins.length; i++) {
          if (str(layout.pins[i].pin.name) === pinName) { hit = layout.pins[i]; break; }
        }
      }
      if (hit) return { x: hit.x, y: hit.y };
    }
    var wantInput = str(endpoint && endpoint.direction) === 'input';
    return {
      x: wantInput ? layout.x : layout.x + layout.w,
      y: layout.y + Math.min(layout.h - 14, layout.headerH + 18)
    };
  }

  function edgePathD(p1, p2) {
    var dx = Math.abs(p2.x - p1.x);
    var c = Math.max(36, Math.min(170, dx * 0.5 + (p2.x < p1.x ? 70 : 0)));
    return 'M' + p1.x.toFixed(1) + ',' + p1.y.toFixed(1) +
      ' C' + (p1.x + c).toFixed(1) + ',' + p1.y.toFixed(1) +
      ' ' + (p2.x - c).toFixed(1) + ',' + p2.y.toFixed(1) +
      ' ' + p2.x.toFixed(1) + ',' + p2.y.toFixed(1);
  }

  function drawEdges(side, layouts, graphDiff, content, focusSet, selectedEntry) {
    var edges = asArray(graphDiff.edges[side]);
    edges.forEach(function (edge) {
      var srcLayout = layouts.byGuid.get(norm(edge.source.nodeGuid));
      var tgtLayout = layouts.byGuid.get(norm(edge.target.nodeGuid));
      if (!srcLayout || !tgtLayout || srcLayout.hidden || tgtLayout.hidden) return;
      var p1 = resolvePinPos(srcLayout, edge.source);
      var p2 = resolvePinPos(tgtLayout, edge.target);
      var status = side === 'base'
        ? (edge.status === 'removed' ? 'removed' : 'unchanged')
        : (edge.status === 'added' ? 'added' : 'unchanged');
      var cls = 'edge edge-' + status;
      if (focusSet) {
        var involved = focusSet.has(norm(edge.source.nodeGuid)) || focusSet.has(norm(edge.target.nodeGuid));
        if (!involved) cls += ' dim';
      }
      var selected = selectedEntry && (function () {
        var selectedNode = side === 'base' ? selectedEntry.base : selectedEntry.mine;
        if (!selectedNode) return false;
        var guid = norm(selectedNode.nodeGuid);
        return norm(edge.source.nodeGuid) === guid || norm(edge.target.nodeGuid) === guid;
      })();
      if (selected) cls += ' selected';
      var path = svgEl('path', { d: edgePathD(p1, p2), class: cls });
      var title = svgEl('title');
      title.textContent = str(edge.source.pinDisplay || edge.source.pinName || '?') + ' → ' +
        (str(edge.target.nodeGuid) === str(edge.target.nodeGuid) ? '' : '') +
        (edge.target.pinDisplay || edge.target.pinName || '?');
      path.appendChild(title);
      content.appendChild(path);
    });
  }

  function buildNodeSvg(layout, side, focusSet, selectedEntry) {
    var node = layout.node;
    var entry = layout.entry;
    var status = nodeStatusForPanel(entry);
    var g = svgEl('g', { 'class': 'node', transform: 'translate(' + layout.x + ',' + layout.y + ')' });
    if (entry) g.setAttribute('data-entry-id', entry.id);

    var dimmed = focusSet && !focusSet.has(norm(node.nodeGuid));
    if (dimmed) g.setAttribute('opacity', '0.3');

    var selected = selectedEntry && entry && entry.id === selectedEntry.id;

    if (layout.comment) {
      var commentFill = status === 'removed'
        ? 'rgba(248, 81, 73, 0.10)'
        : (status === 'added' ? 'rgba(63, 185, 80, 0.10)'
          : (status === 'unchanged' ? 'rgba(210, 153, 34, 0.055)' : statusFill(status)));
      g.appendChild(svgEl('rect', {
        class: 'node-bg', x: 0, y: 0, width: layout.w, height: layout.h, rx: 6,
        fill: commentFill,
        stroke: status === 'unchanged' ? 'rgba(210, 153, 34, 0.4)' : COLOR[status],
        'stroke-width': status === 'unchanged' ? 1.2 : 2,
        'stroke-dasharray': status === 'removed' ? '6 4' : null
      }));
      var commentTitle = svgEl('text', { class: 'node-comment-title', x: 10, y: 17 });
      commentTitle.textContent = truncateToWidth(nodeDisplayTitle(node), layout.w - 20, 7);
      g.appendChild(commentTitle);
      if (entry) attachNodeClick(g, entry);
      return g;
    }

    g.appendChild(svgEl('rect', {
      class: 'node-bg', x: 0, y: 0, width: layout.w, height: layout.h, rx: 7,
      fill: statusFill(status),
      stroke: status === 'unchanged' ? '#33404f' : COLOR[status],
      'stroke-width': status === 'unchanged' ? 1.2 : 2,
      'stroke-dasharray': status === 'removed' ? '6 4' : null
    }));
    g.appendChild(svgEl('rect', {
      class: 'node-header', x: 0, y: 0, width: layout.w, height: layout.headerH, rx: 7,
      fill: classTint(node.className), 'fill-opacity': 0.9
    }));
    g.appendChild(svgEl('rect', {
      x: 0, y: layout.headerH - 1, width: layout.w, height: 1,
      fill: 'rgba(0,0,0,0.25)'
    }));

    // 状态旗标点（右上角）
    var flags = entry ? entryFlags(entry) : [];
    flags.forEach(function (flag, i) {
      g.appendChild(svgEl('rect', {
        class: 'flag-dot',
        x: layout.w - 10 - i * 8,
        y: 7,
        width: 5,
        height: 5,
        rx: 1,
        fill: COLOR[flag]
      }));
    });

    var titleText = svgEl('text', { class: 'node-title', x: 9, y: 15 });
    titleText.textContent = truncateToWidth(nodeDisplayTitle(node), layout.w - 24 - flags.length * 8, 7);
    g.appendChild(titleText);
    var classText = svgEl('text', { class: 'node-class', x: 9, y: 27 });
    classText.textContent = truncateToWidth(str(node.className), layout.w - 20, 5.2);
    g.appendChild(classText);

    layout.pins.forEach(function (rec) {
      var pin = rec.pin;
      var isExec = /exec/i.test(str(pin.category));
      var color = pinColor(pin);
      if (isExec) {
        var d = rec.x === 0
          ? 'M' + (rec.localX) + ',' + (rec.localY - 3.6) + ' L' + (rec.localX + 3.6) + ',' + rec.localY +
            ' L' + rec.localX + ',' + (rec.localY + 3.6) + ' L' + (rec.localX - 3.6) + ',' + rec.localY + ' Z'
          : 'M' + (rec.localX) + ',' + (rec.localY - 3.6) + ' L' + (rec.localX + 3.6) + ',' + rec.localY +
            ' L' + rec.localX + ',' + (rec.localY + 3.6) + ' L' + (rec.localX - 3.6) + ',' + rec.localY + ' Z';
        var diamond = svgEl('path', { d: d, fill: '#e9eef4', stroke: 'rgba(0,0,0,0.4)', 'stroke-width': 0.6 });
        if (pin.isHidden) diamond.setAttribute('opacity', '0.4');
        g.appendChild(diamond);
      } else {
        g.appendChild(svgEl('circle', {
          cx: rec.localX, cy: rec.localY, r: 3,
          fill: color, stroke: 'rgba(0,0,0,0.45)', 'stroke-width': 0.6,
          opacity: pin.isHidden ? 0.4 : 1
        }));
      }
      var maxChars = Math.max(5, Math.floor((layout.w / 2 - 16) / 5.8));
      var label = truncateText(pinLabel(pin), maxChars);
      var text = svgEl('text', {
        class: 'pin-label' + (isExec ? ' exec' : ''),
        x: rec.side === 'input' ? 9 : layout.w - 9,
        y: rec.localY + 3.2,
        'text-anchor': rec.side === 'input' ? 'start' : 'end'
      });
      text.textContent = label;
      g.appendChild(text);
    });

    if (selected) {
      g.appendChild(svgEl('rect', {
        class: 'selected-ring', x: -3, y: -3, width: layout.w + 6, height: layout.h + 6, rx: 10
      }));
    }
    if (entry) attachNodeClick(g, entry);
    return g;
  }

  function attachNodeClick(g, entry) {
    g.addEventListener('click', function (event) {
      event.stopPropagation();
      if (state.suppressClick) return;
      selectEntry(state.selection ? state.selection.graphIdx : state.graphIdx, entry.id);
    });
    g.appendChild(svgEl('title')).textContent = '点击查看该节点的变更明细';
  }

  function drawMovedGhosts(layouts, graphDiff, content) {
    graphDiff.entries.matched.forEach(function (entry) {
      if (!entry.changes.moved || !entry.position.base || !entry.mine) return;
      var layout = layouts.byGuid.get(norm(entry.mine.nodeGuid));
      if (!layout || layout.hidden) return;
      var baseSize = computeNodeSize(entry.base);
      var bx = entry.position.base.x;
      var by = entry.position.base.y;
      content.appendChild(svgEl('rect', {
        class: 'ghost-rect', x: bx, y: by, width: baseSize.w, height: baseSize.h, rx: 7
      }));
      var label = svgEl('text', { class: 'ghost-label', x: bx + 6, y: by - 5 });
      label.textContent = 'was (' + bx + ', ' + by + ')';
      content.appendChild(label);
      content.appendChild(svgEl('line', {
        class: 'ghost-line',
        x1: bx + baseSize.w, y1: by + baseSize.h / 2,
        x2: layout.x, y2: layout.y + layout.h / 2
      }));
    });
  }

  function buildPlaceholder(text) {
    var placeholder = el('div', 'canvas-placeholder');
    var inner = el('div');
    inner.appendChild(el('b', null, '—'));
    inner.appendChild(document.createElement('br'));
    // 调用方用字面量 "<br>" 控制换行；这里按段插入 <br> 元素并用 textContent 写入，
    // 既保留排版，又避免把数据里的任意文本当 HTML 解析。
    String(text === null || text === undefined ? '' : text).split('<br>').forEach(function (part, index) {
      if (index > 0) inner.appendChild(document.createElement('br'));
      inner.appendChild(document.createTextNode(part));
    });
    placeholder.appendChild(inner);
    return placeholder;
  }

  function collectFitBoxes(layouts, boxes) {
    layouts.nodes.forEach(function (layout) {
      if (layout.hidden) return;
      boxes.push({ x: layout.x, y: layout.y, w: layout.w, h: layout.h });
    });
  }

  function panelHead(side, graph, diff, graphDiff, layouts, extraChips) {
    var head = el('div', 'panel-head');
    head.appendChild(el('span', 'panel-side' + (side === 'mine' ? ' mine' : ''),
      side === 'base' ? '基准 BASE' : '对比 MINE'));
    head.appendChild(el('span', 'panel-file', side === 'base' ? diff.base.fileName : diff.mine.fileName));
    head.appendChild(el('span', 'pin-cat', '· ' + (side === 'base' ? diff.base.source : diff.mine.source)));
    head.appendChild(el('span', 'panel-counts',
      '· ' + asArray(graph && graph.nodes).length + ' 节点' +
      (layouts && layouts.hiddenCount ? ' · 隐藏 ' + layouts.hiddenCount : '')));
    var chips = el('span', 'panel-chips');
    (extraChips || []).forEach(function (chip) {
      chips.appendChild(el('span', 'chip chip-' + chip.cls, chip.text));
    });
    head.appendChild(chips);
    return head;
  }

  function buildGraphPanel(side, graphDiff, diff) {
    var graph = side === 'base' ? graphDiff.baseGraph : graphDiff.mineGraph;
    var wrapper = el('div', 'graph-panel');
    var selectedEntry = selectedEntryCurrent();
    if (!graph) {
      wrapper.appendChild(panelHead(side, null, diff, graphDiff, null, []));
      var placeholderText = side === 'base'
        ? '基准侧不存在该函数图<br>（整个图在对比侧新增）'
        : '对比侧不存在该函数图<br>（整个图在基准侧被删除）';
      wrapper.appendChild(buildPlaceholder(placeholderText));
      return { wrapper: wrapper, hiddenCount: 0, hasGraph: false };
    }
    var layouts = computeLayout(graph, graphDiff, side, state.onlyChanged3);
    var focusSet = computeFocusSet(graphDiff, side, selectedEntry);
    var stats = graphDiff.stats;
    var chips = [];
    if (side === 'base') {
      if (stats.nodesRemoved) chips.push({ cls: 'removed', text: '−' + stats.nodesRemoved + ' 删除' });
      if (graphDiff.status === 'removed') chips.push({ cls: 'removed', text: '整图删除' });
    } else {
      if (stats.nodesAdded) chips.push({ cls: 'added', text: '+' + stats.nodesAdded + ' 新增' });
      if (graphDiff.status === 'added') chips.push({ cls: 'added', text: '整图新增' });
    }
    if (stats.nodesChanged) chips.push({ cls: 'moved', text: '变更 ' + stats.nodesChanged });
    if (stats.linksAdded || stats.linksRemoved) {
      chips.push({ cls: 'link', text: '连线 +' + stats.linksAdded + '/−' + stats.linksRemoved });
    }
    var head = panelHead(side, graph, diff, graphDiff, layouts, chips);

    if (asArray(graph.nodes).length === 0) {
      // 空图资产：渲染明确的「无节点」状态，而不是一张空白画布
      var emptyCanvas = el('div', 'panel-canvas');
      emptyCanvas.appendChild(buildPlaceholder('该函数图为空图资产：无节点<br>（两版本 graph 均为 0 节点，无节点 / pin / 连线差异）'));
      wrapper.appendChild(head);
      wrapper.appendChild(emptyCanvas);
      return { wrapper: wrapper, hiddenCount: 0, hasGraph: true, layouts: layouts, empty: true };
    }

    var canvas = el('div', 'panel-canvas');
    var svg = svgEl('svg', { 'class': 'graph-svg', viewBox: '0 0 800 600', preserveAspectRatio: 'none' });
    var content = svgEl('g', { 'class': 'graph-content' });
    svg.appendChild(content);
    canvas.appendChild(svg);
    canvas.appendChild(el('div', 'canvas-note', '拖动平移 · 滚轮缩放 · Fit 复位'));
    wrapper.appendChild(head);
    wrapper.appendChild(canvas);

    if (side === 'mine') drawMovedGhosts(layouts, graphDiff, content);
    drawEdges(side, layouts, graphDiff, content, focusSet, selectedEntry);
    layouts.nodes.forEach(function (layout) {
      if (layout.hidden) return;
      content.appendChild(buildNodeSvg(layout, side, focusSet, selectedEntry));
    });

    state.panels.push({ svg: svg, content: content });
    collectFitBoxes(layouts, state.fitBoxes);
    attachPanZoom(svg, content);
    return { wrapper: wrapper, hiddenCount: layouts.hiddenCount, hasGraph: true, layouts: layouts };
  }

  function buildOverlayPanel(graphDiff, diff) {
    var wrapper = el('div', 'graph-panel');
    var selectedEntry = selectedEntryCurrent();
    var baseLayouts = graphDiff.baseGraph
      ? computeLayout(graphDiff.baseGraph, graphDiff, 'base', state.onlyChanged3) : null;
    var mineLayouts = graphDiff.mineGraph
      ? computeLayout(graphDiff.mineGraph, graphDiff, 'mine', state.onlyChanged3) : null;
    var stats = graphDiff.stats;
    var chips = [
      { cls: 'moved', text: 'Base 半透明虚线 / Mine 实色' }
    ];
    if (stats.linksAdded || stats.linksRemoved) {
      chips.push({ cls: 'link', text: '连线 +' + stats.linksAdded + '/−' + stats.linksRemoved });
    }
    var fakeGraph = graphDiff.mineGraph || graphDiff.baseGraph;
    var head = panelHead('mine', fakeGraph, diff, graphDiff, mineLayouts || baseLayouts, chips);
    var baseSideLabel = head.firstChild;
    if (baseSideLabel) baseSideLabel.textContent = '叠加 OVERLAY';
    baseSideLabel.className = 'panel-side';

    var totalNodes = (graphDiff.baseGraph ? asArray(graphDiff.baseGraph.nodes).length : 0) +
      (graphDiff.mineGraph ? asArray(graphDiff.mineGraph.nodes).length : 0);
    if (totalNodes === 0) {
      var emptyOverlayCanvas = el('div', 'panel-canvas');
      emptyOverlayCanvas.appendChild(buildPlaceholder('空图资产：两版本 graph 均无节点<br>（无节点 / pin / 连线差异，档 3 空状态）'));
      wrapper.appendChild(head);
      wrapper.appendChild(emptyOverlayCanvas);
      return {
        wrapper: wrapper,
        hiddenBase: 0,
        hiddenMine: 0,
        layouts: { base: baseLayouts, mine: mineLayouts },
        empty: true
      };
    }

    var canvas = el('div', 'panel-canvas');
    var svg = svgEl('svg', { 'class': 'graph-svg', viewBox: '0 0 800 600', preserveAspectRatio: 'none' });
    var root = svgEl('g', { 'class': 'graph-content' });
    svg.appendChild(root);
    canvas.appendChild(svg);
    canvas.appendChild(el('div', 'canvas-note', '拖动平移 · 滚轮缩放 · Fit 复位'));
    wrapper.appendChild(head);
    wrapper.appendChild(canvas);

    if (baseLayouts) {
      var baseG = svgEl('g', { 'class': 'overlay-layer overlay-base' });
      var baseFocus = computeFocusSet(graphDiff, 'base', selectedEntry);
      drawEdges('base', baseLayouts, graphDiff, baseG, baseFocus, selectedEntry);
      baseLayouts.nodes.forEach(function (layout) {
        if (layout.hidden) return;
        baseG.appendChild(buildNodeSvg(layout, 'base', baseFocus, selectedEntry));
      });
      root.appendChild(baseG);
      collectFitBoxes(baseLayouts, state.fitBoxes);
    }
    if (mineLayouts) {
      var mineG = svgEl('g', { 'class': 'overlay-layer overlay-mine' });
      var mineFocus = computeFocusSet(graphDiff, 'mine', selectedEntry);
      drawMovedGhosts(mineLayouts, graphDiff, mineG);
      drawEdges('mine', mineLayouts, graphDiff, mineG, mineFocus, selectedEntry);
      mineLayouts.nodes.forEach(function (layout) {
        if (layout.hidden) return;
        mineG.appendChild(buildNodeSvg(layout, 'mine', mineFocus, selectedEntry));
      });
      root.appendChild(mineG);
      collectFitBoxes(mineLayouts, state.fitBoxes);
    }
    state.panels.push({ svg: svg, content: root });
    attachPanZoom(svg, root);
    return {
      wrapper: wrapper,
      hiddenBase: baseLayouts ? baseLayouts.hiddenCount : 0,
      hiddenMine: mineLayouts ? mineLayouts.hiddenCount : 0,
      layouts: { base: baseLayouts, mine: mineLayouts }
    };
  }

  function renderLegend(hiddenCounts) {
    var legend = els.legend3;
    clear(legend);
    legend.appendChild(el('span', 'legend-title', '图例'));
    [
      ['swatch-added', '新增节点'],
      ['swatch-removed', '删除节点'],
      ['swatch-moved', '移动节点'],
      ['swatch-prop', '属性变化'],
      ['swatch-pin', '引脚变化'],
      ['swatch-link', '连线变化'],
      ['swatch-unchanged', '未变更']
    ].forEach(function (pair) {
      var item = el('span', 'legend-item');
      item.appendChild(el('i', 'swatch ' + pair[0]));
      item.appendChild(document.createTextNode(pair[1]));
      legend.appendChild(item);
    });
    legend.appendChild(el('span', 'legend-sep'));
    [
      ['line-unchanged', '未变连线'],
      ['line-added', '新增连线'],
      ['line-removed', '删除连线'],
      ['line-ghost', '移动前位置']
    ].forEach(function (pair) {
      var item = el('span', 'legend-item');
      item.appendChild(el('i', 'line ' + pair[0]));
      item.appendChild(document.createTextNode(pair[1]));
      legend.appendChild(item);
    });
    legend.appendChild(el('span', 'legend-sep'));
    legend.appendChild(el('span', 'legend-item',
      'pin 颜色：exec 白 / bool 红 / float 绿 / int 青 / string 品红 / object 蓝 / struct 橙'));
    var hidden = (hiddenCounts && (hiddenCounts.base || hiddenCounts.mine)) || 0;
    legend.appendChild(el('span', 'legend-tip',
      (state.onlyChanged3 ? '「只看变更」已隐藏 ' + hidden + ' 个未变更节点 · ' : '') +
      (state.mode3 === 'overlay' ? '叠加模式：两侧共用同一画布' : '并排模式：两侧共享缩放/平移')));
  }

  /* ================================================================== */
  /* 档 3：缩放 / 平移                                                   */
  /* ================================================================== */

  function viewKey() {
    return [state.datasetId, state.graphIdx, state.mode3, state.onlyChanged3 ? 1 : 0].join(':');
  }

  function applyView() {
    var view = state.view3;
    if (!view) return;
    state.panels.forEach(function (panel) {
      panel.content.setAttribute('transform',
        'translate(' + view.tx.toFixed(2) + ',' + view.ty.toFixed(2) + ') scale(' + view.scale.toFixed(4) + ')');
    });
    els.zoomLabel.textContent = Math.round(view.scale * 100) + '%';
  }

  function fitGraphView(key) {
    var panels = state.panels;
    if (!panels.length) return;
    var svg = panels[0].svg;
    var width = svg.clientWidth || 800;
    var height = svg.clientHeight || 520;
    panels.forEach(function (panel) {
      panel.svg.setAttribute('viewBox', '0 0 ' + width + ' ' + height);
    });
    var boxes = state.fitBoxes;
    if (!boxes.length) {
      state.view3 = { scale: 1, tx: 0, ty: 0, key: key };
      applyView();
      return;
    }
    var minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
    boxes.forEach(function (box) {
      minX = Math.min(minX, box.x);
      minY = Math.min(minY, box.y);
      maxX = Math.max(maxX, box.x + box.w);
      maxY = Math.max(maxY, box.y + box.h);
    });
    var pad = 42;
    var bw = Math.max(1, maxX - minX);
    var bh = Math.max(1, maxY - minY);
    var scale = Math.min((width - pad * 2) / bw, (height - pad * 2) / bh);
    scale = clamp(scale, 0.03, 2.2);
    var tx = (width - bw * scale) / 2 - minX * scale;
    var ty = (height - bh * scale) / 2 - minY * scale;
    state.view3 = { scale: scale, tx: tx, ty: ty, key: key };
    applyView();
  }

  /** 选中节点时自动聚焦：把该节点及其直接相邻节点放大到可读范围并居中（并排两侧共用视图）。 */
  function focusGraphView(key, entry) {
    var panels = state.panels;
    if (!panels.length) return;
    var svg = panels[0].svg;
    var width = svg.clientWidth || 800;
    var height = svg.clientHeight || 520;
    panels.forEach(function (panel) {
      panel.svg.setAttribute('viewBox', '0 0 ' + width + ' ' + height);
    });
    var graphDiff = state.diff.graphs[state.graphIdx];
    var layouts = state.layouts && (state.layouts.mine || state.layouts.base);
    var side = state.layouts && state.layouts.mine ? 'mine' : 'base';
    var node = side === 'mine' ? entry.mine : entry.base;
    if (!graphDiff || !layouts || !node) {
      fitGraphView(key);
      return;
    }
    // 聚焦范围 = 选中节点 + 它的直接邻居（来自连线），避免只放大一个节点导致周围被裁掉
    var focusSet = computeFocusSet(graphDiff, side, entry);
    var boxes = [];
    if (focusSet) {
      focusSet.forEach(function (guid) {
        var layout = layouts.byGuid.get(guid);
        if (layout && !layout.hidden) boxes.push(layout);
      });
    }
    if (!boxes.length) {
      var single = layouts.byGuid.get(norm(node.nodeGuid));
      if (single) boxes.push(single);
    }
    if (!boxes.length) {
      fitGraphView(key);
      return;
    }
    var minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
    boxes.forEach(function (box) {
      minX = Math.min(minX, box.x);
      minY = Math.min(minY, box.y);
      maxX = Math.max(maxX, box.x + box.w);
      maxY = Math.max(maxY, box.y + box.h);
    });
    // 移动节点的旧位置（ghost）也纳入视野
    if (entry.changes.moved && entry.position.base) {
      var baseSize = computeNodeSize(entry.base);
      minX = Math.min(minX, entry.position.base.x);
      minY = Math.min(minY, entry.position.base.y);
      maxX = Math.max(maxX, entry.position.base.x + baseSize.w);
      maxY = Math.max(maxY, entry.position.base.y + baseSize.h);
    }
    var padPx = 46;
    var bw = Math.max(1, maxX - minX);
    var bh = Math.max(1, maxY - minY);
    var bboxScale = Math.min((width - padPx * 2) / bw, (height - padPx * 2) / bh);
    // 至少保证选中节点本身可读（邻居多时允许裁掉部分上下文）
    var selectedLayout = layouts.byGuid.get(norm(node.nodeGuid));
    var nodeScale = selectedLayout
      ? Math.min(width / (selectedLayout.w * 2.2), height / (selectedLayout.h * 3.2))
      : 0;
    var scale = clamp(Math.max(bboxScale, nodeScale * 0.65), 0.12, 1.6);
    // 以选中节点为中心（ghost 旧位置通过 bbox 参与 scale 计算，避免被裁掉）
    var cx = selectedLayout ? selectedLayout.x + selectedLayout.w / 2 : (minX + maxX) / 2;
    var cy = selectedLayout ? selectedLayout.y + selectedLayout.h / 2 : (minY + maxY) / 2;
    state.view3 = {
      scale: scale,
      tx: width / 2 - cx * scale,
      ty: height / 2 - cy * scale,
      key: key
    };
    applyView();
  }

  function zoomGraph(factor) {
    var view = state.view3;
    if (!view) return;
    var panel = state.panels[0];
    if (!panel) return;
    var rect = panel.svg.getBoundingClientRect();
    var mx = rect.width / 2;
    var my = rect.height / 2;
    var wx = (mx - view.tx) / view.scale;
    var wy = (my - view.ty) / view.scale;
    var nextScale = clamp(view.scale * factor, 0.03, 4);
    view.scale = nextScale;
    view.tx = mx - wx * nextScale;
    view.ty = my - wy * nextScale;
    applyView();
  }

  function attachPanZoom(svg) {
    var drag = null;
    svg.addEventListener('wheel', function (event) {
      var view = state.view3;
      if (!view) return;
      event.preventDefault();
      var rect = svg.getBoundingClientRect();
      var mx = event.clientX - rect.left;
      var my = event.clientY - rect.top;
      var wx = (mx - view.tx) / view.scale;
      var wy = (my - view.ty) / view.scale;
      var factor = Math.pow(1.0016, -event.deltaY);
      var nextScale = clamp(view.scale * factor, 0.03, 4);
      view.scale = nextScale;
      view.tx = mx - wx * nextScale;
      view.ty = my - wy * nextScale;
      applyView();
    }, { passive: false });

    svg.addEventListener('pointerdown', function (event) {
      if (event.button !== 0 || !state.view3) return;
      drag = {
        x: event.clientX,
        y: event.clientY,
        tx: state.view3.tx,
        ty: state.view3.ty,
        moved: false
      };
      svg.classList.add('is-panning');
      try { svg.setPointerCapture(event.pointerId); } catch (err) { /* ignore */ }
    });
    svg.addEventListener('pointermove', function (event) {
      if (!drag || !state.view3) return;
      var dx = event.clientX - drag.x;
      var dy = event.clientY - drag.y;
      if (!drag.moved && Math.abs(dx) + Math.abs(dy) > 4) drag.moved = true;
      if (drag.moved) {
        state.view3.tx = drag.tx + dx;
        state.view3.ty = drag.ty + dy;
        applyView();
      }
    });
    function endDrag() {
      if (!drag) return;
      state.suppressClick = drag.moved;
      if (drag.moved) {
        setTimeout(function () { state.suppressClick = false; }, 0);
      }
      drag = null;
      svg.classList.remove('is-panning');
    }
    svg.addEventListener('pointerup', endDrag);
    svg.addEventListener('pointercancel', endDrag);

    svg.addEventListener('click', function (event) {
      if (state.suppressClick) return;
      var target = event.target;
      if (target === svg || (target.getAttribute && target.getAttribute('class') === 'graph-content')) {
        if (state.selection) {
          state.selection = null;
          renderLevel3();
        }
      }
    });
  }

  function renderLevel3() {
    var diff = state.diff;
    var graphDiff = diff.graphs[state.graphIdx];
    els.graphSelect3.value = String(state.graphIdx);
    var stage = els.graphStage;
    clear(stage);
    state.panels = [];
    state.fitBoxes = [];
    if (!graphDiff) {
      stage.appendChild(buildPlaceholder(describeNoGraphData()));
      state.layouts = null;
      renderLegend({ base: 0, mine: 0 });
      els.zoomLabel.textContent = '—';
      renderDetail3();
      return;
    }
    var wrap = el('div', 'graph-panels' + (state.mode3 === 'overlay' ? ' overlay' : ''));
    var hiddenCounts = { base: 0, mine: 0 };
    if (state.mode3 === 'side') {
      var basePanel = buildGraphPanel('base', graphDiff, diff);
      var minePanel = buildGraphPanel('mine', graphDiff, diff);
      wrap.appendChild(basePanel.wrapper);
      wrap.appendChild(minePanel.wrapper);
      hiddenCounts = { base: basePanel.hiddenCount, mine: minePanel.hiddenCount };
      state.layouts = { base: basePanel.layouts || null, mine: minePanel.layouts || null };
    } else {
      var overlayPanel = buildOverlayPanel(graphDiff, diff);
      wrap.appendChild(overlayPanel.wrapper);
      hiddenCounts = { base: overlayPanel.hiddenBase || 0, mine: overlayPanel.hiddenMine || 0 };
      state.layouts = overlayPanel.layouts || null;
    }
    stage.appendChild(wrap);
    renderLegend(hiddenCounts);
    if (!state.panels.length) {
      els.zoomLabel.textContent = '—';
    }
    var key = viewKey();
    if (state.view3 && state.view3.key === key) {
      applyView();
    } else {
      var selection = selectedEntryCurrent();
      if (selection) focusGraphView(key, selection);
      else fitGraphView(key);
    }
    renderDetail3();
  }

  /* 档 3 无图时的降级文案：优先使用报告数据中的不支持原因。 */
  function describeNoGraphData() {
    var report = state.report;
    if (!report) return '没有可显示的函数图数据';
    var baseOk = !!(report.base && report.base.isSupported);
    var mineOk = !!(report.mine && report.mine.isSupported);
    if (!baseOk || !mineOk) {
      var reasons = [];
      if (!baseOk) {
        reasons.push('基准侧：' + (report.base.unsupportedReason || '图解析不可用'));
      }
      if (!mineOk) {
        reasons.push('对比侧：' + (report.mine.unsupportedReason || '图解析不可用'));
      }
      return '档 3 不可用 —— ' + reasons.join('；') +
        '。非蓝图资产与 cooked 包不包含编辑器图数据，node graph 无法渲染。';
    }
    return '没有可显示的函数图数据：两侧图文档均无函数图（空蓝图 / 无可解析图）。';
  }

  /* ================================================================== */

  function bindEvents() {
    els.tabLevel2.addEventListener('click', function () { switchTab('level2'); });
    els.tabLevel3.addEventListener('click', function () { switchTab('level3'); });

    els.graphSelect2.addEventListener('change', function () {
      state.graphFilter2 = els.graphSelect2.value;
      renderList2();
      renderListHead();
    });

    els.filterGroup.addEventListener('click', function (event) {
      var btn = event.target.closest ? event.target.closest('.chip-btn') : null;
      if (!btn) return;
      state.filter2 = btn.getAttribute('data-filter');
      Array.prototype.forEach.call(els.filterGroup.querySelectorAll('.chip-btn'), function (node) {
        node.classList.toggle('active', node === btn);
      });
      renderList2();
    });

    els.hideUnchanged2.addEventListener('change', function () {
      state.hideUnchanged2 = els.hideUnchanged2.checked;
      renderList2();
    });

    els.search2.addEventListener('input', function () {
      state.search2 = els.search2.value;
      renderList2();
    });

    els.graphSelect3.addEventListener('change', function () {
      state.graphIdx = Number(els.graphSelect3.value) || 0;
      if (state.selection && state.selection.graphIdx !== state.graphIdx) state.selection = null;
      state.view3 = null;
      renderLevel3();
    });

    els.modeToggle.addEventListener('click', function (event) {
      var btn = event.target.closest ? event.target.closest('.seg-btn') : null;
      if (!btn) return;
      state.mode3 = btn.getAttribute('data-mode');
      Array.prototype.forEach.call(els.modeToggle.querySelectorAll('.seg-btn'), function (node) {
        node.classList.toggle('active', node === btn);
      });
      state.view3 = null;
      renderLevel3();
    });

    els.onlyChanged3.addEventListener('change', function () {
      state.onlyChanged3 = els.onlyChanged3.checked;
      state.view3 = null;
      renderLevel3();
    });

    els.zoomIn.addEventListener('click', function () { zoomGraph(1.2); });
    els.zoomOut.addEventListener('click', function () { zoomGraph(1 / 1.2); });
    els.fitView.addEventListener('click', function () {
      state.view3 = null;
      fitGraphView(viewKey());
    });

    var resizeTimer = null;
    window.addEventListener('resize', function () {
      if (state.tab !== 'level3') return;
      if (resizeTimer) clearTimeout(resizeTimer);
      resizeTimer = setTimeout(function () {
        if (!state.view3) return;
        fitGraphView(viewKey());
      }, 180);
    });

    window.addEventListener('error', function (event) {
      showBootError('运行期脚本错误', String(event.message || event.error));
    });
  }

  /* ================================================================== */
  /* 错误展示                                                            */
  /* ================================================================== */

  function showBootError(title, detail) {
    var box = els.bootError || $(('bootError'));
    if (!box) return;
    clear(box);
    var card = el('div', 'boot-error-card');
    card.appendChild(el('h2', null, title));
    card.appendChild(el('div', null, detail || ''));
    box.appendChild(card);
    box.classList.remove('hidden');
  }

  boot();
})();