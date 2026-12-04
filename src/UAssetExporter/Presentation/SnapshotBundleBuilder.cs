using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using UAssetExporter.Diff;

namespace UAssetExporter.Presentation;

/// <summary>S1 结构化快照构建选项。</summary>
public sealed class SnapshotBuildOptions
{
    /// <summary>单实体 marked JSON 字节上限（默认 16KB；超限跳过该实体并记统计）。</summary>
    public int MaxEntityBytes { get; init; } = 16 * 1024;

    /// <summary>是否按默认规则跳过派生 / 编译缓存实体（<c>AnimBlueprintExtension_*</c> 等）。</summary>
    public bool ExcludeDerivedEntities { get; init; } = true;

    /// <summary>单实体节点数安全上限（防御异常巨大的对象；超限按“不可展开”跳过）。</summary>
    public int MaxEntityNodes { get; init; } = 50_000;
}

/// <summary>S1 快照构建统计（只用于诊断 / 测试 / 报告，不进入 payload）。</summary>
public sealed class SnapshotBuildStats
{
    /// <summary>输入 <see cref="DiffReport.ConciseChanges"/> 条数。</summary>
    public int ConciseChanges { get; internal set; }

    /// <summary>被跳过的 imports 合成行数（<c>Imports[+ ...]</c> / <c>Imports[- ...]</c>，无导出树实体）。</summary>
    public int SyntheticImports { get; internal set; }

    /// <summary>path 无法解析的行数（fail-safe 跳过）。</summary>
    public int UnparsedPaths { get; internal set; }

    /// <summary>被 concise 变更触及的实体组数（= S0 实体数，不含 imports 合成行）。</summary>
    public int EntityGroups { get; internal set; }

    /// <summary>实际写入 bundle 的实体数。</summary>
    public int Entities { get; internal set; }

    /// <summary>因派生 / 编译缓存规则跳过的实体数。</summary>
    public int SkippedDerived { get; internal set; }

    /// <summary>因单实体 JSON 超限（或节点数超限）跳过的实体数。</summary>
    public int SkippedOversize { get; internal set; }

    /// <summary>实体根在快照侧导出树中无法导航（如纯 Removed 实体）而跳过的数量。</summary>
    public int SkippedUnresolved { get; internal set; }

    /// <summary>单实体构建异常而跳过的数量。</summary>
    public int SkippedFailed { get; internal set; }

    /// <summary>已标记的变更叶子数（快照 4 元组数量）。</summary>
    public int MarkedLeaves { get; internal set; }

    /// <summary>变更 path 在快照侧无法导航（该侧不存在等）而未标记的数量。</summary>
    public int UnresolvedLeaves { get; internal set; }

    /// <summary>bundle 节点总数（标量 / 对象 / 数组 / 4 元组各计 1）。</summary>
    public int TotalNodes { get; internal set; }

    /// <summary>解压后 bundle JSON 字节数（UTF-8）。</summary>
    public long BundleJsonBytes { get; internal set; }

    /// <summary>gzip 后字节数。</summary>
    public long GzipBytes { get; internal set; }

    /// <summary>base64 后字符数（写入报告的 data 字段长度）。</summary>
    public long Base64Bytes { get; internal set; }

    /// <summary>构建耗时（毫秒，Stopwatch 口径）。</summary>
    public double BuildMilliseconds { get; internal set; }

    /// <summary>被跳过的派生实体 key（诊断）。</summary>
    public List<string> SkippedDerivedKeys { get; } = new();

    /// <summary>被跳过的超限实体 key（诊断）。</summary>
    public List<string> SkippedOversizeKeys { get; } = new();

    /// <summary>已标记 rawRef → 原始 concise path（诊断/测试）。</summary>
    public Dictionary<int, string> MarkedRawRefs { get; } = new();
}

/// <summary>S1 快照构建结果：报告 <c>presentation</c> payload + 解压后 bundle JSON + 统计。</summary>
public sealed class PresentationBuildResult
{
    /// <summary>写入报告 JSON 的 <c>presentation</c> 对象（<see cref="GraphHtmlReportInput.Presentation"/> 直接接收）。</summary>
    public required IReadOnlyDictionary<string, object?> Payload { get; init; }

    /// <summary>解压后的 SnapshotBundle JSON（紧凑格式；诊断/样例用）。</summary>
    public required string BundleJson { get; init; }

