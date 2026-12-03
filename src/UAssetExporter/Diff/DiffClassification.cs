namespace UAssetExporter.Diff;

/// <summary>
/// 差异分类器：把一条差异路径映射为 <see cref="DiffCategory"/>，并决定精简模式是否隐藏。
/// 判据与保守原则见 <see cref="ConciseDiffRules"/>（规则可配置）与代码内注释。
/// </summary>
internal static class DiffClassification
{
    /// <summary>
    /// 给一条差异补充分类信息（返回带 <see cref="DiffEntry.Category"/> 与
    /// <see cref="DiffEntry.HiddenInConcise"/> 的新条目，record 不可变）。
    /// </summary>
    public static DiffEntry Classify(DiffEntry entry, ConciseDiffRules rules)
    {
        var category = Categorize(entry.Path, entry.IsBinary, rules);
        // 精简模式隐藏「非语义」差异；Imports 分类需要单独判断：完整模式下的 imports 条目都是下标漂移，
        // 一律隐藏（精简模式会用按值集合比较合成的人类可读条目替代，见 DiffEngine.BuildConciseChanges）。
        var hidden = category != DiffCategory.Semantic
            && (category != DiffCategory.Imports || rules.SetCompareImports);
        if (!hidden && category != DiffCategory.Semantic)
            return entry with { Category = category };

        return entry with { Category = category, HiddenInConcise = hidden };
    }

    /// <summary>路径 → 分类（纯函数，便于测试）。</summary>
    public static DiffCategory Categorize(string path, bool isBinary, ConciseDiffRules rules)
    {
        // 1) 二进制载荷兜底：Payloads.* / *Hash / *Size（由 DiffPath.IsBinaryPath 判定，已有稳定契约）。
        if (rules.ClassifyPayloadsAsNoise && isBinary)
            return DiffCategory.BinaryFallback;

        // 2) imports 表：完整模式按下标比较产生的差异（含索引漂移）；精简模式由引擎另外合成集合差异。
        if (IsImportsPath(path, rules))
            return DiffCategory.Imports;

        // 3) 序列化簿记：末段名命中（如 Subsystem.Library.DestPaths[9].PathSegmentStartIndex）。
        if (rules.SerializationLeafNames.Contains(LeafName(path)))
            return DiffCategory.Serialization;

        // 4) 存档派生元信息：仅 Package 下的派生字段（ObjectVersion/PackageFlags 等保守算语义）。
        if (IsPackageDerivedMetadata(path, rules))
            return DiffCategory.DerivedSaveMetadata;

        return DiffCategory.Semantic;
    }

    private static bool IsImportsPath(string path, ConciseDiffRules rules)
    {
        foreach (var key in rules.ImportsKeys)
        {
            if (path.Length < key.Length)
                continue;
            if (!path.StartsWith(key, StringComparison.Ordinal))
                continue;
            if (path.Length == key.Length)
                return true;
            var next = path[key.Length];
            if (next == '[' || next == '.')
                return true;
        }

        return false;
    }

    private static bool IsPackageDerivedMetadata(string path, ConciseDiffRules rules)
    {
        if (!path.StartsWith("Package.", StringComparison.Ordinal))
            return false;

        return rules.DerivedPackageKeys.Contains(LeafName(path));
    }

    /// <summary>
    /// 路径末段名：<c>A.B.C</c> → <c>C</c>；<c>A.B[Name=X]</c> → <c>Name=X</c>；
    /// 带引号键 <c>A["x"]</c> → <c>x</c>。
    /// </summary>
    internal static string LeafName(string path)
    {
        var lastBracket = path.LastIndexOf('[');
        var lastDot = path.LastIndexOf('.');
        if (lastBracket > lastDot)
        {
            var segment = path[(lastBracket + 1)..];
            if (segment.EndsWith(']'))
                segment = segment[..^1];
            if (segment.Length >= 2 && segment[0] == '"' && segment[^1] == '"')
                segment = segment[1..^1];
            return segment;
        }

        return lastDot < 0 ? path : path[(lastDot + 1)..];
    }
}