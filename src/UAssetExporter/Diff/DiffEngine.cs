namespace UAssetExporter.Diff;

/// <summary>
/// 通用语义化 Diff 引擎：对导出器产出的任意
/// <c>Dictionary&lt;string, object?&gt;</c> 树（字典 / 列表 / 标量）做递归比较，
/// 不依赖任何具体导出键是否出现（Package / Payloads / ExtrasHash / RawDataHash 等可选）。
/// </summary>
public static class DiffEngine
{
    /// <summary>
    /// 比较两棵导出对象树。
    /// </summary>
    /// <param name="baseRoot">旧版本导出树（不可为 null）。</param>
    /// <param name="mineRoot">新版本导出树（不可为 null）。</param>
    /// <param name="options">比较选项；null 时使用默认值。</param>
    /// <returns>差异报告；被忽略规则命中的条目单独放在 <see cref="DiffReport.Ignored"/>。</returns>
    public static DiffReport Compare(
        IReadOnlyDictionary<string, object?> baseRoot,
        IReadOnlyDictionary<string, object?> mineRoot,
        DiffOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(baseRoot);
        ArgumentNullException.ThrowIfNull(mineRoot);

        options ??= new DiffOptions();
        var ignorePatterns = options.IgnorePatterns ?? Array.Empty<string>();

        var collector = new Collector();
        collector.CompareDictionaries(string.Empty, baseRoot, mineRoot);

        var changes = new List<DiffEntry>(collector.Entries.Count);
        var ignored = new List<DiffEntry>();
        foreach (var entry in collector.Entries)
        {
            if (IsIgnored(entry, options.IgnorePayloads, ignorePatterns))
                ignored.Add(entry);
            else
                changes.Add(entry);
        }

        SortByPath(changes);
        SortByPath(ignored);

        return new DiffReport(changes, ignored, BuildSummary(changes, ignored), options.MaxValueLength);
    }

    private static bool IsIgnored(DiffEntry entry, bool ignorePayloads, IReadOnlyList<string> patterns)
    {
        if (ignorePayloads && entry.IsBinary)
            return true;

        return GlobMatcher.IsIgnored(entry.Path, patterns);
    }

    private static void SortByPath(List<DiffEntry> entries)
    {
        entries.Sort(static (left, right) =>
        {
            var byPath = string.CompareOrdinal(left.Path, right.Path);
            return byPath != 0 ? byPath : left.Kind.CompareTo(right.Kind);
        });
    }

    private static DiffSummary BuildSummary(List<DiffEntry> changes, List<DiffEntry> ignored)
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

    /// <summary>列表元素的身份键：Owner+Name &gt; Name &gt; Class（按出现顺序配对，允许重复）。</summary>
    private readonly record struct ElementIdentity(string Key, string Segment, string[] SkipKeys);

    /// <summary>递归遍历的收集器（无状态共享，仅在一次 Compare 内使用）。</summary>
    private sealed class Collector
    {
        public List<DiffEntry> Entries { get; } = new();

        public void CompareDictionaries(
            string parentPath,
            IReadOnlyDictionary<string, object?> baseDictionary,
            IReadOnlyDictionary<string, object?> mineDictionary)
        {
            var keys = new SortedSet<string>(StringComparer.Ordinal);
            keys.UnionWith(baseDictionary.Keys);
            keys.UnionWith(mineDictionary.Keys);

            foreach (var key in keys)
            {
                var path = DiffPath.AppendKey(parentPath, key);
                var hasBase = baseDictionary.TryGetValue(key, out var baseValue);
                var hasMine = mineDictionary.TryGetValue(key, out var mineValue);

                if (hasBase && hasMine)
                    CompareValue(path, baseValue, mineValue);
                else if (hasMine)
                    EmitAddedSubtree(path, mineValue);
                else
                    EmitRemovedSubtree(path, baseValue);
            }
        }

        private void CompareValue(string path, object? baseValue, object? mineValue)
        {
            var baseIsDictionary = DiffValues.TryGetDictionary(baseValue, out var baseDictionary);
            var mineIsDictionary = DiffValues.TryGetDictionary(mineValue, out var mineDictionary);
            if (baseIsDictionary && mineIsDictionary)
            {
                CompareDictionaries(path, baseDictionary, mineDictionary);
                return;
            }

            var baseIsList = DiffValues.TryGetList(baseValue, out var baseList);
            var mineIsList = DiffValues.TryGetList(mineValue, out var mineList);
            if (baseIsList && mineIsList)
            {
                CompareLists(path, baseList, mineList);
                return;
            }

            if (baseIsDictionary || mineIsDictionary || baseIsList || mineIsList)
            {
                // 容器与标量互换：整棵子树作为一个变更。
                Add(path, ChangeKind.Changed, baseValue, mineValue);
                return;
            }

            if (!DiffValues.ScalarEquals(baseValue, mineValue))
                Add(path, ChangeKind.Changed, baseValue, mineValue);
        }

