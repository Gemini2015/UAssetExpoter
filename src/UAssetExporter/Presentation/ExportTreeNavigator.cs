using UAssetExporter.Diff;

namespace UAssetExporter.Presentation;

/// <summary>
/// 列表身份索引缓存：按列表对象引用缓存「身份键 → 元素下标列表」，避免同一大列表（如 CR 的
/// <c>OtherExports</c> 数百元素）在每条变更路径导航时被重复扫描，把 S1 构建耗时压到目标内。
/// <para>
/// 身份键规则与 <see cref="DiffEngine"/> / <see cref="SnapshotPathGroup"/> 一致：
/// Owner+Name &gt; Name &gt; Class &gt; Owner（见 <c>DiffEngine.TryBuildElementIdentity</c>）。
/// </para>
/// </summary>
internal sealed class ListIdentityIndex
{
    internal sealed class Entry
    {
        public bool IdentityMode { get; set; }

        public Dictionary<string, List<int>> Groups { get; } = new(StringComparer.Ordinal);

        public List<string> Keys { get; } = new();

        public List<string> Segments { get; } = new();
    }

    private readonly Dictionary<object, Entry> _cache = new(ReferenceEqualityComparer.Instance);

    public Entry Get(IReadOnlyList<object?> list)
    {
        if (_cache.TryGetValue(list, out var cached))
            return cached;

        var entry = Build(list);
        _cache[list] = entry;
        return entry;
    }

    private static Entry Build(IReadOnlyList<object?> list)
    {
        var entry = new Entry { IdentityMode = true };
        for (var i = 0; i < list.Count; i++)
        {
            if (!ExportTreeNavigator.TryGetElementIdentity(list[i], out var name, out var owner, out var className))
            {
                entry.IdentityMode = false;
                entry.Keys.Clear();
                entry.Segments.Clear();
                entry.Groups.Clear();
                return entry;
            }

            string key;
            string segment;
            if (name is not null && owner is not null)
            {
                key = "O:" + owner + "\u0000" + name;
                segment = DiffPath.BuildIdentitySegment(name, owner, className: null);
            }
            else if (name is not null)
            {
                key = "N:" + name;
                segment = DiffPath.BuildIdentitySegment(name, owner: null, className: null);
            }
            else if (className is not null)
            {
                key = "C:" + className;
                segment = DiffPath.BuildIdentitySegment(name: null, owner: null, className);
            }
            else
            {
                key = "O:" + owner;
                segment = DiffPath.BuildIdentitySegment(name: null, owner, className: null);
            }

            entry.Keys.Add(key);
            entry.Segments.Add(segment);
            if (!entry.Groups.TryGetValue(key, out var indexes))
            {
                indexes = new List<int>(1);
                entry.Groups[key] = indexes;
            }

            indexes.Add(i);
        }

        return entry;
    }

    /// <summary>把路径身份段映射为身份键（与 <see cref="DiffEngine"/> 的分组键同构）；无法映射时返回 null。</summary>
    public static string? GroupLookupKey(SnapshotPathGroup group)
    {
        if (group.Name is not null && group.Owner is not null)
            return "O:" + group.Owner + "\u0000" + group.Name;
        if (group.Name is not null)
            return "N:" + group.Name;
        if (group.Class is not null)
            return "C:" + group.Class;
        if (group.Owner is not null)
            return "O:" + group.Owner;
        return null;
    }
}

/// <summary>
/// 导出树（<see cref="Dictionary{TKey,TValue}"/> / <see cref="List{T}"/> / 标量）按 diff path 导航的工具。
/// <para>
/// 身份键规则与 <see cref="DiffEngine"/> 完全一致（Owner+Name &gt; Name &gt; Class &gt; Owner，
/// 见 <c>DiffEngine.TryBuildElementIdentity</c>），只用于「把一条 concise change path 落到当前导出树的节点」，
/// 不修改树、不参与比较。
/// </para>
/// </summary>
internal static class ExportTreeNavigator
{
    /// <summary>按已解析路径段从根导航；成功时返回节点值、父容器与子键（字典 key 或列表下标），用于变更标记。</summary>
    public static bool TryNavigate(
        IReadOnlyDictionary<string, object?> root,
        IReadOnlyList<SnapshotPathSegment> segments,
        out object? value,
        out object? container,
        out object? childKey,
        ListIdentityIndex? identityIndex = null)
    {
        return TryNavigateFromNode(root, segments, out value, out container, out childKey, identityIndex);
    }

