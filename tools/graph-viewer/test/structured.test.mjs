/**
 * structured.cjs 单元测试（node --test，零依赖）
 * 运行：cd tools/graph-viewer && node --test
 *
 * fixture 为真实 ABP_10001/CR_10001 精简 diff path 的裁剪抽样，保持文件小、可读。
 */
import test from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { gzipSync } from 'node:zlib';

const require = createRequire(import.meta.url);
const S = require('../src/structured.cjs');

/** 构造 semantic.concise.changes 形状的 fixture 行。 */
function change(path, kind, base, mine, extra) {
  return Object.assign({
    path,
    kind,
    base: base === undefined ? null : base,
    mine: mine === undefined ? null : mine,
    binary: false,
    category: 'semantic',
    noise: false,
    valueTruncated: false
  }, extra || {});
}

const ABP_FIXTURE = [
  change('DefaultProperties.AnimGraphNode_ControlRig.DestPropertyNames[8]', 'Added', null, 'ShoulderLOffset'),
  change('DefaultProperties.AnimGraphNode_ControlRig.DestPropertyNames[9]', 'Added', null, 'ShoulderROffset'),
  change('DefaultProperties.MouthRotation', 'Removed', '(MouthRotation=(-0, 0, -0.7071067811865476, 0.7071067811865477))', null),
  change('DefaultProperties.__CustomProperty_ShoulderLOffset_1837193B4193504B9C83B6B241907C3C', 'Added', null, '(__CustomProperty_ShoulderLOffset_1837193B4193504B9C83B6B241907C3C=(0, 0, 0))'),
  change('Graphs[Name=ExecuteUbergraph_ABP_10001].NodeCount', 'Changed', '184', '191'),
  change('Imports[+ /Script/CoreUObject.Vector]', 'Added', null, '/Script/CoreUObject.Vector'),
  change('OtherExports[Name=AnimBlueprintExtension_PropertyAccess_0].Properties.Subsystem.Library.CopyBatchArray[0].Copies[10].Type', 'Changed', 'EPropertyAccessCopyType::Plain', 'EPropertyAccessCopyType::Struct'),
  change('OtherExports[Name=AnimBlueprintExtension_PropertyAccess_0].Properties.Subsystem.Library.CopyBatchArray[0].Copies[29].AccessIndex', 'Added', null, '3'),
  change('OtherExports[Name=AnimGraphNode_ControlRig_0].Properties.CustomPinProperties[8].PropertyName', 'Added', null, 'ShoulderLOffset'),
  change('OtherExports[Name=AnimGraphNode_ControlRig_0].Properties.CustomPinProperties[8].bShowPin', 'Added', null, 'true'),
  change('OtherExports[Name=AnimGraphNode_ControlRig_0].Properties.CustomPinProperties[8].PropertyTooltip', 'Added', null, ''),
  change('OtherExports[Name="New Function_ContainedGraph"#4].Properties.LastStructureHash', 'Changed', 'md5[aaaabbbbccccdddd]', 'md5[1111222233334444]'),
  change('OtherExports[Name="New Function_ContainedGraph"#4].Properties.Links[10]', 'Added', null, '7'),
  change('OtherExports[Name=K2Node_VariableGet_10,Owner=AnimGraph].Properties.VariableReference.MemberName', 'Added', null, 'ShoulderLOffset'),
  change('OtherExports[Name=K2Node_VariableGet_10,Owner=AnimGraph].Properties.NodePosX', 'Added', null, '-640'),
  change('OtherExports[Name=A#38].Properties.CPPType', 'Changed', 'FVector', 'FStruct'),
  change('OtherExports[Name=A#38].Properties.Direction', 'Changed', 'Output', 'Input'),
  change('OtherExports[Name=Value#23].Properties.DefaultValue', 'Removed', '0.0', null),
];