        private void CompareLists(string path, IReadOnlyList<object?> baseList, IReadOnlyList<object?> mineList)
        {
            if (TryGetIdentities(baseList, out var baseIdentities)
                && TryGetIdentities(mineList, out var mineIdentities))
            {
                CompareIdentityKeyedLists(path, baseList, mineList, baseIdentities, mineIdentities);
                return;
            }

            CompareIndexedLists(path, baseList, mineList);
        }

        private void CompareIdentityKeyedLists(
            string path,
            IReadOnlyList<object?> baseList,
            IReadOnlyList<object?> mineList,
            List<ElementIdentity> baseIdentities,
            List<ElementIdentity> mineIdentities)
        {
            var baseGroups = GroupByIdentity(baseIdentities);
            var mineGroups = GroupByIdentity(mineIdentities);

            var keys = new SortedSet<string>(StringComparer.Ordinal);
            keys.UnionWith(baseGroups.Keys);
            keys.UnionWith(mineGroups.Keys);

            foreach (var key in keys)
            {
                var baseIndexes = baseGroups.TryGetValue(key, out var baseGroup) ? baseGroup : EmptyGroup;
                var mineIndexes = mineGroups.TryGetValue(key, out var mineGroup) ? mineGroup : EmptyGroup;

                var commonLength = Math.Min(baseIndexes.Count, mineIndexes.Count);
                for (var i = 0; i < commonLength; i++)
                {
                    var baseIndex = baseIndexes[i];
                    var mineIndex = mineIndexes[i];
                    var elementPath = DiffPath.AppendIdentity(path, baseIdentities[baseIndex].Segment, i + 1);
                    CompareValue(elementPath, baseList[baseIndex], mineList[mineIndex]);
                }

                for (var i = commonLength; i < mineIndexes.Count; i++)
                {
                    var mineIndex = mineIndexes[i];
                    var elementPath = DiffPath.AppendIdentity(path, mineIdentities[mineIndex].Segment, i + 1);
                    EmitAddedSubtree(elementPath, mineList[mineIndex], mineIdentities[mineIndex].SkipKeys);
                }

                for (var i = commonLength; i < baseIndexes.Count; i++)
                {
                    var baseIndex = baseIndexes[i];
                    var elementPath = DiffPath.AppendIdentity(path, baseIdentities[baseIndex].Segment, i + 1);
                    EmitRemovedSubtree(elementPath, baseList[baseIndex], baseIdentities[baseIndex].SkipKeys);
                }
            }
        }

        private void CompareIndexedLists(string path, IReadOnlyList<object?> baseList, IReadOnlyList<object?> mineList)
        {
            var commonLength = Math.Min(baseList.Count, mineList.Count);
            for (var i = 0; i < commonLength; i++)
                CompareValue(DiffPath.AppendIndex(path, i), baseList[i], mineList[i]);

            for (var i = commonLength; i < mineList.Count; i++)
                EmitAddedSubtree(DiffPath.AppendIndex(path, i), mineList[i]);

            for (var i = commonLength; i < baseList.Count; i++)
                EmitRemovedSubtree(DiffPath.AppendIndex(path, i), baseList[i]);
        }

        private void EmitAddedSubtree(string path, object? value, string[]? skipKeys = null)
        {
            if (DiffValues.TryGetDictionary(value, out var dictionary))
            {
                if (dictionary.Count == 0)
                {
                    Add(path, ChangeKind.Added, null, dictionary);
                    return;
                }

                var emittedBefore = Entries.Count;
                foreach (var key in SortedKeys(dictionary))
                {
                    if (skipKeys is not null && Array.IndexOf(skipKeys, key) >= 0)
                        continue;

                    EmitAddedSubtree(DiffPath.AppendKey(path, key), dictionary[key]);
                }

                // 只含身份键的列表元素：跳过身份键后无可报告字段，仍要记录该元素本身。
                if (skipKeys is not null && Entries.Count == emittedBefore)
                    Add(path, ChangeKind.Added, null, dictionary);

                return;
            }

            if (DiffValues.TryGetList(value, out var list))
            {
                if (list.Count == 0)
                {
                    Add(path, ChangeKind.Added, null, list);
                    return;
                }

                if (TryGetIdentities(list, out var identities))
                {
                    var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (var i = 0; i < list.Count; i++)
                    {
                        var occurrence = NextOccurrence(occurrences, identities[i].Key);
                        var elementPath = DiffPath.AppendIdentity(path, identities[i].Segment, occurrence);
                        EmitAddedSubtree(elementPath, list[i], identities[i].SkipKeys);
                    }
                }
                else
                {
                    for (var i = 0; i < list.Count; i++)
                        EmitAddedSubtree(DiffPath.AppendIndex(path, i), list[i]);
                }

                return;
            }

            Add(path, ChangeKind.Added, null, value);
        }