    /// <summary>构建统计。</summary>
    public required SnapshotBuildStats Stats { get; init; }
}

/// <summary>
/// S1「结构化快照」构建器：把 base/mine 的内存导出树中被精简模式（concise）变更触及的实体，
/// 转成 marked JSON tree（未变内容原样、变更叶子 = <c>["@", left, right, rawRef]</c>），
/// 整包 gzip（SmallestSize）+ base64 后写入报告的 <c>presentation.snapshots</c>。
/// <para>
/// 契约见 artifacts/tmp/design/impl/impl-structured.md §3.2：
/// <list type="bullet">
/// <item>实体按 <see cref="DiffReport.ConciseChanges"/> 首次出现顺序输出；<c>entityKey</c> 取 path 字面量前缀，
///       与前端 S0 从同一 path 解析出的实体键逐字符一致（join 主键）。</item>
/// <item><c>rawRef</c> = <c>semantic.concise.changes</c> 的绝对下标；left/right 与该条目的 base/mine
///       逐字符一致（共用 <see cref="ReportValueFormatter"/>）。</item>
/// <item>剔除噪声叶子（复用 <see cref="DiffClassification"/> / <see cref="ConciseDiffRules"/>：
///       <c>*Hash/*Size</c>、<c>PathSegmentStartIndex/Count</c>、<c>Payloads.*</c>、Package 派生元信息等）。</item>
/// <item>派生 / 编译缓存实体（<c>AnimBlueprintExtension_*</c> 等）默认不嵌；单实体 JSON &gt;16KB 跳过。</item>
/// <item>失败 fail-safe：任何异常都不输出 presentation（报告与 exit code 不变）。</item>
/// </list>
/// </para>
/// </summary>
public static class SnapshotBundleBuilder
{
    /// <summary>presentation 段的 schema 版本（契约 §3.2）。</summary>
    public const int SchemaVersion = 1;

    /// <summary>解压后 SnapshotBundle 的版本。</summary>
    public const int SnapshotBundleVersion = 1;

    /// <summary>presentation.generator 固定值（前端/测试依赖）。</summary>
    public const string Generator = "UAssetExporter.Presentation.Snapshots";

    /// <summary>rawRef 指向的语义载荷名（固定 concise；full 模式也内嵌该投影，前端始终按此取）。</summary>
    public const string RawSource = "concise";

    /// <summary>快照压缩编码。</summary>
    public const string CompressionEncoding = "gzip+base64";

    /// <summary>默认单实体上限（契约 §3.2：≤16KB）。</summary>
    public const int DefaultMaxEntityBytes = 16 * 1024;

    private static readonly JsonSerializerOptions BundleJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>多实体顶层段：<c>Section[identity].…</c> 的实体键含 identity 段。</summary>
    private static readonly HashSet<string> IdentityEntitySections = new(StringComparer.Ordinal)
    {
        "OtherExports",
        "Exports",
        "Components",
        "Graphs",
        "StateMachines",
    };

    /// <summary>
    /// 尝试构建 S1 快照。无变更 / 无可嵌入实体 / 任何异常时返回 null（fail-safe：报告不出现 presentation）。
    /// </summary>
    public static PresentationBuildResult? TryBuild(
        IReadOnlyDictionary<string, object?>? baseRoot,
        IReadOnlyDictionary<string, object?>? mineRoot,
        DiffReport? report,
        SnapshotBuildOptions? options = null)
    {
        if (baseRoot is null || mineRoot is null || report is null)
            return null;
        if (report.ConciseChanges.Count == 0)
            return null;

        options ??= new SnapshotBuildOptions();
        var stopwatch = Stopwatch.StartNew();
        try
        {
            return BuildCore(baseRoot, mineRoot, report, options, stopwatch);
        }
        catch (Exception)
        {
            // fail-safe：S1 是纯展示增强，失败绝不影响报告生成与退出码。
            return null;
        }
    }

