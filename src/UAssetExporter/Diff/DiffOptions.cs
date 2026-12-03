namespace UAssetExporter.Diff;

/// <summary>
/// <see cref="DiffEngine.Compare"/> 的选项。
/// </summary>
public sealed class DiffOptions
{
    /// <summary>
    /// 忽略规则（glob）。支持 <c>*</c>（段内任意字符）与 <c>?</c>（段内单个字符）；
    /// 规则同整路径匹配或以 <c>"规则."</c> 为前缀时生效。被忽略的差异进入
    /// <see cref="DiffReport.Ignored"/>，不影响 <see cref="DiffReport.HasChanges"/>。
    /// </summary>
    public IReadOnlyList<string> IgnorePatterns { get; init; } = Array.Empty<string>();

    /// <summary>忽略所有二进制载荷兜底差异（等价于忽略所有 <see cref="DiffEntry.IsBinary"/> 的条目）。</summary>
    public bool IgnorePayloads { get; init; }

    /// <summary>报告中单个值显示的最大长度（字符）；&lt;= 0 表示不截断。</summary>
    public int MaxValueLength { get; init; } = 160;
}