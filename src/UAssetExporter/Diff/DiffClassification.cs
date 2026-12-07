namespace UAssetExporter.Diff;

/// <summary>
/// 差异分类器：把一条差异路径映射为 <see cref="DiffCategory"/>，并决定精简模式是否隐藏。
/// 判据与保守原则见 <see cref="ConciseDiffRules"/>（规则可配置）与代码内注释。
/// <para>
/// 判定顺序固定为：二进制兜底 → imports → 序列化簿记 → 存档派生元信息 → 图覆盖 → 语义。
/// 「图覆盖」规则需要部分条目的 base/mine 值（<c>Functions[...]</c> 尾号槽位漂移），
/// 因此 <see cref="Classify"/> 走 entry-aware 的内部重载；仅按路径判定的
/// <see cref="Categorize(string,bool,ConciseDiffRules)"/> 仍保留（值相关规则保守跳过）。
/// </para>
/// </summary>
internal static class DiffClassification
{
    /// <summary>
    /// 给一条差异补充分类信息（返回带 <see cref="DiffEntry.Category"/> 与
    /// <see cref="DiffEntry.HiddenInConcise"/> 的新条目，record 不可变）。
    /// </summary>
    public static DiffEntry Classify(DiffEntry entry, ConciseDiffRules rules)
    {
        var category = Categorize(entry.Path, entry.IsBinary, entry.BaseValue, entry.MineValue, rules);
        // 精简模式隐藏「非语义」差异；Imports 分类需要单独判断：完整模式下的 imports 条目都是下标漂移，
        // 一律隐藏（精简模式会用按值集合比较合成的人类可读条目替代，见 DiffEngine.BuildConciseChanges）。
        var hidden = category != DiffCategory.Semantic
            && (category != DiffCategory.Imports || rules.SetCompareImports);
        if (!hidden && category != DiffCategory.Semantic)
            return entry with { Category = category };

        return entry with { Category = category, HiddenInConcise = hidden };
    }

    /// <summary>
    /// 路径 → 分类（纯函数，便于测试）。不含需要 base/mine 值的
    /// <see cref="ConciseDiffRules.ClassifyFunctionsSlotNoise"/> 规则（无值时保守按语义处理）；
    /// 需要完整判定时用 <see cref="Categorize(DiffEntry,ConciseDiffRules)"/>。
    /// </summary>
    public static DiffCategory Categorize(string path, bool isBinary, ConciseDiffRules rules)
    {
        return Categorize(path, isBinary, baseValue: null, mineValue: null, rules);
    }

    /// <summary>条目 → 分类（含需要 base/mine 值的图覆盖规则）。</summary>
    public static DiffCategory Categorize(DiffEntry entry, ConciseDiffRules rules)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Categorize(entry.Path, entry.IsBinary, entry.BaseValue, entry.MineValue, rules);
    }

    /// <summary>路径 + 值 → 分类（纯函数，便于测试）。</summary>
    private static DiffCategory Categorize(
        string path,
        bool isBinary,
        object? baseValue,
        object? mineValue,
        ConciseDiffRules rules)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(rules);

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

        // 5) 图覆盖：node graph 已有更准确呈现的派生噪声（规则见 ConciseDiffRules 注释）。
        if (IsGraphCovered(path, baseValue, mineValue, rules))
            return DiffCategory.GraphCovered;

        return DiffCategory.Semantic;
    }

    /// <summary>
    /// 图覆盖判定（顺序：图派生统计 → 节点引用列表 → 图节点导出对象 → Functions 尾号槽位漂移）。
    /// </summary>
    private static bool IsGraphCovered(
        string path,
        object? baseValue,
        object? mineValue,
        ConciseDiffRules rules)
    {
        if (path.Length == 0)
            return false;

        foreach (var prefix in rules.GraphSectionPrefixes)
        {
            if (prefix.Length > 0 && path.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }

        var nodeListFragment = rules.GraphNodeListPathFragment;
        if (!string.IsNullOrEmpty(nodeListFragment)
            && path.Contains(nodeListFragment, StringComparison.Ordinal))
        {
            return true;
        }

        if (TryGetExportName(path, out var exportName)
            && MatchesAnyPrefix(exportName, rules.GraphNodeExportPrefixes))
        {
            return true;
        }

        // Functions[i] 导出名尾号槽位漂移：归一化（去掉末尾 _<数字>）后相等 → 仅重存导致的槽位变化。
        if (rules.ClassifyFunctionsSlotNoise
            && path.StartsWith("Functions[", StringComparison.Ordinal)
            && IsSameExportNameIgnoringTrailingSlot(baseValue, mineValue))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// 解析 <c>OtherExports[Name=&lt;导出名&gt;...]</c> / <c>Exports[Name=&lt;导出名&gt;...]</c> 的导出名。
    /// 导出名到 <c>,</c>（Owner 等附加身份键）或 <c>]</c> 为止。
    /// </summary>
    private static bool TryGetExportName(string path, out string exportName)
    {
        exportName = string.Empty;
        foreach (var marker in ExportListNameMarkers)
        {
            if (!path.StartsWith(marker, StringComparison.Ordinal))
                continue;

            var start = marker.Length;
            if (start >= path.Length)
                return false;

            var end = start;
            while (end < path.Length && path[end] != ',' && path[end] != ']')
                end++;

            if (end == start)
                return false;

            exportName = path[start..end];
            return true;
        }

        return false;
    }

    /// <summary>路径列表前缀（导出对象列表的身份段起始标记）。</summary>
    private static readonly string[] ExportListNameMarkers = { "OtherExports[Name=", "Exports[Name=" };

    private static bool MatchesAnyPrefix(string value, IReadOnlyCollection<string> prefixes)
    {
        foreach (var prefix in prefixes)
        {
            if (prefix.Length > 0 && value.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>
    /// base/mine 是否都是字符串、且去掉末尾 <c>_\d+</c> 槽位编号后相等（导出名尾号漂移）。
    /// 非字符串（增/删）或归一化后不相等 → false（保守保留为语义，可能是真实函数重命名）。
    /// </summary>
    private static bool IsSameExportNameIgnoringTrailingSlot(object? baseValue, object? mineValue)
    {
        if (baseValue is not string baseText || mineValue is not string mineText)
            return false;
        if (baseText.Length == 0 || mineText.Length == 0)
            return false;

        return string.Equals(
            RemoveTrailingSlotSuffix(baseText),
            RemoveTrailingSlotSuffix(mineText),
            StringComparison.Ordinal);
    }

    /// <summary>去掉导出名末尾的 <c>_\d+</c> 槽位编号（无匹配时原样返回）。</summary>
    private static string RemoveTrailingSlotSuffix(string value)
    {
        var digitStart = value.Length;
        while (digitStart > 0 && char.IsDigit(value[digitStart - 1]))
            digitStart--;

        if (digitStart == value.Length) // 末尾不是数字
            return value;

        if (digitStart == 0 || value[digitStart - 1] != '_') // 数字前不是下划线（不是 _<数字> 槽位）
            return value;

        return value[..(digitStart - 1)];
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