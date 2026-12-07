namespace UAssetExporter.Diff;

/// <summary>
/// 一条语义差异的「来源分类」。分类只用于展示层降噪与 JSON/HTML 分组，
/// <b>不改变</b> <see cref="DiffReport.HasChanges"/>、退出码与摘要原始计数。
/// <para>
/// 分类判据见 <see cref="DiffClassification"/>；精简模式（<see cref="DiffMode.Concise"/>）默认隐藏
/// <see cref="Imports"/> 索引漂移、<see cref="Serialization"/>、<see cref="BinaryFallback"/>、
/// <see cref="DerivedSaveMetadata"/> 与 <see cref="GraphCovered"/>，完整模式（<see cref="DiffMode.Full"/>）全量展示。
/// </para>
/// </summary>
public enum DiffCategory
{
    /// <summary>普通语义差异（默认分类；不确定时一律算语义，宁可保守少隐藏）。</summary>
    Semantic = 0,

    /// <summary>
    /// <c>Imports</c> 表差异。完整模式保留既有的按下标比较结果（索引漂移噪声）；
    /// 精简模式按导入值集合比较，只输出新增 / 删除的 import 路径（人类可读），不输出索引漂移。
    /// </summary>
    Imports = 1,

    /// <summary>
    /// UE 序列化簿记字段（FPropertyPathSegment 的 <c>PathSegmentStartIndex</c> / <c>PathSegmentCount</c> 等）：
    /// 由其它数据推导出的下标/长度，本身不携带用户语义。
    /// </summary>
    Serialization = 2,

    /// <summary>
    /// 二进制载荷兜底差异（<c>Payloads.*</c>、<c>ExtrasHash/ExtrasSize/RawDataHash/RawDataSize/RawSerialHash/RawSerialSize</c>）。
    /// 这些值是字节级 hash/size，能指示「某处二进制变了」但无法定位用户语义，精简模式聚合为计数。
    /// </summary>
    BinaryFallback = 3,

    /// <summary>
    /// 存档派生元信息（<c>Package.ImportCount/ExportCount/NameCount/RecordedEngineVersion</c> 等）：
    /// 由资产内容/编辑环境推导，不是被测资产的用户语义。<c>ObjectVersion/PackageFlags</c> 等仍算语义（保守）。
    /// </summary>
    DerivedSaveMetadata = 4,

    /// <summary>
    /// 图覆盖差异：蓝图 / 动画蓝图的 <b>node graph 已覆盖</b> 的派生噪声 —— 图节点的导出对象
    /// （<c>K2Node_*</c> / <c>AnimGraphNode_*</c> / <c>AnimBlueprintExtension_*</c> 等）重建/重命名、
    /// <c>Graphs[...].NodeCount/FunctionFlags/Type</c> 等图派生统计、图导出上的
    /// <c>.Properties.Nodes[...]</c> 节点引用列表、以及 <c>Functions[...]</c> 只差末尾 <c>_&lt;数字&gt;</c>
    /// 槽位的导出名漂移。这些差异在图 diff / Node Graph 里已有更准确的呈现，语义 diff 重复输出只会淹没
    /// 真实改动；判据见 <see cref="ConciseDiffRules"/> 的图覆盖规则。精简模式隐藏、完整模式可见。
    /// </summary>
    GraphCovered = 5,
}

/// <summary><see cref="DiffCategory"/> 的稳定 JSON / 报告文本名称（续期兼容契约）。</summary>
public static class DiffCategoryNames
{
    /// <summary>camelCase JSON 名：semantic / imports / serialization / binaryFallback / derivedSaveMetadata / graphCovered。</summary>
    public static string ToJsonName(DiffCategory category) => category switch
    {
        DiffCategory.Imports => "imports",
        DiffCategory.Serialization => "serialization",
        DiffCategory.BinaryFallback => "binaryFallback",
        DiffCategory.DerivedSaveMetadata => "derivedSaveMetadata",
        DiffCategory.GraphCovered => "graphCovered",
        _ => "semantic",
    };

    /// <summary>中文展示名（报告里的人类可读说明）。</summary>
    public static string ToDisplayName(DiffCategory category) => category switch
    {
        DiffCategory.Imports => "imports 索引漂移",
        DiffCategory.Serialization => "序列化簿记",
        DiffCategory.BinaryFallback => "二进制兜底",
        DiffCategory.DerivedSaveMetadata => "存档元信息",
        DiffCategory.GraphCovered => "图覆盖",
        _ => "语义",
    };

    /// <summary>按 JSON 名解析（大小写不敏感）；未知值返回 false。</summary>
    public static bool TryParseJsonName(string? name, out DiffCategory category)
    {
        switch (name?.Trim().ToLowerInvariant())
        {
            case "semantic":
                category = DiffCategory.Semantic;
                return true;
            case "imports":
                category = DiffCategory.Imports;
                return true;
            case "serialization":
                category = DiffCategory.Serialization;
                return true;
            case "binaryfallback":
                category = DiffCategory.BinaryFallback;
                return true;
            case "derivedsavemetadata":
                category = DiffCategory.DerivedSaveMetadata;
                return true;
            case "graphcovered":
                category = DiffCategory.GraphCovered;
                return true;
            default:
                category = DiffCategory.Semantic;
                return false;
        }
    }
}