const CR_FIXTURE = [
  change('DefaultProperties.ShoulderLOffset', 'Added', null, '(ShoulderLOffset=(X=0.000000,Y=0.000000,Z=0.000000))'),
  change('OtherExports[Name=CR_10001].Properties.NewVariables[0].VarType', 'Changed', '(Type=FVector)', '(Type=FCustomStruct)'),
  change('OtherExports[Name=CR_10001].Properties.NewVariables[0].DefaultValue', 'Changed', '(Value=0)', '(Value=1)'),
  change('OtherExports[Name=SetShoulderLTranslation].Properties.Nodes[10]', 'Added', null, '(Node=(0, 0))'),
  change('OtherExports[Name=SetShoulderLTranslation].Properties.Links[8]', 'Added', null, '3'),
  change('OtherExports[Name=A#38].Properties.CPPType', 'Changed', 'FVector', 'FStruct'),
  change('OtherExports[Name=B#38].Properties.DefaultValue', 'Changed', '(0, 0, 0)', '(1, 2, 3)'),
  change('OtherExports[Name=CachedIndex#22].Properties.AccessIndex', 'Added', null, '2'),
  change('OtherExports[Name=Transform#10].Properties.Rotation', 'Added', null, '(Pitch=0,Yaw=90,Roll=0)'),
  change('OtherExports[Name=Value#24].Properties.DefaultValue', 'Removed', 'true', null),
];

function flattenDefaults(model, extra) {
  return S.flatten(model, Object.assign({
    query: '', kind: 'all', hideBinary: false
  }, extra || {}));
}

/* ------------------------------------------------------------------ */
/* 1. path 解析 / 实体键                                                */
/* ------------------------------------------------------------------ */

test('parsePath: OtherExports identity 前缀逐字符保留（含引号与 #n）', () => {
  const cases = [
    ['OtherExports[Name=AnimGraphNode_ControlRig_0].Properties.CustomPinProperties[8].PropertyName',
      'OtherExports[Name=AnimGraphNode_ControlRig_0]', ['Properties', 'CustomPinProperties', '8', 'PropertyName']],
    ['OtherExports[Name=K2Node_VariableGet_10,Owner=AnimGraph].Properties.NodePosX',
      'OtherExports[Name=K2Node_VariableGet_10,Owner=AnimGraph]', ['Properties', 'NodePosX']],
    ['OtherExports[Name="New Function_ContainedGraph"#4].Properties.Links[10]',
      'OtherExports[Name="New Function_ContainedGraph"#4]', ['Properties', 'Links', '10']],
    ['OtherExports[Name=A#38].Properties.CPPType',
      'OtherExports[Name=A#38]', ['Properties', 'CPPType']],
    ['Graphs[Name=ExecuteUbergraph_ABP_10001].NodeCount',
      'Graphs[Name=ExecuteUbergraph_ABP_10001]', ['NodeCount']],
  ];
  for (const [path, entityKey, labels] of cases) {
    const parsed = S.parsePath(path);
    assert.equal(parsed.entityKey, entityKey, path);
    assert.deepEqual(parsed.attrSegs.map((seg) => seg.type === 'index' ? String(seg.index) : (seg.type === 'key' ? seg.key : seg.raw)), labels, path);
  }
});

