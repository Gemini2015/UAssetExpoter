namespace UAssetExporter.Diff;

/// <summary>
/// 一条差异。路径格式见 <see cref="DiffEngine"/> 的说明；值保留原始对象（标量或容器），
/// 由格式化器负责显示与截断。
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
    bool IsBinary);