using UAssetAPI;

namespace UAssetExporter.Parsing;

/// <summary>
/// 单次资产加载的诊断信息：warning 列表 + 内存/耗时统计。
/// <para>
/// 设计目的：安全解析（两阶段）把“包级解析”和“逐导出解析”分开，单个导出失败不再让整次加载失败；
/// 失败面通过 <see cref="Warnings"/> 暴露给调用方/测试，内存与耗时通过 <see cref="Stats"/> 可观测。
/// </para>
/// </summary>
public sealed class AssetLoadResult
{
    public AssetLoadResult(UAsset asset, IReadOnlyList<AssetLoadWarning> warnings, AssetLoadStats stats)
    {
        Asset = asset ?? throw new ArgumentNullException(nameof(asset));
        Warnings = warnings ?? throw new ArgumentNullException(nameof(warnings));
        Stats = stats ?? throw new ArgumentNullException(nameof(stats));
    }

    /// <summary>加载完成的资产。失败的导出已 fail-closed 降级为 <c>RawExport</c>（保留原始字节）。</summary>
    public UAsset Asset { get; }

    /// <summary>加载过程中的非致命警告（按产生顺序；数量可能较多，调用方负责汇总展示）。</summary>
    public IReadOnlyList<AssetLoadWarning> Warnings { get; }

    /// <summary>加载统计（耗时 / 导出计数 / 内存 / GC）。</summary>
    public AssetLoadStats Stats { get; }
}

/// <summary>安全解析警告类别。</summary>
public enum AssetLoadWarningKind
{
    /// <summary>导出类属于 UAssetAPI 无法语义解析（自定义序列化）的已知类，直接按原始字节处理。</summary>
    KnownUnparseableClass,

    /// <summary>单个导出解析抛异常，已回退为原始字节。</summary>
    ParseException,

    /// <summary>触发内存预算保护：已中止剩余导出的语义解析（回退原始字节）。</summary>
    MemoryBudgetExceeded,

    /// <summary>单个导出解析期间分配异常大（UAssetAPI 病态解析的内存放大），已主动回收；导出已回退原始字节。</summary>
    PathologicalAllocation,

    /// <summary>依赖排序失败，已退回按导出表顺序解析（不影响加载成功，但可能与全量解析顺序不同）。</summary>
    DependencyOrderFallback,
}

/// <summary>一条安全解析警告。导出级警告带 0 基导出索引；资产级警告索引为 -1。</summary>
/// <param name="Kind">警告类别。</param>
/// <param name="ExportIndex">0 基导出索引；资产级警告为 -1。</param>
/// <param name="ExportName">导出对象名（资产级警告为空字符串）。</param>
/// <param name="ClassName">导出类名（不可用时为空字符串）。</param>
/// <param name="Message">人类可读说明。</param>
public sealed record AssetLoadWarning(
    AssetLoadWarningKind Kind,
    int ExportIndex,
    string ExportName,
    string ClassName,
    string Message);

/// <summary>安全解析统计。所有计数与耗时均为“本次加载”口径（不跨加载累计）。</summary>
public sealed record AssetLoadStats
{
    /// <summary>是否走了两阶段安全解析（false 表示包内没有可解析导出，等价旧全量解析的跳过分支）。</summary>
    public bool UsedSafeParsing { get; init; }

    /// <summary>阶段 1（包级 header/名称表/导入表/导出表/原始字节）耗时。</summary>
    public long Phase1Milliseconds { get; init; }

    /// <summary>阶段 2（逐导出语义解析）耗时；未走安全解析时为 0。</summary>
    public long ExportParseMilliseconds { get; init; }

    /// <summary>包内导出总数。</summary>
    public int ExportCount { get; init; }

    /// <summary>成功完成语义解析的导出数（<c>NormalExport</c> 及其子类，或解析成功后的具体子类）。</summary>
    public int ParsedExportCount { get; init; }

    /// <summary>因类名命中“已知不可解析类”而直接按原始字节处理的导出数。</summary>
    public int KnownUnparseableExportCount { get; init; }

    /// <summary>解析抛异常并回退原始字节的导出数。</summary>
    public int ParseExceptionCount { get; init; }

    /// <summary>最终不是语义对象（保持/回退为 <c>RawExport</c>）的导出数，等于已知类 + 解析异常 + 预算中止波及的剩余导出。</summary>
    public int RawFallbackExportCount { get; init; }

    /// <summary>是否触发内存预算保护（触发后剩余导出不再语义解析，加载本身仍然成功）。</summary>
    public bool MemoryBudgetExceeded { get; init; }