    private static PresentationBuildResult? BuildCore(
        IReadOnlyDictionary<string, object?> baseRoot,
        IReadOnlyDictionary<string, object?> mineRoot,
        DiffReport report,
        SnapshotBuildOptions options,
        Stopwatch stopwatch)
    {
        var stats = new SnapshotBuildStats
        {
            ConciseChanges = report.ConciseChanges.Count,
        };

        var identityIndex = new ListIdentityIndex();
        var groups = new Dictionary<string, EntityGroup>(StringComparer.Ordinal);
        var order = new List<EntityGroup>();
        var rawRef = 0;
        foreach (var entry in report.ConciseChanges)
        {
            try
            {
                GroupChange(entry, rawRef, groups, order, stats);
            }
            catch (Exception)
            {
                stats.UnparsedPaths++;
            }

            rawRef++;
        }

        stats.EntityGroups = order.Count;

        var entities = new List<Dictionary<string, object?>>();
        foreach (var group in order)
        {
            try
            {
                var entity = BuildEntity(group, baseRoot, mineRoot, options, stats, identityIndex);
                if (entity is not null)
                {
                    entities.Add(entity);
                    stats.Entities++;
                }
            }
            catch (Exception)
            {
                stats.SkippedFailed++;
            }
        }

        if (entities.Count == 0)
            return null;

        var bundle = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["v"] = SnapshotBundleVersion,
            ["entities"] = entities,
        };

        var bundleBytes = JsonSerializer.SerializeToUtf8Bytes(bundle, BundleJsonOptions);
        var gzipBytes = Gzip(bundleBytes);
        var base64 = Convert.ToBase64String(gzipBytes);

