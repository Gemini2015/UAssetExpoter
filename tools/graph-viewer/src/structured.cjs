/*!
 * structured.js — 语义 diff「结构化双栏」核心（纯函数，无 DOM 依赖）
 * ---------------------------------------------------------------
 * 职责：
 *  1. 把服务端 semantic.changes / concise.changes 的扁平行（path/kind/base/mine）解析成
 *     实体（OtherExports[Name=..] / DefaultProperties.<prop> / Graphs[..] / Imports）
 *     → 属性链 → 变更叶子的结构树；两栏同构对齐由结构树本身保证。
 *  2. 实体可读标题启发（Name / __CustomProperty / Class / RigVM pin / 扩展缓存），派生/内部数据折叠。
 *  3. 值友好化（Vector/Quat/Rotator/GUID/TObjectPtr/enum/hash/raw-struct/bool/颜色…），原始值保留在 raw。
 *  4. S1 快照消费：gzip+base64 → SnapshotBundle → 带 4 元组标记 JSON 树 → 两栏渲染行。
 *  5. flatten()：按展开态 / 只看变更 / 搜索 / 分类过滤，生成渲染行（app.js 只做简单 DOM 组装）。
 *
 * 本文件由 minify.mjs 拼接到 app.js 资源前部（浏览器 window.UAStruct）；
 * node:test 通过 CommonJS require 直接测试同一份源码，避免双份实现。
 */
