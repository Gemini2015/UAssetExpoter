namespace UAssetExporter.Diff;

/// <summary>
/// <see cref="DiffEngine.Compare"/> 的结果。
/// <para>
/// 数据口径（重要）：
/// <list type="bullet">
/// <item><see cref="Changes"/> / <see cref="Summary"/> 是<b>原始全量口径</b>（与历史契约一致，含序列化噪声）；
///       <see cref="HasChanges"/> 与 CLI 退出码只由它们决定，因此精简 / 完整模式的退出码完全一致。</item>
/// <item><see cref="ConciseChanges"/> / <see cref="ConciseSummary"/> 是精简模式（默认）的展示投影：
///       隐藏噪声 + 用 import 值集合差异替代下标漂移；<see cref="HiddenChanges"/> 被隐藏的噪声条目。</item>
/// <item><see cref="DisplayChanges"/> / <see cref="DisplaySummary"/> 按 <see cref="Mode"/> 选择上面两套口径，
///       供 console/text/markdown/json 格式化器与 HTML 报告使用。</item>
/// </list>
/// </para>
/// </summary>
public sealed class DiffReport
{
    public DiffReport(
        IReadOnlyList<DiffEntry> changes,
        IReadOnlyList<DiffEntry> ignored,
        DiffSummary summary,
        int maxValueLength = 160,
        DiffMode mode = DiffMode.Concise,
        IReadOnlyList<DiffEntry>? conciseChanges = null,
        DiffSummary? conciseSummary = null,
        IReadOnlyDictionary<DiffCategory, int>? categoryCounts = null)
    {
        Changes = changes ?? throw new ArgumentNullException(nameof(changes));
        Ignored = ignored ?? throw new ArgumentNullException(nameof(ignored));
        Summary = summary ?? throw new ArgumentNullException(nameof(summary));
        MaxValueLength = maxValueLength;
        Mode = mode;

        if (conciseChanges is null)
        {
            var visible = new List<DiffEntry>(Changes.Count);
            foreach (var entry in Changes)
            {
                if (!entry.HiddenInConcise)
                    visible.Add(entry);
            }

            ConciseChanges = visible;
        }
        else
        {
            ConciseChanges = conciseChanges;
        }

        var hidden = new List<DiffEntry>();
        foreach (var entry in Changes)
        {
            if (entry.HiddenInConcise)
                hidden.Add(entry);
        }

        HiddenChanges = hidden;
        ConciseSummary = conciseSummary ?? DiffSummaryBuilder.Build(ConciseChanges, Ignored);
        CategoryCounts = categoryCounts ?? CountByCategory(Changes);
    }

    /// <summary>未被忽略的<b>全量</b>差异（按路径 Ordinal 排序，含精简模式会隐藏的噪声条目）。</summary>
    public IReadOnlyList<DiffEntry> Changes { get; }

    /// <summary>被忽略规则命中的差异（按路径 Ordinal 排序），不计入 <see cref="HasChanges"/>。</summary>
    public IReadOnlyList<DiffEntry> Ignored { get; }

    /// <summary>全量口径差异统计（原始 summary，含二进制条目）。</summary>
    public DiffSummary Summary { get; }

    /// <summary>是否存在未被忽略的差异（<b>全量口径</b>；不受 <see cref="Mode"/> 影响）。</summary>
    public bool HasChanges => Changes.Count > 0;

    /// <summary>格式化器显示值时的最大长度（来自 <see cref="DiffOptions.MaxValueLength"/>）。</summary>
    public int MaxValueLength { get; }

    /// <summary>展示模式。</summary>
    public DiffMode Mode { get; }

    /// <summary>
    /// 精简模式展示投影：普通语义差异 + 按值集合比较合成的 imports 新增 / 删除条目（按路径 Ordinal 排序）。
    /// </summary>
    public IReadOnlyList<DiffEntry> ConciseChanges { get; }

    /// <summary>精简模式摘要（按 <see cref="ConciseChanges"/> 统计；ignored 与全量一致）。</summary>
    public DiffSummary ConciseSummary { get; }

    /// <summary>被精简模式隐藏的噪声条目（<see cref="DiffEntry.HiddenInConcise"/>；完整模式也保留该信息供 JSON/HTML 展示）。</summary>
    public IReadOnlyList<DiffEntry> HiddenChanges { get; }

    /// <summary>被精简模式隐藏的条目总数。</summary>
    public int HiddenCount => HiddenChanges.Count;

    /// <summary>当前模式下的展示差异（<see cref="DiffMode.Full"/> → <see cref="Changes"/>，否则 <see cref="ConciseChanges"/>）。</summary>
    public IReadOnlyList<DiffEntry> DisplayChanges => Mode == DiffMode.Full ? Changes : ConciseChanges;

    /// <summary>当前模式下的差异统计。</summary>
    public DiffSummary DisplaySummary => Mode == DiffMode.Full ? Summary : ConciseSummary;

    /// <summary>全量差异按 <see cref="DiffCategory"/> 分组的计数。</summary>
    public IReadOnlyDictionary<DiffCategory, int> CategoryCounts { get; }

    private static IReadOnlyDictionary<DiffCategory, int> CountByCategory(IReadOnlyList<DiffEntry> changes)
    {
        var counts = new Dictionary<DiffCategory, int>();
        foreach (var entry in changes)
            counts[entry.Category] = counts.TryGetValue(entry.Category, out var count) ? count + 1 : 1;

        return counts;
    }
}