        stats.BundleJsonBytes = bundleBytes.Length;
        stats.GzipBytes = gzipBytes.Length;
        stats.Base64Bytes = base64.Length;

        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["schemaVersion"] = SchemaVersion,
            ["generator"] = Generator,
            ["mode"] = "concise",
            ["rawSource"] = RawSource,
            ["snapshots"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["v"] = SnapshotBundleVersion,
                ["encoding"] = CompressionEncoding,
                ["data"] = base64,
                ["entityCount"] = entities.Count,
            },
        };

        stopwatch.Stop();
        stats.BuildMilliseconds = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 3);
        return new PresentationBuildResult
        {
            Payload = payload,
            BundleJson = Encoding.UTF8.GetString(bundleBytes),
            Stats = stats,
        };
    }

    // ------------------------------------------------------------------
    // 实体分组：把 concise change path 映射为实体前缀（与前端 S0 同一规则）
    // ------------------------------------------------------------------

    private sealed class EntityGroup
    {
        public required string Key { get; init; }

        public required string Section { get; init; }

        /// <summary>实体 key 在 path 中的结束偏移（exclusive）；用于把变更路径裁剪成「实体内后缀」再导航。</summary>
        public required int EntityEnd { get; init; }

        public required List<SnapshotPathSegment> EntitySegments { get; init; }

        public List<EntityChange> Changes { get; } = new();
    }

    private sealed class EntityChange
    {
        public required int RawRef { get; init; }

        public required DiffEntry Entry { get; init; }

        public required List<SnapshotPathSegment> Segments { get; init; }
    }

    private static void GroupChange(
        DiffEntry entry,
        int rawRef,
        Dictionary<string, EntityGroup> groups,
        List<EntityGroup> order,
        SnapshotBuildStats stats)
    {
        var segments = SnapshotPathParser.Parse(entry.Path);
        if (segments is null)
        {
            stats.UnparsedPaths++;
            return;
        }

        // imports 合成行（Imports[+ /Game/...]）：无导出树实体，S1 无可展开内容。
        if (segments[0].HasGroup(SnapshotPathGroupKind.Imports))
        {
            stats.SyntheticImports++;
            return;
        }

        var entityEnd = TryGetEntityPrefixEnd(segments);
        if (entityEnd is null)
        {
            stats.UnparsedPaths++;
            return;
        }

        var entityKey = entry.Path[..entityEnd.Value];
        if (!groups.TryGetValue(entityKey, out var group))
        {
            group = new EntityGroup
            {
                Key = entityKey,
                Section = segments[0].Head,
                EntityEnd = entityEnd.Value,
                EntitySegments = SliceSegments(segments, entityEnd.Value),
            };
            groups[entityKey] = group;
            order.Add(group);
        }

        group.Changes.Add(new EntityChange
        {
            RawRef = rawRef,
            Entry = entry,
            Segments = segments,
        });
    }

    /// <summary>
    /// 实体前缀结束偏移（path 中实体 key 的 exclusive end）。规则与 feat-frontend 的 S0 解析对齐：
    /// <list type="bullet">
    /// <item><c>OtherExports[Name=...]</c> 等：含 identity 方括号段的整段。</item>
    /// <item><c>DefaultProperties</c>：per-property（<c>DefaultProperties.&lt;第一段&gt;</c>；
    ///       属性名带引号时 <c>DefaultProperties["..."]</c>）。</item>
    /// <item>其它顶层段（<c>Package</c>/<c>Functions</c>/<c>Extras</c>/标量等）：只取顶层段名。</item>
    /// </list>
    /// </summary>
    private static int? TryGetEntityPrefixEnd(List<SnapshotPathSegment> segments)
    {
        var first = segments[0];
        var section = first.Head;

        if (IdentityEntitySections.Contains(section))
        {
            // Section[<identity>]… / Section[<index>]…：实体到第一个方括号组结束。
            if (first.Groups.Count > 0)
                return first.Groups[0].End;
            if (segments.Count > 1 && segments[1].Groups.Count > 0)
                return segments[1].Groups[0].End;
            return first.End;
        }

        if (string.Equals(section, "DefaultProperties", StringComparison.Ordinal))
        {
            if (first.Groups.Count > 0)
                return first.Groups[0].End;
            if (segments.Count > 1)
            {
                var property = segments[1];
                return property.Head.Length > 0 ? property.Start + property.Head.Length : property.End;
            }

            return first.End;
        }

        // 其它顶层段：包名/标量/列表段等，实体 = 顶层段本身（如 Package / Functions / Extras）。
        if (first.Groups.Count > 0 && section.Length == 0)
            return first.Groups[0].End;
        return first.End;
    }

    /// <summary>取实体前缀对应的路径段（不做字符串重解析，直接按偏移裁剪）。</summary>
    private static List<SnapshotPathSegment> SliceSegments(List<SnapshotPathSegment> segments, int entityEnd)
    {
        var result = new List<SnapshotPathSegment>();
        foreach (var segment in segments)
        {
            if (segment.Start >= entityEnd)
                break;
            if (segment.End <= entityEnd)
            {
                result.Add(segment);
                continue;
            }

            // 实体前缀结束在段内部（如连续引号键 DefaultProperties["a"]["b"]）：只保留前缀内的组。
            var truncated = new SnapshotPathSegment
            {
                Text = "",
                Head = segment.Head,
                Start = segment.Start,
                End = entityEnd,
            };
            foreach (var group in segment.Groups)
            {
                if (group.End <= entityEnd)
                    truncated.Groups.Add(group);
            }

            result.Add(truncated);
            break;
        }

        return result;
    }

    /// <summary>
    /// 把一条变更路径裁剪成「实体 key 之后」的后缀段（实体根已定位时只需导航后缀）。
    /// <paramref name="exact"/> 为 false 表示实体前缀截断在某个段内部（连续引号键的罕见形态），调用方应回退完整导航。
    /// </summary>
    private static List<SnapshotPathSegment> SliceChangeSuffix(
        List<SnapshotPathSegment> segments,
        int entityEnd,
        out bool exact)
    {
        exact = true;
        var result = new List<SnapshotPathSegment>();
        foreach (var segment in segments)
        {
            if (segment.Start >= entityEnd)
            {
                result.Add(segment);
                continue;
            }

            if (segment.End > entityEnd)
            {
                exact = false;
                result.Clear();
                return result;
            }
        }

        return result;
    }

    // ------------------------------------------------------------------
    // 单实体快照
    // ------------------------------------------------------------------

    private sealed class EntityMarks
    {
        private readonly Dictionary<object, Dictionary<object, int>> _byContainer =
            new(ReferenceEqualityComparer.Instance);

        public bool TryGet(object container, object childKey, out int rawRef)
        {
            rawRef = -1;
            return _byContainer.TryGetValue(container, out var marks) && marks.TryGetValue(childKey, out rawRef);
        }

        public void Add(object container, object childKey, int rawRef)
        {
            if (!_byContainer.TryGetValue(container, out var marks))
            {
                marks = new Dictionary<object, int>();
                _byContainer[container] = marks;
            }

            marks.TryAdd(childKey, rawRef);
        }
    }

    private static Dictionary<string, object?>? BuildEntity(
        EntityGroup group,
        IReadOnlyDictionary<string, object?> baseRoot,
        IReadOnlyDictionary<string, object?> mineRoot,
        SnapshotBuildOptions options,
        SnapshotBuildStats stats,
        ListIdentityIndex identityIndex)
    {
        var side = SelectSnapshotSide(group);
        var sideRoot = string.Equals(side, "mine", StringComparison.Ordinal) ? mineRoot : baseRoot;

        if (options.ExcludeDerivedEntities && IsDerivedEntity(group))
        {
            stats.SkippedDerived++;
            stats.SkippedDerivedKeys.Add(group.Key);
            return null;
        }

        if (!ExportTreeNavigator.TryNavigate(
                sideRoot, group.EntitySegments, out var entityValue, out _, out _, identityIndex))
        {
            stats.SkippedUnresolved++;
            return null;
        }

        var marks = new EntityMarks();
        int? rootRawRef = null;
        var changesByRawRef = new Dictionary<int, DiffEntry>();
        foreach (var change in group.Changes)
        {
            changesByRawRef[change.RawRef] = change.Entry;
            if (string.Equals(change.Entry.Path, group.Key, StringComparison.Ordinal))
            {
                rootRawRef = change.RawRef;
                stats.MarkedLeaves++;
                stats.MarkedRawRefs[change.RawRef] = change.Entry.Path;
                continue;
            }

            // 实体根已定位：只导航实体 key 之后的后缀段（避免每条变更都从根重扫大列表）。
            // 实体前缀可能截断在段内部（连续引号键）的罕见情形，回退到从根完整导航。
            var suffix = SliceChangeSuffix(change.Segments, group.EntityEnd, out var exact);
            var navigated = exact
                ? ExportTreeNavigator.TryNavigateFromNode(
                    entityValue, suffix, out _, out var container, out var childKey, identityIndex)
                : ExportTreeNavigator.TryNavigate(
                    sideRoot, change.Segments, out _, out container, out childKey, identityIndex);

            if (!navigated || container is null)
            {
                // 快照侧不存在该叶子（mixed 实体里另一侧的 Removed 行 / 索引漂移等）：该行留给 S0 变更树展示。
                stats.UnresolvedLeaves++;
                continue;
            }

            marks.Add(container!, childKey!, change.RawRef);
            stats.MarkedLeaves++;
            stats.MarkedRawRefs[change.RawRef] = change.Entry.Path;
        }

        var nodeCount = 0;
        object? markedTree;
        if (rootRawRef is not null)
        {
            markedTree = BuildMarkedTuple(changesByRawRef[rootRawRef.Value], rootRawRef.Value);
            nodeCount = 1;
        }
        else
        {
            markedTree = BuildMarkedNode(entityValue, group.Key, marks, changesByRawRef, identityIndex, ref nodeCount, depth: 0);
        }

        if (nodeCount > options.MaxEntityNodes)
        {
            stats.SkippedOversize++;
            stats.SkippedOversizeKeys.Add(group.Key);
            return null;
        }

        var treeJsonBytes = JsonSerializer.SerializeToUtf8Bytes(markedTree, BundleJsonOptions);
        if (treeJsonBytes.Length > options.MaxEntityBytes)
        {
            stats.SkippedOversize++;
            stats.SkippedOversizeKeys.Add(group.Key);
            return null;
        }

        var title = BuildTitle(group, entityValue);
        stats.TotalNodes += nodeCount;

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["k"] = group.Key,
            ["s"] = side,
            ["t"] = title,
            ["n"] = nodeCount,
            ["d"] = markedTree,
        };
    }

    private static string SelectSnapshotSide(EntityGroup group)
    {
        foreach (var change in group.Changes)
        {
            if (change.Entry.Kind != ChangeKind.Removed)
                return "mine";
        }

        return "base";
    }

    /// <summary>变更叶子 4 元组：<c>["@", left, right, rawRef]</c>（left/right = 该侧展示文本，null = 该侧不存在）。</summary>
    private static object?[] BuildMarkedTuple(DiffEntry entry, int rawRef)
    {
        return new object?[]
        {
            "@",
            ReportValueFormatter.FormatChangeSide(entry.BaseValue),
            ReportValueFormatter.FormatChangeSide(entry.MineValue),
            rawRef,
        };
    }

    /// <summary>
    /// marked JSON tree 构建：未变标量原值 / 对象 {key: node}（key 按 Ordinal 排序保证确定性）/
    /// 数组 [node, ...] / 变更叶子 4 元组。噪声叶子在此剔除。
    /// </summary>
    private static object? BuildMarkedNode(
        object? value,
        string fullPath,
        EntityMarks marks,
        IReadOnlyDictionary<int, DiffEntry> changesByRawRef,
        ListIdentityIndex identityIndex,
        ref int nodeCount,
        int depth)
    {
        nodeCount++;
        if (depth > 128)
            throw new InvalidOperationException("快照树嵌套过深");

        if (ExportTreeNavigator.TryGetDictionary(value, out var dictionary))
        {
            var result = new Dictionary<string, object?>(dictionary.Count, StringComparer.Ordinal);
            var keys = new List<string>(dictionary.Count);
            keys.AddRange(dictionary.Keys);
            keys.Sort(StringComparer.Ordinal);
            foreach (var key in keys)
            {
                if (!dictionary.TryGetValue(key, out var child))
                    continue;

                if (marks.TryGet(value!, key, out var rawRef)
                    && changesByRawRef.TryGetValue(rawRef, out var entry))
                {
                    result[key] = BuildMarkedTuple(entry, rawRef);
                    nodeCount++;
                    continue;
                }

                var childPath = DiffPath.AppendKey(fullPath, key);
                if (IsScalarValue(child))
                {
                    if (IsNoiseLeafPath(childPath))
                        continue;
                    result[key] = NormalizeScalar(child);
                    nodeCount++;
                    continue;
                }

                if (IsNoiseContainerPath(childPath))
                    continue;

                result[key] = BuildMarkedNode(child, childPath, marks, changesByRawRef, identityIndex, ref nodeCount, depth + 1);
            }

            return result;
        }

        if (DiffValues.TryGetList(value, out var list))
        {
            var result = new List<object?>(list.Count);
            var identityEntry = identityIndex.Get(list);
            var identityMode = identityEntry.IdentityMode;
            var identityKeys = identityEntry.Keys;
            var identitySegments = identityEntry.Segments;
            var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < list.Count; i++)
            {
                var child = list[i];
                string childPath;
                if (identityMode)
                {
                    var identityKey = identityKeys[i];
                    var occurrence = occurrences.TryGetValue(identityKey, out var current) ? current + 1 : 1;
                    occurrences[identityKey] = occurrence;
                    childPath = DiffPath.AppendIdentity(fullPath, identitySegments[i], occurrence);
                }
                else
                {
                    childPath = DiffPath.AppendIndex(fullPath, i);
                }

                if (marks.TryGet(value!, i, out var rawRef)
                    && changesByRawRef.TryGetValue(rawRef, out var entry))
                {
                    result.Add(BuildMarkedTuple(entry, rawRef));
                    nodeCount++;
                    continue;
                }

                if (IsScalarValue(child))
                {
                    if (IsNoiseLeafPath(childPath))
                        continue;
                    result.Add(NormalizeScalar(child));
                    nodeCount++;
                    continue;
                }

                result.Add(BuildMarkedNode(child, childPath, marks, changesByRawRef, identityIndex, ref nodeCount, depth + 1));
            }

            return result;
        }

        return NormalizeScalar(value);
    }

    private static bool IsScalarValue(object? value)
    {
        return !DiffValues.TryGetDictionary(value, out _) && !DiffValues.TryGetList(value, out _);
    }

    /// <summary>把导出树标量规整为 JSON 原生值（防御异常的第三方类型）。</summary>
    private static object? NormalizeScalar(object? value)
    {
        return value switch
        {
            null => null,
            string text => text,
            bool boolean => boolean,
            sbyte or byte or short or ushort or int or uint or long or ulong => value,
            float or double or decimal => value,
            char character => character.ToString(),
            _ => ReportValueFormatter.Format(value, int.MaxValue, out _),
        };
    }

    /// <summary>噪声叶子判定：复用报告精简模式的分类规则（*Hash/*Size、PathSegment*、Payloads.*、Package 派生元信息等）。</summary>
    private static bool IsNoiseLeafPath(string fullPath)
    {
        var isBinary = DiffPath.IsBinaryPath(fullPath);
        var category = DiffClassification.Categorize(fullPath, isBinary, ConciseDiffRules.Default);
        return category != DiffCategory.Semantic;
    }

    /// <summary>整个 <c>Payloads</c> 子树都是字节级兜底噪声，直接裁剪。</summary>
    private static bool IsNoiseContainerPath(string fullPath)
    {
        return string.Equals(fullPath, "Payloads", StringComparison.Ordinal)
               || fullPath.StartsWith("Payloads.", StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // 标题 / 派生实体判定
    // ------------------------------------------------------------------

    private static string BuildTitle(EntityGroup group, object? entityValue)
    {
        var identity = FindEntityIdentity(group);
        if (ExportTreeNavigator.TryGetDictionary(entityValue, out var dictionary))
        {
            var name = ExportTreeNavigator.TryGetNonEmptyScalar(dictionary, "Name");
            var owner = ExportTreeNavigator.TryGetNonEmptyScalar(dictionary, "Owner");
            if (!string.IsNullOrEmpty(name))
            {
                if (!string.IsNullOrEmpty(owner) && !string.Equals(owner, name, StringComparison.Ordinal))
                    return name + " (" + owner + ")";
                if (identity is { Occurrence: > 1 }
                    && string.Equals(identity.Name, name, StringComparison.Ordinal)
                    && string.IsNullOrEmpty(identity.Owner))
                    return name + "#" + identity.Occurrence.ToString(CultureInfo.InvariantCulture);
                return name!;
            }
        }

        // 身份段：Name/Owner/Class（#n 保留在标题里，便于区分重复项）。
        if (identity is not null)
        {
            if (!string.IsNullOrEmpty(identity.Name))
            {
                if (!string.IsNullOrEmpty(identity.Owner)
                    && !string.Equals(identity.Owner, identity.Name, StringComparison.Ordinal))
                    return identity.Name + " (" + identity.Owner + ")";
                if (identity.Occurrence > 1)
                    return identity.Name + "#" + identity.Occurrence.ToString(CultureInfo.InvariantCulture);
                return identity.Name;
            }

            if (!string.IsNullOrEmpty(identity.Class))
                return identity.Class;
            if (!string.IsNullOrEmpty(identity.Owner))
                return identity.Owner;
        }

        // DefaultProperties.<prop>：显示属性名。
        var last = group.EntitySegments[^1];
        if (last.Head.Length > 0)
            return last.Head;
        foreach (var key in last.Groups)
        {
            if (key.Kind == SnapshotPathGroupKind.Key && !string.IsNullOrEmpty(key.Name))
                return key.Name;
        }

        return group.Section;
    }

    private static SnapshotPathGroup? FindEntityIdentity(EntityGroup group)
    {
        for (var i = group.EntitySegments.Count - 1; i >= 0; i--)
        {
            foreach (var identity in group.EntitySegments[i].Groups)
            {
                if (identity.Kind == SnapshotPathGroupKind.Identity)
                    return identity;
            }
        }

        return null;
    }

    /// <summary>
    /// 派生 / 编译缓存实体判定：<c>AnimBlueprintExtension_*</c>（ABP 属性访问编译缓存）、
    /// <c>RigVMModel</c>（ControlRig 编译缓存）等默认不嵌（契约 §3.2）。
    /// </summary>
    private static bool IsDerivedEntity(EntityGroup group)
    {
        if (LooksDerivedName(group.Key))
            return true;

        foreach (var segment in group.EntitySegments)
        {
            foreach (var identity in segment.Groups)
            {
                if (identity.Kind != SnapshotPathGroupKind.Identity)
                    continue;
                if (LooksDerivedName(identity.Name))
                    return true;
            }
        }

        return false;
    }

    private static bool LooksDerivedName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        return name.Contains("AnimBlueprintExtension", StringComparison.Ordinal)
               || name.StartsWith("RigVMModel", StringComparison.Ordinal)
               || name.Contains("Name=RigVMModel", StringComparison.Ordinal)
               || name.Contains("Name=\"RigVMModel", StringComparison.Ordinal);
    }

    private static byte[] Gzip(byte[] data)
    {
        using var memory = new MemoryStream();
        using (var gzip = new GZipStream(memory, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(data, 0, data.Length);
        }

        return memory.ToArray();
    }
}