test('parsePath: DefaultProperties 逐属性实体 / Imports 集合行 / 嵌套身份段', () => {
  let parsed = S.parsePath('DefaultProperties.AnimGraphNode_ControlRig.DestPropertyNames[8]');
  assert.equal(parsed.entityKey, 'DefaultProperties.AnimGraphNode_ControlRig');
  assert.equal(parsed.section, 'DefaultProperties');

  parsed = S.parsePath('DefaultProperties.__CustomProperty_ShoulderLOffset_1837193B4193504B9C83B6B241907C3C');
  assert.equal(parsed.entityKey, 'DefaultProperties.__CustomProperty_ShoulderLOffset_1837193B4193504B9C83B6B241907C3C');
  assert.equal(parsed.attrSegs.length, 0);

  parsed = S.parsePath('Imports[+ /Script/CoreUObject.Vector]');
  assert.equal(parsed.entityKey, 'Imports');
  assert.equal(parsed.attrSegs[0].type, 'value');

  parsed = S.parsePath('OtherExports[Name=AnimBlueprintExtension_PropertyAccess_0].Properties.Subsystem.Library.PathSegments[Name=ShoulderLOffset].ArrayIndex');
  assert.equal(parsed.entityKey, 'OtherExports[Name=AnimBlueprintExtension_PropertyAccess_0]');
  assert.equal(parsed.attrSegs[4].type, 'identity');
  assert.equal(S.parseIdentity(parsed.attrSegs[4].raw).name, 'ShoulderLOffset');

  assert.equal(S.parsePath('DefaultProperties["90001"]').entityKey, 'DefaultProperties["90001"]');
  assert.equal(S.parsePath('Package.ExportCount').entityKey, 'Package');
});

test('parseIdentity: Name/Owner/Class 与出现序号', () => {
  assert.deepEqual(
    { name: S.parseIdentity('Name=K2Node_VariableGet_10,Owner=AnimGraph').name, owner: S.parseIdentity('Name=K2Node_VariableGet_10,Owner=AnimGraph').owner },
    { name: 'K2Node_VariableGet_10', owner: 'AnimGraph' });

  const quoted = S.parseIdentity('Name="New Function_ContainedGraph"#4');
  assert.equal(quoted.name, 'New Function_ContainedGraph');
  assert.equal(quoted.occurrence, 4);
  assert.equal(quoted.nameQuoted, true);

  const pin = S.parseIdentity('Name=Value#24');
  assert.equal(pin.name, 'Value');
  assert.equal(pin.occurrence, 24);
  assert.equal(pin.nameQuoted, false);

  assert.equal(S.parseIdentity('Class=AnimGraphNode_ControlRig').className, 'AnimGraphNode_ControlRig');
});

/* ------------------------------------------------------------------ */
/* 2. 模型构建 / 实体标题 / 派生折叠                                    */
/* ------------------------------------------------------------------ */

test('buildModel: ABP 抽样 → 实体分组 / 实体键 / 叶子 rawRef / 两栏值', () => {
  const model = S.buildModel({ rows: ABP_FIXTURE }, {});
  const keys = model.entities.map((entity) => entity.key);
  assert.ok(keys.includes('OtherExports[Name=AnimGraphNode_ControlRig_0]'));
  assert.ok(keys.includes('OtherExports[Name=AnimBlueprintExtension_PropertyAccess_0]'));
  assert.ok(keys.includes('DefaultProperties.MouthRotation'));
  assert.ok(keys.includes('Imports'));
  assert.ok(keys.includes('Graphs[Name=ExecuteUbergraph_ABP_10001]'));

  const cir = model.entities.find((entity) => entity.key === 'OtherExports[Name=AnimGraphNode_ControlRig_0]');
  assert.equal(cir.title, 'AnimGraphNode_ControlRig_0');
  assert.equal(cir.hint, 'AnimGraphNode_ControlRig');
  assert.equal(cir.kinds.added, 3);
  assert.equal(cir.leaves[0].rawRef, ABP_FIXTURE.findIndex((row) => row.path.endsWith('CustomPinProperties[8].PropertyName')));

  // Changed 叶子两侧值 + 词级高亮可用的 text；Removed 仅 base、Added 仅 mine
  const changed = S.flatten(model, { query: 'CopyBatchArray' }).find((row) => row.t === 'leaf');
  assert.equal(changed.kind, 'changed');
  assert.equal(changed.leaf.base.present, true);
  assert.equal(changed.leaf.mine.present, true);
  assert.equal(changed.leaf.base.text, 'Plain');
  assert.equal(changed.leaf.mine.text, 'Struct');

  const removed = S.flatten(model, { query: 'MouthRotation' }).find((row) => row.t === 'leaf');
  assert.equal(removed.kind, 'removed');
  assert.equal(removed.leaf.mine.present, false);
  assert.equal(removed.leaf.base.text, '(0, 0, -0.7071, 0.7071)');
});