    /// <summary>解析期间单导出分配超过“大分配阈值”的导出数（触发主动回收；通常是 UAssetAPI 病态解析）。</summary>
    public int PathologicalAllocationExportCount { get; init; }

    /// <summary>解析期间主动触发的 full GC 次数（仅在托管堆超过软上限时触发，并非固定节奏）。</summary>
    public int GcCollectionCount { get; init; }

    /// <summary>解析期间采样到的进程 WorkingSet 峰值（字节；读取失败时为 0）。</summary>
    public long PeakWorkingSetBytes { get; init; }

    /// <summary>解析结束时托管堆大小（未强制回收口径，字节）。</summary>
    public long ManagedHeapBytesAfter { get; init; }

    /// <summary>阶段 2 期间托管累计分配字节数（含垃圾；用于量化 UAssetAPI 分配放大与回归）。</summary>
    public long TotalAllocatedBytes { get; init; }

    /// <summary>是否因依赖排序失败退回导出表顺序。</summary>
    public bool DependencyOrderFallbackUsed { get; init; }
}

/// <summary>
/// 安全解析选项。默认值针对“内存有界、失败面最小”：
/// <list type="bullet">
/// <item><see cref="GcIntervalExports"/>：每解析 N 个导出检查一次托管堆（不固定强制 GC，避免正常资产变慢）；</item>
/// <item><see cref="SoftMemoryLimitBytes"/>：超过则强制 full GC；</item>
/// <item><see cref="HardMemoryLimitBytes"/>：GC 后仍超过则中止剩余导出的语义解析（fail-closed，保留原始字节）。</item>
/// </list>
/// 默认值可通过环境变量覆盖（运维/大资产无需重新编译）：
/// <c>UASSET_EXPORTER_PARSE_GC_INTERVAL</c>、<c>UASSET_EXPORTER_PARSE_SOFT_LIMIT_MB</c>、
/// <c>UASSET_EXPORTER_PARSE_HARD_LIMIT_MB</c>、<c>UASSET_EXPORTER_RAW_ONLY_CLASSES</c>（逗号分隔，追加到已知不可解析类）。
/// </summary>
public sealed record AssetLoadOptions
{
    /// <summary>每解析多少个导出做一次内存检查。</summary>
    public int GcIntervalExports { get; init; } = 32;

    /// <summary>托管堆软上限：超过时主动触发一次 full GC。</summary>
    public long SoftMemoryLimitBytes { get; init; } = 1536L * 1024L * 1024L;

    /// <summary>托管堆硬上限：GC 后仍超过时中止剩余导出的语义解析（回退原始字节，加载仍成功）。</summary>
    public long HardMemoryLimitBytes { get; init; } = 3L * 1024L * 1024L * 1024L;

    /// <summary>额外按“不可语义解析类”处理的导出类名（环境变量 <c>UASSET_EXPORTER_RAW_ONLY_CLASSES</c> 的值也合并到默认选项）。</summary>
    public IReadOnlySet<string>? AdditionalRawOnlyClasses { get; init; }

    /// <summary>默认选项（应用环境变量覆盖后）。</summary>
    public static AssetLoadOptions CreateDefault()
    {
        var defaults = new AssetLoadOptions();
        return defaults with
        {
            GcIntervalExports = ReadPositiveInt("UASSET_EXPORTER_PARSE_GC_INTERVAL") ?? defaults.GcIntervalExports,
            SoftMemoryLimitBytes = ReadPositiveInt("UASSET_EXPORTER_PARSE_SOFT_LIMIT_MB") is { } soft
                ? soft * 1024L * 1024L
                : defaults.SoftMemoryLimitBytes,
            HardMemoryLimitBytes = ReadPositiveInt("UASSET_EXPORTER_PARSE_HARD_LIMIT_MB") is { } hard
                ? hard * 1024L * 1024L
                : defaults.HardMemoryLimitBytes,
            AdditionalRawOnlyClasses = ReadClassList("UASSET_EXPORTER_RAW_ONLY_CLASSES"),
        };
    }

    private static int? ReadPositiveInt(string variableName)
    {
        var raw = Environment.GetEnvironmentVariable(variableName);
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        return int.TryParse(raw.Trim(), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : null;
    }

    private static IReadOnlySet<string>? ReadClassList(string variableName)
    {
        var raw = Environment.GetEnvironmentVariable(variableName);
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            set.Add(token);

        return set.Count == 0 ? null : set;
    }
}