    /// <summary>从任意节点（如已定位的实体根）按路径段继续导航。</summary>
    public static bool TryNavigateFromNode(
        object? root,
        IReadOnlyList<SnapshotPathSegment> segments,
        out object? value,
        out object? container,
        out object? childKey,
        ListIdentityIndex? identityIndex = null)
    {
        value = root;
        container = null;
        childKey = null;

        foreach (var segment in segments)
        {
            if (segment.Head.Length > 0)
            {
                if (!TryGetDictionaryValue(value, segment.Head, out var next))
                    return false;
                container = value;
                childKey = segment.Head;
                value = next;
            }

            foreach (var group in segment.Groups)
            {
                switch (group.Kind)
                {
                    case SnapshotPathGroupKind.Key:
                        if (!TryGetDictionaryValue(value, group.Name ?? "", out var keyed))
                            return false;
                        container = value;
                        childKey = group.Name ?? "";
                        value = keyed;
                        break;

                    case SnapshotPathGroupKind.Index:
                        if (!TryGetListElement(value, group.Index, out var indexed))
                            return false;
                        container = value;
                        childKey = group.Index;
                        value = indexed;
                        break;

                    case SnapshotPathGroupKind.Identity:
                        if (!TryGetListElement(value, group, out var identityIndexValue, out var identified, identityIndex))
                            return false;
                        container = value;
                        childKey = identityIndexValue;
                        value = identified;
                        break;

                    default:
                        // Imports 合成行不在导出树里（上层已跳过）；导航时出现即视为不可解析。
                        return false;
                }
            }
        }

        return true;
    }

    /// <summary>按身份段（Name/Owner/Class + #n）在字典列表里找元素下标；规则与 DiffEngine 的身份键一致。</summary>
    public static bool TryResolveIdentityIndex(
        IReadOnlyList<object?> list,
        SnapshotPathGroup group,
        out int index,
        ListIdentityIndex? identityIndex = null)
    {
        index = -1;
        if (identityIndex is not null)
        {
            var entry = identityIndex.Get(list);
            if (entry.IdentityMode)
            {
                var lookupKey = ListIdentityIndex.GroupLookupKey(group);
                if (lookupKey is not null
                    && entry.Groups.TryGetValue(lookupKey, out var indexes)
                    && indexes.Count >= Math.Max(1, group.Occurrence))
                {
                    index = indexes[Math.Max(1, group.Occurrence) - 1];
                    return true;
                }

                if (lookupKey is not null)
                    return false;
            }
        }

        var matches = new List<int>(1);
        for (var i = 0; i < list.Count; i++)
        {
            if (!TryGetElementIdentity(list[i], out var name, out var owner, out var className))
                continue;

            var matched = false;
            if (group.Name is not null && group.Owner is not null)
                matched = string.Equals(name, group.Name, StringComparison.Ordinal)
                          && string.Equals(owner, group.Owner, StringComparison.Ordinal);
            else if (group.Name is not null)
                matched = string.Equals(name, group.Name, StringComparison.Ordinal)
                          && owner is null;
            else if (group.Class is not null)
                matched = string.Equals(className, group.Class, StringComparison.Ordinal);
            else if (group.Owner is not null)
                matched = string.Equals(owner, group.Owner, StringComparison.Ordinal);

            if (matched)
                matches.Add(i);
        }

        var occurrence = Math.Max(1, group.Occurrence);
        if (matches.Count < occurrence)
            return false;

        index = matches[occurrence - 1];
        return true;
    }