test('buildModel: 内部实体检测 —— 扩展缓存 / 匿名 RigVM pin / 引号函数名不算内部', () => {
  const model = S.buildModel({ rows: CR_FIXTURE }, {});
  const byKey = Object.fromEntries(model.entities.map((entity) => [entity.key, entity]));
  assert.equal(byKey['OtherExports[Name=A#38]'].internal, true);
  assert.equal(byKey['OtherExports[Name=A#38]'].reason, 'rigvm-pin');
  assert.equal(byKey['OtherExports[Name=CachedIndex#22]'].internal, true);
  assert.equal(byKey['OtherExports[Name=SetShoulderLTranslation]'].internal, false);
  assert.equal(byKey['OtherExports[Name=CR_10001]'].internal, false);

  const abp = S.buildModel({ rows: ABP_FIXTURE }, {}).entities.find((entity) => entity.key === 'OtherExports[Name=AnimBlueprintExtension_PropertyAccess_0]');
  assert.equal(abp.internal, true);
  assert.equal(abp.reason, 'extension');
  assert.equal(abp.hint, '编译缓存扩展');
});

test('buildModel: 派生/内部折叠 —— 纯新增组折叠、含变更组默认展开并带警示', () => {
  const model = S.buildModel({ rows: CR_FIXTURE }, {});
  const folds = model.sections.flatMap((section) => section.items.filter((item) => item.type === 'fold'));
  const changedFold = folds.find((fold) => fold.hasNonAdded);
  const addedFold = folds.find((fold) => !fold.hasNonAdded);
  assert.ok(changedFold, '应存在含变更/删除的内部折叠组');
  assert.ok(addedFold, '应存在纯新增的内部折叠组');
  assert.equal(changedFold.openByDefault, true, '含 Changed/Removed 的折叠组不得默认折叠');
  assert.equal(addedFold.openByDefault, false, '纯 Added 的派生组默认折叠');
  assert.ok(changedFold.note.includes('⚠'));

  const rows = flattenDefaults(model);
  const foldRow = rows.find((row) => row.t === 'fold' && row.open);
  assert.ok(foldRow);
  // 折叠组展开后，其内部实体头可见（changed 行不被静默隐藏）
  const nested = rows.findIndex((row) => row.t === 'fold' && row.open);
  assert.ok(rows.slice(nested + 1).some((row) => row.t === 'entity' && row.inFold));
});

test('buildModel: 完整模式的序列化/二进制兜底行进入派生分类折叠（不混入主树）', () => {
  const rows = [
    change('Package.ExportCount', 'Changed', '453', '455', { category: 'derivedSaveMetadata', noise: true }),
    change('OtherExports[Name=AnimBlueprintExtension_Attributes_0].RawSerialHash', 'Changed', 'md5[aaaabbbbccccdddd]', 'md5[1111222233334444]', { category: 'binaryFallback', noise: true }),
    change('Imports[110]', 'Changed', '/Script/Engine', '/Script/CoreUObject.Vector', { category: 'imports', noise: true }),
    change('OtherExports[Name=AnimGraphNode_ControlRig_0].Properties.NodePosX', 'Changed', '-160', '-150'),
  ];
  const model = S.buildModel({ rows }, {});
  assert.equal(model.stats.derived, 3);
  assert.equal(model.entities.length, 1);
  assert.deepEqual(model.derivedFolds.map((fold) => fold.category).sort(), ['binaryFallback', 'derivedSaveMetadata', 'imports']);
  assert.ok(model.derivedFolds.every((fold) => fold.openByDefault === false));
  const defaultRows = flattenDefaults(model);
  assert.equal(defaultRows.filter((row) => row.t === 'fold').length, model.derivedFolds.length);
});