        private void EmitRemovedSubtree(string path, object? value, string[]? skipKeys = null)
        {
            if (DiffValues.TryGetDictionary(value, out var dictionary))
            {
                if (dictionary.Count == 0)
                {
                    Add(path, ChangeKind.Removed, dictionary, null);
                    return;
                }

                var emittedBefore = Entries.Count;
                foreach (var key in SortedKeys(dictionary))
                {
                    if (skipKeys is not null && Array.IndexOf(skipKeys, key) >= 0)
                        continue;

                    EmitRemovedSubtree(DiffPath.AppendKey(path, key), dictionary[key]);
                }

                if (skipKeys is not null && Entries.Count == emittedBefore)
                    Add(path, ChangeKind.Removed, dictionary, null);

                return;
            }

            if (DiffValues.TryGetList(value, out var list))
            {
                if (list.Count == 0)
                {
                    Add(path, ChangeKind.Removed, list, null);
                    return;
                }

                if (TryGetIdentities(list, out var identities))
                {
                    var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (var i = 0; i < list.Count; i++)
                    {
                        var occurrence = NextOccurrence(occurrences, identities[i].Key);
                        var elementPath = DiffPath.AppendIdentity(path, identities[i].Segment, occurrence);
                        EmitRemovedSubtree(elementPath, list[i], identities[i].SkipKeys);
                    }
                }
                else
                {
                    for (var i = 0; i < list.Count; i++)
                        EmitRemovedSubtree(DiffPath.AppendIndex(path, i), list[i]);
                }

                return;
            }

            Add(path, ChangeKind.Removed, value, null);
        }

        private void Add(string path, ChangeKind kind, object? baseValue, object? mineValue)
        {
            Entries.Add(new DiffEntry(path, kind, baseValue, mineValue, DiffPath.IsBinaryPath(path)));
        }

        private static readonly List<int> EmptyGroup = new();

        private static Dictionary<string, List<int>> GroupByIdentity(List<ElementIdentity> identities)
        {
            var groups = new Dictionary<string, List<int>>(identities.Count, StringComparer.Ordinal);
            for (var i = 0; i < identities.Count; i++)
            {
                if (!groups.TryGetValue(identities[i].Key, out var group))
                {
                    group = new List<int>(1);
                    groups[identities[i].Key] = group;
                }

                group.Add(i);
            }

            return groups;
        }

        private static int NextOccurrence(Dictionary<string, int> occurrences, string key)
        {
            var occurrence = occurrences.TryGetValue(key, out var current) ? current + 1 : 1;
            occurrences[key] = occurrence;
            return occurrence;
        }

        private static IEnumerable<string> SortedKeys(IReadOnlyDictionary<string, object?> dictionary)
        {
            var keys = new List<string>(dictionary.Count);
            keys.AddRange(dictionary.Keys);
            keys.Sort(StringComparer.Ordinal);
            return keys;
        }

        /// <summary>
        /// 列表是否可按身份键匹配：每个元素都是能确定身份键的字典（Owner+Name &gt; Name &gt; Class）。
        /// 空列表视为满足（便于一侧为空时仍按身份键路径输出）；同一身份键可重复出现，按出现顺序配对。
        /// </summary>
        private static bool TryGetIdentities(IReadOnlyList<object?> list, out List<ElementIdentity> identities)
        {
            identities = new List<ElementIdentity>(list.Count);
            foreach (var element in list)
            {
                if (!TryBuildElementIdentity(element, out var identity))
                {
                    identities = new List<ElementIdentity>();
                    return false;
                }

                identities.Add(identity);
            }

            return true;
        }

        private static bool TryBuildElementIdentity(object? element, out ElementIdentity identity)
        {
            identity = default;
            if (!DiffValues.TryGetDictionary(element, out var dictionary))
                return false;

            var name = TryGetNonEmptyScalar(dictionary, "Name");
            var owner = TryGetNonEmptyScalar(dictionary, "Owner");
            var className = TryGetNonEmptyScalar(dictionary, "Class");

            if (name is not null && owner is not null)
            {
                identity = new ElementIdentity(
                    "O:" + owner + "\u0000" + name,
                    DiffPath.BuildIdentitySegment(name, owner, className: null),
                    new[] { "Name", "Owner" });
                return true;
            }

            if (name is not null)
            {
                identity = new ElementIdentity(
                    "N:" + name,
                    DiffPath.BuildIdentitySegment(name, owner: null, className: null),
                    new[] { "Name" });
                return true;
            }

            if (className is not null)
            {
                identity = new ElementIdentity(
                    "C:" + className,
                    DiffPath.BuildIdentitySegment(name: null, owner: null, className),
                    new[] { "Class" });
                return true;
            }

            if (owner is not null)
            {
                identity = new ElementIdentity(
                    "O:" + owner,
                    DiffPath.BuildIdentitySegment(name: null, owner, className: null),
                    new[] { "Owner" });
                return true;
            }

            return false;
        }

        private static string? TryGetNonEmptyScalar(IReadOnlyDictionary<string, object?> dictionary, string key)
        {
            if (!dictionary.TryGetValue(key, out var value) || value is null)
                return null;

            if (DiffValues.TryGetDictionary(value, out _) || DiffValues.TryGetList(value, out _))
                return null;

            var text = DiffValues.ScalarText(value);
            return text.Length == 0 ? null : text;
        }
    }
}