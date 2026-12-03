namespace UAssetExporter.Diff;

/// <summary>
/// <see cref="DiffEngine.Compare"/> 的结果。
/// </summary>
public sealed class DiffReport
{
    public DiffReport(
        IReadOnlyList<DiffEntry> changes,
        IReadOnlyList<DiffEntry> ignored,
        DiffSummary summary,
        int maxValueLength = 160)
    {
        Changes = changes ?? throw new ArgumentNullException(nameof(changes));
        Ignored = ignored ?? throw new ArgumentNullException(nameof(ignored));
        Summary = summary ?? throw new ArgumentNullException(nameof(summary));
        MaxValueLength = maxValueLength;
    }

    /// <summary>未被忽略的差异（按路径 Ordinal 排序）。</summary>
    public IReadOnlyList<DiffEntry> Changes { get; }

    /// <summary>被忽略规则命中的差异（按路径 Ordinal 排序），不计入 <see cref="HasChanges"/>。</summary>
    public IReadOnlyList<DiffEntry> Ignored { get; }

    public DiffSummary Summary { get; }

    /// <summary>是否存在未被忽略的差异。</summary>
    public bool HasChanges => Changes.Count > 0;

    /// <summary>格式化器显示值时的最大长度（来自 <see cref="DiffOptions.MaxValueLength"/>）。</summary>
    public int MaxValueLength { get; }
}