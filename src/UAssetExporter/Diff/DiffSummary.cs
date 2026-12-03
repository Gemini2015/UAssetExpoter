namespace UAssetExporter.Diff;

/// <summary>
/// 差异统计。所有计数均只统计未被忽略的差异（<see cref="Ignored"/> 除外）。
/// </summary>
public sealed class DiffSummary
{
    /// <summary>两侧都有但值不同的条目数。</summary>
    public int Changed { get; init; }

    /// <summary>只在新版本中存在的条目数。</summary>
    public int Added { get; init; }

    /// <summary>只在旧版本中存在的条目数。</summary>
    public int Removed { get; init; }

    /// <summary>被忽略规则命中的条目数。</summary>
    public int Ignored { get; init; }

    /// <summary>未忽略差异中属于二进制载荷兜底字段的条目数。</summary>
    public int BinaryChanged { get; init; }

    /// <summary>顶层路径段 -&gt; 该段下的未忽略差异数（按 Ordinal 排序的只读字典）。</summary>
    public IReadOnlyDictionary<string, int> Sections { get; init; } =
        new SortedDictionary<string, int>(StringComparer.Ordinal);
}