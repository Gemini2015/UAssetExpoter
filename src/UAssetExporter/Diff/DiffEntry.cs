namespace UAssetExporter.Diff;

/// <summary>
/// 一条差异。路径格式见 <see cref="DiffEngine"/> 的说明；值保留原始对象（标量或容器），
/// 由格式化器负责显示与截断。
/// <para>
/// <see cref="Category"/> 与 <see cref="HiddenInConcise"/> 是展示层元数据：由
/// <see cref="DiffClassification"/> 在比较时填充，不参与相等性/排序，也不改变原始差异集合。
/// </para>
/// </summary>
/// <param name="Path">差异路径，例如 <c>DefaultProperties.EnergySprintDrain</c>。</param>
/// <param name="Kind">差异种类。</param>
/// <param name="BaseValue">旧版本在该路径的值；Added 时为 null。</param>
/// <param name="MineValue">新版本在该路径的值；Removed 时为 null。</param>
/// <param name="IsBinary">是否为“二进制载荷兜底”字段（Payloads.* / *Hash / *Size 等）。</param>
public sealed record DiffEntry(
    string Path,
    ChangeKind Kind,
    object? BaseValue,
    object? MineValue,
    bool IsBinary)
{
    /// <summary>差异来源分类（默认 <see cref="DiffCategory.Semantic"/>）。</summary>
    public DiffCategory Category { get; init; } = DiffCategory.Semantic;

    /// <summary>
    /// 精简模式（<see cref="DiffMode.Concise"/>）是否隐藏该条差异。
    /// 完整模式永远展示全部差异；被隐藏的条目仍计入 <see cref="DiffReport.HasChanges"/> 与原始摘要。
    /// </summary>
    public bool HiddenInConcise { get; init; }

    /// <summary>是否属于精简模式噪声（等价于 <see cref="HiddenInConcise"/>，供 JSON / HTML 命名使用）。</summary>
    public bool IsNoise => HiddenInConcise;
}