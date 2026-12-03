namespace UAssetExporter.Diff;

/// <summary>
/// <see cref="DiffSummary"/> 的统一构建入口：差异总数 / 种类计数 / 二进制计数 / 顶层分段计数。
/// <see cref="DiffEngine"/> 与 <see cref="DiffReport"/>（精简投影摘要）共用，保证口径一致。
/// </summary>
internal static class DiffSummaryBuilder
{
    /// <summary>统计一组差异（ignored 只影响 <see cref="DiffSummary.Ignored"/> 计数）。</summary>
    public static DiffSummary Build(IReadOnlyList<DiffEntry> changes, IReadOnlyList<DiffEntry> ignored)
    {
        var changed = 0;
        var added = 0;
        var removed = 0;
        var binaryChanged = 0;
        var sections = new SortedDictionary<string, int>(StringComparer.Ordinal);

        foreach (var entry in changes)
        {
            switch (entry.Kind)
            {
                case ChangeKind.Added: added++; break;
                case ChangeKind.Removed: removed++; break;
                default: changed++; break;
            }

            if (entry.IsBinary)
                binaryChanged++;

            var section = DiffPath.TopLevelSection(entry.Path);
            if (section.Length > 0)
                sections[section] = sections.TryGetValue(section, out var count) ? count + 1 : 1;
        }

        return new DiffSummary
        {
            Changed = changed,
            Added = added,
            Removed = removed,
            Ignored = ignored.Count,
            BinaryChanged = binaryChanged,
            Sections = sections,
        };
    }
}