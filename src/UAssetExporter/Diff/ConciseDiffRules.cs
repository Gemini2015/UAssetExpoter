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
}