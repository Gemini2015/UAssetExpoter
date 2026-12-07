/*!
 * diff.js — Blueprint Graph JSON diff engine (POC)
 * ------------------------------------------------------------------
 * 输入：两份符合 artifacts/blueprint-diff-poc/CONTRACT.md §2 的 graph-dump JSON。
 * 输出：按 graph 分组的节点/pin/连线差异，供档 2（节点列表）与档 3（node graph）
 *       两个视图渲染。本文件不依赖 DOM，可在浏览器（window.BPDiff）与 Node
 *       （require('./diff.js')）中运行，便于单元测试。
 *
 * 匹配策略（契约要求）：
 *   节点：nodeGuid → exportName → className+position → className+title（最后一级为兜底）
 *   引脚：pinGuid → name+direction → name
 *   图：  name → graphGuid
 *
 * 变更分类：
 *   added / removed / moved / propertyChanged / pinChanged / linkChanged
 * 其中 title 差异标记为启发式（heuristic），不计入 propertyChanged，避免解析器
 * 标题启发式噪音污染节点级结论。
 */
(function (root, factory) {
  'use strict';
  if (typeof module === 'object' && module.exports) {
    module.exports = factory();
  } else {
    root.BPDiff = factory();
  }
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';

  var ENGINE_VERSION = '1.0.0';

  /* ------------------------------------------------------------------ */
  /* 基础工具                                                             */
  /* ------------------------------------------------------------------ */

  function isObj(v) {
    return v !== null && typeof v === 'object' && !Array.isArray(v);
  }

  function asArr(v) {
    return Array.isArray(v) ? v : [];
  }

  function str(v) {
    return v === null || v === undefined ? '' : String(v);
  }

  function num(v, dflt) {
    var n = Number(v);
    return Number.isFinite(n) ? n : (dflt || 0);
  }

  function normGuid(v) {
    return v ? String(v).trim().toLowerCase() : '';
  }

  /** 确定性序列化，用于稳定的深比较。 */
  function stable(v) {
    if (v === null || v === undefined) return v;
    if (Array.isArray(v)) return v.map(stable);
    if (typeof v === 'object') {
      var out = {};
      Object.keys(v).sort().forEach(function (k) { out[k] = stable(v[k]); });
      return out;
    }
    return v;
  }

  function valueKey(v) {
    return JSON.stringify(stable(v));
  }

  function hasOwn(obj, key) {
    return Object.prototype.hasOwnProperty.call(obj, key);
  }

  /* ------------------------------------------------------------------ */
  /* 节点 / pin 归一化                                                    */
  /* ------------------------------------------------------------------ */

  function nodePosition(node) {
    if (!isObj(node)) return { x: 0, y: 0 };
    if (isObj(node.position)) {
      return { x: num(node.position.x), y: num(node.position.y) };
    }
    var props = isObj(node.properties) ? node.properties : {};
    return { x: num(props.NodePosX), y: num(props.NodePosY) };
  }

  function nodeTitle(node) {
    if (!isObj(node)) return '';
    return str(node.title) || str(node.exportName) || str(node.className) || '(node)';
  }

  function pinName(pin) {
    return str(pin && (pin.friendlyName || pin.name)) || '(unnamed)';
  }

  function pinIdentity(pin) {
    if (!isObj(pin)) return '?';
    var g = normGuid(pin.pinGuid);
    if (g) return 'guid:' + g;
    return 'name:' + str(pin.name) + '|' + str(pin.direction);
  }

  function boolField(pin, field) {
    return pin && pin[field] === true;
  }

  /** 引脚语义字段（参与 pinChanged 判定）。 */
  var PIN_SEMANTIC = ['name', 'direction', 'category', 'subCategory', 'containerType', 'defaultValue', 'defaultObject'];
  /** 引脚显示元数据（展示用；差异只计入 pinMetadataOnly 噪声）。 */
  var PIN_METADATA = ['friendlyName', 'isHidden', 'isNotConnectable'];
  var NUMERIC_TEXT = /^[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?$/;

  /** 引脚值归一化：""/"None" 等价；数值文本按数值归一（"0"/"0.000000"、"1.0"/"1" 等价）。 */
  function normPinValue(value) {
    var text = str(value).trim();
    if (!text || text.toLowerCase() === 'none') return '';
    if (NUMERIC_TEXT.test(text)) {
      var number = Number(text);
      if (Number.isFinite(number)) return String(number === 0 ? 0 : number);
    }
    return text;
  }

  function pinFieldValue(pin, field) {
    if (!isObj(pin)) return undefined;
    if (field === 'isHidden' || field === 'isNotConnectable') return boolField(pin, field);
    if (field === 'defaultValue' || field === 'defaultObject') return normPinValue(pin[field]);
    return str(pin[field]);
  }

  var NODE_PROPERTY_IGNORE = { NodePosX: true, NodePosY: true };

  function summarizePin(pin, node) {
    return {
      name: str(pin.name),
      friendlyName: str(pin.friendlyName),
      displayName: pinName(pin),
      direction: str(pin.direction),
      category: str(pin.category),
      subCategory: str(pin.subCategory),
      containerType: str(pin.containerType),
      defaultValue: str(pin.defaultValue),
      defaultObject: str(pin.defaultObject),
      isHidden: boolField(pin, 'isHidden'),
      isNotConnectable: boolField(pin, 'isNotConnectable'),
      pinGuid: normGuid(pin.pinGuid),
      linkCount: Array.isArray(pin && pin.links) ? pin.links.length : 0,
      nodeTitle: node ? nodeTitle(node) : ''
    };
  }

  /* ------------------------------------------------------------------ */
  /* 匹配                                                                 */
  /* ------------------------------------------------------------------ */

  /**
   * 通用两阶段匹配：按 keyFn 生成 key，对每个 mine 元素取最早未使用的 base 元素。
   * 返回 { pairs: [{baseIndex, mineIndex, strategy}], unmatchedBase, unmatchedMine }
   */
  function matchByKeys(baseItems, mineItems, passes) {
    var baseUsed = new Array(baseItems.length);
    var mineUsed = new Array(mineItems.length);
    var i;
    for (i = 0; i < baseItems.length; i++) baseUsed[i] = false;
    for (i = 0; i < mineItems.length; i++) mineUsed[i] = false;

    var pairs = [];
    var strategyCounts = {};

    for (var p = 0; p < passes.length; p++) {
      var pass = passes[p];
      var buckets = new Map();
      for (i = 0; i < baseItems.length; i++) {
        if (baseUsed[i]) continue;
        var bk = pass.key(baseItems[i], i);
        if (bk === null || bk === undefined) continue;
        if (!buckets.has(bk)) buckets.set(bk, []);
        buckets.get(bk).push(i);
      }
      if (buckets.size === 0) continue;
      for (var j = 0; j < mineItems.length; j++) {
        if (mineUsed[j]) continue;
        var mk = pass.key(mineItems[j], j);
        if (mk === null || mk === undefined) continue;
        var list = buckets.get(mk);
        if (!list || list.length === 0) continue;
        var bi = list.shift();
        baseUsed[bi] = true;
        mineUsed[j] = true;
        pairs.push({ baseIndex: bi, mineIndex: j, strategy: pass.name });
        strategyCounts[pass.name] = (strategyCounts[pass.name] || 0) + 1;
      }
    }

    var unmatchedBase = [];
    var unmatchedMine = [];
    for (i = 0; i < baseItems.length; i++) if (!baseUsed[i]) unmatchedBase.push(i);
    for (i = 0; i < mineItems.length; i++) if (!mineUsed[i]) unmatchedMine.push(i);

    // 按 base 顺序稳定输出
    pairs.sort(function (a, b) { return a.baseIndex - b.baseIndex; });
    return { pairs: pairs, unmatchedBase: unmatchedBase, unmatchedMine: unmatchedMine, strategyCounts: strategyCounts };
  }

  function matchNodes(baseNodes, mineNodes) {
    return matchByKeys(baseNodes, mineNodes, [
      {
        name: 'nodeGuid',
        key: function (n) { var g = normGuid(n && n.nodeGuid); return g || null; }
      },
      {
        name: 'exportName',
        key: function (n) { return str(n && n.exportName) || null; }
      },
      {
        name: 'className+position',
        key: function (n) {
          var cls = str(n && n.className);
          if (!cls) return null;
          var p = nodePosition(n);
          return cls + '@' + p.x + ',' + p.y;
        }
      },
      {
        name: 'className+title',
        key: function (n) {
          var cls = str(n && n.className);
          var t = str(n && n.title);
          if (!cls || !t) return null;
          return cls + '#' + t;
        }
      }
    ]);
  }

  function matchPins(basePins, minePins) {
    return matchByKeys(basePins, minePins, [
      {
        name: 'pinGuid',
        key: function (p) { var g = normGuid(p && p.pinGuid); return g || null; }
      },
      {
        name: 'name+direction',
        key: function (p) {
          var n = str(p && p.name);
          if (!n) return null;
          return n + '|' + str(p && p.direction);
        }
      },
      {
        name: 'name',
        key: function (p) { return str(p && p.name) || null; }
      }
    ]);
  }

  /* ------------------------------------------------------------------ */
  /* 属性 / pin 差异                                                      */
  /* ------------------------------------------------------------------ */

  function diffPropertyMaps(baseProps, mineProps) {
    var b = isObj(baseProps) ? baseProps : {};
    var m = isObj(mineProps) ? mineProps : {};
    var keys = Object.create(null);
    Object.keys(b).forEach(function (k) { keys[k] = true; });
    Object.keys(m).forEach(function (k) { keys[k] = true; });

    var out = [];
    Object.keys(keys).sort().forEach(function (k) {
      if (NODE_PROPERTY_IGNORE[k]) return;
      var hb = hasOwn(b, k);
      var hm = hasOwn(m, k);
      if (!hb) {
        out.push({ key: k, status: 'added', base: undefined, mine: m[k] });
      } else if (!hm) {
        out.push({ key: k, status: 'removed', base: b[k], mine: undefined });
      } else if (valueKey(b[k]) !== valueKey(m[k])) {
        out.push({ key: k, status: 'changed', base: b[k], mine: m[k] });
      }
    });
    return out;
  }

  function diffPinsOfPair(baseNode, mineNode) {
    var basePins = asArr(baseNode && baseNode.pins);
    var minePins = asArr(mineNode && mineNode.pins);
    var result = matchPins(basePins, minePins);

    var added = result.unmatchedMine.map(function (idx) {
      return summarizePin(minePins[idx], mineNode);
    });
    var removed = result.unmatchedBase.map(function (idx) {
      return summarizePin(basePins[idx], baseNode);
    });
    var changed = [];
    var metadata = [];
    result.pairs.forEach(function (pair) {
      var bp = basePins[pair.baseIndex];
      var mp = minePins[pair.mineIndex];
      var changes = [];
      var displayChanges = [];
      [PIN_SEMANTIC, PIN_METADATA].forEach(function (fields, isMetadata) {
        fields.forEach(function (field) {
          var bv = pinFieldValue(bp, field);
          var mv = pinFieldValue(mp, field);
          if (valueKey(bv) === valueKey(mv)) return;
          (isMetadata ? displayChanges : changes).push({ field: field, base: bv, mine: mv });
        });
      });
      if (changes.length) {
        changed.push({
          pin: summarizePin(mp, mineNode),
          basePin: summarizePin(bp, baseNode),
          changes: changes,
          strategy: pair.strategy
        });
      }
      if (displayChanges.length) {
        metadata.push({ pin: summarizePin(mp, mineNode), changes: displayChanges, displayOnly: true });
      }
    });

    return {
      added: added,
      removed: removed,
      changed: changed,
      // 仅显示元数据差异：语义上不构成 pin 变化，归入噪声 pinMetadataOnly。
      metadata: metadata,
      metadataCount: metadata.length,
      pinCountBase: basePins.length,
      pinCountMine: minePins.length,
      strategies: result.strategyCounts
    };
  }

  /* ------------------------------------------------------------------ */
  /* 连线收集与比较                                                        */
  /* ------------------------------------------------------------------ */

  function buildNodeIndex(graph) {
    var byGuid = new Map();
    asArr(graph && graph.nodes).forEach(function (node, idx) {
      var g = normGuid(node && node.nodeGuid);
      if (!g) return;
      if (!byGuid.has(g)) byGuid.set(g, { node: node, index: idx });
    });
    return byGuid;
  }

  function pinKeyOf(pin) {
    var guid = normGuid(pin && pin.pinGuid);
    return guid || (str(pin && pin.name) + '|' + str(pin && pin.direction));
  }

  /**
   * 每侧节点的逻辑身份表：匹配对用 `m:<baseIndex>`，未匹配节点用侧内身份；
   * pin 用 matchPins 配对结果 `p:<pairIndex>`，未匹配 pin 用 pin 身份 `x:`。
   * 连线 key 由两侧逻辑身份构成，GUID 漂移（配对仍成功）不会改变 key，
   * 避免把同一拓扑误报为 links added/removed。
   */
  function buildSideLogical(side, graph, ctx) {
    var entriesByNode = side === 'base' ? ctx.baseEntryByNode : ctx.mineEntryByNode;
    var result = new Map();
    asArr(graph && graph.nodes).forEach(function (node, nodeIdx) {
      var pins = asArr(node && node.pins);
      var entry = entriesByNode.get(node) || null;
      var nodeKey;
      var pinKeys;
      if (entry && entry.kind === 'matched') {
        nodeKey = 'm:' + entry.baseIndex;
        var pm = matchPins(asArr(entry.base && entry.base.pins), asArr(entry.mine && entry.mine.pins));
        var pinned = new Map();
        pm.pairs.forEach(function (pair, pairIdx) {
          pinned.set(side === 'base' ? pair.baseIndex : pair.mineIndex, 'p:' + pairIdx);
        });
        pinKeys = pins.map(function (pin, pinIdx) {
          return pinned.get(pinIdx) || ('x:' + pinKeyOf(pin));
        });
      } else {
        nodeKey = entry ? entry.logicalNodeKey : ('x:' + nodeIdx);
        pinKeys = pins.map(function (pin) { return 'x:' + pinKeyOf(pin); });
      }
      var byGuid = new Map();
      pins.forEach(function (pin, pinIdx) {
        var guid = normGuid(pin && pin.pinGuid);
        if (guid && !byGuid.has(guid)) byGuid.set(guid, pinIdx);
      });
      result.set(nodeIdx, { key: nodeKey, pins: pins, pinKeys: pinKeys, byGuid: byGuid, node: node });
    });
    return result;
  }

  function logicalEndpoint(logical, pinIdx) {
    var pin = logical.pins[pinIdx];
    return {
      nodeKey: logical.key,
      nodeGuid: normGuid(logical.node && logical.node.nodeGuid),
      exportName: str(logical.node && logical.node.exportName),
      pinGuid: normGuid(pin && pin.pinGuid),
      pinName: str(pin && pin.name),
      pinDisplay: pinName(pin),
      direction: str(pin && pin.direction),
      resolved: !!pin,
      node: logical.node,
      pin: pin
    };
  }

  function collectEdges(graph, side, ctx) {
    var logical = buildSideLogical(side, graph, ctx);
    var nodeIndex = side === 'base' ? ctx.baseNodeIndex : ctx.mineNodeIndex;
    var edges = [];
    var seen = Object.create(null);
    var dangling = 0;

    asArr(graph && graph.nodes).forEach(function (node, nodeIdx) {
      var own = logical.get(nodeIdx);
      asArr(node && node.pins).forEach(function (pin, pinIdx) {
        asArr(pin && pin.links).forEach(function (link) {
          var targetGuid = normGuid(link && link.nodeGuid);
          var targetInfo = targetGuid ? nodeIndex.get(targetGuid) : null;
          if (!targetInfo) { dangling++; return; }
          var other = logical.get(targetInfo.index);
          var refGuid = normGuid(link && link.pinGuid);
          var refIdx = refGuid && other.byGuid.has(refGuid) ? other.byGuid.get(refGuid) : -1;
          if (refIdx < 0) { dangling++; return; }
          var aKey = own.key + '::' + own.pinKeys[pinIdx];
          var bKey = other.key + '::' + other.pinKeys[refIdx];
          var key = aKey < bKey ? (aKey + '|' + bKey) : (bKey + '|' + aKey);
          if (seen[key]) return;
          seen[key] = true;

          var a = logicalEndpoint(own, pinIdx);
          var b = logicalEndpoint(other, refIdx);
          var source = a;
          var target = b;
          if (a.direction === 'input') { source = b; target = a; }
          else if (!a.direction && b.direction === 'input') { source = a; target = b; }

          edges.push({ key: key, side: side, status: side === 'base' ? 'removed' : 'added', a: a, b: b, source: source, target: target });
        });
      });
    });

    return { edges: edges, dangling: dangling, invalid: 0 };
  }

  function endpointDisplay(endpoint) {
    return {
      nodeGuid: endpoint.nodeGuid,
      exportName: endpoint.exportName,
      nodeTitle: nodeTitle(endpoint.node),
      nodeClass: str(endpoint.node && endpoint.node.className),
      pinName: endpoint.pinName,
      pinDisplay: endpoint.pinDisplay,
      pinGuid: endpoint.pinGuid,
      direction: endpoint.direction,
      resolved: endpoint.resolved
    };
  }

  function describeEdge(edge, entry) {
    var mineSide = edge.side === 'mine';
    var ownEndpoint = null;
    var otherEndpoint = null;
    if (edge.a.nodeKey === (mineSide ? entry.logicalNodeKey : entry.baseLogicalKey)) {
      ownEndpoint = edge.a;
      otherEndpoint = edge.b;
    } else if (edge.b.nodeKey === (mineSide ? entry.logicalNodeKey : entry.baseLogicalKey)) {
      ownEndpoint = edge.b;
      otherEndpoint = edge.a;
    } else {
      ownEndpoint = edge.a;
      otherEndpoint = edge.b;
    }
    return {
      key: edge.key,
      side: edge.side,
      status: edge.status,
      pin: ownEndpoint ? ownEndpoint.pinDisplay : '',
      pinDirection: ownEndpoint ? ownEndpoint.direction : '',
      other: endpointDisplay(otherEndpoint),
      own: endpointDisplay(ownEndpoint)
    };
  }

  function incidentKeySet(edges, logicalNodeKey) {
    var set = Object.create(null);
    edges.forEach(function (edge) {
      if (edge.a.nodeKey === logicalNodeKey || edge.b.nodeKey === logicalNodeKey) {
        set[edge.key] = true;
      }
    });
    return set;
  }

  /* ------------------------------------------------------------------ */
  /* 图差异                                                               */
  /* ------------------------------------------------------------------ */

  function diffGraphPair(baseGraph, mineGraph, status, options) {
    var baseNodes = asArr(baseGraph && baseGraph.nodes);
    var mineNodes = asArr(mineGraph && mineGraph.nodes);
    var graphName = str(baseGraph && baseGraph.name) || str(mineGraph && mineGraph.name) || '(unnamed graph)';
    var warnings = [];

    if (status === 'added') {
      return diffWholeGraphOnly(mineGraph, 'added', graphName);
    }
    if (status === 'removed') {
      return diffWholeGraphOnly(baseGraph, 'removed', graphName);
    }

    var nodeMatch = matchNodes(baseNodes, mineNodes);

    // 关键索引
    var baseNodeIndex = new Map();
    baseNodes.forEach(function (n, i) {
      var g = normGuid(n && n.nodeGuid);
      if (g && !baseNodeIndex.has(g)) baseNodeIndex.set(g, { node: n, index: i });
    });
    var mineNodeIndex = new Map();
    mineNodes.forEach(function (n, i) {
      var g = normGuid(n && n.nodeGuid);
      if (g && !mineNodeIndex.has(g)) mineNodeIndex.set(g, { node: n, index: i });
    });

    var baseEntryByIndex = new Map();
    var mineEntryByIndex = new Map();
    var entries = [];

    // 先建匹配节点条目，保证 pin 映射可用
    var pairByBaseIndex = new Map();
    nodeMatch.pairs.forEach(function (pair) { pairByBaseIndex.set(pair.baseIndex, pair); });

    // 匹配节点：先分配逻辑 key，order 稍后统一
    nodeMatch.pairs.forEach(function (pair) {
      var baseNode = baseNodes[pair.baseIndex];
      var mineNode = mineNodes[pair.mineIndex];
      var basePos = nodePosition(baseNode);
      var minePos = nodePosition(mineNode);

      var entry = {
        id: '',
        kind: 'matched',
        graphName: graphName,
        matchStrategy: pair.strategy,
        baseIndex: pair.baseIndex,
        mineIndex: pair.mineIndex,
        base: baseNode,
        mine: mineNode,
        // 逻辑身份使用匹配对（baseIndex），与 GUID 漂移解耦。
        baseLogicalKey: 'm:' + pair.baseIndex,
        logicalNodeKey: 'm:' + pair.baseIndex,
        position: {
          base: basePos,
          mine: minePos,
          delta: { dx: minePos.x - basePos.x, dy: minePos.y - basePos.y }
        },
        changes: {
          added: false, removed: false, moved: false, propertyChanged: false,
          pinChanged: false, linkChanged: false, nameChanged: false, metadataChanged: false
        },
        fieldDiffs: [],
        nameDiff: null,
        propertyDiffs: (options && options.ignoreProperties)
          ? []
          : diffPropertyMaps(baseNode && baseNode.properties, mineNode && mineNode.properties),
        heuristicDiffs: [],
        pinDiffs: null,
        linkDiffs: { added: [], removed: [], unchangedCount: 0 },
        noise: false,
        noiseReasons: [],
        baseIncident: Object.create(null),
        mineIncident: Object.create(null)
      };

      entry.changes.moved = basePos.x !== minePos.x || basePos.y !== minePos.y;

      // 类名变化计入语义属性；exportName 仅展示/匹配用，变化记为噪声 nameOnly。
      if (str(baseNode && baseNode.className) !== str(mineNode && mineNode.className)) {
        entry.fieldDiffs.push({
          field: 'className',
          base: str(baseNode && baseNode.className),
          mine: str(mineNode && mineNode.className)
        });
      }
      if (str(baseNode && baseNode.exportName) !== str(mineNode && mineNode.exportName)) {
        entry.nameDiff = { base: str(baseNode.exportName), mine: str(mineNode.exportName) };
        entry.changes.nameChanged = true;
      }
      if (str(baseNode && baseNode.title) !== str(mineNode && mineNode.title)) {
        entry.heuristicDiffs.push({
          field: 'title',
          heuristic: true,
          base: str(baseNode && baseNode.title),
          mine: str(mineNode && mineNode.title)
        });
      }

      entry.changes.propertyChanged = entry.fieldDiffs.length > 0 || entry.propertyDiffs.length > 0;
      entry.pinDiffs = diffPinsOfPair(baseNode, mineNode);
      entry.changes.pinChanged = entry.pinDiffs.added.length > 0 ||
        entry.pinDiffs.removed.length > 0 || entry.pinDiffs.changed.length > 0;
      entry.changes.metadataChanged = entry.pinDiffs.metadataCount > 0;

      entries.push(entry);
      baseEntryByIndex.set(pair.baseIndex, entry);
      mineEntryByIndex.set(pair.mineIndex, entry);
    });

    // 未匹配节点 → 新增 / 删除条目
    nodeMatch.unmatchedMine.forEach(function (mineIndex) {
      var node = mineNodes[mineIndex];
      var pos = nodePosition(node);
      var entry = {
        id: '',
        kind: 'added',
        graphName: graphName,
        matchStrategy: null,
        baseIndex: -1,
        mineIndex: mineIndex,
        base: null,
        mine: node,
        baseLogicalKey: null,
        logicalNodeKey: 'a:' + (normGuid(node && node.nodeGuid) || '@' + mineIndex),
        position: { base: null, mine: pos, delta: null },
        changes: {
          added: true, removed: false, moved: false, propertyChanged: false,
          pinChanged: false, linkChanged: false, nameChanged: false, metadataChanged: false
        },
        fieldDiffs: [],
        nameDiff: null,
        propertyDiffs: [],
        heuristicDiffs: [],
        pinDiffs: {
          added: asArr(node && node.pins).map(function (p) { return summarizePin(p, node); }),
          removed: [], changed: [], metadata: [], metadataCount: 0,
          pinCountBase: 0, pinCountMine: asArr(node && node.pins).length, strategies: {}
        },
        linkDiffs: { added: [], removed: [], unchangedCount: 0 },
        noise: false,
        noiseReasons: [],
        baseIncident: Object.create(null),
        mineIncident: Object.create(null)
      };
      entry.changes.pinChanged = false;
      entries.push(entry);
      mineEntryByIndex.set(mineIndex, entry);
    });

    nodeMatch.unmatchedBase.forEach(function (baseIndex) {
      var node = baseNodes[baseIndex];
      var pos = nodePosition(node);
      var entry = {
        id: '',
        kind: 'removed',
        graphName: graphName,
        matchStrategy: null,
        baseIndex: baseIndex,
        mineIndex: -1,
        base: node,
        mine: null,
        baseLogicalKey: 'r:' + (normGuid(node && node.nodeGuid) || '@' + baseIndex),
        logicalNodeKey: 'r:' + (normGuid(node && node.nodeGuid) || '@' + baseIndex),
        position: { base: pos, mine: null, delta: null },
        changes: {
          added: false, removed: true, moved: false, propertyChanged: false,
          pinChanged: false, linkChanged: false, nameChanged: false, metadataChanged: false
        },
        fieldDiffs: [],
        nameDiff: null,
        propertyDiffs: [],
        heuristicDiffs: [],
        pinDiffs: {
          added: [], removed: asArr(node && node.pins).map(function (p) { return summarizePin(p, node); }),
          changed: [], metadata: [], metadataCount: 0,
          pinCountBase: asArr(node && node.pins).length, pinCountMine: 0, strategies: {}
        },
        linkDiffs: { added: [], removed: [], unchangedCount: 0 },
        noise: false,
        noiseReasons: [],
        baseIncident: Object.create(null),
        mineIncident: Object.create(null)
      };
      entries.push(entry);
      baseEntryByIndex.set(baseIndex, entry);
    });

    // 节点对象 → 条目（连线逻辑身份用；对象同一性可靠，避免 GUID 缺失时失配）
    var baseEntryByNode = new Map();
    var mineEntryByNode = new Map();
    entries.forEach(function (entry) {
      if (entry.base) baseEntryByNode.set(entry.base, entry);
      if (entry.mine) mineEntryByNode.set(entry.mine, entry);
    });

    var ctx = {
      baseNodeIndex: baseNodeIndex,
      mineNodeIndex: mineNodeIndex,
      baseEntryByIndex: baseEntryByIndex,
      mineEntryByIndex: mineEntryByIndex,
      baseEntryByNode: baseEntryByNode,
      mineEntryByNode: mineEntryByNode
    };

    // 收集连线（两侧）
    var baseCollected = collectEdges(baseGraph, 'base', ctx);
    var mineCollected = collectEdges(mineGraph, 'mine', ctx);
    if (baseCollected.dangling) warnings.push('基准图有 ' + baseCollected.dangling + ' 条连线引用无法解析的目标节点/pin');
    if (mineCollected.dangling) warnings.push('对比图有 ' + mineCollected.dangling + ' 条连线引用无法解析的目标节点/pin');

    var baseEdgeByKey = new Map();
    baseCollected.edges.forEach(function (e) { baseEdgeByKey.set(e.key, e); });
    var mineEdgeByKey = new Map();
    mineCollected.edges.forEach(function (e) { mineEdgeByKey.set(e.key, e); });

    var addedEdges = [];
    var removedEdges = [];
    var unchangedEdges = [];
    mineEdgeByKey.forEach(function (e, key) {
      if (baseEdgeByKey.has(key)) unchangedEdges.push(e);
      else { e.status = 'added'; addedEdges.push(e); }
    });
    baseEdgeByKey.forEach(function (e, key) {
      if (!mineEdgeByKey.has(key)) { e.status = 'removed'; removedEdges.push(e); }
      else e.status = 'unchanged';
    });
    mineEdgeByKey.forEach(function (e) {
      if (baseEdgeByKey.has(e.key)) e.status = 'unchanged';
    });

    // 节点级连线变更标记 & 明细
    entries.forEach(function (entry) {
      var baseSet = null;
      var mineSet = null;
      if (entry.kind !== 'added') {
        baseSet = incidentKeySet(baseCollected.edges, entry.baseLogicalKey);
        entry.baseIncident = baseSet;
      }
      if (entry.kind !== 'removed') {
        mineSet = incidentKeySet(mineCollected.edges, entry.logicalNodeKey);
        entry.mineIncident = mineSet;
      }

      var addedList = [];
      var removedList = [];
      var unchangedCount = 0;
      if (mineSet) {
        mineCollected.edges.forEach(function (e) {
          if (e.a.nodeKey !== entry.logicalNodeKey && e.b.nodeKey !== entry.logicalNodeKey) return;
          if (!baseSet || !baseSet[e.key]) addedList.push(describeEdge(e, entry));
          else unchangedCount++;
        });
      }
      if (baseSet) {
        baseCollected.edges.forEach(function (e) {
          if (e.a.nodeKey !== entry.baseLogicalKey && e.b.nodeKey !== entry.baseLogicalKey) return;
          if (!mineSet || !mineSet[e.key]) removedList.push(describeEdge(e, entry));
        });
      }

      if (entry.kind === 'matched') {
        // 对称差（用 key 集合判断更准确）
        var diffCount = 0;
        Object.keys(entry.mineIncident || {}).forEach(function (k) {
          if (!entry.baseIncident || !entry.baseIncident[k]) diffCount++;
        });
        Object.keys(entry.baseIncident || {}).forEach(function (k) {
          if (!entry.mineIncident || !entry.mineIncident[k]) diffCount++;
        });
        entry.changes.linkChanged = diffCount > 0;
      }

      entry.linkDiffs = {
        added: addedList,
        removed: removedList,
        unchangedCount: unchangedCount
      };
    });

    // 排序 entries：匹配按 base 顺序，然后新增、删除
    entries.sort(function (a, b) {
      var rank = function (e) { return e.kind === 'matched' ? 0 : (e.kind === 'added' ? 1 : 2); };
      var ra = rank(a), rb = rank(b);
      if (ra !== rb) return ra - rb;
      if (a.kind === 'matched') return a.baseIndex - b.baseIndex;
      if (a.kind === 'added') return a.mineIndex - b.mineIndex;
      return a.baseIndex - b.baseIndex;
    });
    entries.forEach(function (entry, idx) { entry.id = 'n' + idx; });

    var matched = entries.filter(function (e) { return e.kind === 'matched'; });
    var addedEntries = entries.filter(function (e) { return e.kind === 'added'; });
    var removedEntries = entries.filter(function (e) { return e.kind === 'removed'; });

    // 噪声分类：noise=true 表示“只有噪声、无真实改动”，默认被「只看真实改动」过滤。
    entries.forEach(function (entry) {
      if (entry.kind !== 'matched') return;
      var reasons = [];
      if (entry.changes.moved) reasons.push('positionOnly');
      if (entry.changes.nameChanged) reasons.push('nameOnly');
      if (entry.changes.metadataChanged) reasons.push('pinMetadataOnly');
      if (entry.heuristicDiffs.length) reasons.push('titleOnly');
      var meaningful = entry.fieldDiffs.length > 0 || entry.propertyDiffs.length > 0 ||
        entry.pinDiffs.added.length > 0 || entry.pinDiffs.removed.length > 0 ||
        entry.pinDiffs.changed.length > 0 || entry.linkDiffs.added.length > 0 ||
        entry.linkDiffs.removed.length > 0;
      entry.noiseReasons = reasons;
      entry.noise = !meaningful && reasons.length > 0;
    });

    // 计数器与引擎 graphSummary.noise 对齐：只在“仅该噪声类别”时计入对应类别。
    var noise = { positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0, titleOnly: 0, total: 0 };
    matched.forEach(function (entry) {
      if (!entry.noise) return;
      noise.total++;
      var categories = entry.noiseReasons.filter(function (reason) { return reason !== 'titleOnly'; });
      if (!categories.length) noise.titleOnly++;
      else if (categories.length === 1) noise[categories[0]]++;
    });

    var stats = {
      graphName: graphName,
      graphStatus: status,
      nodesBase: baseNodes.length,
      nodesMine: mineNodes.length,
      nodesAdded: addedEntries.length,
      nodesRemoved: removedEntries.length,
      nodesMatched: matched.length,
      nodesMoved: matched.filter(function (e) { return e.changes.moved; }).length,
      nodesPropertyChanged: matched.filter(function (e) { return e.changes.propertyChanged; }).length,
      nodesPinChanged: matched.filter(function (e) { return e.changes.pinChanged; }).length,
      nodesLinkChanged: matched.filter(function (e) { return e.changes.linkChanged; }).length,
      nodesChanged: matched.filter(function (e) {
        return e.changes.moved || e.changes.propertyChanged || e.changes.pinChanged ||
          e.changes.linkChanged || e.changes.nameChanged || e.changes.metadataChanged;
      }).length,
      nodesMeaningful: matched.filter(function (e) {
        return !e.noise && (e.changes.moved || e.changes.propertyChanged ||
          e.changes.pinChanged || e.changes.linkChanged);
      }).length,
      nodesNoise: noise.total,
      noise: noise,
      pinsBase: matched.reduce(function (sum, e) { return sum + e.pinDiffs.pinCountBase; }, 0),
      pinsMine: matched.reduce(function (sum, e) { return sum + e.pinDiffs.pinCountMine; }, 0),
      pinsAdded: matched.reduce(function (sum, e) { return sum + e.pinDiffs.added.length; }, 0),
      pinsRemoved: matched.reduce(function (sum, e) { return sum + e.pinDiffs.removed.length; }, 0),
      pinsChanged: matched.reduce(function (sum, e) { return sum + e.pinDiffs.changed.length; }, 0),
      linksBase: baseCollected.edges.length,
      linksMine: mineCollected.edges.length,
      linksAdded: addedEdges.length,
      linksRemoved: removedEdges.length,
      linksUnchanged: unchangedEdges.length,
      danglingLinks: baseCollected.dangling + mineCollected.dangling,
      matchStrategies: nodeMatch.strategyCounts,
      danglingLinksDetails: {
        base: baseCollected.dangling,
        mine: mineCollected.dangling,
        invalidDirection: baseCollected.invalid + mineCollected.invalid
      }
    };

    var entryById = Object.create(null);
    entries.forEach(function (e) { entryById[e.id] = e; });

    return {
      name: graphName,
      status: status,
      baseGraph: baseGraph,
      mineGraph: mineGraph,
      baseIndex: -1,
      mineIndex: -1,
      entries: { matched: matched, added: addedEntries, removed: removedEntries, all: entries },
      entryById: entryById,
      edges: {
        base: baseCollected.edges,
        mine: mineCollected.edges,
        added: addedEdges,
        removed: removedEdges,
        unchanged: unchangedEdges
      },
      matching: {
        strategies: nodeMatch.strategyCounts,
        unmatchedBase: nodeMatch.unmatchedBase.length,
        unmatchedMine: nodeMatch.unmatchedMine.length
      },
      stats: stats,
      warnings: warnings
    };
  }

  /** 只存在于一侧的 graph：所有节点视作新增/删除。 */
  function diffWholeGraphOnly(graph, status, graphName) {
    var nodes = asArr(graph && graph.nodes);
    var entries = nodes.map(function (node, idx) {
      var pos = nodePosition(node);
      var isAdded = status === 'added';
      var guid = normGuid(node && node.nodeGuid) || ('@' + idx);
      return {
        id: 'n' + idx,
        kind: isAdded ? 'added' : 'removed',
        graphName: graphName,
        matchStrategy: null,
        baseIndex: isAdded ? -1 : idx,
        mineIndex: isAdded ? idx : -1,
        base: isAdded ? null : node,
        mine: isAdded ? node : null,
        baseLogicalKey: isAdded ? null : ('r:' + guid),
        logicalNodeKey: isAdded ? ('a:' + guid) : ('r:' + guid),
        position: isAdded
          ? { base: null, mine: pos, delta: null }
          : { base: pos, mine: null, delta: null },
        changes: {
          added: isAdded, removed: !isAdded, moved: false,
          propertyChanged: false, pinChanged: false, linkChanged: false,
          nameChanged: false, metadataChanged: false
        },
        fieldDiffs: [],
        nameDiff: null,
        propertyDiffs: [],
        heuristicDiffs: [],
        pinDiffs: {
          added: isAdded ? asArr(node && node.pins).map(function (p) { return summarizePin(p, node); }) : [],
          removed: isAdded ? [] : asArr(node && node.pins).map(function (p) { return summarizePin(p, node); }),
          changed: [], metadata: [], metadataCount: 0,
          pinCountBase: isAdded ? 0 : asArr(node && node.pins).length,
          pinCountMine: isAdded ? asArr(node && node.pins).length : 0, strategies: {}
        },
        linkDiffs: { added: [], removed: [], unchangedCount: 0 },
        noise: false,
        noiseReasons: [],
        baseIncident: Object.create(null),
        mineIncident: Object.create(null)
      };
    });

    var entryById = Object.create(null);
    entries.forEach(function (e) { entryById[e.id] = e; });

    var stats = {
      graphName: graphName,
      graphStatus: status,
      nodesBase: status === 'removed' ? nodes.length : 0,
      nodesMine: status === 'added' ? nodes.length : 0,
      nodesAdded: status === 'added' ? nodes.length : 0,
      nodesRemoved: status === 'removed' ? nodes.length : 0,
      nodesMatched: 0, nodesMoved: 0, nodesPropertyChanged: 0,
      nodesPinChanged: 0, nodesLinkChanged: 0, nodesChanged: 0,
      nodesMeaningful: 0, nodesNoise: 0,
      noise: { positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0, titleOnly: 0, total: 0 },
      pinsBase: 0, pinsMine: 0, pinsAdded: 0, pinsRemoved: 0, pinsChanged: 0,
      linksBase: 0, linksMine: 0, linksAdded: 0, linksRemoved: 0, linksUnchanged: 0,
      danglingLinks: 0, matchStrategies: {}, danglingLinksDetails: { base: 0, mine: 0, invalidDirection: 0 }
    };

    return {
      name: graphName,
      status: status,
      baseGraph: status === 'removed' ? graph : null,
      mineGraph: status === 'added' ? graph : null,
      baseIndex: -1,
      mineIndex: -1,
      entries: {
        matched: [],
        added: status === 'added' ? entries : [],
        removed: status === 'removed' ? entries : [],
        all: entries
      },
      entryById: entryById,
      edges: { base: [], mine: [], added: [], removed: [], unchanged: [] },
      matching: { strategies: {}, unmatchedBase: status === 'removed' ? nodes.length : 0, unmatchedMine: status === 'added' ? nodes.length : 0 },
      stats: stats,
      warnings: []
    };
  }

  /* ------------------------------------------------------------------ */
  /* 资产差异（顶层入口）                                                  */
  /* ------------------------------------------------------------------ */

  function summarizeAsset(asset) {
    var graphs = asArr(asset && asset.graphs);
    var nodeCount = 0;
    var pinCount = 0;
    var linkCount = 0;
    graphs.forEach(function (g) {
      asArr(g && g.nodes).forEach(function (n) {
        nodeCount++;
        asArr(n && n.pins).forEach(function (p) {
          pinCount++;
          linkCount += asArr(p && p.links).length;
        });
      });
    });
    return {
      assetPath: str(asset && asset.assetPath),
      fileName: str(asset && asset.fileName),
      source: str(asset && asset.source),
      engineVersion: str(asset && asset.engineVersion),
      schemaVersion: asset && asset.schemaVersion,
      runtimeNormalized: !!(asset && asset.runtimeNormalized),
      graphCount: graphs.length,
      nodeCount: nodeCount,
      pinCount: pinCount,
      linkRecordCount: linkCount
    };
  }

  function matchGraphs(baseGraphs, mineGraphs) {
    return matchByKeys(baseGraphs, mineGraphs, [
      { name: 'name', key: function (g) { return str(g && g.name) || null; } },
      { name: 'graphGuid', key: function (g) { var x = normGuid(g && g.graphGuid); return x || null; } }
    ]);
  }

  function emptyStats() {
    return {
      graphsBase: 0, graphsMine: 0, graphsAdded: 0, graphsRemoved: 0, graphsMatched: 0,
      graphsWithChanges: 0,
      nodesBase: 0, nodesMine: 0, nodesAdded: 0, nodesRemoved: 0, nodesMatched: 0,
      nodesMoved: 0, nodesPropertyChanged: 0, nodesPinChanged: 0, nodesLinkChanged: 0, nodesChanged: 0,
      nodesMeaningful: 0, nodesNoise: 0,
      noise: { positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0, titleOnly: 0, total: 0 },
      pinsBase: 0, pinsMine: 0, pinsAdded: 0, pinsRemoved: 0, pinsChanged: 0,
      linksBase: 0, linksMine: 0, linksAdded: 0, linksRemoved: 0, linksUnchanged: 0,
      danglingLinks: 0,
      matchStrategies: { nodeGuid: 0, exportName: 0, 'className+position': 0, 'className+title': 0 },
      matchUnmatchedBase: 0,
      matchUnmatchedMine: 0
    };
  }

  function accumulateStats(total, graphStats) {
    total.nodesBase += graphStats.nodesBase;
    total.nodesMine += graphStats.nodesMine;
    total.nodesAdded += graphStats.nodesAdded;
    total.nodesRemoved += graphStats.nodesRemoved;
    total.nodesMatched += graphStats.nodesMatched;
    total.nodesMoved += graphStats.nodesMoved;
    total.nodesPropertyChanged += graphStats.nodesPropertyChanged;
    total.nodesPinChanged += graphStats.nodesPinChanged;
    total.nodesLinkChanged += graphStats.nodesLinkChanged;
    total.nodesChanged += graphStats.nodesChanged;
    total.nodesMeaningful += graphStats.nodesMeaningful;
    total.nodesNoise += graphStats.nodesNoise;
    ['positionOnly', 'nameOnly', 'pinMetadataOnly', 'titleOnly', 'total'].forEach(function (key) {
      total.noise[key] += graphStats.noise[key];
    });
    total.pinsBase += graphStats.pinsBase;
    total.pinsMine += graphStats.pinsMine;
    total.pinsAdded += graphStats.pinsAdded;
    total.pinsRemoved += graphStats.pinsRemoved;
    total.pinsChanged += graphStats.pinsChanged;
    total.linksBase += graphStats.linksBase;
    total.linksMine += graphStats.linksMine;
    total.linksAdded += graphStats.linksAdded;
    total.linksRemoved += graphStats.linksRemoved;
    total.linksUnchanged += graphStats.linksUnchanged;
    total.danglingLinks += graphStats.danglingLinks;
    Object.keys(graphStats.matchStrategies || {}).forEach(function (k) {
      total.matchStrategies[k] = (total.matchStrategies[k] || 0) + graphStats.matchStrategies[k];
    });
  }

  /**
   * 主入口：比较两份 graph-dump JSON。
   * @param {object} baseAsset 基准（old）资产 JSON
   * @param {object} mineAsset 对比（new）资产 JSON
   * @param {object} [options] { label }
   * @returns {object} diff 结果
   */
  function diffAssets(baseAsset, mineAsset, options) {
    options = options || {};
    var baseGraphs = asArr(baseAsset && baseAsset.graphs);
    var mineGraphs = asArr(mineAsset && mineAsset.graphs);
    var graphMatch = matchGraphs(baseGraphs, mineGraphs);

    var graphDiffs = [];
    var total = emptyStats();
    total.graphsBase = baseGraphs.length;
    total.graphsMine = mineGraphs.length;

    var pairByBase = new Map();
    graphMatch.pairs.forEach(function (p) { pairByBase.set(p.baseIndex, p); });

    baseGraphs.forEach(function (bg, baseIdx) {
      var pair = pairByBase.get(baseIdx);
      if (!pair) {
        var gdRemoved = diffWholeGraphOnly(bg, 'removed', str(bg && bg.name) || '(unnamed graph)');
        gdRemoved.baseIndex = baseIdx;
        graphDiffs.push(gdRemoved);
        total.graphsRemoved++;
        accumulateStats(total, gdRemoved.stats);
        return;
      }
      var mg = mineGraphs[pair.mineIndex];
      var gd = diffGraphPair(bg, mg, 'matched', options);
      gd.baseIndex = baseIdx;
      gd.mineIndex = pair.mineIndex;
      gd.matchStrategy = pair.strategy;
      graphDiffs.push(gd);
      total.graphsMatched++;
      accumulateStats(total, gd.stats);
      if (gd.stats.nodesChanged || gd.stats.nodesAdded || gd.stats.nodesRemoved ||
          gd.stats.linksAdded || gd.stats.linksRemoved || gd.stats.pinsAdded ||
          gd.stats.pinsRemoved || gd.stats.pinsChanged) {
        total.graphsWithChanges++;
      }
    });

    graphMatch.unmatchedMine.forEach(function (mineIdx) {
      var mg = mineGraphs[mineIdx];
      var gd = diffWholeGraphOnly(mg, 'added', str(mg && mg.name) || '(unnamed graph)');
      gd.mineIndex = mineIdx;
      graphDiffs.push(gd);
      total.graphsAdded++;
      accumulateStats(total, gd.stats);
    });

    // 未匹配节点数（用于展示匹配质量）
    graphDiffs.forEach(function (gd) {
      if (gd.status === 'matched' && gd.matching) {
        total.matchUnmatchedBase += gd.matching.unmatchedBase;
        total.matchUnmatchedMine += gd.matching.unmatchedMine;
      }
    });

    var warnings = [];
    asArr(baseAsset && baseAsset.warnings).forEach(function (w) {
      warnings.push({ side: 'base', stage: str(w && w.stage), message: str(w && w.message) });
    });
    asArr(mineAsset && mineAsset.warnings).forEach(function (w) {
      warnings.push({ side: 'mine', stage: str(w && w.stage), message: str(w && w.message) });
    });
    graphDiffs.forEach(function (gd) {
      asArr(gd.warnings).forEach(function (msg) {
        warnings.push({ side: 'diff', stage: 'link-diff', message: gd.name + ': ' + msg });
      });
    });

    return {
      engine: 'BPDiff ' + ENGINE_VERSION,
      schemaVersion: 1,
      label: str(options.label),
      base: summarizeAsset(baseAsset),
      mine: summarizeAsset(mineAsset),
      graphs: graphDiffs,
      stats: total,
      warnings: warnings
    };
  }

  /* ------------------------------------------------------------------ */
  /* 图列表过滤（Node Graph 档 3）                                        */
  /* 按「只看真实改动 / 只看变更」筛函数图；纯函数，供 app.js 与单测复用。    */
  /* ------------------------------------------------------------------ */

  /** 整图新增/删除属于图级真实事件（即使 0 节点也要保留，避免“新加了空图”被隐藏）。 */
  function isGraphLevelChange(status) {
    return status === 'added' || status === 'removed';
  }

  /** 图内“任意变更”计数（含噪声；与档 2 的 · 变更 N 口径一致）。 */
  function graphAnyChangeCount(stats, status) {
    var s = isObj(stats) ? stats : {};
    var count = num(s.nodesAdded) + num(s.nodesRemoved) + num(s.nodesChanged) +
      num(s.pinsAdded) + num(s.pinsRemoved) + num(s.pinsChanged) +
      num(s.linksAdded) + num(s.linksRemoved);
    return isGraphLevelChange(status) ? Math.max(1, count) : count;
  }

  /** 图内“真实改动”计数（排除噪声；nodesMeaningful 已剔除 noise-only 节点）。 */
  function graphMeaningfulChangeCount(stats, status) {
    var s = isObj(stats) ? stats : {};
    var count = num(s.nodesAdded) + num(s.nodesRemoved) + num(s.nodesMeaningful) +
      num(s.pinsAdded) + num(s.pinsRemoved) + num(s.pinsChanged) +
      num(s.linksAdded) + num(s.linksRemoved);
    return isGraphLevelChange(status) ? Math.max(1, count) : count;
  }

  /**
   * 按过滤开关计算可见图下标（原顺序）：
   * - 只看真实改动（onlyReal）：只保留有真实改动的图；
   * - 只看变更（onlyChanged）：只保留有任何变更（含噪声）的图；
   * - 两者都开：取交集（真实改动）；都关：全部图。
   */
  function visibleGraphIndices(graphs, opts) {
    var list = asArr(graphs);
    var onlyReal = !!(opts && opts.onlyReal);
    var onlyChanged = !!(opts && opts.onlyChanged);
    var indices = [];
    if (!onlyReal && !onlyChanged) {
      for (var i = 0; i < list.length; i++) indices.push(i);
      return { indices: indices, hidden: 0 };
    }
    for (var j = 0; j < list.length; j++) {
      var gd = isObj(list[j]) ? list[j] : {};
      var ok = true;
      if (onlyReal) ok = graphMeaningfulChangeCount(gd.stats, gd.status) > 0;
      if (ok && onlyChanged) ok = graphAnyChangeCount(gd.stats, gd.status) > 0;
      if (ok) indices.push(j);
    }
    return { indices: indices, hidden: list.length - indices.length };
  }

  return {
    VERSION: ENGINE_VERSION,
    diffAssets: diffAssets,
    diffGraphPair: diffGraphPair,
    // 图列表过滤（Node Graph「函数图」下拉）
    graphAnyChangeCount: graphAnyChangeCount,
    graphMeaningfulChangeCount: graphMeaningfulChangeCount,
    visibleGraphIndices: visibleGraphIndices,
    // 暴露给测试 / UI 的辅助函数
    internals: {
      matchNodes: matchNodes,
      matchPins: matchPins,
      nodePosition: nodePosition,
      diffPropertyMaps: diffPropertyMaps,
      pinIdentity: pinIdentity,
      normPinValue: normPinValue,
      nodeTitle: nodeTitle,
      summarizePin: summarizePin,
      graphAnyChangeCount: graphAnyChangeCount,
      graphMeaningfulChangeCount: graphMeaningfulChangeCount,
      visibleGraphIndices: visibleGraphIndices
    }
  };
});