test('buildModel: graphCovered（图覆盖）行归入派生分类折叠且不混入主树', () => {
  const rows = [
    change('OtherExports[Name=AnimGraphNode_ControlRig_0].Properties.NodeGuid', 'Changed', 'aaa', 'bbb', { category: 'graphCovered' }),
    change('OtherExports[Name=AnimGraphNode_ControlRig_0].Properties.NodePosX', 'Changed', '-160', '-150'),
  ];
  const model = S.buildModel({ rows }, {});
  assert.equal(model.stats.derived, 1);
  assert.equal(model.entities.length, 1);
  const fold = model.derivedFolds.find((item) => item.category === 'graphCovered');
  assert.ok(fold, 'graphCovered 应生成派生分类折叠');
  assert.ok(fold.label.includes('图覆盖'), '折叠标签应含分类显示名「图覆盖」：' + fold.label);
  assert.equal(fold.openByDefault, false, '派生分类折叠默认折叠');
  const defaultRows = flattenDefaults(model);
  const foldRow = defaultRows.find((row) => row.t === 'fold' && row.id === 'derived:graphCovered');
  assert.ok(foldRow, '默认视图应出现 graphCovered 折叠行');
  assert.equal(foldRow.open, false);
  // 主树（唯一实体）只含 NodePosX；NodeGuid 只在折叠内，默认不可见
  const visiblePaths = defaultRows.filter((row) => row.t === 'leaf').map((row) => row.path);
  assert.ok(visiblePaths.some((path) => path.endsWith('.NodePosX')));
  assert.ok(!visiblePaths.some((path) => path.endsWith('.NodeGuid')));
});

test('buildModel: 旧报告无 graphCovered 分类时不受影响', () => {
  const model = S.buildModel({ rows: [change('DefaultProperties.MouthRotation', 'Removed', '(0, 0, 0, 1)', null)] }, {});
  assert.equal(model.derivedFolds.length, 0);
  assert.equal(flattenDefaults(model).filter((row) => row.t === 'fold').length, 0);
});

test('buildModel: ignored 行单独成「按规则忽略」折叠组，不进入主树', () => {
  const model = S.buildModel({
    rows: [change('OtherExports[Name=AnimGraphNode_ControlRig_0].Properties.NodePosX', 'Changed', '-160', '-150')],
    ignored: [change('OtherExports[Name=RigVMModel].Properties.RegisteredTypes[0]', 'Changed', 'A', 'B', { kind: 'Ignored', category: 'ignored' })]
  }, {});
  assert.ok(model.ignoredFold);
  assert.equal(model.ignoredFold.members.length, 1);
  const rows = flattenDefaults(model);
  const ignoredFold = rows.find((row) => row.t === 'fold' && row.id === 'ignored');
  assert.ok(ignoredFold);
  assert.equal(ignoredFold.open, false);
});

/* ------------------------------------------------------------------ */
/* 3. flatten：默认预算 / 过滤 / 搜索                                   */
/* ------------------------------------------------------------------ */

test('flatten: ABP 抽样默认首屏行数 ≤200，实体/目录行结构正确', () => {
  const model = S.buildModel({ rows: ABP_FIXTURE }, {});
  const rows = flattenDefaults(model);
  assert.ok(rows.length <= 200, '首屏 DOM 行应 ≤200，实际 ' + rows.length);
  assert.equal(rows[0].t, 'section');
  assert.equal(rows[0].label, 'OtherExports');
  const entityRow = rows.find((row) => row.t === 'entity');
  assert.ok(entityRow);
  assert.ok(entityRow.depth >= 1);
  // 每行都有两侧可渲染数据（leaf）或标签（node/entity/fold/section）
  rows.forEach((row) => {
    if (row.t === 'leaf') assert.ok(row.leaf && row.leaf.mine && row.leaf.base);
    else assert.ok(typeof row.label === 'string' && row.label.length >= 0);
  });
});

