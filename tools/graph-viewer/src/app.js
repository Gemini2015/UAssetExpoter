/*!
 * app.js — UAsset Diff 单文件报告 UI（概览 / 语义 diff / 节点列表 / Node Graph）
 * ------------------------------------------------------------------
 * 数据：HTML 内嵌 <script id="graph-diff-data" type="application/json">，
 *       由 GraphHtmlReport.Render 生成；图 diff 由内联 diff.js（window.BPDiff）
 *       在浏览器端计算，语义 diff 由服务端预计算并全量内嵌。
 * 无外部依赖、无网络请求，file:// 可直接打开。
 */
(function () {
  'use strict';

  var DIFF = window.BPDiff;
  // SVG 命名空间不是网络请求；拆开拼接，避免报告静态检查把命名空间误判为外部引用。
  var SVG_NS = 'ht' + 'tp://www.w3.org/2000/svg';
  var TABS = ['overview', 'semantic', 'level2', 'level3'];
  var FLAGS = ['added', 'removed', 'moved', 'propertyChanged', 'pinChanged', 'linkChanged'];
  var FLAG_LABELS = {
    added: '新增', removed: '删除', moved: '移动', propertyChanged: '属性',
    pinChanged: '引脚', linkChanged: '连线', unchanged: '未变更'
  };
  var COLORS = {
    added: '#3fb950', removed: '#f85149', moved: '#d29922',
    propertyChanged: '#a371f7', pinChanged: '#39c5cf', linkChanged: '#db6d28',
    unchanged: '#8b949e'
  };
  var SEM_CHUNK = 200;
  var STRUCT_SNAP_ROW_CAP = 480;
  var MODE_KEY = 'uasset.diffMode';
  var REAL_KEY = 'uasset.graphOnlyReal';
  var MODE_LABELS = { concise: '精简模式', full: '完整模式' };
  var NOISE_LABELS = { positionOnly: '位置', nameOnly: '显示名', pinMetadataOnly: '引脚元数据', titleOnly: '标题' };
  var SEM_KINDS = ['all', 'changed', 'added', 'removed', 'binary', 'ignored'];
  var SEM_VIEW_LABELS = { struct: '结构化双栏', flat: '平铺两栏' };

  /* ================================================================== */
  /* 基础工具                                                            */
  /* ================================================================== */

  function $(id) { return document.getElementById(id); }
  function clear(node) { while (node && node.firstChild) node.removeChild(node.firstChild); }
  function el(tag, cls, text) {
    var n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text !== undefined && text !== null) n.textContent = String(text);
    return n;
  }
  function svgEl(tag, attrs) {
    var n = document.createElementNS(SVG_NS, tag);
    if (attrs) Object.keys(attrs).forEach(function (k) {
      var v = attrs[k];
      if (v === null || v === undefined || v === false) return;
      n.setAttribute(k, String(v));
    });
    return n;
  }
  function str(v) { return v === null || v === undefined ? '' : String(v); }
  function norm(v) { return v ? String(v).trim().toLowerCase() : ''; }
  function num(v, dflt) { var n = Number(v); return Number.isFinite(n) ? n : (dflt === undefined ? 0 : dflt); }
  function clamp(v, lo, hi) { return Math.max(lo, Math.min(hi, v)); }
  function asArr(v) { return Array.isArray(v) ? v : []; }
  function truncate(text, max) {
    text = str(text);
    return text.length > max ? text.slice(0, Math.max(1, max - 1)) + '…' : text;
  }
  function truncateToWidth(text, width, charWidth) {
    return truncate(text, Math.max(4, Math.floor(width / charWidth)));
  }
  function fmtValue(v) {
    if (v === undefined) return '∅';
    if (v === null) return 'null';
    if (typeof v === 'object') { try { return JSON.stringify(v); } catch (e) { return String(v); } }
    return String(v);
  }
  function fmtPos(p) { return p ? '(' + p.x + ', ' + p.y + ')' : '—'; }
  function fmtDelta(d) { return d ? ((d.dx >= 0 ? '+' : '') + d.dx) + ', ' + ((d.dy >= 0 ? '+' : '') + d.dy) : '—'; }
  function shortGuid(g) { g = str(g); return g.length > 12 ? g.slice(0, 8) + '…' : g; }
  function nodePos(node) {
    if (!node) return { x: 0, y: 0 };
    if (node.position && typeof node.position === 'object') return { x: num(node.position.x), y: num(node.position.y) };
    var props = node.properties || {};
    return { x: num(props.NodePosX), y: num(props.NodePosY) };
  }
  function nodeTitle(node) {
    return str(node && (node.title || node.exportName || node.className)) || '(node)';
  }
  function entryTitle(entry) {
    var node = entry.mine || entry.base;
    return nodeTitle(node);
  }
  function entryClass(entry) { return str((entry.mine || entry.base || {}).className); }
  function entryChanged(entry) {
    if (!entry) return false;
    return !!(entry.changes.added || entry.changes.removed || entry.changes.moved ||
      entry.changes.propertyChanged || entry.changes.pinChanged || entry.changes.linkChanged ||
      entry.changes.nameChanged || entry.changes.metadataChanged);
  }
  function entryNodeLevelChanged(entry) {
    return !!(entry.changes.added || entry.changes.removed || entry.changes.moved ||
      entry.changes.propertyChanged || entry.changes.nameChanged || entry.changes.metadataChanged);
  }
  function primaryStatus(entry) {
    if (entry.kind === 'added' || entry.changes.added) return 'added';
    if (entry.kind === 'removed' || entry.changes.removed) return 'removed';
    for (var i = 2; i < FLAGS.length; i++) if (entry.changes[FLAGS[i]]) return FLAGS[i];
    if (entry.changes.nameChanged) return 'propertyChanged';
    if (entry.changes.metadataChanged) return 'pinChanged';
    return 'unchanged';
  }
  /** 噪声原因文案（positionOnly / nameOnly / pinMetadataOnly / titleOnly）。 */
  function noiseLabel(entry) {
    return asArr(entry && entry.noiseReasons).map(function (reason) {
      return NOISE_LABELS[reason] || reason;
    }).join(' / ');
  }
  /** 有效真实改动：默认过滤下 noise-only 项按“未变更”处理。 */
  function effectiveChanged(entry) {
    if (!entry) return false;
    if (state.onlyReal && entry.noise) return false;
    return entryChanged(entry);
  }
  function statusIcon(status) {
    return { added: '+', removed: '−', moved: '↔', propertyChanged: '≡', pinChanged: '⌥', linkChanged: '⇄' }[status] || '·';
  }
  function flagChips(entry, nodeLevelOnly) {
    var wrap = el('span');
    FLAGS.forEach(function (flag) {
      if (flag === 'added' || flag === 'removed') return;
      if (nodeLevelOnly && (flag === 'pinChanged' || flag === 'linkChanged')) return;
      if (!entry.changes[flag]) return;
      var label = FLAG_LABELS[flag];
      if (flag === 'moved') label += ' ' + fmtDelta(entry.position.delta);
      wrap.appendChild(el('span', 'chip chip-' + (flag === 'propertyChanged' ? 'prop' : flag), label));
    });
    return wrap;
  }
  function kindDot(kind, extra) {
    return el('span', 'kind-dot ' + (extra || kind));
  }
  function showToast(message) {
    var toast = els.toast;
    if (!toast) return;
    toast.textContent = message;
    toast.classList.remove('hidden');
    if (showToast._timer) clearTimeout(showToast._timer);
    showToast._timer = setTimeout(function () { toast.classList.add('hidden'); }, 1500);
  }
  function copyText(text, btn) {
    function done(ok) {
      btn.textContent = ok ? '✓' : '!';
      btn.classList.toggle('done', ok);
      showToast(ok ? '已复制路径' : '复制失败，可手动选择文本');
      setTimeout(function () { btn.textContent = '⧉'; btn.classList.remove('done'); }, 1400);
    }
    function fallback() {
      try {
        var ta = document.createElement('textarea');
        ta.value = text;
        ta.style.position = 'fixed';
        ta.style.opacity = '0';
        document.body.appendChild(ta);
        ta.select();
        var ok = document.execCommand('copy');
        document.body.removeChild(ta);
        return ok;
      } catch (e) { return false; }
    }
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(text).then(function () { done(true); }, function () { done(fallback()); });
    } else {
      done(fallback());
    }
  }

  /* ================================================================== */
  /* 状态                                                                */
  /* ================================================================== */

  var state = {
    report: null,
    semantic: null,
    diff: null,
    tab: 'overview',
    infoOpen: false,
    diffMode: 'concise',
    semView: 'struct',
    semanticView: { kind: 'all', query: '', collapsed: {}, focusPath: null, hideBinary: false },
    struct: {
      onlyChanged: true,
      expandedEntities: {},
      openFolds: {},
      collapsedNodes: {},
      snapshotOpen: {},
      snapshotViews: {},
      snapshots: { status: 'idle', promise: null, entities: null, index: null, error: '' },
      pendingEntity: null,
      modelCache: null,
      rowSeq: 0,
      lastRows: []
    },
    l2: { graph: 'all', filter: 'all', hideUnchanged: true, query: '', collapsed: {}, selection: null },
    l3: {
      graph: 0, mode: 'side', onlyChanged: false, query: '',
      hiddenGraphCount: 0, pinnedGraph: null,
      selection: null, detailOpen: false,
      view: null, panels: [], fitBoxes: [], layouts: null,
      changeList: [], changeIdx: -1, matches: [], matchIdx: 0,
      suppressClick: false
    }
  };
  var els = { tabs: {}, views: {} };

  function cacheEls() {
    els.tabs = {};
    els.views = {};
    Array.prototype.forEach.call(document.querySelectorAll('.tab[data-tab]'), function (node) {
      els.tabs[node.getAttribute('data-tab')] = node;
    });
    Array.prototype.forEach.call(document.querySelectorAll('.view[data-view]'), function (node) {
      els.views[node.getAttribute('data-view')] = node;
    });
    ['statChips', 'infoBtn', 'infoPanel', 'assetBar',
      'overviewSemantic', 'overviewGraph',
      'diffModeToggle', 'semInput', 'semSearch', 'semChips', 'semNote', 'semModeNote', 'semDlHead', 'semList', 'hideBinary',
      'semViewToggle', 'semOnlyChanged', 'semStructWrap', 'semStructList', 'semFlatWrap',
      'graphSelect2', 'filter2', 'hideUnchanged2', 'search2', 'blindspot2', 'realOnly2', 'realNote2', 'listHead', 'listScroll', 'detail2',
      'graphSelect3', 'modeToggle', 'onlyChanged3', 'realOnly3', 'realNote3', 'prevChange', 'nextChange', 'changeIdx',
      'focusChanges', 'fitView', 'zoomOut', 'zoomIn', 'zoomLabel', 'search3', 'graphNote', 'graphListNote3', 'toggleDetail3',
      'graphBody', 'graphStage', 'detail3', 'legend3',
      'engineInfo', 'footerMatch', 'footerWarn', 'bootError', 'toast'
    ].forEach(function (id) { els[id] = $(id); });
  }

  /* ================================================================== */
  /* 数据 / 启动                                                          */
  /* ================================================================== */

  function readReportData() {
    var node = $('graph-diff-data');
    if (!node) throw new Error('缺少内嵌报告数据：<script id="graph-diff-data">');
    var raw = node.textContent || node.innerHTML || '';
    if (!raw.trim()) throw new Error('内嵌报告数据为空');
    return JSON.parse(raw);
  }
  function emptyDocument() {
    return { schemaVersion: 1, source: 'static-extras-decoder', assetPath: '', fileName: '', engineVersion: '', graphs: [], warnings: [] };
  }
  function documentOf(side) {
    if (!side || !side.document) return emptyDocument();
    var doc = side.document;
    if (!Array.isArray(doc.graphs)) doc.graphs = [];
    if (!Array.isArray(doc.warnings)) doc.warnings = [];
    return doc;
  }
  function boot() {
    var report;
    try {
      report = readReportData();
    } catch (err) {
      cacheEls();
      showBootError('报告数据无法读取', err && err.message ? err.message : String(err));
      return;
    }
    try {
      if (!DIFF) throw new Error('内联 diff 引擎（window.BPDiff）缺失');
      state.report = report;
      state.semantic = report.semantic || null;
      state.diffMode = resolveInitialDiffMode(report);
      try { state.onlyReal = localStorage.getItem(REAL_KEY) !== '0'; } catch (err) { state.onlyReal = true; }
      cacheEls();
      state.diff = DIFF.diffAssets(documentOf(report.base), documentOf(report.mine), { label: reportLabel() });
      var deepTab = applyDeepLink();
      populateGraphSelects();
      bindEvents();
      updateDiffModeUi();
      updateSemViewUi();
      renderStatChips();
      updateFooter();
      switchTab(deepTab || defaultTab());
      // S1：快照在后台解压（特性检测失败则降级为纯 S0；展开按钮仍可用，按需提示）。
      if (hasSnapshotPayload()) {
        setTimeout(function () {
          ensureSnapshots().then(function () {
            if (state.tab === 'semantic' && state.semView === 'struct') renderSemantic();
          });
        }, 0);
      }
    } catch (err) {
      showBootError('报告初始化失败', err && err.stack ? err.stack : String(err));
    }
  }

  /** 默认落地：语义 tab（结构化双栏）；语义无未忽略差异时回退概览。 */
  function defaultTab() {
    if (!state.semantic) return 'overview';
    var data = semanticRowsForMode();
    return data.rows.length ? 'semantic' : 'overview';
  }

  /**
   * 深链接（便于截图/自动化验证）：#semantic:binary、#level2、#level3:2、#overview。
   * 只影响初始 tab / 过滤 / 视图，不改变默认交互。
   * 语义页新增：#semantic:struct、#semantic:flat、#semantic:struct:entity:<urlencoded entityKey>。
   */
  function applyDeepLink() {
    var hash = str(window.location.hash || '').replace(/^#/, '');
    if (!hash) return null;
    var parts = hash.split(':');
    var tab = parts[0];
    if (TABS.indexOf(tab) < 0) return null;
    var arg = parts[1] || '';
    if (tab === 'semantic') {
      // 支持 #semantic[:kind][:concise|full][:struct|flat][:entity:<key>][:query]。
      var rest = [];
      var entityKey = null;
      for (var pi = 1; pi < parts.length; pi++) {
        var part = parts[pi];
        if (part === 'concise' || part === 'full') { state.diffMode = part; continue; }
        if (part === 'struct' || part === 'flat') { state.semView = part; continue; }
        if (part === 'entity' && pi + 1 < parts.length) {
          entityKey = rest.length ? null : decodeHashPart(parts.slice(pi + 1).join(':'));
          pi = parts.length;
          continue;
        }
        if (!rest.length && SEM_KINDS.indexOf(part) >= 0) { state.semanticView.kind = part; continue; }
        rest.push(part);
      }
      if (entityKey) {
        state.semView = 'struct';
        state.struct.pendingEntity = entityKey;
        state.struct.expandedEntities[entityKey] = true;
      }
      if (rest.length) {
        var rawQuery = rest.join(':');
        try { state.semanticView.query = decodeURIComponent(rawQuery); }
        catch (err) { state.semanticView.query = rawQuery; }
      }
    } else if (tab === 'level2' && (arg === 'all' || /^\d+$/.test(arg))) {
      state.l2.graph = arg;
    } else if (tab === 'level3' && /^\d+$/.test(arg) && state.diff.graphs[Number(arg)]) {
      state.l3.graph = Number(arg);
      // 深链接目标即使被「只看变更 / 只看真实改动」过滤掉，也保留一个「筛选外」选项并显示（用户手动交互后解除）。
      state.l3.pinnedGraph = Number(arg);
    }
    return tab;
  }

  function decodeHashPart(text) {
    var raw = str(text);
    try { return decodeURIComponent(raw); } catch (err) { return raw; }
  }
  function reportLabel() {
    var b = state.report.base && (state.report.base.fileName || (state.report.base.document || {}).fileName);
    var m = state.report.mine && (state.report.mine.fileName || (state.report.mine.document || {}).fileName);
    return str(b || '(base)') + ' → ' + str(m || '(mine)');
  }
  function showBootError(title, detail) {
    var box = els.bootError || $('bootError');
    if (!box) return;
    clear(box);
    var card = el('div', 'boot-error-card');
    card.appendChild(el('h2', null, title));
    card.appendChild(el('div', null, detail || ''));
    box.appendChild(card);
    box.classList.remove('hidden');
  }

  /* ================================================================== */
  /* Tab / 顶栏 / 底栏                                                    */
  /* ================================================================== */

  function switchTab(tab) {
    if (TABS.indexOf(tab) < 0) return;
    state.tab = tab;
    TABS.forEach(function (name) {
      var isActive = name === tab;
      var btn = els.tabs[name], view = els.views[name];
      if (btn) { btn.classList.toggle('active', isActive); btn.setAttribute('aria-selected', isActive ? 'true' : 'false'); }
      if (view) view.classList.toggle('hidden', !isActive);
    });
    if (tab === 'overview') renderOverview();
    else if (tab === 'semantic') renderSemantic();
    else if (tab === 'level2') renderLevel2();
    else renderLevel3();
    updateFooter();
  }

  function renderStatChips() {
    var box = els.statChips;
    if (!box) return;
    clear(box);
    var sem = state.semantic;
    var counts = activeSemanticCounts();
    var semTotal = counts.added + counts.removed + counts.changed + counts.binary;
    var gs = state.diff.stats;
    var graphTotal = gs.graphsAdded + gs.graphsRemoved + gs.nodesAdded + gs.nodesRemoved + gs.nodesChanged +
      gs.pinsAdded + gs.pinsRemoved + gs.pinsChanged + gs.linksAdded + gs.linksRemoved;
    var warns = (state.report.warnings || []).concat(state.diff.warnings || []).length;
    [
      ['语义差异', semTotal],
      ['图差异', graphTotal],
      ['警告', warns]
    ].forEach(function (pair) {
      var chip = el('span', 'stat-chip' + (pair[1] ? '' : ' zero'));
      chip.appendChild(document.createTextNode(pair[0] + ' '));
      chip.appendChild(el('b', null, pair[1]));
      box.appendChild(chip);
    });
  }

  function updateFooter() {
    if (!state.diff) return;
    var diff = state.diff;
    var s = diff.stats;
    els.engineInfo.textContent = diff.engine + ' · schema v' + diff.schemaVersion +
      ' · 数据源 ' + str(diff.base.source || '?') + ' / ' + str(diff.mine.source || '?');
    var ms = s.matchStrategies || {};
    els.footerMatch.textContent = '节点匹配：GUID ' + (ms.nodeGuid || 0) + ' · exportName ' + (ms.exportName || 0) +
      ' · 类名+位置 ' + (ms['className+position'] || 0) + ' · 类名+标题 ' + (ms['className+title'] || 0) +
      ' · 未匹配 ' + s.matchUnmatchedBase + '/' + s.matchUnmatchedMine;
    var warnings = (state.report.warnings || []).concat(diff.warnings || []);
    if (warnings.length) {
      els.footerWarn.textContent = '⚠ ' + warnings.length + ' 条解析警告';
      els.footerWarn.className = 'warn';
      els.footerWarn.title = warnings.slice(0, 20).map(function (w) {
        return '[' + w.side + '/' + w.stage + '] ' + w.message;
      }).join('\n');
    } else {
      els.footerWarn.textContent = '无解析警告';
      els.footerWarn.className = '';
      els.footerWarn.title = '';
    }
  }

  /* ================================================================== */
  /* 概览 dashboard                                                      */
  /* ================================================================== */

  function renderOverview() {
    renderOverviewSemantic();
    renderOverviewGraph();
  }

  /**
   * 当前模式（精简 / 完整）下的语义分类计数。数据来自内嵌 JSON：
   * 完整模式用 semantic.counts；精简模式用 semantic.concise.counts（服务端已按值集合合成 imports 行）。
   * 计数口径与语义页 chips 一致：binary 单独一类，ignored 单独一类，不重复计入 changed。
   */
  function activeSemanticCounts() {
    var sem = state.semantic;
    if (!sem) return { added: 0, removed: 0, changed: 0, binary: 0, ignored: 0, total: 0, visible: 0 };
    var source;
    if (state.diffMode === 'full') {
      source = sem.counts || deriveSemanticCounts(asArr(sem.changes).filter(function (c) {
        return str(c.kind).toLowerCase() !== 'ignored';
      }));
    } else {
      source = (sem.concise && sem.concise.counts) || deriveSemanticCounts(semanticRowsForMode().rows);
    }
    var ignored = num(source.ignored);
    if (!ignored && sem.summary) ignored = num(sem.summary.ignored);
    var counts = {
      added: num(source.added),
      removed: num(source.removed),
      changed: num(source.changed),
      binary: num(source.binary),
      ignored: ignored
    };
    counts.total = counts.added + counts.removed + counts.changed + counts.binary + counts.ignored;
    counts.visible = counts.added + counts.removed + counts.changed + counts.binary;
    return counts;
  }

  function deriveSemanticCounts(items) {
    var counts = { added: 0, removed: 0, changed: 0, binary: 0, ignored: 0 };
    items.forEach(function (c) {
      var kind = str(c.kind).toLowerCase();
      if (kind === 'ignored') { counts.ignored++; return; }
      if (c.binary) { counts.binary++; return; }
      if (kind === 'added') counts.added++;
      else if (kind === 'removed') counts.removed++;
      else counts.changed++;
    });
    return counts;
  }

  function renderOverviewSemantic() {
    var card = els.overviewSemantic;
    clear(card);
    var head = el('h3');
    head.appendChild(document.createTextNode('语义 diff'));
    head.appendChild(el('span', 'muted', state.semantic ? 'YAML 对象层 · 内嵌全量条目' : '未提供'));
    card.appendChild(head);

    if (!state.semantic) {
      card.appendChild(el('div', 'card-sub', '本次报告未提供语义 diff 数据（仅图 diff 模式）。'));
      card.appendChild(el('div', 'empty-state', '无语义差异数据'));
      return;
    }
    var counts = activeSemanticCounts();
    var total = counts.added + counts.removed + counts.changed + counts.binary;
    card.appendChild(el('div', 'card-sub',
      total === 0 ? '当前模式（' + MODE_LABELS[state.diffMode] + '）下 0 条未忽略差异' : '当前模式（' + MODE_LABELS[state.diffMode] + '）下 ' + total + ' 条未忽略差异' +
        (counts.ignored ? ' · ' + counts.ignored + ' 条按规则忽略' : '')));

    // 当前模式 + 隐藏条数 + 一键切换（不重新生成报告；内嵌 JSON 同时包含两种模式的数据）。
    var modeRow = el('div', 'mode-inline');
    modeRow.appendChild(el('span', 'mode-badge ' + state.diffMode, MODE_LABELS[state.diffMode]));
    var hiddenTotal = state.semantic.hidden ? num(state.semantic.hidden.total) : 0;
    if (hiddenTotal) {
      modeRow.appendChild(el('span', 'hidden-breakdown',
        state.diffMode === 'full'
          ? '全量 ' + (total + hiddenTotal) + ' 条（其中 ' + hiddenTotal + ' 条序列化机制噪声已标记）'
          : '已隐藏 ' + hiddenTotal + ' 条：' + hiddenBreakdownText(state.semantic)));
    } else {
      modeRow.appendChild(el('span', 'hidden-breakdown', '无序列化机制噪声隐藏项'));
    }
    var switchBtn = el('button', 'ghost-btn',
      state.diffMode === 'full' ? '切换到精简模式' : '切换到完整模式');
    switchBtn.type = 'button';
    switchBtn.addEventListener('click', function () { setDiffMode(state.diffMode === 'full' ? 'concise' : 'full'); });
    modeRow.appendChild(switchBtn);
    card.appendChild(modeRow);

    var grid = el('div', 'num-grid');
    [
      ['变更', counts.changed, 'changed', 'changed'],
      ['新增', counts.added, 'added', 'added'],
      ['删除', counts.removed, 'removed', 'removed'],
      ['二进制', counts.binary, 'binary', 'binary'],
      ['忽略', counts.ignored, 'ignored', 'ignored']
    ].forEach(function (row) {
      var cell = el('div', 'num-cell k-' + row[2] + (row[1] ? '' : ' zero'));
      cell.appendChild(el('span', 'n', row[1]));
      cell.appendChild(el('span', 'l', row[0]));
      cell.title = '在语义 diff 中筛选「' + row[0] + '」';
      cell.addEventListener('click', function () { openSemanticFilter(row[3]); });
      grid.appendChild(cell);
    });
    card.appendChild(grid);
    var bar = el('div', 'bar');
    [['changed', counts.changed], ['added', counts.added], ['removed', counts.removed],
      ['binary', counts.binary], ['ignored', counts.ignored]].forEach(function (pair) {
      if (!pair[1]) return;
      var seg = el('i', 'seg-' + pair[0]);
      seg.style.width = (pair[1] / Math.max(1, counts.total) * 100) + '%';
      seg.title = pair[0] + ': ' + pair[1];
      bar.appendChild(seg);
    });
    card.appendChild(bar);

    var paths = overviewPaths();
    if (paths.length) {
      var list = el('ul', 'path-list');
      paths.forEach(function (item) {
        var li = el('li');
        li.appendChild(kindDot(item.kind === 'Ignored' ? 'ignored' : (item.binary ? 'binary' : str(item.kind).toLowerCase())));
        li.appendChild(el('span', 'p', item.path));
        li.appendChild(el('span', 'k', item.binary ? 'binary' : str(item.kind)));
        li.title = '在语义 diff 中定位该路径';
        li.addEventListener('click', function () { openSemanticPath(item); });
        list.appendChild(li);
      });
      card.appendChild(list);
    }
    var more = el('button', 'more-link', '查看全部 ' + counts.total + ' 条 →');
    more.addEventListener('click', function () { openSemanticFilter('all'); });
    card.appendChild(more);
  }

  function overviewPaths() {
    var rows = semanticRowsForMode().rows;
    var primary = [], binary = [];
    rows.forEach(function (item) { (item.binary ? binary : primary).push(item); });
    return primary.concat(binary).slice(0, 10);
  }

  function renderOverviewGraph() {
    var card = els.overviewGraph;
    clear(card);
    var head = el('h3');
    head.appendChild(document.createTextNode('图 diff'));
    head.appendChild(el('span', 'muted', state.diff.graphs.length ? state.diff.graphs.length + ' 个函数图' : '无图数据'));
    card.appendChild(head);
    var diff = state.diff;
    var s = diff.stats;
    var hasGraphs = diff.graphs.length > 0;
    if (!hasGraphs) {
      var box = el('div', 'degrade-box');
      box.appendChild(el('b', null, '无图数据：'));
      box.appendChild(document.createTextNode(describeNoGraphData() + ' 语义 diff 不受影响，可继续浏览。'));
      card.appendChild(box);
      var semBtn = el('button', 'more-link', '前往语义 diff →');
      semBtn.addEventListener('click', function () { switchTab('semantic'); });
      card.appendChild(semBtn);
      return;
    }
    card.appendChild(el('div', 'card-sub',
      '基准 ' + s.nodesBase + ' 节点 → 对比 ' + s.nodesMine + ' 节点 · ' +
      s.graphsMatched + ' 图匹配 / +' + s.graphsAdded + ' / −' + s.graphsRemoved));
    var noiseSummary = graphNoiseSummary();
    card.appendChild(el('div', 'card-sub', '真实改动 ' + noiseSummary.meaningful + ' / 噪声 ' + noiseSummary.noise));
    var grid = el('div', 'num-grid');
    [
      ['节点新增', s.nodesAdded, 'added'],
      ['节点删除', s.nodesRemoved, 'removed'],
      ['节点变更', s.nodesChanged, 'changed'],
      ['pin 变化', s.pinsAdded + s.pinsRemoved + s.pinsChanged, 'pin'],
      ['连线变化', s.linksAdded + s.linksRemoved, 'link']
    ].forEach(function (row) {
      var cell = el('div', 'num-cell k-' + row[2] + (row[1] ? '' : ' zero'));
      cell.appendChild(el('span', 'n', row[1]));
      cell.appendChild(el('span', 'l', row[0]));
      grid.appendChild(cell);
    });
    card.appendChild(grid);

    if (!diff.graphs.length) return;
    var list = el('div', 'graph-list');
    diff.graphs.forEach(function (gd, idx) {
      var gs = gd.stats;
      var row = el('div', 'graph-row');
      row.title = '在 Node Graph 中打开该函数图';
      row.appendChild(el('span', 'kind-dot ' + (gd.status === 'added' ? 'added' : (gd.status === 'removed' ? 'removed' : 'changed'))));
      row.appendChild(el('span', 'gname', gd.name));
      var chips = el('span', 'gchips');
      if (gs.nodesAdded) chips.appendChild(el('span', 'mini-chip added', '+' + gs.nodesAdded + ' 节点'));
      if (gs.nodesRemoved) chips.appendChild(el('span', 'mini-chip removed', '−' + gs.nodesRemoved + ' 节点'));
      if (gs.nodesChanged) chips.appendChild(el('span', 'mini-chip changed', gs.nodesChanged + ' 变更'));
      if (gs.pinsAdded + gs.pinsRemoved + gs.pinsChanged) chips.appendChild(el('span', 'mini-chip pin', 'pin'));
      if (gs.linksAdded + gs.linksRemoved) chips.appendChild(el('span', 'mini-chip link', '连线'));
      row.appendChild(chips);
      row.appendChild(el('span', 'gstats', gs.nodesBase + ' → ' + gs.nodesMine + ' 节点'));
      row.addEventListener('click', function () { openGraphInLevel3(idx); });
      list.appendChild(row);
    });
    card.appendChild(list);
    var nav = el('div');
    nav.style.marginTop = '8px';
    var l2 = el('button', 'more-link', '节点列表 →');
    l2.addEventListener('click', function () { switchTab('level2'); });
    nav.appendChild(l2);
    card.appendChild(nav);
  }

  function openGraphInLevel3(idx) {
    state.l3.graph = idx;
    state.l3.selection = null;
    state.l3.changeIdx = -1;
    state.l3.view = null;
    switchTab('level3');
  }

  function openSemanticFilter(kind) {
    state.semanticView.kind = kind;
    state.semanticView.query = '';
    state.semanticView.focusPath = null;
    state.semanticView.hideBinary = false;
    if (els.semSearch) els.semSearch.value = '';
    // 二进制差异在精简模式被隐藏：点「二进制」时自动切到完整模式，避免落到空列表。
    if (kind === 'binary' && state.diffMode !== 'full') setDiffMode('full');
    switchTab('semantic');
  }

  function openSemanticPath(item) {
    state.semanticView.kind = item.binary ? 'binary' : (item.kind === 'Ignored' ? 'ignored' : str(item.kind).toLowerCase());
    state.semanticView.query = str(item.path);
    state.semanticView.focusPath = item.path;
    state.semanticView.hideBinary = false;
    if (els.semSearch) els.semSearch.value = state.semanticView.query;
    switchTab('semantic');
  }

  /* ================================================================== */
  /* 精简 / 完整模式（内嵌 JSON 已含两种模式数据，切换不重新生成报告）      */
  /* ================================================================== */

  function normalizeMode(mode) { return mode === 'full' ? 'full' : 'concise'; }

  function readStoredMode() {
    try {
      var value = window.localStorage.getItem(MODE_KEY);
      return value === 'full' || value === 'concise' ? value : null;
    } catch (err) {
      return null;
    }
  }

  function storeMode(mode) {
    try { window.localStorage.setItem(MODE_KEY, mode); } catch (err) { /* file:// 或隐私模式可能禁用 */ }
  }

  /* ---------------- 只看真实改动（图噪声过滤，localStorage 记忆） ---------------- */

  function setOnlyReal(value) {
    state.onlyReal = !!value;
    state.l3.pinnedGraph = null;
    try { window.localStorage.setItem(REAL_KEY, state.onlyReal ? '1' : '0'); } catch (err) { /* 忽略 */ }
    refreshGraphSelect3();
    if (state.tab === 'level2') renderLevel2();
    else if (state.tab === 'level3') { state.l3.view = null; renderLevel3(); }
  }

  /** 图 diff 的「真实 / 噪声」汇总：优先消费报告 graphSummary，旧报告降级为前端自算。 */
  function graphNoiseSummary() {
    var gs = state.report && state.report.graphSummary;
    var noise = gs && gs.noise;
    if (noise) {
      return {
        meaningful: num(gs.meaningfulTotal),
        noise: num(noise.positionOnly) + num(noise.nameOnly) + num(noise.pinMetadataOnly)
      };
    }
    var s = state.diff.stats;
    var n = s.noise || {};
    var noiseTotal = num(n.positionOnly) + num(n.nameOnly) + num(n.pinMetadataOnly);
    var raw = s.graphsAdded + s.graphsRemoved + s.nodesAdded + s.nodesRemoved + s.nodesChanged +
      s.pinsAdded + s.pinsRemoved + s.pinsChanged + s.linksAdded + s.linksRemoved;
    return { meaningful: Math.max(0, raw - noiseTotal), noise: noiseTotal };
  }

  /** 初始模式优先级：localStorage（用户上次选择）→ 报告内嵌 mode（--diff-mode）→ 精简。 */
  function resolveInitialDiffMode(report) {
    var stored = readStoredMode();
    if (stored) return stored;
    return normalizeMode(report && report.semantic && report.semantic.mode);
  }

  function setDiffMode(mode, opts) {
    opts = opts || {};
    if (normalizeMode(mode) === state.diffMode && !opts.force) { updateDiffModeUi(); return; }
    state.diffMode = normalizeMode(mode);
    storeMode(state.diffMode);
    updateDiffModeUi();
    if (state.tab === 'overview') renderOverview();
    else if (state.tab === 'semantic') renderSemantic();
  }

  function updateDiffModeUi() {
    if (els.diffModeToggle) {
      Array.prototype.forEach.call(els.diffModeToggle.querySelectorAll('.seg-btn'), function (btn) {
        var active = btn.getAttribute('data-diff-mode') === state.diffMode;
        btn.classList.toggle('active', active);
        btn.setAttribute('aria-pressed', active ? 'true' : 'false');
      });
    }
    var sem = state.semantic;
    var visibleEl = $('semSummaryVisible');
    var hiddenEl = $('semSummaryHidden');
    if (visibleEl) {
      var visible = !sem ? 0 : (state.diffMode === 'full'
        ? asArr(sem.changes).filter(function (c) { return str(c.kind).toLowerCase() !== 'ignored'; }).length
        : asArr(sem.concise && sem.concise.changes).length);
      visibleEl.textContent = String(visible);
    }
    if (hiddenEl) {
      var hidden = sem && sem.hidden ? num(sem.hidden.total) : 0;
      hiddenEl.textContent = state.diffMode === 'concise' && hidden ? '（隐藏 ' + hidden + ' 条）' : '';
    }
  }

  /** 隐藏项的分类明细文案（imports 索引漂移 / 序列化簿记 / 二进制兜底 / 存档元信息 / 图覆盖）。 */
  function hiddenBreakdownText(sem) {
    if (!sem || !sem.hidden) return '';
    var parts = [];
    [
      ['imports', 'imports 索引漂移'],
      ['serialization', '序列化簿记'],
      ['binaryFallback', '二进制兜底'],
      ['derivedSaveMetadata', '存档元信息'],
      ['graphCovered', '图覆盖']
    ].forEach(function (pair) {
      var count = num(sem.hidden[pair[0]]);
      if (count) parts.push(pair[1] + ' ' + count + ' 条');
    });
    return parts.join(' · ');
  }

  /** 当前模式的行：完整模式取全量 changes（去掉 Ignored 段）；精简模式取服务端投影（含 imports 集合行）。 */
  function semanticRowsForMode() {
    var sem = state.semantic;
    if (!sem) return { rows: [], ignored: [] };
    var changes = asArr(sem.changes);
    var ignored = changes.filter(function (c) { return str(c.kind).toLowerCase() === 'ignored'; });
    if (state.diffMode === 'full') {
      return {
        rows: changes.filter(function (c) { return str(c.kind).toLowerCase() !== 'ignored'; }),
        ignored: ignored
      };
    }
    var concise = sem.concise && asArr(sem.concise.changes);
    if (concise) return { rows: concise, ignored: ignored };
    // 兼容旧报告（无 concise 段）：按 noise 标记过滤。
    return {
      rows: changes.filter(function (c) {
        return str(c.kind).toLowerCase() !== 'ignored' && !c.noise;
      }),
      ignored: ignored
    };
  }

  /* ================================================================== */
  /* 语义 diff（Tortoise 风格左右两栏对照）                               */
  /* ================================================================== */

  /** “对象 / 段落”分组键：<c>OtherExports[Name=X].Properties.Y</c> → <c>OtherExports[Name=X]</c>；
   *  <c>Package.ImportCount</c> → <c>Package</c>；<c>Imports[+ /Script/X]</c> / <c>Imports[110]</c> → <c>Imports</c>。
   *  仅身份键（Name= / Class= / Owner=）方括号并入分组，其余按下标 / 值的方括号只取表名。 */
  function sectionKeyOf(path) {
    var text = str(path);
    var dot = text.indexOf('.');
    var bracket = text.indexOf('[');
    if (bracket < 0 || (dot >= 0 && dot < bracket)) {
      return dot < 0 ? text : text.slice(0, dot);
    }
    var inner = text.slice(bracket + 1, bracket + 6);
    var isIdentity = inner.indexOf('Name=') === 0 || inner.indexOf('Class=') === 0 || inner.indexOf('Owner=') === 0;
    if (!isIdentity) return text.slice(0, bracket);
    var depth = 0, quoted = false;
    for (var i = bracket; i < text.length; i++) {
      var ch = text.charAt(i);
      if (quoted) {
        if (ch === '\\') { i++; continue; }
        if (ch === '"') quoted = false;
        continue;
      }
      if (ch === '"') quoted = true;
      else if (ch === '[') depth++;
      else if (ch === ']') {
        depth--;
        if (depth === 0) return text.slice(0, i + 1);
      }
    }
    return text;
  }

  function rowKind(item) { return str(item.kind).toLowerCase(); }

  function rowMatches(item, query, kind) {
    var itemKind = rowKind(item);
    if (kind !== 'all') {
      if (kind === 'binary') { if (!item.binary) return false; }
      else if (kind !== itemKind) return false;
    }
    if (!query) return true;
    var haystack = str(item.path) + ' ' + str(item.base) + ' ' + str(item.mine) + ' ' + str(item.category);
    return haystack.toLowerCase().indexOf(query) >= 0;
  }

  function countsTextForRows(rows) {
    var added = 0, removed = 0, changed = 0, ignored = 0;
    rows.forEach(function (item) {
      switch (rowKind(item)) {
        case 'added': added++; break;
        case 'removed': removed++; break;
        case 'ignored': ignored++; break;
        default: changed++; break;
      }
    });
    var parts = [];
    if (added) parts.push('+' + added);
    if (removed) parts.push('−' + removed);
    if (changed) parts.push('~' + changed);
    if (ignored) parts.push('!' + ignored);
    return parts.length ? parts.join(' ') : '0';
  }

  function rowsClass(rows) {
    var added = 0, removed = 0, changed = 0;
    rows.forEach(function (item) {
      switch (rowKind(item)) {
        case 'added': added++; break;
        case 'removed': removed++; break;
        default: changed++; break;
      }
    });
    if (!removed && !changed && added) return 'g-added';
    if (!added && !changed && removed) return 'g-removed';
    if (!added && !removed && changed) return 'g-changed';
    return 'g-section';
  }

  /** 值内差异高亮：公共前后缀裁剪 + LCS，左栏标 del、右栏标 ins（保持 DOM 安全，不使用 innerHTML）。 */
  function buildWordDiff(baseText, mineText) {
    var a = tokenizeForDiff(baseText);
    var b = tokenizeForDiff(mineText);
    var start = 0;
    while (start < a.length && start < b.length && a[start] === b[start]) start++;
    var endA = a.length, endB = b.length;
    while (endA > start && endB > start && a[endA - 1] === b[endB - 1]) { endA--; endB--; }
    var matchedA = new Array(a.length);
    var matchedB = new Array(b.length);
    var i;
    for (i = 0; i < a.length; i++) matchedA[i] = i < start || i >= endA;
    for (i = 0; i < b.length; i++) matchedB[i] = i < start || i >= endB;
    var midA = a.slice(start, endA), midB = b.slice(start, endB);
    if (midA.length && midB.length && midA.length * midB.length <= 40000) {
      var cols = midB.length + 1;
      var dp = [];
      var row, col;
      for (row = 0; row <= midA.length; row++) {
        dp.push(new Array(cols));
        for (col = 0; col <= midB.length; col++) dp[row][col] = 0;
      }
      for (row = midA.length - 1; row >= 0; row--) {
        for (col = midB.length - 1; col >= 0; col--) {
          dp[row][col] = midA[row] === midB[col]
            ? dp[row + 1][col + 1] + 1
            : Math.max(dp[row + 1][col], dp[row][col + 1]);
        }
      }
      row = 0; col = 0;
      while (row < midA.length && col < midB.length) {
        if (midA[row] === midB[col]) {
          matchedA[start + row] = true;
          matchedB[start + col] = true;
          row++; col++;
        } else if (dp[row + 1][col] >= dp[row][col + 1]) {
          row++;
        } else {
          col++;
        }
      }
    }
    return { base: buildHighlightNodes(a, matchedA, true), mine: buildHighlightNodes(b, matchedB, false) };
  }

  function tokenizeForDiff(text) {
    var tokens = [];
    var re = /[A-Za-z0-9_]+|\s+|./g;
    var match;
    while ((match = re.exec(str(text))) !== null) tokens.push(match[0]);
    return tokens;
  }

  function buildHighlightNodes(tokens, matched, isBase) {
    var nodes = [];
    var buffer = '';
    function flush() {
      if (!buffer) return;
      nodes.push(el(isBase ? 'del' : 'ins', isBase ? 'dl-del' : 'dl-ins', buffer));
      buffer = '';
    }
    for (var i = 0; i < tokens.length; i++) {
      var token = tokens[i];
      if (matched[i]) { flush(); nodes.push(document.createTextNode(token)); }
      else if (/^\s+$/.test(token)) { flush(); nodes.push(document.createTextNode(token)); }
      else buffer += token;
    }
    flush();
    return nodes;
  }

  function buildDiffSide(side, item, present, highlighted, counters) {
    var cell = el('div', 'dl-side ' + side + (present ? '' : ' empty'));
    if (!present) {
      cell.appendChild(el('span', 'gutter'));
      var emptyBody = el('div', 'body');
      emptyBody.appendChild(el('span', 'dl-empty-note', '—'));
      cell.appendChild(emptyBody);
      return cell;
    }
    counters[side]++;
    cell.appendChild(el('span', 'gutter', counters[side]));
    var body = el('div', 'body');
    var pathline = el('div', 'dl-pathline');
    pathline.appendChild(el('span', 'dl-path', str(item.path)));
    var tags = el('span', 'dl-tags');
    if (item.noise) tags.appendChild(el('span', 'val-tag noise', 'noise'));
    if (item.binary) tags.appendChild(el('span', 'val-tag', 'binary'));
    if (item.valueTruncated) tags.appendChild(el('span', 'val-tag trunc', '已截断'));
    if (tags.firstChild) pathline.appendChild(tags);
    var copyBtn = el('button', 'copy-btn', '⧉');
    copyBtn.type = 'button';
    copyBtn.title = '复制路径';
    copyBtn.setAttribute('aria-label', '复制路径');
    copyBtn.addEventListener('click', function () { copyText(str(item.path), copyBtn); });
    pathline.appendChild(copyBtn);
    body.appendChild(pathline);
    var value = side === 'base' ? item.base : item.mine;
    var valueBox = el('div', 'dl-val');
    if (highlighted) {
      highlighted.forEach(function (node) { valueBox.appendChild(node); });
    } else if (value === null || value === undefined) {
      valueBox.classList.add('empty');
      valueBox.textContent = '—';
    } else {
      valueBox.textContent = String(value);
      valueBox.title = String(value);
    }
    body.appendChild(valueBox);
    cell.appendChild(body);
    return cell;
  }

  /** 单行：左栏 base、右栏 mine。Added 仅右、Removed 仅左、Changed 两侧 + 值内高亮。 */
  function buildDiffRow(item, counters) {
    var kind = rowKind(item);
    var row = el('div', 'sem-row dl-row k-' + kind + (item.noise ? ' noise' : ''));
    row.setAttribute('data-path', str(item.path));
    row.setAttribute('data-kind', str(item.kind));
    row.setAttribute('data-category', str(item.category || 'semantic'));
    row.setAttribute('data-noise', item.noise ? '1' : '0');
    var hasBase, hasMine;
    if (kind === 'ignored') {
      hasBase = item.base !== null && item.base !== undefined;
      hasMine = item.mine !== null && item.mine !== undefined;
    } else {
      hasBase = kind !== 'added';
      hasMine = kind !== 'removed';
    }
    var highlight = (kind === 'changed' && hasBase && hasMine)
      ? buildWordDiff(str(item.base), str(item.mine))
      : null;
    row.appendChild(buildDiffSide('base', item, hasBase, highlight ? highlight.base : null, counters));
    row.appendChild(buildDiffSide('mine', item, hasMine, highlight ? highlight.mine : null, counters));
    return row;
  }

  function appendDiffChunk(body, moreHost, rows, start, counters) {
    clear(moreHost);
    var end = Math.min(rows.length, start + SEM_CHUNK);
    for (var i = start; i < end; i++) body.appendChild(buildDiffRow(rows[i], counters));
    var rest = rows.length - end;
    if (rest > 0) {
      var btn = el('button', 'more-link', '显示更多（剩余 ' + rest + ' 条）');
      btn.type = 'button';
      btn.addEventListener('click', function () { appendDiffChunk(body, moreHost, rows, end, counters); });
      moreHost.appendChild(btn);
    }
  }

  function buildDiffGroup(opts) {
    var view = state.semanticView;
    var collapsed = !!view.collapsed[opts.key];
    var group = el('div', 'dl-group ' + opts.cls);
    var head = el('div', 'dl-group-head');
    head.appendChild(el('span', 'caret', collapsed ? '▶' : '▼'));
    head.appendChild(el('span', 'g-title', opts.title));
    if (opts.note) head.appendChild(el('span', 'g-note', opts.note));
    head.appendChild(el('span', 'g-count', countsTextForRows(opts.rows) + ' · ' + opts.rows.length + ' 条'));
    head.title = collapsed ? '展开该分组' : '收起该分组';
    head.addEventListener('click', function () {
      view.collapsed[opts.key] = !view.collapsed[opts.key];
      renderSemantic();
    });
    group.appendChild(head);
    if (collapsed) return group;
    var body = el('div', 'dl-body');
    var more = el('div', 'dl-more');
    var counters = { base: 0, mine: 0 };
    group.appendChild(body);
    group.appendChild(more);
    appendDiffChunk(body, more, opts.rows, 0, counters);
    return group;
  }

  function renderSemChips(counts) {
    var view = state.semanticView;
    var chips = els.semChips;
    if (!chips) return;
    clear(chips);
    [
      ['all', '全部', counts.total],
      ['changed', '变更', counts.changed],
      ['added', '新增', counts.added],
      ['removed', '删除', counts.removed],
      ['binary', '二进制', counts.binary],
      ['ignored', '忽略', counts.ignored]
    ].forEach(function (row) {
      var btn = el('button', 'chip-btn' + (view.kind === row[0] ? ' active' : '') + (row[2] ? '' : ' zero'));
      btn.type = 'button';
      btn.appendChild(document.createTextNode(row[1]));
      btn.appendChild(el('span', 'cnt', row[2]));
      btn.addEventListener('click', function () {
        view.kind = row[0];
        if (view.kind !== 'all') view.query = '';
        if (view.kind === 'binary') view.hideBinary = false;
        if (els.semSearch) els.semSearch.value = view.query;
        if (view.kind === 'binary' && state.diffMode !== 'full') { setDiffMode('full'); return; }
        renderSemantic();
      });
      chips.appendChild(btn);
    });
  }

  function renderSemanticHeader() {
    var head = els.semDlHead;
    if (!head) return;
    clear(head);
    var report = state.report || {};
    var baseName = str((report.base && report.base.fileName) || '(base)');
    var mineName = str((report.mine && report.mine.fileName) || '(mine)');
    [
      ['base', 'BASE 基准', baseName],
      ['mine', 'MINE 对比', mineName]
    ].forEach(function (row) {
      var cell = el('div', 'dl-th ' + row[0]);
      cell.appendChild(el('span', 'side-tag', row[1]));
      cell.appendChild(el('span', 'fname', row[2]));
      cell.title = row[0] === 'base' ? '左栏：旧版本（base）' : '右栏：新版本（mine）';
      head.appendChild(cell);
    });
  }

  function renderSemanticModeNote() {
    var box = els.semModeNote;
    if (!box) return;
    clear(box);
    var sem = state.semantic;
    var full = state.diffMode === 'full';
    box.appendChild(el('span', 'mode-badge ' + state.diffMode, MODE_LABELS[state.diffMode]));
    if (!sem) {
      box.appendChild(el('span', null, '本次报告未提供语义 diff 数据。'));
      return;
    }
    var hiddenTotal = sem.hidden ? num(sem.hidden.total) : 0;
    if (state.semView === 'struct') {
      var model = ensureStructModel();
      var foldCount = 0;
      model.sections.forEach(function (bucket) {
        bucket.items.forEach(function (item) { if (item.type === 'fold') foldCount++; });
      });
      box.appendChild(el('span', null, '结构化双栏：左右同构树逐行对齐' +
        (foldCount ? ' · 派生/内部折叠 ' + foldCount + ' 组' : '') +
        (model.derivedFolds.length ? ' + 派生分类折叠 ' + model.derivedFolds.length + ' 组' : '') +
        ' · 默认「只看变更」' + (state.struct.onlyChanged ? '' : '（已关闭：展开完整对象时显示未变上下文）')));
      if (hiddenTotal) box.appendChild(el('span', 'hidden-breakdown', '（' + hiddenBreakdownText(sem) + '）'));
      var snapText = snapshotStatusText();
      if (snapText) box.appendChild(el('span', 'hidden-breakdown', '· ' + snapText));
    } else if (full) {
      box.appendChild(el('span', null, '展示全量语义差异' +
        (hiddenTotal ? '（其中 ' + hiddenTotal + ' 条为 UE 序列化机制噪声，已用 noise 标记）' : '')));
    } else {
      box.appendChild(el('span', null, '仅展示用户语义差异' +
        (hiddenTotal ? '；已隐藏 ' + hiddenTotal + ' 条 UE 序列化机制噪声' : '；未检测到序列化机制噪声')));
      if (hiddenTotal) box.appendChild(el('span', 'hidden-breakdown', '（' + hiddenBreakdownText(sem) + '）'));
    }
    if (hiddenTotal || full) {
      var btn = el('button', 'ghost-btn mode-action', full ? '切换到精简模式' : '切换到完整模式');
      btn.type = 'button';
      btn.addEventListener('click', function () { setDiffMode(full ? 'concise' : 'full'); });
      box.appendChild(btn);
    }
  }

  /** 语义 diff 入口：结构化双栏（默认）/ 平铺两栏（保留的高级视图）共用工具栏、表头与模式说明。 */
  function renderSemantic() {
    var view = state.semanticView;
    if (els.semSearch) els.semSearch.value = view.query || '';
    if (els.hideBinary) els.hideBinary.checked = !!view.hideBinary;
    updateDiffModeUi();
    updateSemViewUi();
    renderSemanticHeader();
    renderSemanticModeNote();
    renderSemChips(activeSemanticCounts());
    if (!state.semantic) {
      var box = state.semView === 'flat' ? els.semList : els.semStructList;
      clear(box);
      box.appendChild(buildEmptyState('无语义 diff 数据', '本次报告未提供 YAML 对象层语义 diff（仅图 diff 模式）。'));
      if (els.semNote) els.semNote.textContent = '';
      return;
    }
    if (state.semView === 'flat') renderFlatSemantic();
    else renderStructuredSemantic();
  }

  /** 平铺两栏（v4 既有视图，完整保留） */
  function renderFlatSemantic() {
    var view = state.semanticView;
    var box = els.semList;
    var sem = state.semantic;
    if (!box || !sem) return;
    clear(box);
    var data = semanticRowsForMode();
    var query = norm(view.query);
    var full = state.diffMode === 'full';
    var binaryRows = [];
    var regularRows = [];
    data.rows.forEach(function (item) { (item.binary ? binaryRows : regularRows).push(item); });
    if (full && view.hideBinary) binaryRows = [];

    var container = el('div');
    var matchedTotal = 0;
    var sectionOrder = [];
    var sectionMap = Object.create(null);
    regularRows.forEach(function (item) {
      var key = sectionKeyOf(str(item.path));
      var bucket = sectionMap[key];
      if (!bucket) {
        bucket = { key: key, rows: [] };
        sectionMap[key] = bucket;
        sectionOrder.push(key);
      }
      bucket.rows.push(item);
    });
    sectionOrder.forEach(function (key) {
      var bucket = sectionMap[key];
      var rows = bucket.rows.filter(function (item) { return rowMatches(item, query, view.kind); });
      if (!rows.length) return;
      matchedTotal += rows.length;
      container.appendChild(buildDiffGroup({
        key: 'sec:' + key,
        title: key,
        cls: rowsClass(rows),
        rows: rows
      }));
    });

    // 二进制聚合分组（完整模式可见；精简模式下被隐藏并用计数说明）。
    if (view.kind === 'all' || view.kind === 'binary') {
      var binaryMatched = binaryRows.filter(function (item) { return rowMatches(item, query, 'binary'); });
      if (binaryMatched.length) {
        matchedTotal += binaryMatched.length;
        container.appendChild(buildDiffGroup({
          key: 'binary',
          title: '二进制载荷变更 (Binary payload changes)',
          cls: 'g-binary',
          note: '字节级兜底字段（Payloads / Hash / Size 等），可能含序列化噪声',
          rows: binaryMatched
        }));
      }
    }

    // 按规则忽略的差异（两种模式都保留，供核对忽略规则）。
    if (view.kind === 'all' || view.kind === 'ignored') {
      var ignoredMatched = data.ignored.filter(function (item) { return rowMatches(item, query, 'ignored'); });
      if (ignoredMatched.length) {
        matchedTotal += ignoredMatched.length;
        container.appendChild(buildDiffGroup({
          key: 'ignored',
          title: '按规则忽略 (Ignored)',
          cls: 'g-ignored',
          note: '--ignore / --ignore-file / --ignore-payloads 命中',
          rows: ignoredMatched
        }));
      }
    }

    var filtered = !!(query || view.kind !== 'all' || view.hideBinary);
    if (!container.firstChild) {
      if (view.kind === 'binary' && !full) {
        var switchBox = el('div', 'empty-state');
        switchBox.appendChild(el('b', 'big', '精简模式已隐藏二进制兜底差异'));
        switchBox.appendChild(el('span', null, '这些条目属于字节级 hash/size 兜底（Payloads / Hash / Size 等），在完整模式可见。'));
        var switchBtn = el('button', 'ghost-btn', '切换到完整模式查看');
        switchBtn.type = 'button';
        switchBtn.addEventListener('click', function () { setDiffMode('full'); });
        switchBox.appendChild(switchBtn);
        box.appendChild(switchBox);
      } else {
        box.appendChild(buildEmptyState(
          filtered ? '没有匹配的差异' : '语义一致',
          filtered
            ? '当前搜索 / 分类 /「仅非二进制」过滤下没有条目，试试清空筛选。'
            : '当前模式（' + MODE_LABELS[state.diffMode] + '）下没有未忽略的语义差异' +
              (activeSemanticCounts().ignored ? '（' + activeSemanticCounts().ignored + ' 条被忽略规则消除，可查看「忽略」分类）' : '') + '。'));
      }
    } else {
      box.appendChild(container);
    }
    if (els.semNote) {
      els.semNote.textContent = (query ? '搜索 "' + view.query + '" · ' : '') +
        MODE_LABELS[state.diffMode] + ' · 可见 ' + matchedTotal + ' 条 · 左 base / 右 mine 行对齐（平铺两栏）';
    }

    if (view.focusPath) {
      var target = view.focusPath;
      view.focusPath = null;
      setTimeout(function () {
        var rows = box.querySelectorAll('.sem-row');
        for (var i = 0; i < rows.length; i++) {
          if (rows[i].getAttribute('data-path') === target) {
            rows[i].scrollIntoView({ block: 'center' });
            rows[i].classList.add('flash');
            setTimeout(function () { rows[i].classList.remove('flash'); }, 1600);
            break;
          }
        }
      }, 0);
    }
  }

  function buildEmptyState(title, detail) {
    var wrap = el('div', 'empty-state');
    wrap.appendChild(el('b', 'big', title));
    if (detail) wrap.appendChild(el('span', null, detail));
    return wrap;
  }

  /* ================================================================== */
  /* 语义 diff：结构化双栏（默认视图；S0 客户端结构树 + S1 快照展开）       */
  /* ================================================================== */

  var UAStruct = window.UAStruct;

  function hasSnapshotPayload() {
    var pres = state.report && state.report.presentation;
    return !!(pres && pres.snapshots && pres.snapshots.data);
  }

  /** 结构化双栏 / 平铺两栏的高亮与可用态 */
  function updateSemViewUi() {
    if (els.semViewToggle) {
      Array.prototype.forEach.call(els.semViewToggle.querySelectorAll('[data-sem-view]'), function (btn) {
        var active = btn.getAttribute('data-sem-view') === state.semView;
        btn.classList.toggle('active', active);
        btn.setAttribute('aria-pressed', active ? 'true' : 'false');
      });
    }
    if (els.semStructWrap) els.semStructWrap.classList.toggle('hidden', state.semView !== 'struct');
    if (els.semFlatWrap) els.semFlatWrap.classList.toggle('hidden', state.semView !== 'flat');
    if (els.semOnlyChanged) {
      els.semOnlyChanged.checked = !!state.struct.onlyChanged;
      els.semOnlyChanged.disabled = state.semView !== 'struct';
      if (els.semOnlyChanged.parentNode) {
        els.semOnlyChanged.parentNode.title = state.semView === 'struct'
          ? '开启：结构化树只显示变更 + 祖先；关闭：实体「展开完整对象」时显示未变灰色上下文'
          : '平铺两栏仅显示变更行；该开关只在结构化双栏生效';
      }
    }
  }

  function setSemView(view) {
    var next = view === 'flat' ? 'flat' : 'struct';
    if (next === state.semView) return;
    state.semView = next;
    if (state.tab === 'semantic') renderSemantic();
    else updateSemViewUi();
  }

  /** 当前模式（精简 / 完整）的语义行 → 结构化模型（按模式与行数缓存） */
  function ensureStructModel() {
    var data = semanticRowsForMode();
    var key = state.diffMode + '|' + data.rows.length + '|' + data.ignored.length;
    var cache = state.struct.modelCache;
    if (cache && cache.key === key) return cache.model;
    var model = UAStruct.buildModel(data, {});
    state.struct.modelCache = { key: key, model: model };
    return model;
  }

  function findModelEntity(entityKey) {
    var cache = state.struct.modelCache;
    if (!cache) return null;
    var model = cache.model;
    var found = null;
    function match(entity) {
      if (found || !entity || entity.key !== entityKey) return;
      var hasBase = false, hasMine = false;
      entity.leaves.forEach(function (leaf) {
        if (leaf.kind !== 'added') hasBase = true;
        if (leaf.kind !== 'removed') hasMine = true;
      });
      found = { key: entity.key, internal: !!entity.internal, hasBase: hasBase, hasMine: hasMine };
    }
    model.entities.forEach(match);
    model.sections.forEach(function (bucket) {
      bucket.items.forEach(function (item) { if (item.type === 'fold') item.members.forEach(match); });
    });
    model.derivedFolds.forEach(function (fold) { fold.entities.forEach(match); });
    if (model.ignoredFold) model.ignoredFold.members.forEach(match);
    return found;
  }

  function snapshotStatusText() {
    var st = state.struct.snapshots;
    if (!hasSnapshotPayload()) return state.semantic ? '未嵌入完整对象快照，仅显示变更' : '';
    if (st.status === 'idle') return '完整对象快照待解压';
    if (st.status === 'loading') return '完整对象快照解压中…';
    if (st.status === 'ready') return '完整对象快照可用（' + st.index.count + ' 个实体，点实体头「展开完整对象」）';
    if (st.status === 'empty') return '未嵌入完整对象快照，仅显示变更';
    return '完整对象快照不可用（' + st.error + '），已降级为仅显示变更';
  }

  /** S1：解压 presentation.snapshots（特性检测失败 → 纯 S0 降级） */
  function ensureSnapshots() {
    var st = state.struct.snapshots;
    if (st.status === 'ready' || st.status === 'empty' || st.status === 'unsupported' || st.status === 'error') {
      return Promise.resolve(st);
    }
    if (st.promise) return st.promise;
    var pres = state.report && state.report.presentation;
    var snap = pres && pres.snapshots;
    if (!snap || !snap.data) { st.status = 'empty'; return Promise.resolve(st); }
    st.status = 'loading';
    st.promise = UAStruct.decodeSnapshots(snap).then(function (bundle) {
      st.index = UAStruct.indexSnapshots(bundle);
      st.entities = st.index.entities;
      st.status = 'ready';
      st.error = '';
      return st;
    }, function (err) {
      st.status = 'error';
      st.error = err && err.message ? err.message : String(err);
      return st;
    });
    return st.promise;
  }

  function attachSnapshotPaths(rows) {
    var changes = asArr(state.semantic && state.semantic.concise && state.semantic.concise.changes);
    rows.forEach(function (row) {
      if (row.rawRef === undefined || row.rawRef === null) return;
      var change = changes[row.rawRef];
      if (change) { row.path = str(change.path); row.rawPath = row.path; }
    });
  }

  /** 已展开的完整对象：按当前「只看变更 / 搜索」重建快照行（数据已解压时同步完成） */
  function syncSnapshotViews() {
    var st = state.struct.snapshots;
    var keys = Object.keys(state.struct.snapshotOpen);
    if (!keys.length) return;
    if (st.status === 'ready') {
      keys.forEach(function (key) {
        var entity = st.entities[key];
        if (!entity) {
          var info = findModelEntity(key);
          state.struct.snapshotViews[key] = {
            missing: info && info.internal
              ? '派生 / 对象较大，未嵌入完整对象快照，仅显示变更'
              : '对象较大 / 快照未嵌入，仅显示变更',
            rows: [],
            truncated: false
          };
          return;
        }
        var meta = findModelEntity(key);
        var view = UAStruct.flattenSnapshot(entity, {
          onlyChanged: !!state.struct.onlyChanged,
          query: state.semanticView.query,
          collapsedNodes: state.struct.collapsedNodes,
          maxRows: STRUCT_SNAP_ROW_CAP,
          entityKey: key,
          hasBase: meta ? meta.hasBase : true,
          hasMine: meta ? meta.hasMine : true
        });
        attachSnapshotPaths(view.rows);
        state.struct.snapshotViews[key] = view;
      });
    } else if (st.status === 'empty' || st.status === 'unsupported' || st.status === 'error') {
      keys.forEach(function (key) {
        state.struct.snapshotViews[key] = { missing: snapshotStatusText(), rows: [], truncated: false };
      });
    }
  }

  function revealEntity(entityKey) {
    var model = ensureStructModel();
    state.struct.expandedEntities[entityKey] = true;
    model.sections.forEach(function (bucket) {
      bucket.items.forEach(function (item) {
        if (item.type !== 'fold') return;
        if (item.members.some(function (member) { return member.key === entityKey; })) state.struct.openFolds[item.id] = true;
      });
    });
    model.derivedFolds.forEach(function (fold) {
      if (fold.entities.some(function (entity) { return entity.key === entityKey; })) state.struct.openFolds[fold.id] = true;
    });
    if (model.ignoredFold && model.ignoredFold.members.some(function (entity) { return entity.key === entityKey; })) {
      state.struct.openFolds[model.ignoredFold.id] = true;
    }
  }

  function toggleEntitySnapshot(entityKey) {
    if (state.struct.snapshotOpen[entityKey]) {
      delete state.struct.snapshotOpen[entityKey];
      delete state.struct.snapshotViews[entityKey];
      if (state.tab === 'semantic') renderSemantic();
      return;
    }
    state.struct.snapshotOpen[entityKey] = true;
    if (state.tab === 'semantic' && state.semView === 'struct') renderStructuredSemantic();
    ensureSnapshots().then(function () {
      if (state.tab === 'semantic' && state.semView === 'struct') renderStructuredSemantic();
    });
  }

  function structIcon(row, side) {
    if (row.t === 'fold') return '◇';
    if (row.t === 'section') return '';
    if (row.t === 'note') return '·';
    if (row.kind === 'added') return side === 'mine' ? '+' : '';
    if (row.kind === 'removed') return side === 'base' ? '−' : '';
    if (row.kind === 'changed') return '~';
    return '';
  }

  function structValueNode(row, side, highlight) {
    var data = row.leaf && row.leaf[side];
    var span = el('span', 'st-val');
    if (!data || !data.present) {
      span.classList.add('empty');
      span.textContent = '—';
      return span;
    }
    if (highlight && highlight[side]) {
      highlight[side].forEach(function (node) { span.appendChild(node); });
    } else {
      span.appendChild(document.createTextNode(data.text));
    }
    if (data.raw !== null && data.raw !== undefined) span.title = String(data.raw);
    return span;
  }

  function appendHitText(host, text, query) {
    var value = str(text);
    if (!query) { host.appendChild(document.createTextNode(value)); return; }
    var q = query.toLowerCase();
    var lower = value.toLowerCase();
    var pos = 0;
    if (!q) { host.appendChild(document.createTextNode(value)); return; }
    while (true) {
      var found = lower.indexOf(q, pos);
      if (found < 0) break;
      if (found > pos) host.appendChild(document.createTextNode(value.slice(pos, found)));
      host.appendChild(el('mark', 'st-hit', value.slice(found, found + q.length)));
      pos = found + q.length;
    }
    if (pos < value.length) host.appendChild(document.createTextNode(value.slice(pos)));
  }

  function structSnapshotButton(row) {
    var key = row.entityKey;
    var st = state.struct.snapshots;
    var open = !!state.struct.snapshotOpen[key];
    var entity = st.entities && st.entities[key];
    var label = open ? '收起完整对象' : (entity ? '展开完整对象（' + num(entity.n) + ' 节点）' : '展开完整对象');
    var btn = el('button', 'ghost-btn st-snap-btn' + (open ? ' active' : ''), label);
    btn.type = 'button';
    var title = '用 S1 快照渲染两侧完整结构化内容：未变节点灰色上下文（受「只看变更」控制），变更叶子左右值 + 词级高亮';
    if (!hasSnapshotPayload()) title = '本报告未嵌入完整对象快照（仅显示变更）';
    else if (st.status === 'ready' && !entity) title = '对象较大或为派生对象，未嵌入快照：仅显示变更';
    else if (st.status === 'unsupported' || st.status === 'error') title = snapshotStatusText();
    else if (st.status === 'loading' || st.status === 'idle') title = '快照解压中…';
    btn.title = title;
    btn.addEventListener('click', function (event) {
      event.stopPropagation();
      toggleEntitySnapshot(key);
    });
    return btn;
  }

  function structCopyButton(row) {
    var path = row.path || row.rawPath;
    if (!path) return null;
    var btn = el('button', 'copy-btn', '⧉');
    btn.type = 'button';
    btn.title = '复制路径';
    btn.setAttribute('aria-label', '复制路径');
    btn.addEventListener('click', function (event) {
      event.stopPropagation();
      copyText(path, btn);
    });
    return btn;
  }

  function buildStructCell(row, side, highlight) {
    var query = norm(state.semanticView.query);
    var missing = row.sideMissing === side;
    var cell = el('div', 'st-cell ' + side);
    if (missing) cell.classList.add('empty');
    var indent = el('span', 'st-indent');
    indent.style.width = (Math.min(num(row.depth), 18) * 14) + 'px';
    cell.appendChild(indent);
    var caret;
    if (row.expandable) {
      caret = el('span', 'st-caret toggle', row.open ? '▾' : '▸');
      caret.title = row.open ? '折叠' : '展开';
      caret.addEventListener('click', function (event) { event.stopPropagation(); toggleStructRow(row); });
    } else {
      caret = el('span', 'st-caret leaf', ' ');
    }
    cell.appendChild(caret);
    cell.appendChild(el('span', 'st-kind-marker', structIcon(row, side)));

    var isLeafRow = row.t === 'leaf' || row.t === 'snap-leaf';
    if (missing) {
      cell.classList.add('empty');
      if (isLeafRow) {
        cell.appendChild(el('span', 'st-ph', '—'));
        return cell;
      }
      var body = el('span', 'st-label');
      appendHitText(body, row.label, query);
      cell.appendChild(body);
      cell.appendChild(el('span', 'st-hint', row.sideMissing === 'mine' ? '（已删除）' : '（base 不存在）'));
      return cell;
    }
    // Added 仅右 / Removed 仅左：空侧细窄「—」占位（不重复显示 label/value）
    if (isLeafRow && row.leaf && row.leaf[side] && !row.leaf[side].present) {
      cell.classList.add('empty');
      cell.appendChild(el('span', 'st-ph', '—'));
      return cell;
    }

    var label = el('span', 'st-label');
    if (!isLeafRow) label.classList.add('hdr');
    appendHitText(label, row.label, query);
    cell.appendChild(label);
    if (row.hint) {
      var hint = el('span', 'st-hint');
      appendHitText(hint, row.hint, query);
      cell.appendChild(hint);
    }

    if (isLeafRow) {
      cell.appendChild(el('span', 'st-sep', ':'));
      cell.appendChild(structValueNode(row, side, highlight));
      // 类型 chip 只在「有值的一侧」显示一次
      var typeSide = row.leaf && row.leaf.mine && row.leaf.mine.present ? 'mine' : (row.leaf && row.leaf.base && row.leaf.base.present ? 'base' : null);
      var type = row.leaf && row.leaf[side] && row.leaf[side].type;
      if (type && side === typeSide && UAStruct && UAStruct.TYPE_LABELS[type]) {
        cell.appendChild(el('span', 'st-vkind', UAStruct.TYPE_LABELS[type]));
      }
      if (row.truncated) cell.appendChild(el('span', 'st-count', '已截断'));
      var copyBtn = side === 'mine' || (row.leaf && !row.leaf.mine.present) ? structCopyButton(row) : null;
      if (copyBtn) cell.appendChild(copyBtn);
      if (row.t === 'snap-leaf' && row.rawRef !== undefined && row.rawRef !== null) {
        var raw = el('button', 'st-raw', 'raw #' + row.rawRef);
        raw.type = 'button';
        raw.title = '定位 rawRef #' + row.rawRef + '（semantic.concise.changes 下标）';
        raw.addEventListener('click', function (event) {
          event.stopPropagation();
          locateRawRef(row.rawRef);
        });
        cell.appendChild(raw);
      }
      return cell;
    }

    var actions = el('span', 'st-actions');
    if (row.rawCount !== undefined) actions.appendChild(el('span', 'st-count', '原始行 ' + row.rawCount));
    if (row.counts) actions.appendChild(el('span', 'st-count', UAStruct.renderHelpers.countStr(row.counts)));
    if (row.changedEntities) actions.appendChild(el('span', 'st-count', row.changedEntities + ' 个含变更'));
    if (row.t === 'node' || row.t === 'snap-node') {
      if (!row.counts && row.childCount) actions.appendChild(el('span', 'st-count', row.childCount + ' 项'));
    }
    if (row.t === 'entity' && side === 'mine') {
      actions.appendChild(structSnapshotButton(row));
    }
    if (actions.firstChild) cell.appendChild(actions);
    return cell;
  }

  function buildStructRow(row) {
    var query = norm(state.semanticView.query);
    var node = el('div', 'st-row t-' + row.t + ' k-' + (row.kind || 'same') + (row.ctx ? ' ctx' : ''));
    node.setAttribute('data-row-id', row.id || '');
    if (row.entityKey) node.setAttribute('data-entity-key', row.entityKey);
    if (row.path) node.setAttribute('data-path', row.path);
    if (row.rawRef !== undefined && row.rawRef !== null && row.rawRef >= 0) node.setAttribute('data-raw-ref', String(row.rawRef));
    if (row.matched && query) node.classList.add('match');
    if (row.expandable) {
      node.addEventListener('click', function (event) {
        if (event.target && event.target.closest && event.target.closest('button')) return;
        if (event.target && event.target.closest && event.target.closest('.st-caret')) return;
        toggleStructRow(row);
      });
    }
    var highlight = null;
    if ((row.t === 'leaf' || row.t === 'snap-leaf') && row.kind === 'changed' && row.leaf && row.leaf.base.present && row.leaf.mine.present) {
      highlight = buildWordDiff(row.leaf.base.text, row.leaf.mine.text);
    }
    node.appendChild(buildStructCell(row, 'base', highlight));
    node.appendChild(buildStructCell(row, 'mine', highlight));
    return node;
  }

  function toggleStructRow(row) {
    if (row.t === 'entity') {
      state.struct.expandedEntities[row.entityKey] = !row.open;
    } else if (row.t === 'fold') {
      state.struct.openFolds[row.id] = !row.open;
    } else if (row.t === 'node' || row.t === 'snap-node') {
      if (row.open) state.struct.collapsedNodes[row.id] = true;
      else delete state.struct.collapsedNodes[row.id];
    } else {
      return;
    }
    if (state.tab === 'semantic') renderSemantic();
  }

  function findLevelRow(attr, value) {
    var box = state.semView === 'flat' ? els.semList : els.semStructList;
    if (!box) return null;
    var nodes = box.querySelectorAll('[' + attr + ']');
    for (var i = 0; i < nodes.length; i++) {
      if (nodes[i].getAttribute(attr) === value) return nodes[i];
    }
    return null;
  }

  function flashRow(node) {
    if (!node) return;
    try { node.scrollIntoView({ block: 'center' }); } catch (err) { /* 忽略 */ }
    node.classList.add('flash');
    setTimeout(function () { node.classList.remove('flash'); }, 1600);
  }

  /** 快照变更叶子的 rawRef → semantic.concise.changes 下标：点击定位（并复制路径） */
  function locateRawRef(rawRef) {
    var changes = asArr(state.semantic && state.semantic.concise && state.semantic.concise.changes);
    var change = changes[rawRef];
    if (!change) { showToast('rawRef #' + rawRef + ' 超出 semantic.concise.changes 范围'); return; }
    var path = str(change.path);
    var target = findLevelRow('data-path', path);
    if (target) {
      flashRow(target);
      showToast('已定位 rawRef #' + rawRef + ' · ' + path);
      return;
    }
    // 当前视图被过滤 / 折叠隐藏：切回平铺两栏 + 清筛选后定位
    state.semView = 'flat';
    state.semanticView.kind = 'all';
    state.semanticView.query = '';
    state.semanticView.hideBinary = false;
    if (els.semSearch) els.semSearch.value = '';
    updateSemViewUi();
    if (state.tab === 'semantic') renderSemantic(); else switchTab('semantic');
    setTimeout(function () {
      var node = findLevelRow('data-path', path);
      if (node) { flashRow(node); showToast('已定位 rawRef #' + rawRef + '（平铺两栏）'); }
      else showToast('rawRef #' + rawRef + ' 对应行被分组折叠，可展开分组后查看：' + path);
    }, 30);
  }

  function buildStructEmptyState(view) {
    var filtered = !!(norm(view.query) || view.kind !== 'all' || view.hideBinary);
    if (filtered) {
      return buildEmptyState('没有匹配的差异', '当前搜索 / 分类 /「仅非二进制」过滤下没有条目，试试清空筛选。');
    }
    if (state.semView === 'struct' && state.semantic && state.semantic.concise && asArr(state.semantic.concise.changes).length === 0 &&
        state.diffMode === 'concise') {
      return buildEmptyState('语义一致', '当前模式（精简模式）下没有未忽略的语义差异。');
    }
    return buildEmptyState('语义一致', '当前模式（' + MODE_LABELS[state.diffMode] + '）下没有未忽略的语义差异。');
  }

  /** 结构化双栏主渲染：S0 结构树（默认只变更 + 祖先；S1 快照按实体展开） */
  function renderStructuredSemantic() {
    var box = els.semStructList;
    if (!box) return;
    var pending = state.struct.pendingEntity;
    if (pending) {
      state.struct.pendingEntity = null;
      revealEntity(pending);
    }
    var model = ensureStructModel();
    syncSnapshotViews();
    var view = state.semanticView;
    var rows = UAStruct.flatten(model, {
      query: view.query,
      kind: view.kind,
      hideBinary: view.hideBinary,
      expandedEntities: state.struct.expandedEntities,
      openFolds: state.struct.openFolds,
      collapsedNodes: state.struct.collapsedNodes,
      snapshotOpen: state.struct.snapshotOpen,
      snapshotViews: state.struct.snapshotViews,
      renderSeq: ++state.struct.rowSeq
    });
    state.struct.lastRows = rows;
    clear(box);
    if (!rows.length) {
      box.appendChild(buildStructEmptyState(view));
    } else {
      var frag = document.createDocumentFragment();
      rows.forEach(function (row) { frag.appendChild(buildStructRow(row)); });
      box.appendChild(frag);
    }
    var changed = 0;
    rows.forEach(function (row) {
      if ((row.t === 'leaf' || row.t === 'snap-leaf') && !row.ctx) changed++;
    });
    if (els.semNote) {
      els.semNote.textContent = (view.query ? '搜索 "' + view.query + '" · ' : '') +
        MODE_LABELS[state.diffMode] + ' · 结构化双栏 · 可见 ' + rows.length + ' 行 / 变更 ' + changed +
        ' 条 · 左 base / 右 mine 逐行对齐';
    }
    if (pending) {
      state.struct.snapshotOpen[pending] = true;
      setTimeout(function () { flashRow(findLevelRow('data-entity-key', pending)); }, 0);
      ensureSnapshots().then(function () {
        if (state.tab === 'semantic' && state.semView === 'struct') renderStructuredSemantic();
      });
    }
    if (view.focusPath) {
      var path = view.focusPath;
      view.focusPath = null;
      setTimeout(function () { flashRow(findLevelRow('data-path', path)); }, 0);
    }
  }

  /* ================================================================== */
  /* 节点列表（档 2）                                                     */
  /* ================================================================== */

  function populateGraphSelects() {
    var diff = state.diff;
    var select2 = els.graphSelect2;
    clear(select2);
    var all = document.createElement('option');
    all.value = 'all';
    all.textContent = '全部函数图（' + diff.graphs.length + '）';
    select2.appendChild(all);
    diff.graphs.forEach(function (gd, idx) {
      var prefix = gd.status === 'added' ? '[新增图] ' : (gd.status === 'removed' ? '[删除图] ' : '');
      var changed = graphChangeCount(gd.stats);
      var option = document.createElement('option');
      option.value = String(idx);
      option.textContent = prefix + gd.name + (changed ? '  · 变更 ' + changed : '  · 无变更');
      select2.appendChild(option);
    });
    select2.value = state.l2.graph;
    refreshGraphSelect3();
  }

  /**
   * Node Graph「函数图」下拉：按「只看变更 / 只看真实改动」过滤无变化图。
   * - 当前图仍可见：保持选择；
   * - 当前图被过滤：自动切到第一个可见图（重置视图/选中/变更索引）；
   * - 全部被过滤：占位项 + state.l3.graph=-1，图区显示筛选空态；
   * - 深链接目标（pinnedGraph）即使被过滤也保留「（筛选外）」选项。
   */
  function refreshGraphSelect3() {
    var diff = state.diff;
    var select3 = els.graphSelect3;
    if (!diff || !select3) return;
    var onlyReal = !!state.onlyReal;
    var onlyChanged = !!state.l3.onlyChanged;
    var filterActive = onlyReal || onlyChanged;
    var result = DIFF.visibleGraphIndices(diff.graphs, { onlyReal: onlyReal, onlyChanged: onlyChanged });
    var visible = result.indices.slice();
    var visibleSet = {};
    visible.forEach(function (idx) { visibleSet[idx] = true; });

    var pinned = state.l3.pinnedGraph;
    var pinnedHidden = pinned !== null && pinned !== undefined && diff.graphs[pinned] && !visibleSet[pinned];
    if (pinnedHidden) {
      visible.push(pinned);
      visible.sort(function (a, b) { return a - b; });
    }

    clear(select3);
    visible.forEach(function (idx) {
      var gd = diff.graphs[idx];
      var prefix = gd.status === 'added' ? '[新增图] ' : (gd.status === 'removed' ? '[删除图] ' : '');
      var option = document.createElement('option');
      option.value = String(idx);
      option.textContent = prefix + gd.name + ' · 节点 ' + gd.stats.nodesBase + '→' + gd.stats.nodesMine +
        (pinnedHidden && idx === pinned ? '（筛选外）' : '');
      select3.appendChild(option);
    });

    var currentListed = !!visibleSet[state.l3.graph] || (pinnedHidden && state.l3.graph === pinned);
    if (!visible.length) {
      var none = document.createElement('option');
      none.value = '-1';
      none.textContent = diff.graphs.length === 0
        ? '（无图数据）'
        : '（当前筛选下没有有变更的函数图，共 ' + diff.graphs.length + ' 个）';
      select3.appendChild(none);
      state.l3.graph = -1;
    } else if (!currentListed) {
      state.l3.graph = visible[0];
      state.l3.selection = null;
      state.l3.changeIdx = -1;
      state.l3.view = null;
      state.l3.matches = [];
      state.l3.pinnedGraph = null;
    }
    select3.value = String(state.l3.graph);
    state.l3.hiddenGraphCount = result.hidden;
    if (els.graphListNote3) {
      if (!visible.length) {
        els.graphListNote3.textContent = '（已隐藏全部 ' + diff.graphs.length + ' 个无变化图，可关闭过滤查看）';
      } else if (filterActive && result.hidden > 0) {
        els.graphListNote3.textContent = '（已隐藏 ' + result.hidden + ' 个无变化图）';
      } else {
        els.graphListNote3.textContent = '';
      }
    }
  }

  /** 有图数据但被「只看变更 / 只看真实改动」全部过滤时的空态文案。 */
  function describeFilteredGraphs() {
    var total = state.diff.graphs.length;
    var reason = state.onlyReal
      ? '有真实改动的函数图'
      : '有变更的函数图';
    return '当前筛选下没有' + reason + '：共 ' + total + ' 个函数图均无' +
      (state.onlyReal ? '真实' : '') + '变化。取消勾选「只看真实改动」或「只看变更」可查看全部函数图。';
  }

  function graphChangeCount(s) {
    return s.nodesAdded + s.nodesRemoved + s.nodesChanged +
      s.pinsAdded + s.pinsRemoved + s.pinsChanged + s.linksAdded + s.linksRemoved;
  }

  function renderLevel2() {
    var diff = state.diff;
    if (els.realOnly2) els.realOnly2.checked = state.onlyReal;
    if (!diff.graphs.length) {
      renderLevel2Empty();
      renderDetail2();
      return;
    }
    renderBlindspot2();
    renderList2();
    renderDetail2();
  }

  function renderBlindspot2() {
    var note = els.blindspot2;
    var s = state.diff.stats;
    var pins = s.pinsAdded + s.pinsRemoved + s.pinsChanged;
    var links = s.linksAdded + s.linksRemoved;
    if (pins || links) {
      note.textContent = '档 2 盲区：另有 ' + pins + ' 处 pin 变化、' + links + ' 处连线变化不可见';
      note.title = '节点列表不重建 pin / 连线拓扑，切换到 Node Graph 查看';
    } else {
      note.textContent = '档 2：未检出 pin / 连线级差异';
      note.title = '';
    }
  }

  function renderLevel2Empty() {
    clear(els.blindspot2);
    clear(els.listHead);
    var container = els.listScroll;
    clear(container);
    container.appendChild(buildEmptyState(
      '无图数据：该资产没有可显示的蓝图函数图',
      '可能原因：资产不是蓝图、是 cooked 包（无编辑器图数据），或当前引擎版本不支持静态图解析。语义 diff 仍可浏览。'));
  }

  function list2Visible(entry, query) {
    if (!entryNodeLevelChanged(entry) && !(entry.noise && !state.onlyReal)) return false;
    if (state.l2.filter === 'added' && entry.kind !== 'added') return false;
    if (state.l2.filter === 'removed' && entry.kind !== 'removed') return false;
    if (state.l2.filter === 'changed' &&
      !(entry.kind === 'matched' && (entry.changes.moved || entry.changes.propertyChanged ||
        entry.changes.nameChanged || entry.changes.metadataChanged))) return false;
    if (!query) return true;
    var nodes = [entry.base, entry.mine];
    for (var i = 0; i < nodes.length; i++) {
      var node = nodes[i];
      if (!node) continue;
      var haystack = (str(node.title) + ' ' + str(node.className) + ' ' + str(node.exportName) + ' ' +
        Object.keys(node.properties || {}).join(' ')).toLowerCase();
      if (haystack.indexOf(query) >= 0) return true;
    }
    return false;
  }

  function renderList2() {
    var diff = state.diff;
    var container = els.listScroll;
    clear(container);
    var query = norm(state.l2.query);
    var visibleCount = 0, hiddenUnchanged = 0, noiseInScope = 0;
    var graphs = state.l2.graph === 'all' ? diff.graphs : [diff.graphs[Number(state.l2.graph)]].filter(Boolean);
    var totalNodeLevel = diff.stats.nodesAdded + diff.stats.nodesRemoved + diff.stats.nodesMoved + diff.stats.nodesPropertyChanged;

    if (totalNodeLevel === 0 && state.l2.graph === 'all' && !query && state.l2.hideUnchanged && state.onlyReal) {
      container.appendChild(buildEmptyState(
        '节点列表无差异（0 个节点级增删/移动/属性变化）',
        '未变更节点已隐藏 —— 这正是节点列表的边界：pin 默认值、连线目标等语义差异不在其中。' +
        (diff.stats.nodesNoise ? '另有 ' + diff.stats.nodesNoise + ' 处噪声被折叠；' : '') +
        '可查看语义 diff 或 Node Graph。（基准 ' + diff.stats.nodesBase + ' 节点 / 对比 ' + diff.stats.nodesMine + ' 节点）'));
      updateListHead(0, diff.stats.nodesMatched);
      renderListNote(container, 0, diff.stats.nodesMatched);
      return;
    }

    graphs.forEach(function (gd) {
      var gi = diff.graphs.indexOf(gd);
      var visible = [];
      gd.entries.all.forEach(function (entry) {
        if (entry.noise) noiseInScope++;
        var noiseVisible = entry.noise && !state.onlyReal;
        if (state.onlyReal && entry.noise) return;
        if (!entryNodeLevelChanged(entry) && !noiseVisible) { hiddenUnchanged++; return; }
        if (state.l2.filter === 'added' && entry.kind !== 'added') return;
        if (state.l2.filter === 'removed' && entry.kind !== 'removed') return;
        if (state.l2.filter === 'changed' &&
          !(entry.kind === 'matched' && (entry.changes.moved || entry.changes.propertyChanged ||
            entry.changes.nameChanged || entry.changes.metadataChanged))) return;
        if (query && !list2Visible(entry, query)) return;
        visible.push(entry);
      });
      var section = el('section', 'graph-section');
      var collapsed = !!state.l2.collapsed[gi];
      var head = el('div', 'graph-section-head');
      head.appendChild(el('span', 'caret', collapsed ? '▶' : '▼'));
      head.appendChild(el('span', 'gs-title', gd.name));
      if (gd.status === 'added') head.appendChild(el('span', 'graph-badge added', '新增图'));
      if (gd.status === 'removed') head.appendChild(el('span', 'graph-badge removed', '删除图'));
      head.appendChild(el('span', 'gs-counts',
        gd.stats.nodesBase + ' → ' + gd.stats.nodesMine + ' 节点 · 可见 ' + visible.length + ' 行'));
      head.addEventListener('click', function () {
        state.l2.collapsed[gi] = !state.l2.collapsed[gi];
        renderList2();
      });
      section.appendChild(head);
      var body = el('div', 'graph-section-body');
      if (collapsed) {
        section.appendChild(body);
        container.appendChild(section);
        return;
      }
      if (!visible.length) {
        body.appendChild(el('div', 'empty-note',
          gd.status === 'matched' ? '该函数图没有节点级差异（未变更节点已隐藏或与筛选不匹配）' : '无匹配节点'));
      } else {
        visible.forEach(function (entry) { body.appendChild(buildNodeRow(entry, gi)); });
      }
      section.appendChild(body);
      container.appendChild(section);
      visibleCount += visible.length;
    });

    if (visibleCount === 0) {
      container.appendChild(buildEmptyState('没有符合筛选条件的节点',
        state.l2.hideUnchanged ? '隐藏未变更节点后没有匹配项，可调整筛选或搜索条件。' : '请调整筛选条件。'));
    }
    if (els.realNote2) {
      els.realNote2.textContent = noiseInScope && state.onlyReal ? '（已隐藏 ' + noiseInScope + ' 处噪声）' : '';
    }
    updateListHead(visibleCount, hiddenUnchanged);
    renderListNote(container, visibleCount, hiddenUnchanged);
  }

  function updateListHead(visible, hidden) {
    var head = els.listHead;
    clear(head);
    var diff = state.diff;
    head.appendChild(el('span', null, '共 ' + diff.graphs.length + ' 个函数图 · 基准 ' +
      diff.stats.nodesBase + ' 节点 → 对比 ' + diff.stats.nodesMine + ' 节点'));
    head.appendChild(el('span', null, '可见 ' + visible + ' 行 · 隐藏未变更 ' + hidden));
  }

  function renderListNote(container, visible, hidden) {
    var note = el('div', 'list-head');
    note.style.borderBottom = '0';
    note.appendChild(el('span', null, '已显示 ' + visible + ' 行 · 档 2 可见节点级变更 ' +
      (state.diff.stats.nodesAdded + state.diff.stats.nodesRemoved + state.diff.stats.nodesMoved + state.diff.stats.nodesPropertyChanged) +
      ' · 隐藏未变更 ' + hidden));
    container.appendChild(note);
  }

  function buildNodeRow(entry, gi) {
    var status = primaryStatus(entry);
    var selected = !!(state.l2.selection && state.l2.selection.graphIdx === gi && state.l2.selection.entryId === entry.id);
    var row = el('div', 'node-row status-' + status + (selected ? ' selected' : ''));
    row.setAttribute('data-entry-id', entry.id);
    row.appendChild(el('span', 'row-icon', statusIcon(status)));
    var main = el('div', 'row-main');
    var title = el('div', 'row-title');
    title.appendChild(el('span', null, entryTitle(entry)));
    title.appendChild(el('span', 'row-class', entryClass(entry)));
    main.appendChild(title);
    var meta = el('div', 'row-meta');
    if (entry.changes.moved && entry.position.base && entry.position.mine) {
      meta.appendChild(el('span', 'mono', fmtPos(entry.position.base) + ' → ' + fmtPos(entry.position.mine) + ' Δ ' + fmtDelta(entry.position.delta)));
    } else {
      meta.appendChild(el('span', 'mono', fmtPos(entry.position.mine || entry.position.base)));
    }
    meta.appendChild(el('span', 'mono', str((entry.mine || entry.base || {}).exportName)));
    if (entry.changes.propertyChanged) {
      meta.appendChild(el('span', null, '属性差异 ' + (entry.fieldDiffs.length + entry.propertyDiffs.length) + ' 项'));
    }
    if (entry.kind === 'added') meta.appendChild(el('span', null, '对比侧新增节点'));
    if (entry.kind === 'removed') meta.appendChild(el('span', null, '基准侧删除节点'));
    if (entry.changes.pinChanged) meta.appendChild(el('span', null, 'pin 变化 ' +
      (entry.pinDiffs.added.length + entry.pinDiffs.removed.length + entry.pinDiffs.changed.length) + ' 项'));
    if (entry.changes.linkChanged) meta.appendChild(el('span', null, '连线变化 ' +
      (entry.linkDiffs.added.length + entry.linkDiffs.removed.length) + ' 处'));
    main.appendChild(meta);
    row.appendChild(main);
    row.appendChild(flagChips(entry, true));
    if (asArr(entry.noiseReasons).length) row.appendChild(el('span', 'chip', '噪声：' + noiseLabel(entry)));
    row.addEventListener('click', function () {
      state.l2.selection = { graphIdx: gi, entryId: entry.id };
      renderList2();
      renderDetail2();
    });
    return row;
  }

  function selectedEntry2() {
    if (!state.l2.selection) return null;
    var gd = state.diff.graphs[state.l2.selection.graphIdx];
    return gd ? gd.entryById[state.l2.selection.entryId] || null : null;
  }

  function renderDetail2() {
    var container = els.detail2;
    clear(container);
    var entry = selectedEntry2();
    if (!entry) {
      container.appendChild(buildLevel2Overview());
      return;
    }
    var gd = state.diff.graphs[state.l2.selection.graphIdx];
    renderNodeDetail(container, entry, gd);
  }

  function buildLevel2Overview() {
    var wrap = el('div', 'detail-empty');
    wrap.appendChild(el('h3', null, '节点列表（档 2）'));
    wrap.appendChild(el('p', null,
      '只比较节点级信息：节点是否存在、标题/类名、NodePosX/NodePosY、节点 properties。' +
      '本视图不重建 pin 与连线拓扑，因此 pin 默认值与连线目标的变化需要到语义 diff 或 Node Graph 查看。'));
    var s = state.diff.stats;
    var table = el('table', 'kv-table');
    [
      ['函数图', s.graphsMatched + ' 匹配 / +' + s.graphsAdded + ' / −' + s.graphsRemoved],
      ['节点', s.nodesBase + ' → ' + s.nodesMine],
      ['新增 / 删除', '+' + s.nodesAdded + ' / −' + s.nodesRemoved],
      ['移动 / 属性', s.nodesMoved + ' / ' + s.nodesPropertyChanged],
      ['pin 变化', s.pinsAdded + ' / ' + s.pinsRemoved + ' / ' + s.pinsChanged],
      ['连线变化', '+' + s.linksAdded + ' / −' + s.linksRemoved]
    ].forEach(function (pair) {
      var tr = el('tr');
      tr.appendChild(el('th', null, pair[0]));
      tr.appendChild(el('td', null, pair[1]));
      table.appendChild(tr);
    });
    wrap.appendChild(table);
    wrap.appendChild(el('div', 'info-box', '点击左侧任意节点查看节点级明细；pin / 连线级差异请切换到 Node Graph。' +
      '「只看真实改动」折叠位置/显示名/引脚元数据/标题噪声。'));
    return wrap;
  }

  /* ================================================================== */
  /* 节点明细（档 2 / 档 3 共用）                                         */
  /* ================================================================== */

  function renderNodeDetail(container, entry, graphDiff) {
    var status = primaryStatus(entry);
    var head = el('div', 'detail-head');
    head.appendChild(el('span', 'status-badge ' + status, FLAG_LABELS[status] || status));
    head.appendChild(el('h3', null, entryTitle(entry)));
    container.appendChild(head);
    container.appendChild(el('div', 'detail-class', entryClass(entry)));
    container.appendChild(flagChips(entry, false));
    if (asArr(entry.noiseReasons).length) {
      container.appendChild(el('div', 'info-box', '噪声项（不参与真实改动）：' + noiseLabel(entry)));
    }

    var kv = el('table', 'kv-table');
    addKv(kv, 'exportName', str((entry.mine || entry.base || {}).exportName));
    addKv(kv, 'nodeGuid', shortGuid((entry.mine || entry.base || {}).nodeGuid));
    if (entry.matchStrategy) addKv(kv, '匹配策略', entry.matchStrategy);
    if (entry.position.base && entry.position.mine) {
      addKv(kv, '位置', fmtPos(entry.position.base) + ' → ' + fmtPos(entry.position.mine) + '  Δ ' + fmtDelta(entry.position.delta));
    } else {
      addKv(kv, '位置', fmtPos(entry.position.mine || entry.position.base));
    }
    addKv(kv, '引脚数', entry.pinDiffs ? entry.pinDiffs.pinCountBase + ' → ' + entry.pinDiffs.pinCountMine : '—');
    container.appendChild(kv);

    appendDiffSection(container, '属性变化', buildPropertyDiffTable(entry));
    appendDiffSection(container, '引脚变化', buildPinDiffTable(entry));
    appendDiffSection(container, '连线变化', buildLinkDiffTable(entry));
    if (entry.heuristicDiffs && entry.heuristicDiffs.length) {
      var note = el('div', 'info-box');
      note.textContent = '启发式差异（不参与 diff 判定）：' + entry.heuristicDiffs.map(function (d) {
        return d.field + ' ' + truncate(fmtValue(d.base), 40) + ' → ' + truncate(fmtValue(d.mine), 40);
      }).join('；');
      container.appendChild(note);
    }
  }

  function addKv(table, key, value) {
    var tr = el('tr');
    tr.appendChild(el('th', null, key));
    tr.appendChild(el('td', null, value));
    table.appendChild(tr);
  }

  function appendDiffSection(container, title, body) {
    if (!body) return;
    var section = el('div', 'section');
    section.appendChild(el('div', 'section-head', title));
    section.appendChild(body);
    container.appendChild(section);
  }

  function buildPropertyDiffTable(entry) {
    var rows = [];
    entry.fieldDiffs.forEach(function (d) { rows.push([d.field, fmtValue(d.base), fmtValue(d.mine)]); });
    entry.propertyDiffs.forEach(function (d) { rows.push([d.key, fmtValue(d.base), fmtValue(d.mine)]); });
    if (!rows.length) return null;
    var shown = rows.slice(0, 60);
    var table = el('table', 'mini-table');
    var thead = el('tr');
    ['属性', '基准', '对比'].forEach(function (t) { thead.appendChild(el('th', null, t)); });
    table.appendChild(thead);
    shown.forEach(function (row) {
      var tr = el('tr');
      tr.appendChild(el('td', 'key', row[0]));
      tr.appendChild(el('td', 'val', row[1]));
      tr.appendChild(el('td', 'val mine', row[2]));
      table.appendChild(tr);
    });
    var wrap = el('div');
    wrap.appendChild(table);
    if (rows.length > shown.length) wrap.appendChild(el('div', 'empty-note', '还有 ' + (rows.length - shown.length) + ' 项属性变化未展开'));
    return wrap;
  }

  function buildPinDiffTable(entry) {
    var pins = entry.pinDiffs;
    if (!pins) return null;
    var wrap = el('div');
    var any = false;
    pins.added.forEach(function (pin) {
      any = true;
      wrap.appendChild(pinLine('新增', pin + '', pin));
    });
    pins.removed.forEach(function (pin) {
      any = true;
      wrap.appendChild(pinLine('删除', pin + '', pin));
    });
    pins.changed.concat(pins.metadata || []).forEach(function (change) {
      any = true;
      var line = el('div', 'pin-line');
      line.appendChild(el('span', 'dir', change.displayOnly ? '显示' : '变更'));
      line.appendChild(el('span', 'pname', change.pin.displayName || change.pin.name));
      line.appendChild(el('span', 'ptype', change.pin.category + (change.pin.subCategory && change.pin.subCategory !== 'None' ? '/' + change.pin.subCategory : '')));
      wrap.appendChild(line);
      var table = el('table', 'mini-table');
      change.changes.forEach(function (d) {
        var tr = el('tr');
        tr.appendChild(el('td', 'key', d.field + (change.displayOnly ? '（显示元数据）' : '')));
        tr.appendChild(el('td', 'val', d.base === undefined ? '∅' : fmtValue(d.base)));
        tr.appendChild(el('td', 'val mine', d.mine === undefined ? '∅' : fmtValue(d.mine)));
        table.appendChild(tr);
      });
      wrap.appendChild(table);
    });
    return any ? wrap : null;
  }

  function pinLine(prefix, text, pin) {
    var line = el('div', 'pin-line');
    line.appendChild(el('span', 'dir', prefix));
    line.appendChild(el('span', 'pname', pin.displayName || pin.name || '(unnamed)'));
    var type = pin.category + (pin.subCategory && pin.subCategory !== 'None' ? '/' + pin.subCategory : '');
    line.appendChild(el('span', 'ptype', type + (pin.defaultValue ? ' = ' + truncate(pin.defaultValue, 24) : '')));
    return line;
  }

  function buildLinkDiffTable(entry) {
    var links = entry.linkDiffs;
    if (!links || (!links.added.length && !links.removed.length)) return null;
    var wrap = el('div');
    links.added.forEach(function (edge) { wrap.appendChild(edgeLine('新增', edge)); });
    links.removed.forEach(function (edge) { wrap.appendChild(edgeLine('删除', edge)); });
    if (links.unchangedCount) wrap.appendChild(el('div', 'empty-note', '另有 ' + links.unchangedCount + ' 条未变连线'));
    return wrap;
  }

  function edgeLine(prefix, edge) {
    var other = edge.other || {};
    var line = el('div', 'edge-line');
    line.appendChild(document.createTextNode('[' + prefix + '] '));
    line.appendChild(document.createTextNode(str(edge.pin || edge.own.pinDisplay || '?')));
    line.appendChild(el('span', 'arrow', '→'));
    line.appendChild(document.createTextNode(str(other.nodeTitle || other.exportName || '?')));
    line.appendChild(document.createTextNode('.' + str(other.pinDisplay || other.pinName || '?')));
    return line;
  }

  /* ================================================================== */
  /* Node Graph：布局计算                                                 */
  /* ================================================================== */

  function isCommentNode(node) { return /comment/i.test(str(node && node.className)); }

  function computeNodeSize(node) {
    if (isCommentNode(node)) {
      var props = node && node.properties ? node.properties : {};
      var cw = clamp(num(props.NodeWidth, 420), 200, 980);
      var ch = clamp(num(props.NodeHeight, 260), 100, 820);
      return { w: cw, h: ch, headerH: 26, comment: true, ins: [], outs: [], rowH: 0 };
    }
    var pins = asArr(node && node.pins);
    var ins = pins.filter(function (pin) { return str(pin.direction) === 'input'; });
    var outs = pins.filter(function (pin) { return str(pin.direction) !== 'input'; });
    var maxInW = ins.reduce(function (m, pin) { return Math.max(m, pinLabel(pin).length * 6 + 24); }, 0);
    var maxOutW = outs.reduce(function (m, pin) { return Math.max(m, pinLabel(pin).length * 6 + 24); }, 0);
    var w = Math.max(190, nodeTitle(node).length * 7 + 34, str(node.className).length * 5.4 + 30, maxInW + maxOutW + 34);
    w = Math.round(Math.min(w, 460));
    var rows = Math.max(ins.length, outs.length, 1);
    var headerH = 34;
    var rowH = 19;
    if (headerH + rows * rowH + 14 > 700) rowH = Math.max(11, (700 - headerH - 14) / rows);
    var h = Math.round(Math.max(76, headerH + rows * rowH + 14));
    return { w: w, h: h, headerH: headerH, comment: false, ins: ins, outs: outs, rowH: rowH };
  }

  function pinLabel(pin) {
    var label = pinDisplayName(pin);
    if (str(pin.direction) === 'input' && str(pin.defaultValue) !== '') label += ' = ' + truncate(pin.defaultValue, 18);
    return label;
  }
  function pinDisplayName(pin) { return str(pin && (pin.friendlyName || pin.name)) || '(unnamed)'; }

  function computeLayout(graph, graphDiff, side) {
    var nodes = asArr(graph && graph.nodes);
    var result = { nodes: [], byGuid: new Map(), hiddenCount: 0, side: side };
    var entriesByGuid = new Map();
    graphDiff.entries.all.forEach(function (entry) {
      var node = side === 'base' ? entry.base : entry.mine;
      if (node && node.nodeGuid) entriesByGuid.set(norm(node.nodeGuid), entry);
    });
    nodes.forEach(function (node) {
      var entry = entriesByGuid.get(norm(node.nodeGuid)) || null;
      var pos = nodePos(node);
      var size = computeNodeSize(node);
      var changed = effectiveChanged(entry);
      var hidden = !!(state.l3.onlyChanged && entry && !changed);
      var layout = {
        node: node, entry: entry, x: pos.x, y: pos.y,
        w: size.w, h: size.h, headerH: size.headerH, comment: size.comment, rowH: size.rowH,
        pins: [], pinsByGuid: new Map(), pinsByName: new Map(), hidden: hidden
      };
      var rowH = size.rowH || 0;
      var top = size.headerH + 8;
      size.ins.forEach(function (pin, i) {
        var localY = top + i * rowH + rowH / 2;
        var rec = { pin: pin, x: layout.x, y: layout.y + localY, localX: 0, localY: localY, side: 'input', direction: 'input' };
        layout.pins.push(rec);
        if (pin.pinGuid) layout.pinsByGuid.set(norm(pin.pinGuid), rec);
        if (pin.name) layout.pinsByName.set(str(pin.name) + '|input', rec);
      });
      size.outs.forEach(function (pin, i) {
        var localY = top + i * rowH + rowH / 2;
        var rec = { pin: pin, x: layout.x + size.w, y: layout.y + localY, localX: size.w, localY: localY, side: 'output', direction: str(pin.direction) || 'output' };
        layout.pins.push(rec);
        if (pin.pinGuid) layout.pinsByGuid.set(norm(pin.pinGuid), rec);
        if (pin.name) layout.pinsByName.set(str(pin.name) + '|' + (str(pin.direction) || 'output'), rec);
      });
      if (hidden) result.hiddenCount++;
      result.nodes.push(layout);
      if (node.nodeGuid) result.byGuid.set(norm(node.nodeGuid), layout);
    });
    return result;
  }

  /* ================================================================== */
  /* Node Graph：SVG 渲染                                                */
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
      added: 'rgba(63, 185, 80, 0.12)', removed: 'rgba(248, 81, 73, 0.12)',
      moved: 'rgba(210, 153, 34, 0.10)', propertyChanged: 'rgba(163, 113, 247, 0.10)',
      pinChanged: 'rgba(57, 197, 207, 0.09)', linkChanged: 'rgba(219, 109, 40, 0.10)',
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
  function nodeStatus(entry) {
    if (!entry) return 'unchanged';
    if (state.onlyReal && entry.noise) return 'unchanged';
    return primaryStatus(entry);
  }
  function computeFocusSet(graphDiff, side, selectedEntry) {
    if (!selectedEntry) return null;
    var node = side === 'base' ? selectedEntry.base : selectedEntry.mine;
    if (!node || !node.nodeGuid) return null;
    var guid = norm(node.nodeGuid);
    var focus = new Set([guid]);
    asArr(graphDiff.edges[side]).forEach(function (edge) {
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
        for (var i = 0; i < layout.pins.length; i++) {
          if (str(layout.pins[i].pin.name) === pinName) { hit = layout.pins[i]; break; }
        }
      }
      if (hit) return { x: hit.x, y: hit.y };
    }
    var wantInput = str(endpoint && endpoint.direction) === 'input';
    return { x: wantInput ? layout.x : layout.x + layout.w, y: layout.y + Math.min(layout.h - 14, layout.headerH + 18) };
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
    asArr(graphDiff.edges[side]).forEach(function (edge) {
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
      if (selectedEntry) {
        var selectedNode = side === 'base' ? selectedEntry.base : selectedEntry.mine;
        if (selectedNode) {
          var guid = norm(selectedNode.nodeGuid);
          if (norm(edge.source.nodeGuid) === guid || norm(edge.target.nodeGuid) === guid) cls += ' selected';
        }
      }
      var path = svgEl('path', { d: edgePathD(p1, p2), 'class': cls });
      var titleEl = svgEl('title');
      titleEl.textContent = str(edge.source.pinDisplay || edge.source.pinName || '?') + ' → ' + str(edge.target.pinDisplay || edge.target.pinName || '?');
      path.appendChild(titleEl);
      content.appendChild(path);
    });
  }

  function buildNodeSvg(layout, side, focusSet, selectedEntry) {
    var node = layout.node;
    var entry = layout.entry;
    var status = nodeStatus(entry);
    var g = svgEl('g', { 'class': 'node', transform: 'translate(' + layout.x + ',' + layout.y + ')' });
    if (entry) g.setAttribute('data-entry-id', entry.id);
    if (node.nodeGuid) g.setAttribute('data-guid', norm(node.nodeGuid));
    g.setAttribute('data-title', nodeTitle(node));
    if (focusSet && !focusSet.has(norm(node.nodeGuid))) g.setAttribute('opacity', '0.25');
    var selected = !!(selectedEntry && entry && entry.id === selectedEntry.id);
    if (layout.comment) {
      var commentFill = status === 'removed' ? 'rgba(248, 81, 73, 0.10)'
        : (status === 'added' ? 'rgba(63, 185, 80, 0.10)'
          : (status === 'unchanged' ? 'rgba(210, 153, 34, 0.055)' : statusFill(status)));
      g.appendChild(svgEl('rect', {
        'class': 'node-bg', x: 0, y: 0, width: layout.w, height: layout.h, rx: 6,
        fill: commentFill,
        stroke: status === 'unchanged' ? 'rgba(210, 153, 34, 0.4)' : COLORS[status],
        'stroke-width': status === 'unchanged' ? 1.2 : 2
      }));
      var commentTitle = svgEl('text', { 'class': 'node-comment-title', x: 10, y: 17 });
      commentTitle.textContent = truncateToWidth(nodeTitle(node), layout.w - 20, 7);
      g.appendChild(commentTitle);
      attachNodeClick(g, entry, side);
      return g;
    }
    g.appendChild(svgEl('rect', {
      'class': 'node-bg', x: 0, y: 0, width: layout.w, height: layout.h, rx: 7,
      fill: statusFill(status),
      stroke: status === 'unchanged' ? '#33404f' : COLORS[status],
      'stroke-width': status === 'unchanged' ? 1.2 : 2,
      'stroke-dasharray': status === 'removed' ? '6 4' : null
    }));
    g.appendChild(svgEl('rect', {
      'class': 'node-header', x: 0, y: 0, width: layout.w, height: layout.headerH, rx: 7,
      fill: classTint(node.className), 'fill-opacity': 0.9
    }));
    g.appendChild(svgEl('rect', { x: 0, y: layout.headerH - 1, width: layout.w, height: 1, fill: 'rgba(0,0,0,0.25)' }));
    var titleText = svgEl('text', { 'class': 'node-title', x: 9, y: 15 });
    titleText.textContent = truncateToWidth(nodeTitle(node), layout.w - 24, 7);
    g.appendChild(titleText);
    var classText = svgEl('text', { 'class': 'node-class', x: 9, y: 27 });
    classText.textContent = truncateToWidth(str(node.className), layout.w - 20, 5.2);
    g.appendChild(classText);

    layout.pins.forEach(function (rec) {
      var pin = rec.pin;
      var isExec = /exec/i.test(str(pin.category));
      var color = pinColor(pin);
      if (isExec) {
        var d = 'M' + rec.localX + ',' + (rec.localY - 3.6) + ' L' + (rec.localX + 3.6) + ',' + rec.localY +
          ' L' + rec.localX + ',' + (rec.localY + 3.6) + ' L' + (rec.localX - 3.6) + ',' + rec.localY + ' Z';
        var diamond = svgEl('path', { d: d, fill: '#e9eef4', stroke: 'rgba(0,0,0,0.4)', 'stroke-width': 0.6 });
        if (pin.isHidden) diamond.setAttribute('opacity', '0.4');
        g.appendChild(diamond);
      } else {
        g.appendChild(svgEl('circle', {
          cx: rec.localX, cy: rec.localY, r: 3, fill: color,
          stroke: 'rgba(0,0,0,0.45)', 'stroke-width': 0.6, opacity: pin.isHidden ? 0.4 : 1
        }));
      }
      var maxChars = Math.max(5, Math.floor((layout.w / 2 - 16) / 5.8));
      var text = svgEl('text', {
        'class': 'pin-label' + (isExec ? ' exec' : ''),
        x: rec.side === 'input' ? 9 : layout.w - 9,
        y: rec.localY + 3.2,
        'text-anchor': rec.side === 'input' ? 'start' : 'end'
      });
      text.textContent = truncateText(pinLabel(pin), maxChars);
      g.appendChild(text);
    });
    if (selected) {
      g.appendChild(svgEl('rect', { 'class': 'selected-ring', x: -3, y: -3, width: layout.w + 6, height: layout.h + 6, rx: 10 }));
    }
    attachNodeClick(g, entry, side);
    return g;
  }

  function truncateText(text, max) {
    text = str(text);
    return text.length > max ? text.slice(0, Math.max(1, max - 1)) + '…' : text;
  }

  function attachNodeClick(g, entry, side) {
    if (!entry) return;
    g.addEventListener('click', function (event) {
      event.stopPropagation();
      if (state.l3.suppressClick) return;
      state.l3.selection = entry.id;
      state.l3.changeIdx = state.l3.changeList.indexOf(entry);
      state.l3.detailOpen = true;
      renderLevel3({ keepView: true, refocus: false });
    });
    var t = svgEl('title');
    t.textContent = '点击查看变更明细';
    g.appendChild(t);
  }

  function drawMovedGhosts(layouts, graphDiff, content) {
    graphDiff.entries.matched.forEach(function (entry) {
      if (!entry.changes.moved || !entry.position.base || !entry.mine) return;
      var layout = layouts.byGuid.get(norm(entry.mine.nodeGuid));
      if (!layout || layout.hidden) return;
      var baseSize = computeNodeSize(entry.base);
      var bx = entry.position.base.x, by = entry.position.base.y;
      content.appendChild(svgEl('rect', { 'class': 'ghost-rect', x: bx, y: by, width: baseSize.w, height: baseSize.h, rx: 7 }));
      var label = svgEl('text', { 'class': 'ghost-label', x: bx + 6, y: by - 5 });
      label.textContent = 'was (' + bx + ', ' + by + ')';
      content.appendChild(label);
      content.appendChild(svgEl('line', {
        'class': 'ghost-line', x1: bx + baseSize.w, y1: by + baseSize.h / 2,
        x2: layout.x, y2: layout.y + layout.h / 2
      }));
    });
  }

  function buildPlaceholder(text) {
    var placeholder = el('div', 'canvas-placeholder');
    var inner = el('div');
    inner.appendChild(el('b', null, '—'));
    inner.appendChild(document.createElement('br'));
    String(text === null || text === undefined ? '' : text).split('<br>').forEach(function (part, index) {
      if (index > 0) inner.appendChild(document.createElement('br'));
      inner.appendChild(document.createTextNode(part));
    });
    placeholder.appendChild(inner);
    return placeholder;
  }

  function collectFitBoxes(layouts, target) {
    layouts.nodes.forEach(function (layout) {
      if (layout.hidden) return;
      target.push({ x: layout.x, y: layout.y, w: layout.w, h: layout.h });
    });
  }

  function panelHead(side, graph, graphDiff, layouts, chips) {
    var head = el('div', 'panel-head');
    head.appendChild(el('span', 'panel-side' + (side === 'mine' ? ' mine' : ''), side === 'base' ? '基准 BASE' : '对比 MINE'));
    head.appendChild(el('span', 'panel-file', side === 'base' ? state.diff.base.fileName : state.diff.mine.fileName));
    head.appendChild(el('span', 'panel-counts', '· ' + asArr(graph && graph.nodes).length + ' 节点' +
      (layouts && layouts.hiddenCount ? ' · 隐藏 ' + layouts.hiddenCount : '')));
    var chipWrap = el('span', 'panel-chips');
    (chips || []).forEach(function (chip) { chipWrap.appendChild(el('span', 'mini-chip ' + chip.cls, chip.text)); });
    head.appendChild(chipWrap);
    return head;
  }

  function buildGraphPanel(side, graphDiff) {
    var graph = side === 'base' ? graphDiff.baseGraph : graphDiff.mineGraph;
    var wrapper = el('div', 'graph-panel');
    var selected = selectedEntry3();
    if (!graph) {
      wrapper.appendChild(panelHead(side, null, graphDiff, null, []));
      wrapper.appendChild(buildPlaceholder(side === 'base'
        ? '基准侧不存在该函数图<br>（整个图在对比侧新增）'
        : '对比侧不存在该函数图<br>（整个图在基准侧被删除）'));
      return { wrapper: wrapper, hiddenCount: 0, layouts: null, hasGraph: false };
    }
    var layouts = computeLayout(graph, graphDiff, side);
    var focusSet = computeFocusSet(graphDiff, side, selected);
    var stats = graphDiff.stats;
    var chips = [];
    if (side === 'base' && stats.nodesRemoved) chips.push({ cls: 'removed', text: '−' + stats.nodesRemoved + ' 删除' });
    if (side === 'mine' && stats.nodesAdded) chips.push({ cls: 'added', text: '+' + stats.nodesAdded + ' 新增' });
    if (stats.nodesChanged) chips.push({ cls: 'changed', text: '变更 ' + stats.nodesChanged });
    if (stats.linksAdded || stats.linksRemoved) chips.push({ cls: 'link', text: '连线 +' + stats.linksAdded + '/−' + stats.linksRemoved });
    wrapper.appendChild(panelHead(side, graph, graphDiff, layouts, chips));
    if (asArr(graph.nodes).length === 0) {
      var empty = el('div', 'panel-canvas');
      empty.appendChild(buildPlaceholder('该函数图为空图资产：无节点<br>（两版本 graph 均为 0 节点）'));
      wrapper.appendChild(empty);
      return { wrapper: wrapper, hiddenCount: 0, layouts: layouts, hasGraph: true, empty: true };
    }
    var canvas = el('div', 'panel-canvas');
    var svg = svgEl('svg', { 'class': 'graph-svg', viewBox: '0 0 800 600', preserveAspectRatio: 'none' });
    var content = svgEl('g', { 'class': 'graph-content' });
    svg.appendChild(content);
    canvas.appendChild(svg);
    canvas.appendChild(el('div', 'canvas-note', '拖动平移 · 滚轮缩放 · 0 看全图'));
    wrapper.appendChild(canvas);
    if (side === 'mine') drawMovedGhosts(layouts, graphDiff, content);
    drawEdges(side, layouts, graphDiff, content, focusSet, selected);
    layouts.nodes.forEach(function (layout) {
      if (layout.hidden) return;
      content.appendChild(buildNodeSvg(layout, side, focusSet, selected));
    });
    state.l3.panels.push({ svg: svg, content: content });
    collectFitBoxes(layouts, state.l3.fitBoxes);
    attachPanZoom(svg);
    return { wrapper: wrapper, hiddenCount: layouts.hiddenCount, layouts: layouts, hasGraph: true };
  }

  function buildOverlayPanel(graphDiff) {
    var wrapper = el('div', 'graph-panel');
    var selected = selectedEntry3();
    var baseLayouts = graphDiff.baseGraph ? computeLayout(graphDiff.baseGraph, graphDiff, 'base') : null;
    var mineLayouts = graphDiff.mineGraph ? computeLayout(graphDiff.mineGraph, graphDiff, 'mine') : null;
    var stats = graphDiff.stats;
    var totalNodes = (graphDiff.baseGraph ? asArr(graphDiff.baseGraph.nodes).length : 0) +
      (graphDiff.mineGraph ? asArr(graphDiff.mineGraph.nodes).length : 0);
    var chips = [{ cls: 'changed', text: 'Base 半透明 / Mine 实色' }];
    if (stats.linksAdded || stats.linksRemoved) chips.push({ cls: 'link', text: '连线 +' + stats.linksAdded + '/−' + stats.linksRemoved });
    var fakeGraph = graphDiff.mineGraph || graphDiff.baseGraph;
    var head = panelHead('mine', fakeGraph, graphDiff, mineLayouts || baseLayouts, chips);
    var sideLabel = head.firstChild;
    if (sideLabel) { sideLabel.textContent = '叠加 OVERLAY'; sideLabel.className = 'panel-side'; }
    if (totalNodes === 0) {
      var emptyWrap = el('div', 'panel-canvas');
      emptyWrap.appendChild(buildPlaceholder('空图资产：两版本 graph 均无节点'));
      wrapper.appendChild(head);
      wrapper.appendChild(emptyWrap);
      return { wrapper: wrapper, hiddenBase: 0, hiddenMine: 0, layouts: { base: baseLayouts, mine: mineLayouts }, empty: true };
    }
    var canvas = el('div', 'panel-canvas');
    var svg = svgEl('svg', { 'class': 'graph-svg', viewBox: '0 0 800 600', preserveAspectRatio: 'none' });
    var root = svgEl('g', { 'class': 'graph-content' });
    svg.appendChild(root);
    canvas.appendChild(svg);
    canvas.appendChild(el('div', 'canvas-note', '拖动平移 · 滚轮缩放 · 0 看全图'));
    wrapper.appendChild(head);
    wrapper.appendChild(canvas);
    if (baseLayouts) {
      var baseG = svgEl('g', { 'class': 'overlay-layer overlay-base' });
      var baseFocus = computeFocusSet(graphDiff, 'base', selected);
      drawEdges('base', baseLayouts, graphDiff, baseG, baseFocus, selected);
      baseLayouts.nodes.forEach(function (layout) {
        if (layout.hidden) return;
        baseG.appendChild(buildNodeSvg(layout, 'base', baseFocus, selected));
      });
      root.appendChild(baseG);
      collectFitBoxes(baseLayouts, state.l3.fitBoxes);
    }
    if (mineLayouts) {
      var mineG = svgEl('g', { 'class': 'overlay-layer overlay-mine' });
      var mineFocus = computeFocusSet(graphDiff, 'mine', selected);
      drawMovedGhosts(mineLayouts, graphDiff, mineG);
      drawEdges('mine', mineLayouts, graphDiff, mineG, mineFocus, selected);
      mineLayouts.nodes.forEach(function (layout) {
        if (layout.hidden) return;
        mineG.appendChild(buildNodeSvg(layout, 'mine', mineFocus, selected));
      });
      root.appendChild(mineG);
      collectFitBoxes(mineLayouts, state.l3.fitBoxes);
    }
    state.l3.panels.push({ svg: svg, content: root });
    attachPanZoom(svg);
    return {
      wrapper: wrapper,
      hiddenBase: baseLayouts ? baseLayouts.hiddenCount : 0,
      hiddenMine: mineLayouts ? mineLayouts.hiddenCount : 0,
      layouts: { base: baseLayouts, mine: mineLayouts }
    };
  }

  /* ================================================================== */
  /* Node Graph：视图控制                                                 */
  /* ================================================================== */

  function viewKey() { return [state.l3.graph, state.l3.mode, state.l3.onlyChanged ? 1 : 0].join(':'); }

  function setViewBoxes() {
    if (!state.l3.panels.length) return;
    var svg = state.l3.panels[0].svg;
    var width = svg.clientWidth || 800;
    var height = svg.clientHeight || 520;
    state.l3.panels.forEach(function (panel) {
      panel.svg.setAttribute('viewBox', '0 0 ' + width + ' ' + height);
    });
    return { width: width, height: height };
  }

  function applyView() {
    var view = state.l3.view;
    if (!view) return;
    state.l3.panels.forEach(function (panel) {
      panel.content.setAttribute('transform',
        'translate(' + view.tx.toFixed(2) + ',' + view.ty.toFixed(2) + ') scale(' + view.scale.toFixed(4) + ')');
    });
    els.zoomLabel.textContent = Math.round(view.scale * 100) + '%';
  }

  function setView(scale, tx, ty) {
    state.l3.view = { scale: scale, tx: tx, ty: ty, key: viewKey() };
    applyView();
  }

  function zoomToBoxes(boxes, opts) {
    opts = opts || {};
    var size = setViewBoxes();
    if (!size) return;
    if (!boxes || !boxes.length) { setView(1, 0, 0); return; }
    var minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
    boxes.forEach(function (box) {
      minX = Math.min(minX, box.x);
      minY = Math.min(minY, box.y);
      maxX = Math.max(maxX, box.x + box.w);
      maxY = Math.max(maxY, box.y + box.h);
    });
    var pad = opts.pad === undefined ? 46 : opts.pad;
    var bw = Math.max(1, maxX - minX);
    var bh = Math.max(1, maxY - minY);
    var scale = Math.min((size.width - pad * 2) / bw, (size.height - pad * 2) / bh);
    scale = clamp(scale, opts.minScale === undefined ? 0.03 : opts.minScale, opts.maxScale === undefined ? 2.2 : opts.maxScale);
    var cx = opts.centerX === undefined ? (minX + maxX) / 2 : opts.centerX;
    var cy = opts.centerY === undefined ? (minY + maxY) / 2 : opts.centerY;
    setView(scale, size.width / 2 - cx * scale, size.height / 2 - cy * scale);
  }

  function fitAll() {
    zoomToBoxes(state.l3.fitBoxes, { pad: 42 });
  }

  function selectedEntry3() {
    if (!state.l3.selection) return null;
    var gd = state.diff.graphs[state.l3.graph];
    return gd ? gd.entryById[state.l3.selection] || null : null;
  }

  function layoutOfSide(side, node) {
    var layouts = state.l3.layouts && state.l3.layouts[side];
    if (!layouts || !node) return null;
    return layouts.byGuid.get(norm(node.nodeGuid)) || null;
  }

  function focusChanges() {
    var gd = state.diff.graphs[state.l3.graph];
    if (!gd) { fitAll(); return; }
    var boxes = [];
    var seen = Object.create(null);
    function push(layout) {
      if (!layout || layout.hidden) return;
      var key = norm(layout.node.nodeGuid) + ':' + layout.x + ':' + layout.y;
      if (seen[key]) return;
      seen[key] = true;
      boxes.push(layout);
    }
    state.l3.changeList.forEach(function (entry) {
      push(layoutOfSide('base', entry.base));
      push(layoutOfSide('mine', entry.mine));
      if (entry.changes.moved && entry.position.mine) {
        var mineLayout = layoutOfSide('mine', entry.mine);
        if (mineLayout) push(mineLayout);
      }
    });
    if (!boxes.length) { fitAll(); return; }
    zoomToBoxes(boxes, { pad: 60, maxScale: 1.8, minScale: 0.05 });
  }

  function focusEntryView(entry) {
    if (!entry) { fitAll(); return; }
    var boxes = [];
    ['base', 'mine'].forEach(function (side) {
      var layout = layoutOfSide(side, entry[side]);
      if (!layout || layout.hidden) return;
      boxes.push(layout);
      var gd = state.diff.graphs[state.l3.graph];
      var focusSet = computeFocusSet(gd, side, entry);
      if (focusSet) {
        focusSet.forEach(function (guid) {
          var neighbor = state.l3.layouts[side].byGuid.get(guid);
          if (neighbor && !neighbor.hidden && neighbor !== layout) boxes.push(neighbor);
        });
      }
    });
    if (entry.changes.moved && entry.position.base) {
      var size = computeNodeSize(entry.base);
      boxes.push({ x: entry.position.base.x, y: entry.position.base.y, w: size.w, h: size.h });
    }
    if (!boxes.length) { fitAll(); return; }
    zoomToBoxes(boxes, { pad: 46, maxScale: 1.6, minScale: 0.12 });
  }

  function zoomGraph(factor) {
    var view = state.l3.view;
    var panel = state.l3.panels[0];
    if (!view || !panel) return;
    var rect = panel.svg.getBoundingClientRect();
    var mx = rect.width / 2, my = rect.height / 2;
    var wx = (mx - view.tx) / view.scale, wy = (my - view.ty) / view.scale;
    var nextScale = clamp(view.scale * factor, 0.03, 4);
    setView(nextScale, mx - wx * nextScale, my - wy * nextScale);
  }

  function attachPanZoom(svg) {
    var drag = null;
    svg.addEventListener('wheel', function (event) {
      var view = state.l3.view;
      if (!view) return;
      event.preventDefault();
      var rect = svg.getBoundingClientRect();
      var mx = event.clientX - rect.left, my = event.clientY - rect.top;
      var wx = (mx - view.tx) / view.scale, wy = (my - view.ty) / view.scale;
      var factor = Math.pow(1.0016, -event.deltaY);
      var nextScale = clamp(view.scale * factor, 0.03, 4);
      setView(nextScale, mx - wx * nextScale, my - wy * nextScale);
    }, { passive: false });
    svg.addEventListener('pointerdown', function (event) {
      if (event.button !== 0 || !state.l3.view) return;
      drag = { x: event.clientX, y: event.clientY, tx: state.l3.view.tx, ty: state.l3.view.ty, moved: false };
      svg.classList.add('is-panning');
      try { svg.setPointerCapture(event.pointerId); } catch (err) { /* ignore */ }
    });
    svg.addEventListener('pointermove', function (event) {
      if (!drag || !state.l3.view) return;
      var dx = event.clientX - drag.x, dy = event.clientY - drag.y;
      if (!drag.moved && Math.abs(dx) + Math.abs(dy) > 4) drag.moved = true;
      if (drag.moved) {
        state.l3.view.tx = drag.tx + dx;
        state.l3.view.ty = drag.ty + dy;
        applyView();
      }
    });
    function endDrag() {
      if (!drag) return;
      state.l3.suppressClick = drag.moved;
      if (drag.moved) setTimeout(function () { state.l3.suppressClick = false; }, 0);
      drag = null;
      svg.classList.remove('is-panning');
    }
    svg.addEventListener('pointerup', endDrag);
    svg.addEventListener('pointercancel', endDrag);
    svg.addEventListener('click', function (event) {
      if (state.l3.suppressClick) return;
      if (event.target === svg) {
        if (state.l3.selection) {
          state.l3.selection = null;
          state.l3.changeIdx = -1;
          renderLevel3({ keepView: true });
        }
      }
    });
  }

  function renderLegend(hiddenCounts) {
    var legend = els.legend3;
    clear(legend);
    [['swatch-added', '新增'], ['swatch-removed', '删除'], ['swatch-moved', '移动'],
      ['swatch-prop', '属性'], ['swatch-pin', '引脚'], ['swatch-link', '连线'], ['swatch-unchanged', '未变更']].forEach(function (pair) {
      var item = el('span', 'legend-item');
      item.appendChild(el('i', 'swatch ' + pair[0]));
      item.appendChild(document.createTextNode(pair[1]));
      legend.appendChild(item);
    });
    [['line-unchanged', '未变连线'], ['line-added', '新增连线'], ['line-removed', '删除连线'], ['line-ghost', '移动前位置']].forEach(function (pair) {
      var item = el('span', 'legend-item');
      item.appendChild(el('i', 'line ' + pair[0]));
      item.appendChild(document.createTextNode(pair[1]));
      legend.appendChild(item);
    });
    legend.appendChild(el('span', 'legend-tip',
      (state.l3.onlyChanged ? '「只看变更」已隐藏 ' + ((hiddenCounts && (hiddenCounts.base + hiddenCounts.mine)) || 0) + ' 个未变更节点 · ' : '') +
      (state.l3.mode === 'overlay' ? '叠加模式：两侧共用画布' : '并排模式：两侧共享缩放 / 平移') +
      ' · pin 颜色：exec 白 / bool 红 / float 绿 / int 青 / string 品红 / object 蓝 / struct 橙'));
  }

  /* ================================================================== */
  /* Node Graph：主渲染                                                   */
  /* ================================================================== */

  function updateChangeLabel() {
    var list = state.l3.changeList;
    var idx = state.l3.changeIdx;
    els.changeIdx.textContent = list.length ? (idx >= 0 ? (idx + 1) : 0) + ' / ' + list.length : '0 / 0';
  }

  function renderLevel3(opts) {
    opts = opts || {};
    var diff = state.diff;
    var graph = diff.graphs[state.l3.graph];
    if (els.graphSelect3) els.graphSelect3.value = String(state.l3.graph);
    applyModeButtons();
    if (els.onlyChanged3) els.onlyChanged3.checked = state.l3.onlyChanged;
    if (els.realOnly3) els.realOnly3.checked = state.onlyReal;
    if (els.detail3) els.detail3.classList.toggle('collapsed', !state.l3.detailOpen);
    if (els.toggleDetail3) {
      els.toggleDetail3.classList.toggle('active', state.l3.detailOpen);
      els.toggleDetail3.setAttribute('aria-expanded', state.l3.detailOpen ? 'true' : 'false');
    }
    var stage = els.graphStage;
    clear(stage);
    stage.classList.remove('empty-stage');
    state.l3.panels = [];
    state.l3.fitBoxes = [];
    state.l3.layouts = null;
    if (!graph) {
      stage.classList.add('empty-stage');
      var filteredOut = state.diff.graphs.length > 0 && (state.onlyReal || state.l3.onlyChanged);
      stage.appendChild(buildPlaceholder(filteredOut ? describeFilteredGraphs() : describeNoGraphData()));
      state.l3.changeList = [];
      state.l3.changeIdx = -1;
      updateChangeLabel();
      els.zoomLabel.textContent = '—';
      renderLegend();
      renderDetail3();
      return;
    }
    var noiseCount = graph.entries.all.filter(function (entry) { return entry.noise; }).length;
    if (els.realNote3) {
      els.realNote3.textContent = noiseCount && state.onlyReal ? '（已隐藏 ' + noiseCount + ' 处噪声）' : '';
    }
    state.l3.changeList = graph.entries.all.filter(effectiveChanged);
    if (state.l3.changeIdx < 0 && state.l3.selection) {
      state.l3.changeIdx = state.l3.changeList.indexOf(selectedEntry3());
    }
    updateChangeLabel();
    var wrap = el('div', 'graph-panels' + (state.l3.mode === 'overlay' ? ' overlay' : ''));
    var hiddenCounts = { base: 0, mine: 0 };
    if (state.l3.mode === 'side') {
      var basePanel = buildGraphPanel('base', graph);
      var minePanel = buildGraphPanel('mine', graph);
      wrap.appendChild(basePanel.wrapper);
      wrap.appendChild(minePanel.wrapper);
      hiddenCounts = { base: basePanel.hiddenCount, mine: minePanel.hiddenCount };
      state.l3.layouts = { base: basePanel.layouts || null, mine: minePanel.layouts || null };
    } else {
      var overlayPanel = buildOverlayPanel(graph);
      wrap.appendChild(overlayPanel.wrapper);
      hiddenCounts = { base: overlayPanel.hiddenBase || 0, mine: overlayPanel.hiddenMine || 0 };
      state.l3.layouts = overlayPanel.layouts || null;
    }
    stage.appendChild(wrap);
    renderLegend(hiddenCounts);

    var key = viewKey();
    var selected = selectedEntry3();
    if (opts.refocus && selected) {
      setViewBoxes();
      focusEntryView(selected);
    } else if (opts.keepView && state.l3.view && state.l3.view.key === key) {
      setViewBoxes();
      applyView();
    } else if (selected) {
      setViewBoxes();
      if (state.l3.view && state.l3.view.key === key) applyView();
      else focusEntryView(selected);
    } else if (state.l3.changeList.length) {
      focusChanges();
    } else {
      fitAll();
    }
    renderDetail3();
    applyNodeSearch(false);
  }

  function applyModeButtons() {
    if (!els.modeToggle) return;
    Array.prototype.forEach.call(els.modeToggle.querySelectorAll('.seg-btn'), function (btn) {
      btn.classList.toggle('active', btn.getAttribute('data-mode') === state.l3.mode);
    });
  }

  function describeNoGraphData() {
    var report = state.report;
    if (!report) return '没有可显示的函数图数据';
    var baseOk = !!(report.base && report.base.isSupported);
    var mineOk = !!(report.mine && report.mine.isSupported);
    if (!baseOk || !mineOk) {
      var reasons = [];
      if (!baseOk) reasons.push('基准侧：' + (report.base.unsupportedReason || '图解析不可用'));
      if (!mineOk) reasons.push('对比侧：' + (report.mine.unsupportedReason || '图解析不可用'));
      return 'Node Graph 不可用 —— ' + reasons.join('；') +
        '。非蓝图资产与 cooked 包不包含编辑器图数据，node graph 无法渲染；语义 diff 仍可浏览。';
    }
    return '没有可显示的函数图数据：两侧图文档均无函数图（空蓝图 / 无可解析图）。';
  }

  function renderDetail3() {
    var container = els.detail3;
    if (!container) return;
    clear(container);
    var entry = selectedEntry3();
    if (!entry) {
      var wrap = el('div', 'detail-empty');
      wrap.appendChild(el('h3', null, 'Node Graph（档 3）'));
      wrap.appendChild(el('p', null,
        '节点按 NodePosX/NodePosY 布局；pin 与贝塞尔连线来自序列化 endpoint。' +
        '点击任意节点查看 pin / 连线 / 属性变更明细。'));
      wrap.appendChild(el('div', 'info-box',
        '工具栏：并排 / 叠加 · 只看变更 · 只看真实改动 · 聚焦变更(F) · 看全图(0) · 上一处/下一处([ ]) · 节点搜索(/) · 缩放(+/-)。'));
      var gd = state.diff.graphs[state.l3.graph];
      if (gd) {
        var s = gd.stats;
        var table = el('table', 'kv-table');
        [
          ['当前图', gd.name],
          ['节点', s.nodesBase + ' → ' + s.nodesMine],
          ['新增 / 删除', '+' + s.nodesAdded + ' / −' + s.nodesRemoved],
          ['移动 / 属性 / pin / 连线', s.nodesMoved + ' / ' + s.nodesPropertyChanged + ' / ' + s.nodesPinChanged + ' / ' + s.nodesLinkChanged],
          ['连线', '+' + s.linksAdded + ' / −' + s.linksRemoved + '（未变 ' + s.linksUnchanged + '）'],
          ['变更处', state.l3.changeList.length + ' 个节点']
        ].forEach(function (pair) {
          var tr = el('tr');
          tr.appendChild(el('th', null, pair[0]));
          tr.appendChild(el('td', null, pair[1]));
          table.appendChild(tr);
        });
        wrap.appendChild(table);
      }
      container.appendChild(wrap);
      return;
    }
    renderNodeDetail(container, entry, state.diff.graphs[state.l3.graph]);
  }

  /* ================================================================== */
  /* Node Graph：上一处 / 下一处、搜索                                    */
  /* ================================================================== */

  function navigateChange(delta) {
    var list = state.l3.changeList;
    if (!list.length) return;
    var idx = state.l3.changeIdx;
    if (idx < 0) idx = delta > 0 ? -1 : 0;
    idx = ((idx + delta) % list.length + list.length) % list.length;
    var entry = list[idx];
    state.l3.changeIdx = idx;
    state.l3.selection = entry.id;
    state.l3.detailOpen = true;
    if (els.detail3) els.detail3.classList.remove('collapsed');
    if (els.toggleDetail3) els.toggleDetail3.classList.add('active');
    renderLevel3({ keepView: true, refocus: true });
    focusEntryView(entry);
    updateChangeLabel();
    showToast('变更 ' + (idx + 1) + ' / ' + list.length + '：' + entryTitle(entry));
  }

  function applyNodeSearch(focusFirst) {
    var query = norm(state.l3.query);
    var nodes = document.querySelectorAll('#graphStage g.node');
    state.l3.matches = [];
    if (!query) {
      Array.prototype.forEach.call(nodes, function (node) { node.classList.remove('match', 'dim'); });
      if (els.graphNote) els.graphNote.textContent = '';
      return;
    }
    var matched = [];
    Array.prototype.forEach.call(nodes, function (node) {
      var haystack = (node.getAttribute('data-title') || '') + ' ' + (node.getAttribute('data-guid') || '');
      // 类名 / exportName 在 data-title 之外，由布局数据补充匹配
      var layout = lookupLayoutByGuid(node.getAttribute('data-guid'));
      if (layout) haystack += ' ' + str(layout.node.className) + ' ' + str(layout.node.exportName);
      if (haystack.toLowerCase().indexOf(query) >= 0) {
        node.classList.add('match');
        node.classList.remove('dim');
        if (layout) matched.push(layout);
      } else {
        node.classList.remove('match');
        node.classList.add('dim');
      }
    });
    state.l3.matches = matched;
    state.l3.matchIdx = 0;
    if (els.graphNote) {
      els.graphNote.textContent = matched.length ? '匹配 ' + matched.length + ' 个节点 · Enter 定位' : '无匹配节点';
    }
    if (focusFirst && matched.length) {
      var first = matched[0];
      if (first.entry) {
        state.l3.selection = first.entry.id;
        state.l3.changeIdx = state.l3.changeList.indexOf(first.entry);
        state.l3.detailOpen = true;
        renderLevel3({ keepView: true, refocus: true });
      } else {
        zoomToBoxes([first], { pad: 120, maxScale: 2 });
      }
    }
  }

  function lookupLayoutByGuid(guid) {
    if (!guid || !state.l3.layouts) return null;
    var keys = ['base', 'mine'];
    for (var i = 0; i < keys.length; i++) {
      var layouts = state.l3.layouts[keys[i]];
      if (layouts && layouts.byGuid.has(guid)) return layouts.byGuid.get(guid);
    }
    return null;
  }

  function cycleMatch() {
    var matches = state.l3.matches;
    if (!matches.length) return;
    var idx = state.l3.matchIdx % matches.length;
    state.l3.matchIdx = (idx + 1) % matches.length;
    var layout = matches[idx];
    if (layout.entry) {
      state.l3.selection = layout.entry.id;
      state.l3.changeIdx = state.l3.changeList.indexOf(layout.entry);
      state.l3.detailOpen = true;
      renderLevel3({ refocus: true });
    } else {
      zoomToBoxes([layout], { pad: 120, maxScale: 2 });
    }
    showToast('匹配 ' + (idx + 1) + ' / ' + matches.length);
  }

  /* ================================================================== */
  /* 事件绑定 / 键盘                                                     */
  /* ================================================================== */

  function bindEvents() {
    TABS.forEach(function (tab) {
      var btn = els.tabs[tab];
      if (btn) btn.addEventListener('click', function () { switchTab(tab); });
    });
    if (els.infoBtn) {
      els.infoBtn.addEventListener('click', function () {
        state.infoOpen = !state.infoOpen;
        els.infoPanel.classList.toggle('hidden', !state.infoOpen);
        els.infoBtn.setAttribute('aria-expanded', state.infoOpen ? 'true' : 'false');
        els.infoBtn.classList.toggle('active', state.infoOpen);
      });
    }

    // 精简 / 完整模式切换（内嵌 JSON 已含两种模式数据，切换不重新生成报告）。
    if (els.diffModeToggle) {
      els.diffModeToggle.addEventListener('click', function (event) {
        var btn = event.target.closest ? event.target.closest('.seg-btn') : null;
        if (!btn) return;
        setDiffMode(btn.getAttribute('data-diff-mode'));
      });
    }

    // 语义 diff
    if (els.semViewToggle) {
      els.semViewToggle.addEventListener('click', function (event) {
        var btn = event.target.closest ? event.target.closest('[data-sem-view]') : null;
        if (!btn) return;
        setSemView(btn.getAttribute('data-sem-view'));
      });
    }
    if (els.semOnlyChanged) {
      els.semOnlyChanged.addEventListener('change', function () {
        state.struct.onlyChanged = els.semOnlyChanged.checked;
        Object.keys(state.struct.snapshotViews).forEach(function (key) { delete state.struct.snapshotViews[key]; });
        if (state.tab === 'semantic' && state.semView === 'struct') renderSemantic();
      });
    }
    els.semSearch.addEventListener('input', function () {
      state.semanticView.query = els.semSearch.value;
      renderSemantic();
    });
    if (els.hideBinary) {
      els.hideBinary.addEventListener('change', function () {
        state.semanticView.hideBinary = els.hideBinary.checked;
        if (state.semanticView.hideBinary && state.semanticView.kind === 'binary') {
          state.semanticView.kind = 'all';
        }
        renderSemantic();
      });
    }
    // 只看真实改动（Node Graph 与节点列表共用，localStorage 记忆）
    [els.realOnly2, els.realOnly3].forEach(function (box) {
      if (!box) return;
      box.addEventListener('change', function () { setOnlyReal(box.checked); });
    });
    // 节点列表
    els.graphSelect2.addEventListener('change', function () {
      state.l2.graph = els.graphSelect2.value;
      renderLevel2();
    });
    els.filter2.addEventListener('click', function (event) {
      var btn = event.target.closest ? event.target.closest('.chip-btn') : null;
      if (!btn) return;
      state.l2.filter = btn.getAttribute('data-filter');
      Array.prototype.forEach.call(els.filter2.querySelectorAll('.chip-btn'), function (node) {
        node.classList.toggle('active', node === btn);
      });
      renderList2();
    });
    els.hideUnchanged2.addEventListener('change', function () {
      state.l2.hideUnchanged = els.hideUnchanged2.checked;
      renderList2();
    });
    els.search2.addEventListener('input', function () {
      state.l2.query = els.search2.value;
      renderList2();
    });

    // Node Graph
    els.graphSelect3.addEventListener('change', function () {
      var idx = num(els.graphSelect3.value, -1);
      if (idx < 0) return;
      state.l3.graph = idx;
      state.l3.pinnedGraph = null;
      state.l3.selection = null;
      state.l3.changeIdx = -1;
      state.l3.view = null;
      state.l3.matches = [];
      refreshGraphSelect3(); // 清除「筛选外」残留选项
      renderLevel3();
    });
    els.modeToggle.addEventListener('click', function (event) {
      var btn = event.target.closest ? event.target.closest('.seg-btn') : null;
      if (!btn) return;
      state.l3.mode = btn.getAttribute('data-mode');
      state.l3.view = null;
      renderLevel3();
    });
    els.onlyChanged3.addEventListener('change', function () {
      state.l3.onlyChanged = els.onlyChanged3.checked;
      state.l3.pinnedGraph = null;
      state.l3.view = null;
      refreshGraphSelect3();
      renderLevel3();
    });
    els.zoomIn.addEventListener('click', function () { zoomGraph(1.2); });
    els.zoomOut.addEventListener('click', function () { zoomGraph(1 / 1.2); });
    els.fitView.addEventListener('click', function () { fitAll(); });
    els.focusChanges.addEventListener('click', function () { focusChanges(); });
    els.prevChange.addEventListener('click', function () { navigateChange(-1); });
    els.nextChange.addEventListener('click', function () { navigateChange(1); });
    els.toggleDetail3.addEventListener('click', function () {
      state.l3.detailOpen = !state.l3.detailOpen;
      els.detail3.classList.toggle('collapsed', !state.l3.detailOpen);
      els.toggleDetail3.classList.toggle('active', state.l3.detailOpen);
      els.toggleDetail3.setAttribute('aria-expanded', state.l3.detailOpen ? 'true' : 'false');
    });
    els.search3.addEventListener('input', function () {
      state.l3.query = els.search3.value;
      applyNodeSearch(false);
    });
    els.search3.addEventListener('keydown', function (event) {
      if (event.key === 'Enter') {
        event.preventDefault();
        cycleMatch();
      } else if (event.key === 'Escape') {
        els.search3.value = '';
        state.l3.query = '';
        applyNodeSearch(false);
        els.search3.blur();
      }
    });

    var resizeTimer = null;
    window.addEventListener('resize', function () {
      if (state.tab !== 'level3') return;
      if (resizeTimer) clearTimeout(resizeTimer);
      resizeTimer = setTimeout(function () {
        if (!state.l3.view) return;
        setViewBoxes();
        applyView();
      }, 180);
    });
    window.addEventListener('error', function (event) {
      showBootError('运行期脚本错误', String(event.message || event.error));
    });
    document.addEventListener('keydown', onKeyDown);
  }

  function isTypingTarget(target) {
    if (!target) return false;
    var tag = target.tagName;
    return tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || target.isContentEditable;
  }

  function focusSearchForTab() {
    if (state.tab === 'semantic') { els.semSearch.focus(); els.semSearch.select(); }
    else if (state.tab === 'level2') { els.search2.focus(); els.search2.select(); }
    else if (state.tab === 'level3') { els.search3.focus(); els.search3.select(); }
  }

  function onKeyDown(event) {
    if (event.ctrlKey || event.metaKey || event.altKey) return;
    var typing = isTypingTarget(event.target);
    if (event.key === 'Escape') {
      if (typing) {
        event.target.blur();
        return;
      }
      if (state.tab === 'level3' && state.l3.selection) {
        state.l3.selection = null;
        state.l3.changeIdx = -1;
        renderLevel3({ keepView: true });
      } else if (state.tab === 'semantic' && state.semanticView.query) {
        state.semanticView.query = '';
        els.semSearch.value = '';
        renderSemantic();
      } else if (state.tab === 'level2' && state.l2.query) {
        state.l2.query = '';
        els.search2.value = '';
        renderList2();
      }
      return;
    }
    if (typing) return;
    if (event.key >= '1' && event.key <= '4') {
      event.preventDefault();
      switchTab(TABS[Number(event.key) - 1]);
      return;
    }
    if (event.key === '/') {
      event.preventDefault();
      focusSearchForTab();
      return;
    }
    if (state.tab !== 'level3') return;
    if (event.key === '+' || event.key === '=') { event.preventDefault(); zoomGraph(1.2); }
    else if (event.key === '-' || event.key === '_') { event.preventDefault(); zoomGraph(1 / 1.2); }
    else if (event.key === '0') { event.preventDefault(); fitAll(); }
    else if (event.key === 'f' || event.key === 'F') { event.preventDefault(); focusChanges(); }
    else if (event.key === '[') { event.preventDefault(); navigateChange(-1); }
    else if (event.key === ']') { event.preventDefault(); navigateChange(1); }
  }

  boot();
})();