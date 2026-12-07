namespace UAssetExporter.Diff;

/// <summary>
/// 精简模式（<see cref="DiffMode.Concise"/>）的分类 / 降噪规则（可配置）。
/// <para>
/// 默认值依据真实资产对（ABP_10001 旧版本→新版本 等）的噪声样本确定，判定原则：
/// <b>宁可保守，不确定的一律算语义</b>（不确定的字段保留在精简视图里，避免误藏真实变更）。
/// </para>
/// <para>规则清单：</para>
/// <list type="bullet">
/// <item><b>Imports</b>：完整模式沿用按下标比较（会因一条 import 插入产生几十条索引漂移）；
///       精简模式改为按导入值集合比较，只输出真正新增 / 删除的 import 路径（<see cref="SetCompareImports"/>）。</item>
/// <item><b>序列化簿记</b>：FPropertyPathSegment 的 <c>PathSegmentStartIndex</c>（下标）与
///       <c>PathSegmentCount</c>（长度），由 segments 数组位置推导，不携带用户语义（<see cref="SerializationLeafNames"/>）。</item>
/// <item><b>二进制兜底</b>：<c>Payloads.*</c> 与 <c>ExtrasHash/ExtrasSize/RawDataHash/RawDataSize/RawSerialHash/RawSerialSize</c>
///       是字节级 hash/size，能证明「字节变了」但无法定位语义；精简模式聚合为计数（<see cref="ClassifyPayloadsAsNoise"/>）。</item>
/// <item><b>存档派生元信息</b>：<c>Package.ImportCount/ExportCount/NameCount/RecordedEngineVersion</c>
///       由资产内容与编辑环境推导（重新保存即变化），不是资产语义（<see cref="DerivedPackageKeys"/>）。
///       注意 <c>Package.ObjectVersion/ObjectVersionUE5/PackageFlags</c> 仍算语义（可能代表引擎升级，保守保留）。</item>
/// <item><b>图覆盖</b>：蓝图 / 动画蓝图的 node graph 已覆盖的派生噪声（分类见 <see cref="DiffCategory.GraphCovered"/>）：
///       <list type="bullet">
///       <item>图节点的导出对象重建/重命名（<c>OtherExports[Name=K2Node_*/AnimGraphNode_*/...]</c>，
///             <see cref="GraphNodeExportPrefixes"/>）；</item>
///       <item>图派生统计（<c>Graphs[...].NodeCount/FunctionFlags/Type</c> 等，<see cref="GraphSectionPrefixes"/>）；</item>
///       <item>图导出上的节点引用列表（<c>OtherExports[Name=AnimGraph].Properties.Nodes[...]</c>，
///             <see cref="GraphNodeListPathFragment"/>）；</item>
///       <item><c>Functions[...]</c> 导出名只差末尾 <c>_&lt;数字&gt;</c> 槽位的重命名（重存导致的槽位漂移，
///             <see cref="ClassifyFunctionsSlotNoise"/>）；归一化后仍不同则是真实函数重命名，保留为语义。</item>
///       </list>
///       这些差异在图 diff / Node Graph 中已有更准确的呈现，语义 diff 只做去重展示（不改变 HasChanges/退出码）。</item>
/// </list>
/// </summary>
public sealed class ConciseDiffRules
{
    /// <summary>默认规则（单例；不可变）。</summary>
    public static ConciseDiffRules Default { get; } = new();

    /// <summary>
    /// 视为「序列化簿记」的字段末段名（区分大小写，与导出契约的字段名一致）。
    /// 默认：PathSegmentStartIndex / PathSegmentCount。
    /// </summary>
    public IReadOnlySet<string> SerializationLeafNames { get; init; } =
        new HashSet<string>(StringComparer.Ordinal) { "PathSegmentStartIndex", "PathSegmentCount" };

    /// <summary>
    /// 视为「存档派生元信息」的 <c>Package.*</c> 字段名。
    /// 默认：ImportCount / ExportCount / NameCount / RecordedEngineVersion。
    /// </summary>
    public IReadOnlySet<string> DerivedPackageKeys { get; init; } =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "ImportCount", "ExportCount", "NameCount", "RecordedEngineVersion",
        };

    /// <summary>导入表的键名（完整模式按下标比较；精简模式按值集合比较）。</summary>
    public IReadOnlyCollection<string> ImportsKeys { get; init; } = new[] { "Imports" };

    /// <summary>
    /// 是否把 imports 表改为按值集合比较：精简模式隐藏索引漂移，只输出新增/删除的 import 值。
    /// 关闭后精简模式将把 imports 表差异视为普通差异原样展示（不推荐）。
    /// </summary>
    public bool SetCompareImports { get; init; } = true;

    /// <summary>是否把二进制载荷兜底差异（<see cref="DiffEntry.IsBinary"/>）归为噪声并在精简模式隐藏。</summary>
    public bool ClassifyPayloadsAsNoise { get; init; } = true;

    /// <summary>
    /// 「图节点导出对象」的名字前缀（区分大小写；<c>OtherExports</c> / <c>Exports</c> 列表元素的
    /// <c>Name</c> 部分）。这些导出是蓝图 node graph 的节点对象：重存会整体重建/重命名，属于图 diff 已覆盖的噪声。
    /// 默认：K2Node_ / AnimGraphNode_ / AnimState / AnimGraph / EdGraph / EdGraphNode / AnimationGraph /
    /// AnimationState / AnimBlueprintExtension_。
    /// </summary>
    public IReadOnlyCollection<string> GraphNodeExportPrefixes { get; init; } =
        new[]
        {
            "K2Node_", "AnimGraphNode_", "AnimState", "AnimGraph", "EdGraph", "EdGraphNode",
            "AnimationGraph", "AnimationState", "AnimBlueprintExtension_",
        };

    /// <summary>
    /// 「图派生统计」路径前缀（区分大小写）：命中即图覆盖。默认 <c>Graphs[</c>（Graphs 身份列表下的
    /// <c>NodeCount/FunctionFlags/Type</c> 等由图内容推导）。
    /// </summary>
    public IReadOnlyCollection<string> GraphSectionPrefixes { get; init; } = new[] { "Graphs[" };

    /// <summary>
    /// 图导出上的「节点引用列表」路径片段（区分大小写）：路径包含该片段即图覆盖
    /// （<c>OtherExports[Name=AnimGraph].Properties.Nodes[...]</c> 之类由节点集合推导的引用列表）。
    /// 设为 null 或空串可关闭该规则。
    /// </summary>
    public string? GraphNodeListPathFragment { get; init; } = ".Properties.Nodes[";

    /// <summary>
    /// 是否把 <c>Functions[...]</c> 的「导出名尾号槽位漂移」归为图覆盖：base/mine 均为字符串且去掉末尾
    /// <c>_\d+</c> 后相等（重存把 <c>..._13</c> 排成 <c>..._6</c>）；归一化后不等则是真实函数重命名，保持语义。
    /// </summary>
    public bool ClassifyFunctionsSlotNoise { get; init; } = true;
}