test('flatten: 大样本默认实体展开受行预算约束（≤200）', () => {
  const rows = [];
  for (let i = 0; i < 60; i++) {
    rows.push(change('OtherExports[Name=Node' + i + '].Properties.CustomPinProperties[0].PropertyName', 'Added', null, 'Pin' + i));
    rows.push(change('OtherExports[Name=Node' + i + '].Properties.CustomPinProperties[0].bShowPin', 'Added', null, 'true'));
  }
  for (let i = 0; i < 40; i++) rows.push(change('OtherExports[Name=Pin' + i + '#2].Properties.CPPType', 'Changed', 'FVector', 'FStruct'));
  const model = S.buildModel({ rows }, {});
  const defaultRows = flattenDefaults(model);
  assert.ok(defaultRows.length <= 200, '默认行数应 ≤200，实际 ' + defaultRows.length);
  // 含变更/删除的内部实体折叠组默认展开 + 警示
  const changedFold = defaultRows.find((row) => row.t === 'fold' && row.open);
  assert.ok(changedFold);
});

test('flatten: 搜索过滤仅保留命中叶子与祖先，并自动展开', () => {
  const model = S.buildModel({ rows: ABP_FIXTURE }, {});
  const rows = S.flatten(model, { query: 'ShoulderLOffset' });
  assert.ok(rows.length > 0);
  const leafRows = rows.filter((row) => row.t === 'leaf');
  assert.ok(leafRows.length > 0);
  assert.ok(leafRows.every((row) => (row.label + row.path + JSON.stringify(row.leaf) ).toLowerCase().includes('shoulder')));
  // 每个 leaf 的祖先链都在（depth 连续）
  rows.forEach((row, index) => {
    if (row.t !== 'leaf') return;
    for (let depth = 1; depth < row.depth; depth++) {
      assert.ok(rows.slice(0, index).some((prev) => prev.depth === depth && prev.entityKey === row.entityKey), 'leaf 祖先缺失 depth=' + depth);
    }
  });
  // 非命中实体被过滤
  assert.equal(rows.filter((row) => row.t === 'entity' && row.label === 'AnimGraph').length, 0);
});

test('flatten: kind 过滤 / hideBinary 与折叠态可控', () => {
  const model = S.buildModel({ rows: ABP_FIXTURE }, {});
  const removed = S.flatten(model, { kind: 'removed' });
  assert.ok(removed.some((row) => row.t === 'leaf' && row.kind === 'removed'));
  assert.ok(removed.filter((row) => row.t === 'leaf').every((row) => row.kind === 'removed'));

  const added = S.flatten(model, { kind: 'added' });
  assert.ok(added.filter((row) => row.t === 'leaf').every((row) => row.kind === 'added'));

  const collapsed = S.flatten(model, { expandedEntities: { 'OtherExports[Name=AnimGraphNode_ControlRig_0]': false } });
  const entityRow = collapsed.find((row) => row.t === 'entity' && row.label === 'AnimGraphNode_ControlRig_0');
  assert.equal(entityRow.open, false);
  assert.equal(collapsed.filter((row) => row.t === 'leaf' && row.entityKey === 'OtherExports[Name=AnimGraphNode_ControlRig_0]').length, 0);
});

/* ------------------------------------------------------------------ */
/* 4. 值友好化                                                          */
/* ------------------------------------------------------------------ */

