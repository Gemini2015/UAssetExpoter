namespace UAssetExporter.Diff;

/// <summary>
/// 一条差异的种类。
/// </summary>
public enum ChangeKind
{
    /// <summary>该路径只在新版本（mine）中存在。</summary>
    Added,

    /// <summary>该路径只在旧版本（base）中存在。</summary>
    Removed,

    /// <summary>两侧都存在但值不同。</summary>
    Changed,
}