(function (root, factory) {
  'use strict';
  var api = factory();
  if (typeof module === 'object' && module && module.exports) module.exports = api;
  if (root) root.UAStruct = api;
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  'use strict';

  var NAME_KEYS = ['PropertyName', 'PropertyFriendlyName', 'MemberName', 'NodeName', 'DisplayName', 'PinName', 'RowName', 'Title', 'Name'];
  var DERIVED_CATEGORIES = { serialization: 1, binaryFallback: 1, derivedSaveMetadata: 1, graphCovered: 1 };
  var SECTION_ORDER = ['OtherExports', 'DefaultProperties', 'Graphs', 'Imports', 'Package', 'Components'];
  var REASON_LABELS = {
    extension: '编译缓存/扩展对象',
    'rigvm-pin': '匿名 RigVM pin 子导出',
    'rigvm-model': 'RigVM 模型对象',
    internal: '内部子对象'
  };
  var TYPE_LABELS = {
    vector: '向量', quat: '四元数', rotator: '旋转', object: '对象', enum: '枚举',
    bool: 'bool', guid: 'GUID', hash: '哈希', number: '数值', string: '字符串',
    null: '空', color: '颜色', raw: '原始结构', struct: '结构', text: '文本'
  };

  function str(v) { return v === null || v === undefined ? '' : String(v); }
  function norm(v) { return v ? String(v).trim().toLowerCase() : ''; }
  function num(v, d) { var n = Number(v); return Number.isFinite(n) ? n : d; }
  function has(obj, key) { return Object.prototype.hasOwnProperty.call(obj, key); }
  function countStr(c) {
    var parts = [];
    if (c.added) parts.push('+' + c.added);
    if (c.removed) parts.push('−' + c.removed);
    if (c.changed) parts.push('~' + c.changed);
    return parts.length ? parts.join(' ') : '0';
  }
  function cloneCounts(c) { return { added: c.added || 0, removed: c.removed || 0, changed: c.changed || 0 }; }
  function addCounts(into, c) {
    into.added += c.added || 0; into.removed += c.removed || 0; into.changed += c.changed || 0;
    return into;
  }

  /* ================================================================== */
  /* 1. 路径解析                                                         */
  /* ================================================================== */

  /** 读取从 start（必须是 '['）开始的方括号段，尊重引号与反斜杠转义。 */
  function readBracket(text, start) {
    var depth = 0, quoted = false, i;
    for (i = start; i < text.length; i++) {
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
        if (depth === 0) return { inner: text.slice(start + 1, i), start: start, end: i + 1 };
      }
    }
    return { inner: text.slice(start + 1), start: start, end: text.length };
  }

  function indexOutsideQuotes(text, needle, from) {
    var quoted = false;
    for (var i = from || 0; i < text.length; i++) {
      var ch = text.charAt(i);
      if (quoted) {
        if (ch === '\\') { i++; continue; }
        if (ch === '"') quoted = false;
        continue;
      }
      if (ch === '"') { quoted = true; continue; }
      if (ch === needle) return i;
    }
    return -1;
  }

  function lastOutsideQuotes(text, needle) {
    var quoted = false, found = -1;
    for (var i = 0; i < text.length; i++) {
      var ch = text.charAt(i);
      if (quoted) {
        if (ch === '\\') { i++; continue; }
        if (ch === '"') quoted = false;
        continue;
      }
      if (ch === '"') quoted = true;
      else if (ch === needle) found = i;
    }
    return found;
  }

  function splitTopLevel(text, sep) {
    var parts = [], quoted = false, start = 0;
    for (var i = 0; i < text.length; i++) {
      var ch = text.charAt(i);
      if (quoted) {
        if (ch === '\\') { i++; continue; }
        if (ch === '"') quoted = false;
        continue;
      }
      if (ch === '"') quoted = true;
      else if (ch === sep) { parts.push(text.slice(start, i)); start = i + 1; }
    }
    parts.push(text.slice(start));
    return parts;
  }

  function unescapeToken(text) {
    var out = '', i;
    for (i = 0; i < text.length; i++) {
      var ch = text.charAt(i);
      if (ch !== '\\') { out += ch; continue; }
      var next = text.charAt(++i);
      if (next === 'n') out += '\n';
      else if (next === 'r') out += '\r';
      else if (next === 't') out += '\t';
      else out += next;
    }
    return out;
  }

  function unquoteToken(value) {
    var text = str(value).trim();
    if (text.length >= 2 && text.charAt(0) === '"' && text.charAt(text.length - 1) === '"')
      return unescapeToken(text.slice(1, -1));
    return text;
  }

  /** 解析列表身份段（`Name=X,Owner=Y` / `Class=Z` / 末尾 `#n` 出现序号）。 */
  function parseIdentity(inner) {
    var text = str(inner);
    var occurrence = 0;
    var hash = /#(\d+)$/.exec(text);
    if (hash && lastOutsideQuotes(text, '#') === hash.index) {
      occurrence = Number(hash[1]);
      text = text.slice(0, hash.index);
    }
    var id = { name: null, owner: null, className: null, occurrence: occurrence, nameQuoted: false };
    splitTopLevel(text, ',').forEach(function (token) {
      var eq = token.indexOf('=');
      if (eq < 0) return;
      var key = token.slice(0, eq).trim();
      var value = token.slice(eq + 1).trim();
      var quoted = value.length >= 2 && value.charAt(0) === '"' && value.charAt(value.length - 1) === '"';
      if (quoted) value = unescapeToken(value.slice(1, -1));
      if (key === 'Name') { id.name = value; id.nameQuoted = quoted; }
      else if (key === 'Owner') id.owner = value;
      else if (key === 'Class') id.className = value;
    });
    return id;
  }

  function identityLabel(id) {
    var name = id.name !== null ? id.name : (id.className !== null ? id.className : (id.owner !== null ? id.owner : ''));
    return name + (id.occurrence > 1 ? '#' + id.occurrence : '');
  }

  function segKeyText(seg) {
    if (seg.type === 'key') return '.' + seg.key;
    if (seg.type === 'index') return '[' + seg.index + ']';
    return '[' + seg.raw + ']';
  }

  /**
   * 解析 diff path：顶层段 → 实体身份段 → 属性链（.key / [index] / 身份段 / ["quoted key"]）。
   * entityKey 与 C# 侧一致：OtherExports[...] / Graphs[...] 取到 identity 段闭合 ']' 的字面前缀；
   * DefaultProperties 取到第一个属性段；Imports/Payloads/Package 取顶层段名。
   */
  function parsePath(path) {
    var text = str(path);
    var topEnd = text.length, i;
    for (i = 0; i < text.length; i++) {
      var c = text.charAt(i);
      if (c === '.' || c === '[') { topEnd = i; break; }
    }
    var section = text.slice(0, topEnd);
    var segs = [];
    i = topEnd;
    while (i < text.length) {
      var ch = text.charAt(i);
      if (ch === '.') {
        i++;
        if (text.charAt(i) === '[') {
          var br = readBracket(text, i);
          segs.push({ type: 'key', key: unquoteToken(br.inner), raw: br.inner, start: br.start, end: br.end });
          i = br.end;
        } else {
          var start = i;
          while (i < text.length && text.charAt(i) !== '.' && text.charAt(i) !== '[') i++;
          var key = text.slice(start, i);
          segs.push({ type: 'key', key: key, raw: key, start: start, end: i });
        }
      } else if (ch === '[') {
        var b = readBracket(text, i);
        var inner = b.inner, seg;
        if (/^(Name|Class|Owner)=/.test(inner)) {
          seg = { type: 'identity', identity: parseIdentity(inner), raw: inner, start: b.start, end: b.end };
        } else if (/^[+-]\s/.test(inner)) {
          seg = { type: 'value', key: inner, raw: inner, start: b.start, end: b.end };
        } else if (/^\d+$/.test(inner)) {
          seg = { type: 'index', index: Number(inner), key: inner, raw: inner, start: b.start, end: b.end };
        } else if (/^".*"$/.test(inner)) {
          seg = { type: 'key', key: unescapeToken(inner.slice(1, -1)), raw: inner, start: b.start, end: b.end };
        } else {
          seg = { type: 'key', key: inner, raw: inner, start: b.start, end: b.end };
        }
        segs.push(seg);
        i = b.end;
      } else { break; }
    }

    var entitySegCount = 0;
    var entityKey;
    if (section === 'Imports' || section === 'Payloads' || section === 'Package') {
      entityKey = section;
    } else if (segs.length && (segs[0].type === 'identity' || segs[0].type === 'index' || segs[0].type === 'value')) {
      entityKey = text.slice(0, segs[0].end);
      entitySegCount = 1;
    } else if (section === 'DefaultProperties' && segs.length) {
      entityKey = text.slice(0, segs[0].end);
      entitySegCount = 1;
    } else {
      entityKey = section;
    }
    var attrSegs = segs.slice(entitySegCount);
    return {
      section: section,
      entityKey: entityKey,
      attrSegs: attrSegs,
      identity: entitySegCount && segs[0].type === 'identity' ? segs[0].identity : null,
      firstKey: entitySegCount && segs[0].type === 'key' ? segs[0].key : null,
      leaf: attrSegs.length ? attrSegs[attrSegs.length - 1] : null
    };
  }

  function attrSegLabel(seg) {
    if (seg.type === 'key') return seg.key;
    if (seg.type === 'index') return '[' + seg.index + ']';
    if (seg.type === 'identity') return identityLabel(seg.identity);
    return seg.key;
  }

  /** 属性段友好标签：`CustomPinProperties[8]` 之类容器按原样，叶子取段名。 */
  function segLabelOf(seg) {
    if (!seg) return '';
    if (seg.type === 'identity') {
      var id = seg.identity;
      return (id.name !== null ? id.name : (id.className !== null ? id.className : id.owner)) || seg.raw;
    }
    return attrSegLabel(seg);
  }

  function isDerivedCategory(category) {
    return !!DERIVED_CATEGORIES[str(category)];
  }

  /* ================================================================== */
  /* 2. 值友好化                                                         */
  /* ================================================================== */

  function fmtFloat(value) {
    var n = Number(value);
    if (!Number.isFinite(n)) return str(value);
    var rounded = Math.round(n * 10000) / 10000;
    if (Object.is(rounded, -0)) rounded = 0;
    return String(rounded);
  }

  function splitTupleContent(inner) {
    var parts = [], depth = 0, start = 0, quoted = false;
    for (var i = 0; i < inner.length; i++) {
      var ch = inner.charAt(i);
      if (quoted) {
        if (ch === '\\') { i++; continue; }
        if (ch === '"') quoted = false;
        continue;
      }
      if (ch === '"') quoted = true;
      else if (ch === '(') depth++;
      else if (ch === ')') depth--;
      else if (ch === ',' && depth === 0) { parts.push(inner.slice(start, i)); start = i + 1; }
    }
    parts.push(inner.slice(start));
    return parts;
  }

  function parseKVList(inner) {
    var list = [];
    splitTupleContent(inner).forEach(function (part) {
      var text = part.trim();
      if (!text) return;
      var eq = text.indexOf('=');
      if (eq > 0) list.push({ key: text.slice(0, eq).trim(), value: text.slice(eq + 1).trim() });
      else list.push({ key: '', value: text });
    });
    return list;
  }

  function hex2(n) {
    var v = Math.max(0, Math.min(255, Math.round(n * 255)));
    return (v < 16 ? '0' : '') + v.toString(16);
  }

  function unwrapObjectRef(inner, type) {
    var text = inner;
    var tail = /(?:^|;\s*)Path=([^;]+)/.exec(text);
    if (tail) text = tail[1];
    text = text.replace(/^(?:Class|Object)=/, '');
    var dot = text.lastIndexOf('.');
    var slash = text.lastIndexOf('/');
    if (dot > slash && dot < text.length - 1) text = text.slice(dot + 1);
    else if (slash >= 0 && slash < text.length - 1) text = text.slice(slash + 1);
    return { text: text, type: type };
  }

  /**
   * 值友好化：保留原始值（raw，供 title/复制），返回 { text, type, raw, truncated }。
   * 用户命名不翻译：只做结构/包装/类型层面的可读化。
   */
  function formatValue(label, raw) {
    if (raw === null || raw === undefined) return { text: '—', type: '', raw: '', truncated: false };
    var original = String(raw);
    var text = original.trim();
    if (!text) return { text: '""', type: 'string', raw: original, truncated: false };
    if (text === 'null' || text === 'None') return { text: 'None', type: 'null', raw: original, truncated: false };
    var m;

    if (text === 'true' || text === 'false') return { text: text, type: 'bool', raw: original, truncated: false };

    m = /^(md5|sha1|sha256|sha512|crc|hash)\[(.*)\]$/i.exec(text);
    if (m) {
      var digest = m[2];
      var shortDigest = digest.length > 12 ? digest.slice(0, 8) + '…' : digest;
      return { text: m[1].toLowerCase() + ' ' + shortDigest, type: 'hash', raw: original, truncated: false };
    }

    m = /^raw-struct\[(.*?)\]\s*\((\d+)\s*b(?:yte)?s?\)$/i.exec(text);
    if (m) return { text: 'raw-struct · ' + m[2] + 'B', type: 'raw', raw: original, truncated: false };

    m = /^([A-Za-z_][\w]*)\s*\[([\s\S]*)\]$/.exec(text);
    if (m && /^(TObjectPtr|TWeakObjectPtr|TSoftObjectPtr|FSoftObjectPath|FSoftClassPath|TSubclassOf|FFieldPath|FObjectPtr|TLazyObjectPtr|TArray|TSet|TMap)$/.test(m[1])) {
      var unwrapped = unwrapObjectRef(m[2], 'object');
      return { text: unwrapped.text, type: unwrapped.type, raw: original, truncated: false };
    }

    m = /^(?:[A-Za-z_]\w*::)+([A-Za-z_]\w*)$/.exec(text);
    if (m) return { text: m[1], type: 'enum', raw: original, truncated: false };

    m = /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/.exec(text);
    if (m) return { text: text.slice(0, 8) + '…', type: 'guid', raw: original, truncated: false };

    if (/^-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?$/.test(text)) return { text: text, type: 'number', raw: original, truncated: false };

    if (text.charAt(0) === '(' && text.charAt(text.length - 1) === ')') {
      var friendly = formatTuple(label, text.slice(1, -1));
      if (friendly) {
        friendly.raw = original;
        return friendly;
      }
    }

    // 裸数值元组（没有外层括号时也识别：(0, 0, 0) 一定带括号，这里兜底 3/4 个数）
    var bare = splitTupleContent(text);
    if (bare.length === 3 || bare.length === 4) {
      var nums = bare.map(function (part) { return part.trim(); });
      var allNum = nums.every(function (part) { return /^-?\d+(?:\.\d+)?$/.test(part); });
      if (allNum) {
        var joined = nums.map(fmtFloat).join(', ');
        return { text: '(' + joined + ')', type: bare.length === 4 ? 'quat' : 'vector', raw: original, truncated: false };
      }
    }

    var display = text;
    var truncated = original.length > 220;
    if (display.length > 220) display = display.slice(0, 217) + '…';
    return { text: display, type: 'string', raw: original, truncated: truncated };
  }

  /** `(X=0,Y=0,Z=0)` / `(MouthRotation=(...))` / `(R=..,G=..,B=..,A=..)` 等的结构化友好化。 */
  function formatTuple(label, inner) {
    var list = parseKVList(inner);
    if (!list.length) return null;
    var keys = list.map(function (item) { return item.key; });
    var named = keys.filter(Boolean);
    var values = list.map(function (item) { return item.value; });

    // 颜色
    if (named.length === list.length && keys.every(function (k) { return /^(R|G|B|A|r|g|b|a)$/.test(k); }) && keys.length >= 3) {
      var byKey = {};
      list.forEach(function (item) { byKey[item.key.toLowerCase()] = num(item.value, 0); });
      if (byKey.r !== undefined && byKey.g !== undefined && byKey.b !== undefined) {
        var hex = '#' + hex2(byKey.r) + hex2(byKey.g) + hex2(byKey.b);
        return { text: hex + (byKey.a !== undefined && byKey.a < 1 ? ' α' + fmtFloat(byKey.a) : ''), type: 'color' };
      }
    }
    // Rotator
    if (named.length === list.length && /^(Pitch|Yaw|Roll)$/.test(keys[0]) && keys.length === 3) {
      var rot = {};
      list.forEach(function (item) { rot[item.key] = item.value; });
      return {
        text: 'Pitch ' + fmtFloat(rot.Pitch) + ', Yaw ' + fmtFloat(rot.Yaw) + ', Roll ' + fmtFloat(rot.Roll),
        type: 'rotator'
      };
    }
    // 命名的单值包装：`(MouthRotation=(-0, 0, ...))` → 递归内部值（去掉与属性名重复的外壳）
    if (named.length === 1 && named[0] && !keys.some(function (k) { return !k; })) {
      var value = values[0].trim();
      var innerFmt = value.charAt(0) === '(' && value.charAt(value.length - 1) === ')' ? formatTuple(label, value.slice(1, -1)) : null;
      if (!innerFmt) innerFmt = formatValue(named[0], value);
      if (innerFmt && innerFmt.type !== 'string') {
        // 包装名与叶子名重复时只显示值（如 (MouthRotation=(...))）；否则显示 Name 值
        var differs = label && norm(label) !== norm(named[0]) && norm(label).indexOf(norm(named[0])) < 0;
        return { text: differs ? named[0] + ' = ' + innerFmt.text : innerFmt.text, type: innerFmt.type };
      }
      if (value.charAt(0) === '(') {
        var tuple = formatTuple(label, value.slice(1, -1));
        if (tuple) return tuple;
      }
    }
    // 3/4 数值（X=..,Y=..,Z=.. 或 X/Y/Z/W）
    if (named.length === list.length && keys.every(function (k) { return /^[XYZW]$/.test(k); }) && keys.length >= 3) {
      var order = ['X', 'Y', 'Z', 'W'], map = {};
      list.forEach(function (item) { map[item.key] = item.value; });
      var nums = order.slice(0, keys.length).map(function (k) { return fmtFloat(map[k]); });
      return { text: '(' + nums.join(', ') + ')', type: keys.length === 4 ? 'quat' : 'vector' };
    }
    // 裸数值元组：`(-0, 0, -0.707, 0.707)` / `(0, 0, 0)`
    if (named.length === 0 && values.length >= 3 && values.length <= 4 &&
        values.every(function (part) { return /^-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?$/.test(part.trim()); })) {
      return { text: '(' + values.map(function (part) { return fmtFloat(part.trim()); }).join(', ') + ')', type: values.length === 4 ? 'quat' : 'vector' };
    }
    // FName / 枚举 / 单值：`(RowName=...)`
    if (named.length === 1 && named[0]) {
      var single = formatValue(named[0], values[0]);
      return { text: single.text, type: single.type };
    }
    // 带名称的通用结构
    if (named.length === list.length) {
      return {
        text: '(' + list.map(function (item) { return item.key + '=' + formatValue(item.key, item.value).text; }).join(', ') + ')',
        type: 'struct'
      };
    }
    return null;
  }

  /* ================================================================== */
  /* 3. 实体标题启发                                                     */
  /* ================================================================== */

  function deriveClassHint(name) {
    var text = str(name);
    if (!text) return '';
    var stripped = text.replace(/_\d+$/, '');
    if (/^(AnimGraphNode_|K2Node_|EdGraphNode_|EdGraph_|K2Node|AnimGraphNode)/.test(stripped) && stripped !== text) return stripped;
    if (/_C$/.test(text)) return text;
    return '';
  }

  function leafValueTexts(leaf) {
    var out = [];
    if (leaf.mine && leaf.mine.present && leaf.mine.text) out.push(leaf.mine.text);
    if (leaf.base && leaf.base.present && leaf.base.text) out.push(leaf.base.text);
    return out;
  }

  function pickSiblingName(children) {
    for (var i = 0; i < children.length; i++) {
      var leaf = children[i].leaf;
      if (!leaf) continue;
      if (NAME_KEYS.indexOf(leaf.label) < 0) continue;
      var texts = leafValueTexts(leaf);
      for (var j = 0; j < texts.length; j++) {
        var name = cleanNameText(texts[j]);
        if (name) return name;
      }
    }
    return '';
  }

  function cleanNameText(text) {
    var value = str(text).trim();
    if (!value || value === '—' || value === 'None' || value === '""') return '';
    var m = /^\(([A-Za-z_]\w*)=([\s\S]*)\)$/.exec(value);
    if (m) value = m[2].trim();
    if (/^[A-Za-z0-9_ .\-/]+$/.test(value) && value.length <= 64) return value;
    return '';
  }

  function inferPinType(leaves) {
    var labels = {}, paths = '';
    leaves.forEach(function (leaf) {
      labels[leaf.label] = true;
      paths += '\n' + leaf.path;
    });
    if (labels.CPPType || labels.Direction || labels.SubPins) return 'RigVMPin';
    if (/\.Properties\.CustomPinProperties/.test(paths) || /\.Properties\.NodePosX/.test(paths) ||
        labels.NodePosX || labels.NodeGuid || labels.VariableReference) return 'EdGraphNode';
    if (/\.Properties\.Nodes(\[|\.)/.test(paths) || /\.Properties\.Links(\[|\.)/.test(paths)) return 'UEdGraph';
    return '';
  }

  /** 实体可读标题（客户端启发；快照 t 字段可用时由调用方覆盖）。 */
  function entityDisplay(parsed, leaves) {
    var section = parsed.section;
    var id = parsed.identity;
    var title, hint = '', internal = false, reason = '';
    if (id) {
      var name = id.name !== null ? id.name : (id.className !== null ? id.className : (id.owner !== null ? id.owner : parsed.entityKey));
      var occurrence = id.occurrence > 1 ? '#' + id.occurrence : '';
      title = section === 'Graphs' ? '函数图 ' + name + occurrence : name + occurrence;
      var cls = deriveClassHint(name);
      if (/^AnimBlueprintExtension_/.test(name)) {
        internal = true; reason = 'extension';
        hint = '编译缓存扩展';
      } else if (id.occurrence > 1 && !id.nameQuoted) {
        internal = true; reason = 'rigvm-pin';
        var pinType = inferPinType(leaves);
        hint = pinType ? pinType + ' · 子导出' : '内部子导出';
      } else if (section === 'Graphs') {
        hint = 'Graph';
      } else if (id.owner) {
        hint = 'Owner=' + id.owner + (cls ? ' · ' + cls : '');
      } else if (cls) {
        hint = cls;
      } else {
        var inferred = inferPinType(leaves);
        hint = inferred;
      }
    } else if (section === 'DefaultProperties') {
      var prop = parsed.firstKey || '';
      var custom = /^__CustomProperty_(.+)_([0-9A-Fa-f]{32})$/.exec(prop);
      if (custom) { title = custom[1]; hint = '自定义属性 · DefaultProperties'; }
      else { title = prop || 'DefaultProperties'; hint = '默认属性 (CDO)'; }
    } else if (section === 'Graphs') {
      title = '函数图 ' + (parsed.entityKey || '');
      hint = 'Graph';
    } else if (section === 'Imports') {
      title = 'Imports 导入表';
      hint = 'import 集合差异（索引漂移已按值集合折叠）';
    } else if (section === 'Package') {
      title = 'Package';
      hint = '资产级元数据';
    } else {
      title = parsed.entityKey || section || '(实体)';
    }
    return { title: title, hint: hint, internal: internal, reason: reason };
  }

  /* ================================================================== */
  /* 4. 模型构建                                                         */
  /* ================================================================== */

  function normalizeKind(kind) {
    var text = norm(kind);
    if (text === 'added') return 'added';
    if (text === 'removed') return 'removed';
    if (text === 'ignored') return 'ignored';
    return 'changed';
  }

  function makeLeaf(row, index) {
    var parsed = parsePath(row.path);
    var lastSeg = parsed.attrSegs.length ? parsed.attrSegs[parsed.attrSegs.length - 1] : null;
    var label = parsed.attrSegs.length ? segLabelOf(lastSeg) : entityDisplay(parsed, []).title;
    var kind = normalizeKind(row.kind);
    var baseRaw = row.base === null || row.base === undefined ? null : String(row.base);
    var mineRaw = row.mine === null || row.mine === undefined ? null : String(row.mine);
    var baseFmt = baseRaw === null ? null : formatValue(label, baseRaw);
    var mineFmt = mineRaw === null ? null : formatValue(label, mineRaw);
    return {
      index: index,
      rawRef: index,
      path: str(row.path),
      parsed: parsed,
      label: label,
      kind: kind,
      base: { present: baseRaw !== null, text: baseFmt ? baseFmt.text : '', type: baseFmt ? baseFmt.type : '', raw: baseRaw },
      mine: { present: mineRaw !== null, text: mineFmt ? mineFmt.text : '', type: mineFmt ? mineFmt.type : '', raw: mineRaw },
      binary: !!row.binary,
      category: str(row.category || 'semantic'),
      noise: !!row.noise,
      truncated: !!row.valueTruncated,
      derived: isDerivedCategory(row.category) || (str(row.category) === 'imports' && !!row.noise),
      segs: parsed.attrSegs
    };
  }

  function makeNode(id, label, depth, segType) {
    return {
      id: id, label: label, hint: '', depth: depth, segType: segType,
      children: [], bySeg: Object.create(null), leaf: null,
      kinds: { added: 0, removed: 0, changed: 0 },
      nodeCount: 0
    };
  }

  function buildEntityTree(entity) {
    var root = makeNode(entity.key + '\u0001', '', 0, 'root');
    entity.leaves.forEach(function (leaf) {
      var parent = root;
      leaf.segs.forEach(function (seg, index) {
        var key = segKeyText(seg);
        var child = parent.bySeg[key];
        if (!child) {
          child = makeNode(entity.key + '\u0001' + uJoin(leaf.segs, index), segLabelOf(seg), index + 1, seg.type);
          child.segKey = key;
          parent.bySeg[key] = child;
          parent.children.push(child);
        }
        parent = child;
        if (index === leaf.segs.length - 1) parent.leaf = leaf;
      });
      if (!leaf.segs.length) {
        var rootLeaf = makeNode(entity.key + '\u0001value', leaf.label || '(值)', 1, 'value');
        rootLeaf.leaf = leaf;
        root.children.push(rootLeaf);
      }
    });
    computeNodeStats(root);
    return root;
  }

  function uJoin(segs, endIndex) {
    var parts = [];
    for (var i = 0; i <= endIndex; i++) parts.push(segKeyText(segs[i]));
    return parts.join('\u0001');
  }

  function computeNodeStats(node) {
    var counts = { added: 0, removed: 0, changed: 0 };
    var total = node.depth === 0 ? 0 : 1;
    var leafCount = 0;
    if (node.leaf) {
      var leaf = node.leaf;
      if (leaf.kind === 'added') counts.added++;
      else if (leaf.kind === 'removed') counts.removed++;
      else counts.changed++;
      leafCount = 1;
      node.leafCount = 1;
    }
    node.children.forEach(function (child) {
      computeNodeStats(child);
      addCounts(counts, child.kinds);
      total += child.nodeCount;
      leafCount += child.leafCount || 0;
    });
    node.kinds = counts;
    node.nodeCount = total;
    node.leafCount = leafCount;
    if (!node.leaf && node.children.length) {
      var hint = node.segType === 'index' ? pickSiblingName(node.children) : '';
      if (hint) node.hint = hint;
    }
    if (node.segType === 'identity' && node.depth > 0) {
      // 嵌套身份段（如 PathSegments[Name=ShoulderLOffset]）：label 已是名称
      node.hint = node.hint || 'identity';
    }
    return node;
  }

  /** 实体聚合 kind：有 changed 或同时有 added/removed → changed；否则按单向。 */
  function aggregateKind(kinds) {
    if (kinds.changed || (kinds.added && kinds.removed)) return 'changed';
    if (kinds.removed) return 'removed';
    if (kinds.added) return 'added';
    return 'same';
  }

  function buildEntities(rows, model, isDerivedModel) {
    var map = Object.create(null);
    var list = [];
    rows.forEach(function (row, i) {
      var leaf = makeLeaf(row, i);
      var key = leaf.parsed.entityKey;
      var entity = map[key];
      if (!entity) {
        var display = entityDisplay(leaf.parsed, []);
        entity = {
          key: key,
          section: leaf.parsed.section,
          parsed: leaf.parsed,
          leaves: [],
          title: display.title,
          hint: display.hint,
          internal: display.internal,
          reason: display.reason,
          tree: null,
          kinds: { added: 0, removed: 0, changed: 0 },
          nodeCount: 0,
          openByDefault: false,
          inFold: false,
          isDerivedModel: !!isDerivedModel
        };
        map[key] = entity;
        list.push(entity);
      }
      entity.leaves.push(leaf);
    });
    list.forEach(function (entity) {
      entity.tree = buildEntityTree(entity);
      entity.nodeCount = entity.tree.nodeCount;
      entity.leaves.forEach(function (leaf) {
        if (leaf.kind === 'added') entity.kinds.added++;
        else if (leaf.kind === 'removed') entity.kinds.removed++;
        else entity.kinds.changed++;
      });
      entity.kind = aggregateKind(entity.kinds);
      entity.hasNonAdded = !!(entity.kinds.changed || entity.kinds.removed);
      var display = entityDisplay(entity.parsed, entity.leaves);
      // 快照 t 字段在 app 侧覆盖；这里保留启发式结果
      if (!entity.title || entity.title === entity.key) entity.title = display.title;
      if (!entity.hint) entity.hint = display.hint;
      entity.internal = entity.internal || display.internal;
      if (display.reason && !entity.reason) entity.reason = display.reason;
      if (entity.section === 'Package' && !entity.internal) {
        entity.internal = true; entity.reason = entity.reason || 'internal';
      }
    });
    return { map: map, list: list };
  }

  function sectionRank(section) {
    var index = SECTION_ORDER.indexOf(section);
    return index < 0 ? SECTION_ORDER.length : index;
  }

  function makeFold(id, label, note, members) {
    var kinds = { added: 0, removed: 0, changed: 0 };
    members.forEach(function (entity) { addCounts(kinds, entity.kinds); entity.inFold = true; });
    return {
      type: 'fold',
      id: id,
      label: label,
      note: note,
      members: members,
      kinds: kinds,
      hasNonAdded: !!(kinds.changed || kinds.removed),
      openByDefault: false,
      leafCount: members.reduce(function (sum, entity) { return sum + entity.leaves.length; }, 0),
      nodeCount: members.reduce(function (sum, entity) { return sum + entity.nodeCount; }, 0)
    };
  }

  /**
   * 构建结构化模型。
   * @param {{rows:Array, ignored?:Array}} input semanticRowsForMode() 的结果（rows 保持原下标 = rawRef）
   * @param {{rowBudget?:number, foldBudget?:number}} options
   */
  function buildModel(input, options) {
    options = options || {};
    var allRows = (input && input.rows ? input.rows : []).slice();
    var ignoredRows = (input && input.ignored ? input.ignored : []).slice();
    var mainRows = [], derivedRows = [];
    allRows.forEach(function (row) {
      var category = str(row.category);
      if (DERIVED_CATEGORIES[category] || (category === 'imports' && row.noise)) derivedRows.push(row);
      else mainRows.push(row);
    });

    var main = buildEntities(mainRows, null, false);
    var derivedByCategory = Object.create(null);
    derivedRows.forEach(function (row) {
      var category = str(row.category || 'derived');
      if (!derivedByCategory[category]) derivedByCategory[category] = [];
      derivedByCategory[category].push(row);
    });
    var ignoredLeaves = buildEntities(ignoredRows, null, false);

    // 内部实体：分类 + 折叠分组（按 section → reason → 是否含变更）
    var sections = [];
    var sectionMap = Object.create(null);
    main.list.forEach(function (entity) {
      var bucket = sectionMap[entity.section];
      if (!bucket) {
        bucket = { key: entity.section, items: [], entities: [] };
        sectionMap[entity.section] = bucket;
        sections.push(bucket);
      }
      bucket.entities.push(entity);
    });

    sections.forEach(function (bucket) {
      var internalGroups = Object.create(null);
      bucket.entities.forEach(function (entity) {
        if (!entity.internal) { bucket.items.push({ type: 'entity', entity: entity }); return; }
        var reason = entity.reason || 'internal';
        var groupKey = reason + (entity.hasNonAdded ? '|changed' : '|added');
        if (!internalGroups[groupKey]) internalGroups[groupKey] = { reason: reason, hasNonAdded: entity.hasNonAdded, members: [] };
        internalGroups[groupKey].members.push(entity);
      });
      var foldList = [];
      Object.keys(internalGroups).forEach(function (groupKey) {
        var group = internalGroups[groupKey];
        var reasonLabel = REASON_LABELS[group.reason] || REASON_LABELS.internal;
        var kindText = group.hasNonAdded ? '含变更/删除' : '仅新增';
        var fold = makeFold(
          'fold:' + bucket.key + ':' + groupKey,
          '◇ … 派生/内部数据：' + reasonLabel + '（' + group.members.length + ' 个实体 · ' + kindText + '）',
          group.hasNonAdded ? '⚠ 折叠组内含变更/删除行：默认展开，请核对' : '纯新增派生数据，默认折叠（可展开核对）',
          group.members
        );
        fold.reason = group.reason;
        foldList.push(fold);
      });
      bucket.items = bucket.items.concat(foldList);
    });

    // 派生分类折叠（完整模式下的序列化/二进制兜底等噪声行）
    var derivedFolds = [];
    Object.keys(derivedByCategory).sort().forEach(function (category) {
      var model = buildEntities(derivedByCategory[category], null, true);
      var kinds = { added: 0, removed: 0, changed: 0 };
      model.list.forEach(function (entity) { addCounts(kinds, entity.kinds); });
      var labelMap = {
        serialization: '序列化簿记（索引/计数等）',
        binaryFallback: '二进制载荷兜底（hash/size）',
        derivedSaveMetadata: '存档元数据（ExportCount 等）',
        graphCovered: '图覆盖（见 Node Graph）',
        imports: 'Imports 索引漂移'
      };
      derivedFolds.push({
        type: 'derivedFold',
        id: 'derived:' + category,
        category: category,
        label: '◇ … 派生数据：' + (labelMap[category] || category) + '（' + model.list.length + ' 个实体 · 原始行 ' + derivedByCategory[category].length + '）',
        note: '按 category=' + category + ' 折叠；' + countStr(kinds) + ' · 原始行 ' + derivedByCategory[category].length,
        entities: model.list,
        kinds: kinds,
        hasNonAdded: !!(kinds.changed || kinds.removed),
        openByDefault: false,
        leafCount: derivedByCategory[category].length
      });
    });

    sections.sort(function (a, b) { return sectionRank(a.key) - sectionRank(b.key); });
    var ignoredFold = null;
    if (ignoredLeaves.list.length) {
      var ignoredKinds = sumEntities(ignoredLeaves.list);
      ignoredFold = {
        type: 'fold',
        id: 'ignored',
        label: '◇ … 按规则忽略（--ignore / --ignore-file / --ignore-payloads 命中）',
        note: '忽略规则命中的差异，供核对规则；' + countStr(ignoredKinds),
        members: ignoredLeaves.list,
        kinds: ignoredKinds,
        hasNonAdded: true,
        openByDefault: false,
        leafCount: ignoredRows.length,
        nodeCount: 0
      };
      ignoredLeaves.list.forEach(function (entity) { entity.inFold = true; entity.internal = true; });
    }
    var model = {
      sections: sections,
      entities: main.list,
      derivedFolds: derivedFolds,
      ignoredFold: ignoredFold,
      ignoredEntities: ignoredLeaves.list,
      stats: {
        leaves: allRows.length,
        ignored: ignoredRows.length,
        derived: derivedRows.length,
        entities: main.list.length,
        sections: sections.length
      }
    };
    planDefaults(model, options);
    return model;
  }

  function planDefaults(model, options) {
    options = options || {};
    var maxDefaultRows = num(options.maxDefaultRows, 190);
    // 首屏总行数 = 固定头行（section/实体头/折叠行）+ 展开的树行；先扣掉头行再分配树行预算。
    var headerRows = model.sections.length;
    model.entities.forEach(function (entity) { if (!entity.internal) headerRows += 1; });
    model.sections.forEach(function (bucket) {
      bucket.items.forEach(function (item) {
        if (item.type !== 'fold') return;
        headerRows += 1;
        if (item.hasNonAdded) headerRows += item.members.length;
      });
    });
    headerRows += model.derivedFolds.length;
    if (model.ignoredFold) headerRows += 1;
    var available = Math.max(30, maxDefaultRows - headerRows);
    var budget = Math.min(num(options.rowBudget, 108), available);
    var foldBudget = Math.min(num(options.foldBudget, available), available);
    var used = 0;
    model.entities.forEach(function (entity) { entity.openByDefault = false; });

    // 第一优先：非内部实体（用户可见变更），按 path 顺序扩展到预算
    model.entities.forEach(function (entity) {
      if (entity.internal) return;
      if (used + entity.nodeCount <= budget) { entity.openByDefault = true; used += entity.nodeCount; }
    });
    // 第二优先：折叠组内的内部实体 —— 含变更/删除的不默认折叠（在总预算内展开）
    model.sections.forEach(function (bucket) {
      bucket.items.forEach(function (item) {
        if (item.type !== 'fold') return;
        item.openByDefault = item.hasNonAdded;
        if (!item.hasNonAdded) return;
        item.members.forEach(function (entity) {
          if (used + entity.nodeCount <= foldBudget) { entity.openByDefault = true; used += entity.nodeCount; }
        });
      });
    });
    model.derivedFolds.forEach(function (fold) { fold.openByDefault = false; });
    return model;
  }

  /* ================================================================== */
  /* 5. 扁平化（生成渲染行）                                             */
  /* ================================================================== */

  function leafMatch(leaf, query) {
    var hay = (leaf.label + '\u0001' + leaf.path + '\u0001' + leaf.base.raw + '\u0001' + leaf.mine.raw +
      '\u0001' + leaf.base.text + '\u0001' + leaf.mine.text).toLowerCase();
    return hay.indexOf(query) >= 0;
  }

  function leafPasses(leaf, opts) {
    var kindFilter = opts.kind || 'all';
    if (leaf.kind === 'ignored') return kindFilter === 'ignored' || kindFilter === 'all';
    if (kindFilter === 'ignored') return false;
    if (leaf.binary) {
      if (opts.hideBinary) return false;
      if (kindFilter !== 'binary' && kindFilter !== 'all') return false;
    } else {
      if (kindFilter === 'binary') return false;
      if (kindFilter !== 'all' && leaf.kind !== kindFilter) return false;
    }
    if (opts.query && !leafMatch(leaf, opts.query)) return false;
    return true;
  }

  function countVisible(leaf, opts) {
    var counts = { added: 0, removed: 0, changed: 0 };
    if (!leafPasses(leaf, opts)) return counts;
    if (leaf.kind === 'added') counts.added++;
    else if (leaf.kind === 'removed') counts.removed++;
    else counts.changed++;
    return counts;
  }

  function nodeVisible(node, opts) {
    var counts = leafCounts(node, opts);
    return !!(counts.added + counts.removed + counts.changed);
  }

  function leafCounts(node, opts) {
    if (node._filterCache && node._filterCache.key === opts._cacheKey) return node._filterCache.counts;
    var counts = { added: 0, removed: 0, changed: 0 };
    if (node.leaf) addCounts(counts, countVisible(node.leaf, opts));
    node.children.forEach(function (child) { addCounts(counts, leafCounts(child, opts)); });
    node._filterCache = { key: opts._cacheKey, counts: counts };
    return counts;
  }

  function makeLeafRow(leaf, depth, extra) {
    var row = {
      t: 'leaf',
      id: 'leaf:' + leaf.index,
      depth: depth,
      kind: leaf.kind,
      label: leaf.label,
      hint: '',
      entityKey: leaf.parsed.entityKey,
      leaf: leaf,
      path: leaf.path,
      rawRef: leaf.rawRef,
      binary: leaf.binary,
      category: leaf.category,
      truncated: leaf.truncated
    };
    if (extra) { for (var key in extra) if (has(extra, key)) row[key] = extra[key]; }
    return row;
  }

  function makeNodeRow(node, depth, counts, open, childCount, extra) {
    var row = {
      t: 'node',
      id: node.id,
      depth: depth,
      kind: aggregateKind(counts),
      label: node.label,
      hint: node.hint || '',
      entityKey: extra && extra.entityKey || '',
      counts: cloneCounts(counts),
      childCount: childCount,
      open: open,
      expandable: true
    };
    if (extra) { for (var key in extra) if (has(extra, key)) row[key] = extra[key]; }
    return row;
  }

  function appendTreeRows(out, node, depth, opts, baseExtra) {
    node.children.forEach(function (child) {
      if (!nodeVisible(child, opts)) return;
      var counts = leafCounts(child, opts);
      if (child.leaf) {
        out.push(makeLeafRow(child.leaf, depth, baseExtra));
        return;
      }
      var childCount = counts.added + counts.removed + counts.changed;
      var open = opts.query ? true : !(opts.collapsedNodes && opts.collapsedNodes[child.id]);
      out.push(makeNodeRow(child, depth, counts, open, childCount, baseExtra));
      if (open) appendTreeRows(out, child, depth + 1, opts, baseExtra);
    });
  }

  function appendEntityRows(out, entity, depth, opts, inFold) {
    var counts = entity.kinds;
    var matched = 0;
    entity.leaves.forEach(function (leaf) { matched += countVisible(leaf, opts).added + countVisible(leaf, opts).removed + countVisible(leaf, opts).changed; });
    if (opts.query) matched = matched; // 已按 query 过滤
    if (!matched && !opts.query) {
      // 过滤后无可见行：实体整体隐藏（kind/hideBinary 过滤）
      return false;
    }
    if (opts.query && !matched) return false;

    var override = opts.expandedEntities ? opts.expandedEntities[entity.key] : undefined;
    var entityOpen = override === undefined ? entity.openByDefault : !!override;
    if (opts.query) entityOpen = true;
    var row = {
      t: 'entity',
      id: 'entity:' + entity.key,
      depth: depth,
      kind: entity.kind,
      label: entity.title,
      hint: entity.hint,
      entityKey: entity.key,
      counts: cloneCounts(counts),
      matched: matched,
      open: entityOpen,
      expandable: true,
      rawCount: entity.leaves.length,
      internal: entity.internal,
      inFold: !!inFold,
      snapshot: true
    };
    out.push(row);
    if (!entityOpen) return true;

    var snapOpen = opts.snapshotOpen && opts.snapshotOpen[entity.key];
    if (snapOpen) {
      var view = opts.snapshotViews ? opts.snapshotViews[entity.key] : null;
      if (view && view.rows) {
        view.rows.forEach(function (snapRow) {
          var copy = {};
          for (var key in snapRow) if (has(snapRow, key)) copy[key] = snapRow[key];
          copy.depth = snapRow.depth + depth;
          out.push(copy);
        });
        if (view.truncated) {
          out.push({
            t: 'note', id: 'snap-more:' + entity.key, depth: depth + 1, kind: 'same',
            entityKey: entity.key, label: '… 单实体展开已达 ' + view.rows.length + ' 行上限（对象共 ' + view.nodeCount + ' 节点），其余折叠',
            note: 'cap'
          });
        }
      } else if (view && view.missing) {
        out.push({
          t: 'note', id: 'snap-missing:' + entity.key, depth: depth + 1, kind: 'same',
          entityKey: entity.key, label: '对象较大 / 快照不可用，仅显示变更（' + view.missing + '）',
          note: 'missing'
        });
      } else {
        out.push({
          t: 'note', id: 'snap-loading:' + entity.key, depth: depth + 1, kind: 'same',
          entityKey: entity.key, label: '正在解压快照…', note: 'loading'
        });
      }
      return true;
    }
    appendTreeRows(out, entity.tree, depth + 1, opts, { entityKey: entity.key });
    return true;
  }

  function appendFoldRows(out, fold, depth, opts) {
    var counts = { added: 0, removed: 0, changed: 0 };
    fold.members.forEach(function (entity) { addCounts(counts, entity.kinds); });
    var matched = 0;
    fold.members.forEach(function (entity) {
      entity.leaves.forEach(function (leaf) {
        var c = countVisible(leaf, opts);
        matched += c.added + c.removed + c.changed;
      });
    });
    if (opts.query && !matched) return;
    var override = opts.openFolds ? opts.openFolds[fold.id] : undefined;
    var open = opts.query ? true : (override === undefined ? fold.openByDefault : !!override);
    var changedCount = 0;
    fold.members.forEach(function (entity) {
      if (entity.kinds.changed || entity.kinds.removed) changedCount++;
    });
    out.push({
      t: 'fold',
      id: fold.id,
      depth: depth,
      kind: fold.hasNonAdded ? 'changed' : 'added',
      label: fold.label,
      hint: fold.note,
      open: open,
      expandable: true,
      counts: cloneCounts(counts),
      matched: matched,
      rawCount: fold.leafCount,
      entityCount: fold.members.length,
      changedEntities: changedCount
    });
    if (!open) return;
    fold.members.forEach(function (entity) {
      if (nodeHasVisibleLeaf(entity, opts)) appendEntityRows(out, entity, depth + 1, opts, true);
    });
  }

  function nodeHasVisibleLeaf(entity, opts) {
    for (var i = 0; i < entity.leaves.length; i++) {
      if (leafPasses(entity.leaves[i], opts)) return true;
    }
    return false;
  }

  /**
   * 生成结构化双栏渲染行。
   * @param {object} model buildModel 结果
   * @param {object} options {query, kind, hideBinary, expandedEntities, openFolds, collapsedNodes,
   *                          snapshotOpen, snapshotViews, expandedDerived, rowBudget}
   */
  function flatten(model, options) {
    var opts = options || {};
    opts.query = norm(opts.query);
    opts.kind = opts.kind || 'all';
    opts._cacheKey = (opts.query || '') + '|' + opts.kind + '|' + (opts.hideBinary ? 1 : 0) + '|' + (opts.renderSeq || 0);
    var out = [];
    if (!model) return out;

    model.sections.forEach(function (bucket) {
      var sectionOut = [];
      bucket.items.forEach(function (item) {
        if (item.type === 'entity') appendEntityRows(sectionOut, item.entity, 1, opts, false);
        else appendFoldRows(sectionOut, item, 1, opts);
      });
      if (!sectionOut.length) return;
      out.push({
        t: 'section',
        id: 'section:' + bucket.key,
        depth: 0,
        kind: 'same',
        label: bucket.key,
        hint: bucket.entities.length + ' 个实体 · 原始行 ' + rawCountOf(bucket.entities),
        rawCount: rawCountOf(bucket.entities),
        countText: countStr(sumEntities(bucket.entities))
      });
      Array.prototype.push.apply(out, sectionOut);
    });

    if (model.derivedFolds && model.derivedFolds.length) {
      var derivedOut = [];
      model.derivedFolds.forEach(function (fold) { appendDerivedFoldRows(derivedOut, fold, 1, opts); });
      if (derivedOut.length) {
        out.push({
          t: 'section',
          id: 'section:derived',
          depth: 0,
          kind: 'same',
          label: '派生 / 内部数据',
          hint: model.derivedFolds.length + ' 组 · 原始行 ' + model.derivedFolds.reduce(function (s, f) { return s + f.leafCount; }, 0),
          rawCount: 0
        });
        Array.prototype.push.apply(out, derivedOut);
      }
    }

    if (model.ignoredFold) appendFoldRows(out, model.ignoredFold, 1, opts);
    return out;
  }

  function rawCountOf(entities) {
    var sum = 0;
    entities.forEach(function (entity) { sum += entity.leaves.length; });
    return sum;
  }

  function sumEntities(entities) {
    var counts = { added: 0, removed: 0, changed: 0 };
    entities.forEach(function (entity) { addCounts(counts, entity.kinds); });
    return counts;
  }

  function entityMatched(entity, opts) {
    var counts = { added: 0, removed: 0, changed: 0 };
    entity.leaves.forEach(function (leaf) { addCounts(counts, countVisible(leaf, opts)); });
    return counts.added + counts.removed + counts.changed;
  }

  function appendDerivedFoldRows(out, fold, depth, opts) {
    var matched = 0;
    fold.entities.forEach(function (entity) { matched += entityMatched(entity, opts); });
    if (!matched) return;
    var override = opts.openFolds ? opts.openFolds[fold.id] : undefined;
    var open = opts.query ? true : (override === undefined ? fold.openByDefault : !!override);
    out.push({
      t: 'fold',
      id: fold.id,
      depth: depth,
      kind: fold.hasNonAdded ? 'changed' : 'added',
      label: fold.label,
      hint: fold.note,
      open: open,
      expandable: true,
      counts: cloneCounts(fold.kinds),
      matched: matched,
      rawCount: fold.leafCount,
      entityCount: fold.entities.length,
      derived: true
    });
    if (!open) return;
    fold.entities.forEach(function (entity) {
      if (nodeHasVisibleLeaf(entity, opts)) appendEntityRows(out, entity, depth + 1, opts, true);
    });
  }

  function appendEntityRows(out, entity, depth, opts, inFold) {
    var matched = entityMatched(entity, opts);
    if (!matched) return false;
    var override = opts.expandedEntities ? opts.expandedEntities[entity.key] : undefined;
    var entityOpen = override === undefined ? entity.openByDefault : !!override;
    if (opts.query) entityOpen = true;
    var addedOnly = entity.leaves.every(function (leaf) { return leaf.kind === 'added'; });
    var removedOnly = entity.leaves.every(function (leaf) { return leaf.kind === 'removed'; });
    out.push({
      t: 'entity',
      id: 'entity:' + entity.key,
      depth: depth,
      kind: entity.kind,
      label: entity.title,
      hint: entity.hint,
      entityKey: entity.key,
      counts: cloneCounts(entity.kinds),
      matched: matched,
      open: entityOpen,
      expandable: true,
      rawCount: entity.leaves.length,
      internal: entity.internal,
      inFold: !!inFold,
      snapshot: true,
      sideMissing: addedOnly ? 'base' : (removedOnly ? 'mine' : null),
      title: entity.title
    });
    if (!entityOpen) return true;

    var snapOpen = opts.snapshotOpen && opts.snapshotOpen[entity.key];
    if (snapOpen) {
      var view = opts.snapshotViews ? opts.snapshotViews[entity.key] : null;
      if (view && view.rows && view.rows.length) {
        view.rows.forEach(function (snapRow) {
          var copy = {};
          for (var key in snapRow) if (has(snapRow, key)) copy[key] = snapRow[key];
          copy.depth = snapRow.depth + depth;
          out.push(copy);
        });
        if (view.truncated) {
          out.push({
            t: 'note', id: 'snap-more:' + entity.key, depth: depth + 1, kind: 'same',
            entityKey: entity.key,
            label: '… 单实体展开已达 ' + view.rows.length + ' 行展示上限（对象共 ' + (view.nodeCount || '?') + ' 节点），其余折叠',
            note: 'cap'
          });
        }
        return true;
      }
      if (view && view.missing) {
        out.push({
          t: 'note', id: 'snap-missing:' + entity.key, depth: depth + 1, kind: 'same',
          entityKey: entity.key, label: view.missing, note: 'missing'
        });
      } else {
        out.push({
          t: 'note', id: 'snap-loading:' + entity.key, depth: depth + 1, kind: 'same',
          entityKey: entity.key, label: '正在解压快照…', note: 'loading'
        });
      }
      // 快照缺失 / 未就绪时不能隐藏变更：继续渲染 S0 变更树（可追溯）
      appendTreeRows(out, entity.tree, depth + 1, opts, { entityKey: entity.key });
      return true;
    }
    appendTreeRows(out, entity.tree, depth + 1, opts, { entityKey: entity.key });
    return true;
  }

  function appendFoldRows(out, fold, depth, opts) {
    if (fold.members) {
      var kinds = sumEntities(fold.members);
      fold.kinds = kinds;
      fold.hasNonAdded = !!(kinds.changed || kinds.removed);
    }
    var matched = 0;
    fold.members.forEach(function (entity) { matched += entityMatched(entity, opts); });
    if (!matched) return;
    var override = opts.openFolds ? opts.openFolds[fold.id] : undefined;
    var open = opts.query ? true : (override === undefined ? fold.openByDefault : !!override);
    var changedEntities = 0;
    fold.members.forEach(function (entity) {
      if (entity.kinds.changed || entity.kinds.removed) changedEntities++;
    });
    var hint = fold.note;
    out.push({
      t: 'fold',
      id: fold.id,
      depth: depth,
      kind: fold.hasNonAdded ? 'changed' : 'added',
      label: fold.label,
      hint: hint,
      open: open,
      expandable: true,
      counts: cloneCounts(fold.kinds),
      matched: matched,
      rawCount: fold.leafCount,
      entityCount: fold.members.length,
      changedEntities: changedEntities,
      derived: false
    });
    if (!open) return;
    fold.members.forEach(function (entity) {
      if (nodeHasVisibleLeaf(entity, opts)) appendEntityRows(out, entity, depth + 1, opts, true);
    });
  }

  function nodeHasVisibleLeaf(entity, opts) {
    for (var i = 0; i < entity.leaves.length; i++) {
      if (leafPasses(entity.leaves[i], opts)) return true;
    }
    return false;
  }

  /* ================================================================== */
  /* 6. S1 快照：解码 / 建树 / 扁平化                                    */
  /* ================================================================== */

  function base64ToBytes(b64) {
    var text = str(b64);
    if (typeof atob === 'function') {
      var binary = atob(text);
      var bytes = new Uint8Array(binary.length);
      for (var i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
      return bytes;
    }
    if (typeof Buffer !== 'undefined') {
      var buffer = Buffer.from(text, 'base64');
      return new Uint8Array(buffer);
    }
    throw new Error('当前环境不支持 base64 解码');
  }

  function parseBundle(value) {
    var bundle = typeof value === 'string' ? JSON.parse(value) : value;
    if (!bundle || typeof bundle !== 'object') throw new Error('快照 bundle 不是对象');
    if (bundle.v !== undefined && Number(bundle.v) !== 1) throw new Error('快照 bundle 版本不支持: v' + bundle.v);
    if (!Array.isArray(bundle.entities)) throw new Error('快照 bundle 缺少 entities 数组');
    return bundle;
  }

  /** 解压 presentation.snapshots → SnapshotBundle（gzip+base64，或测试用 encoding="json"）。 */
  function decodeSnapshots(snapshot) {
    return new Promise(function (resolve, reject) {
      if (!snapshot || !snapshot.data) { reject(new Error('报告未提供快照数据')); return; }
      var encoding = norm(snapshot.encoding || 'gzip+base64');
      if (encoding === 'json') {
        try { resolve(parseBundle(snapshot.data)); } catch (err) { reject(err); }
        return;
      }
      if (encoding !== 'gzip+base64') { reject(new Error('不支持的快照编码: ' + encoding)); return; }
      if (typeof DecompressionStream !== 'function' || typeof Blob !== 'function' || typeof Response !== 'function') {
        reject(new Error('当前浏览器不支持 DecompressionStream，无法展开完整对象（已降级为仅变更）'));
        return;
      }
      var bytes;
      try { bytes = base64ToBytes(snapshot.data); } catch (err) { reject(err); return; }
      try {
        var stream = new Blob([bytes]).stream().pipeThrough(new DecompressionStream('gzip'));
        new Response(stream).arrayBuffer().then(function (buffer) {
          try {
            resolve(parseBundle(new TextDecoder('utf-8').decode(new Uint8Array(buffer))));
          } catch (err) { reject(err); }
        }, reject);
      } catch (err) { reject(err); }
    });
  }

  function indexSnapshots(bundle) {
    var map = Object.create(null);
    var list = bundle && Array.isArray(bundle.entities) ? bundle.entities : [];
    list.forEach(function (entity) {
      if (!entity || !entity.k || entity.d === undefined) return;
      if (!map[entity.k]) map[entity.k] = entity;
    });
    return { bundle: bundle, entities: map, count: list.length };
  }

  function isMarked(value) {
    return Array.isArray(value) && value.length >= 4 && value[0] === '@';
  }

  function snapshotNodeLabel(key) {
    return /^\d+$/.test(key) ? '[' + key + ']' : key;
  }

  function buildSnapshotTree(value, idPrefix, label, depth, side) {
    var node = {
      id: idPrefix, label: label, depth: depth, side: side,
      children: [], hint: '', marked: null, scalar: undefined, isArray: false
    };
    if (isMarked(value)) {
      node.marked = { left: value[1], right: value[2], rawRef: value[3] };
      return node;
    }
    if (Array.isArray(value)) {
      node.isArray = true;
      value.forEach(function (item, index) {
        node.children.push(buildSnapshotTree(item, idPrefix + '[' + index + ']', '[' + index + ']', depth + 1, side));
      });
    } else if (value && typeof value === 'object') {
      Object.keys(value).forEach(function (key) {
        node.children.push(buildSnapshotTree(value[key], idPrefix + '/' + key, key, depth + 1, side));
      });
    } else {
      node.scalar = value;
    }
    // 数组元素的友好 hint：子键中的名称字段
    if (node.isArray) {
      node.children.forEach(function (child) {
        if (!child.children.length) return;
        for (var i = 0; i < child.children.length; i++) {
          var leaf = child.children[i];
          if (NAME_KEYS.indexOf(leaf.label) < 0) continue;
          var text = snapshotNodeText(leaf);
          var name = cleanNameText(text);
          if (name) { child.hint = name; break; }
        }
      });
    }
    return node;
  }

  function snapshotNodeText(node) {
    if (!node) return '';
    if (node.marked) {
      var right = node.marked.right, left = node.marked.left;
      if (right !== null && right !== undefined) return formatValue('', right).text;
      if (left !== null && left !== undefined) return formatValue('', left).text;
      return '';
    }
    if (node.scalar === undefined) return '';
    return formatValue('', node.scalar).text;
  }

  function snapshotNodeMatched(node, query) {
    if (!query) return true;
    if (node.marked) {
      var hay = (node.label + '\u0001' + str(node.marked.left) + '\u0001' + str(node.marked.right)).toLowerCase();
      return hay.indexOf(query) >= 0;
    }
    if (node.scalar !== undefined) {
      return (node.label + '\u0001' + str(node.scalar)).toLowerCase().indexOf(query) >= 0;
    }
    return false;
  }

  function snapshotNodeVisible(node, opts) {
    if (node.marked) return true;
    if (node.scalar !== undefined) {
      if (opts.onlyChanged) return false;
      return !opts.query || snapshotNodeMatched(node, opts.query);
    }
    for (var i = 0; i < node.children.length; i++) {
      if (snapshotNodeVisible(node.children[i], opts)) return true;
    }
    return false;
  }

  function appendSnapshotRows(out, node, opts, baseExtra) {
    if (out.length >= opts.maxRows) { opts._truncated = true; opts._truncatedCount++; return; }
    if (node.marked) {
      var left = node.marked.left, right = node.marked.right;
      var leftFmt = left === null || left === undefined ? null : formatValue(node.label, left);
      var rightFmt = right === null || right === undefined ? null : formatValue(node.label, right);
      var kind = left === null || left === undefined ? 'added' : (right === null || right === undefined ? 'removed' : 'changed');
      var row = {
        t: 'snap-leaf',
        id: 'snap:' + node.id,
        depth: node.depth,
        kind: kind,
        label: node.label,
        hint: '',
        entityKey: baseExtra.entityKey,
        ctx: false,
        leaf: {
          label: node.label,
          kind: kind,
          base: { present: leftFmt !== null, text: leftFmt ? leftFmt.text : '', type: leftFmt ? leftFmt.type : '', raw: left === null || left === undefined ? null : String(left) },
          mine: { present: rightFmt !== null, text: rightFmt ? rightFmt.text : '', type: rightFmt ? rightFmt.type : '', raw: right === null || right === undefined ? null : String(right) }
        },
        rawRef: node.marked.rawRef,
        sideMissing: baseExtra.sideMissing || null
      };
      out.push(row);
      return;
    }
    if (node.scalar !== undefined) {
      var fmt = formatValue(node.label, node.scalar);
      out.push({
        t: 'snap-leaf',
        id: 'snap:' + node.id,
        depth: node.depth,
        kind: 'same',
        label: node.label,
        hint: '',
        ctx: true,
        entityKey: baseExtra.entityKey,
        leaf: {
          label: node.label,
          kind: 'same',
          base: { present: true, text: fmt.text, type: fmt.type, raw: str(node.scalar) },
          mine: { present: true, text: fmt.text, type: fmt.type, raw: str(node.scalar) }
        },
        sideMissing: baseExtra.sideMissing || null
      });
      return;
    }
    var childCount = 0;
    node.children.forEach(function (child) { if (snapshotNodeVisible(child, opts)) childCount++; });
    if (!childCount) return;
    var closed = opts.collapsedNodes && opts.collapsedNodes['snap:' + node.id];
    var open = !closed;
    out.push({
      t: 'snap-node',
      id: 'snap:' + node.id,
      depth: node.depth,
      kind: 'same',
      label: node.label,
      hint: node.hint || '',
      ctx: true,
      entityKey: baseExtra.entityKey,
      childCount: childCount,
      open: open,
      expandable: true,
      sideMissing: baseExtra.sideMissing || null
    });
    if (open) {
      node.children.forEach(function (child) {
        if (!snapshotNodeVisible(child, opts)) return;
        appendSnapshotRows(out, child, opts, baseExtra);
      });
    }
  }

  /**
   * 展平单个实体的快照（完整对象 / 上下文）。
   * @param {object} bundleEntity {k,s,t,n,d}
   * @param {object} options {onlyChanged, query, collapsedNodes, maxRows, rawSourceChanges, entityKey, hasBase, hasMine}
   */
  function flattenSnapshot(bundleEntity, options) {
    options = options || {};
    if (!bundleEntity || bundleEntity.d === undefined) {
      return { rows: [], truncated: false, nodeCount: 0, changedCount: 0 };
    }
    var opts = {
      onlyChanged: options.onlyChanged !== false,
      query: norm(options.query),
      collapsedNodes: options.collapsedNodes || {},
      maxRows: num(options.maxRows, 480),
      _truncated: false,
      _truncatedCount: 0
    };
    var sideMissing = null;
    if (options.hasBase === false) sideMissing = 'base';
    else if (options.hasMine === false) sideMissing = 'mine';
    var entityKey = options.entityKey || bundleEntity.k;
    var tree = buildSnapshotTree(bundleEntity.d, entityKey + '\u0001', '', options.baseDepth || 0, bundleEntity.s || 'mine');
    var out = [];
    if (tree.children.length || tree.marked) {
      // 根是容器：从子节点开始（实体头已单独渲染）；根是标量/4 元组：作为单行值
      if (tree.children.length && tree.marked === null && tree.scalar === undefined) {
        tree.children.forEach(function (child) {
          if (!snapshotNodeVisible(child, opts)) return;
          appendSnapshotRows(out, child, opts, { entityKey: entityKey, sideMissing: sideMissing });
        });
      } else {
        if (options.baseDepth === undefined) tree.depth = 1;
        appendSnapshotRows(out, tree, opts, { entityKey: entityKey, sideMissing: sideMissing });
      }
    }
    var changedCount = 0;
    out.forEach(function (row) { if (row.t === 'snap-leaf' && row.kind !== 'same') changedCount++; });
    return {
      rows: out,
      truncated: opts._truncated,
      nodeCount: num(bundleEntity.n, 0),
      changedCount: changedCount,
      title: str(bundleEntity.t),
      sideMissing: sideMissing
    };
  }

  /* ================================================================== */
  /* 7. 对外 API                                                         */
  /* ================================================================== */

  return {
    VERSION: 1,
    TYPE_LABELS: TYPE_LABELS,
    NAME_KEYS: NAME_KEYS,
    parsePath: parsePath,
    parseIdentity: parseIdentity,
    buildModel: buildModel,
    planDefaults: planDefaults,
    flatten: flatten,
    flattenSnapshot: flattenSnapshot,
    decodeSnapshots: decodeSnapshots,
    indexSnapshots: indexSnapshots,
    formatValue: formatValue,
    entityDisplay: entityDisplay,
    isDerivedCategory: isDerivedCategory,
    renderHelpers: {
      countStr: countStr,
      aggregateKind: aggregateKind
    }
  };
});