test('formatValue: 结构/包装/类型/原始值保留', () => {
  const cases = [
    ['MouthRotation', '(-0, 0, -0.7071067811865476, 0.7071067811865477)', '(0, 0, -0.7071, 0.7071)', 'quat'],
    ['NodePosX', '-640', '-640', 'number'],
    ['bShowPin', 'true', 'true', 'bool'],
    ['ControlRigClass', 'TObjectPtr[/Game/Res/Characters/10001/Animations/CR_10001.CR_10001_C]', 'CR_10001_C', 'object'],
    ['NodeGuid', '5ed38300-307b-4f94-a1ba-24fbfe0b7ec3', '5ed38300…', 'guid'],
    ['RawSerialHash', 'md5[e07e8c4b88af4663f7b0c148377902e0]', 'md5 e07e8c4b…', 'hash'],
    ['Data', 'raw-struct[AAAA] (69 bytes)', 'raw-struct · 69B', 'raw'],
    ['CopyType', 'EPropertyAccessCopyType::Plain', 'Plain', 'enum'],
    ['NodeColor', '(R=0.050000,G=0.250000,B=0.050000,A=1.000000)', '#0d400d', 'color'],
    ['ShoulderLRotation', '(Pitch=75,Yaw=180,Roll=103)', 'Pitch 75, Yaw 180, Roll 103', 'rotator'],
    ['ShoulderLLocation', '(X=0.000000,Y=0.000000,Z=0.000000)', '(0, 0, 0)', 'vector'],
    ['Path', 'FFieldPath[Owner=ABP_10001_C; Path=__CustomProperty_X_1837193B4193504B9C83B6B241907C3C]', '__CustomProperty_X_1837193B4193504B9C83B6B241907C3C', 'object'],
    ['Null', 'null', 'None', 'null'],
  ];
  for (const [label, raw, text, type] of cases) {
    const formatted = S.formatValue(label, raw);
    assert.equal(formatted.text, text, label);
    assert.equal(formatted.type, type, label);
    assert.equal(formatted.raw, raw, label + ' 原始值必须保留');
  }
  // 用户命名不翻译
  assert.equal(S.formatValue('PropertyName', 'ShoulderLOffset').text, 'ShoulderLOffset');
});

/* ------------------------------------------------------------------ */
/* 5. S1 快照解码 / 展平                                                */
/* ------------------------------------------------------------------ */

const SNAPSHOT_BUNDLE = {
  v: 1,
  entities: [
    {
      k: 'OtherExports[Name=AnimGraphNode_ControlRig_0]',
      s: 'mine',
      t: 'ControlRig',
      n: 8,
      d: {
        Name: 'AnimGraphNode_ControlRig_0',
        Class: 'AnimGraphNode_ControlRig',
        Properties: {
          NodePosX: -160,
          CustomPinProperties: [
            { PropertyName: 'LookPitch', bShowPin: ['@', null, true, 45] },
            { PropertyName: 'ShoulderLOffset', bShowPin: ['@', false, true, 46], Direction: ['@', 'Output', null, 47] }
          ]
        }
      }
    },
    { k: 'DefaultProperties.MouthRotation', s: 'base', t: 'MouthRotation', n: 1, d: ['@', '(-0, 0, -0.7071, 0.7071)', null, 3] }
  ]
};

function encodedGzip(bundle) {
  return { v: 1, encoding: 'gzip+base64', data: gzipSync(Buffer.from(JSON.stringify(bundle), 'utf8')).toString('base64') };
}

test('decodeSnapshots: gzip+base64 与 json 两种编码', async () => {
  const gz = await S.decodeSnapshots(encodedGzip(SNAPSHOT_BUNDLE));
  assert.equal(gz.entities.length, 2);
  assert.equal(gz.entities[0].k, 'OtherExports[Name=AnimGraphNode_ControlRig_0]');

  const plain = await S.decodeSnapshots({ v: 1, encoding: 'json', data: JSON.stringify(SNAPSHOT_BUNDLE) });
  assert.equal(plain.entities.length, 2);

  await assert.rejects(S.decodeSnapshots(null), /快照数据/);
  await assert.rejects(S.decodeSnapshots({ encoding: 'bogus', data: 'x' }), /不支持/);
  await assert.rejects(S.decodeSnapshots({ v: 2, encoding: 'json', data: '{"v":2,"entities":[]}' }), /版本/);
});