    /// <summary>
    /// 列表元素的身份键（与 DiffEngine 同规则；元素无法确定身份键时返回 false）。
    /// </summary>
    public static bool TryGetElementIdentity(
        object? element,
        out string? name,
        out string? owner,
        out string? className)
    {
        name = null;
        owner = null;
        className = null;
        if (!TryGetDictionary(element, out var dictionary))
            return false;

        name = TryGetNonEmptyScalar(dictionary, "Name");
        owner = TryGetNonEmptyScalar(dictionary, "Owner");
        className = TryGetNonEmptyScalar(dictionary, "Class");
        return name is not null || owner is not null || className is not null;
    }

    /// <summary>
    /// 若整个列表可按身份键匹配（每个元素都有身份键），输出每个元素的身份 key 与 path 身份段文本。
    /// 规则与 <see cref="DiffEngine"/> 的 identity-keyed list 判定一致。
    /// </summary>
    public static bool TryGetListIdentities(
        IReadOnlyList<object?> list,
        out List<string> identityKeys,
        out List<string> segments)
    {
        identityKeys = new List<string>(list.Count);
        segments = new List<string>(list.Count);
        foreach (var element in list)
        {
            if (!TryGetElementIdentity(element, out var name, out var owner, out var className))
                return false;

            if (name is not null && owner is not null)
            {
                identityKeys.Add("O:" + owner + "\u0000" + name);
                segments.Add(DiffPath.BuildIdentitySegment(name, owner, className: null));
            }
            else if (name is not null)
            {
                identityKeys.Add("N:" + name);
                segments.Add(DiffPath.BuildIdentitySegment(name, owner: null, className: null));
            }
            else if (className is not null)
            {
                identityKeys.Add("C:" + className);
                segments.Add(DiffPath.BuildIdentitySegment(name: null, owner: null, className));
            }
            else
            {
                identityKeys.Add("O:" + owner);
                segments.Add(DiffPath.BuildIdentitySegment(name: null, owner, className: null));
            }
        }

        return true;
    }

    /// <summary>字典取值（导出树为 <see cref="Dictionary{TKey,TValue}"/>；兼容非泛型 IDictionary）。</summary>
    public static bool TryGetDictionary(
        object? value,
        out IReadOnlyDictionary<string, object?> dictionary)
    {
        return DiffValues.TryGetDictionary(value, out dictionary);
    }

    /// <summary>字典按键取值。</summary>
    public static bool TryGetDictionaryValue(object? container, string key, out object? value)
    {
        if (TryGetDictionary(container, out var dictionary))
            return dictionary.TryGetValue(key, out value);

        value = null;
        return false;
    }

    /// <summary>列表按下标取值。</summary>
    public static bool TryGetListElement(object? container, int index, out object? value)
    {
        if (DiffValues.TryGetList(container, out var list) && index >= 0 && index < list.Count)
        {
            value = list[index];
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>列表按身份段取值。</summary>
    public static bool TryGetListElement(
        object? container,
        SnapshotPathGroup identity,
        out int index,
        out object? value,
        ListIdentityIndex? identityIndex = null)
    {
        index = -1;
        value = null;
        if (!DiffValues.TryGetList(container, out var list))
            return false;
        if (!TryResolveIdentityIndex(list, identity, out index, identityIndex))
            return false;
        value = list[index];
        return true;
    }

    /// <summary>与 DiffEngine.TryGetNonEmptyScalar 同口径：非 null、非容器、稳定文本非空。</summary>
    public static string? TryGetNonEmptyScalar(IReadOnlyDictionary<string, object?> dictionary, string key)
    {
        if (!dictionary.TryGetValue(key, out var value) || value is null)
            return null;
        if (DiffValues.TryGetDictionary(value, out _) || DiffValues.TryGetList(value, out _))
            return null;

        var text = DiffValues.ScalarText(value);
        return text.Length == 0 ? null : text;
    }
}