test('indexSnapshots: 按实体键建索引', async () => {
  const bundle = await S.decodeSnapshots(encodedGzip(SNAPSHOT_BUNDLE));
  const index = S.indexSnapshots(bundle);
  assert.equal(index.count, 2);
  assert.ok(index.entities['DefaultProperties.MouthRotation']);
  assert.equal(index.entities['DefaultProperties.MouthRotation'].s, 'base');
});

test('flattenSnapshot: 4 元组标记 → Added 仅右 / Removed 仅左 / Changed 双侧', async () => {
  const bundle = await S.decodeSnapshots(encodedGzip(SNAPSHOT_BUNDLE));
  const index = S.indexSnapshots(bundle);
  const entity = index.entities['OtherExports[Name=AnimGraphNode_ControlRig_0]'];

  const rows = S.flattenSnapshot(entity, { onlyChanged: true, entityKey: entity.k, hasBase: true, hasMine: true }).rows;
  const changed = rows.find((row) => row.t === 'snap-leaf' && row.kind === 'changed');
  assert.ok(changed);
  assert.equal(changed.leaf.base.text, 'false');
  assert.equal(changed.leaf.mine.text, 'true');
  assert.equal(changed.rawRef, 46);

  const added = rows.find((row) => row.t === 'snap-leaf' && row.kind === 'added');
  assert.ok(added);
  assert.equal(added.leaf.base.present, false);
  assert.equal(added.leaf.mine.present, true);

  const removedEntity = index.entities['DefaultProperties.MouthRotation'];
  const removedRows = S.flattenSnapshot(removedEntity, { onlyChanged: true, entityKey: removedEntity.k, hasBase: true, hasMine: false }).rows;
  const removed = removedRows.find((row) => row.t === 'snap-leaf');
  assert.equal(removed.kind, 'removed');
  assert.equal(removed.leaf.mine.present, false);
  assert.equal(removed.sideMissing, 'mine');

  // 根是 4 元组时作为单行值显示
  assert.equal(removedRows[0].kind, 'removed');
  assert.equal(removedRows[0].leaf.base.text, '(0, 0, -0.7071, 0.7071)');
});

test('flattenSnapshot: 只看变更隐藏未变上下文；关闭后显示灰色上下文', async () => {
  const bundle = await S.decodeSnapshots(encodedGzip(SNAPSHOT_BUNDLE));
  const entity = S.indexSnapshots(bundle).entities['OtherExports[Name=AnimGraphNode_ControlRig_0]'];

  const onlyChanged = S.flattenSnapshot(entity, { onlyChanged: true, hasBase: true, hasMine: true }).rows;
  assert.ok(!onlyChanged.some((row) => row.t === 'snap-leaf' && row.ctx === true), '只看变更不显示未变叶子');

  const withContext = S.flattenSnapshot(entity, { onlyChanged: false, hasBase: true, hasMine: true }).rows;
  assert.ok(withContext.some((row) => row.t === 'snap-leaf' && row.ctx === true));
  assert.ok(withContext.length > onlyChanged.length);
  assert.ok(withContext.some((row) => row.label === 'Class'));
});

test('flattenSnapshot: 单实体行数上限（对象较大时截断标记）', async () => {
  const bundle = await S.decodeSnapshots(encodedGzip(SNAPSHOT_BUNDLE));
  const entity = S.indexSnapshots(bundle).entities['OtherExports[Name=AnimGraphNode_ControlRig_0]'];
  const result = S.flattenSnapshot(entity, { onlyChanged: false, maxRows: 3 });
  assert.equal(result.rows.length, 3);
  assert.equal(result.truncated, true);
  // 正常对象的行数上限为 480
  const full = S.flattenSnapshot(entity, { onlyChanged: false, maxRows: 480 });
  assert.ok(full.rows.length <= 480);
});

test('flattenSnapshot: 快照缺失返回空行（前端降级提示）', () => {
  const missing = S.flattenSnapshot(null, {});
  assert.equal(missing.rows.length, 0);
  assert.equal(missing.nodeCount, 0);
});