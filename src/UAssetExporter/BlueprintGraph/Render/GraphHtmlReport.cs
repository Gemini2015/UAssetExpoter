using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using UAssetExporter.Diff;
using UAssetExporter.Presentation;

namespace UAssetExporter.BlueprintGraph.Render;

/// <summary>
/// HTML 报告渲染输入（冻结契约见 artifacts/blueprint-diff-poc/round3/IMPL-CONTRACT.md §2）。
/// </summary>
public sealed class GraphHtmlReportInput
{
    /// <summary>基准侧（旧版本）uasset 路径。</summary>
    public string BaseAssetPath { get; init; } = "";

    /// <summary>对比侧（新版本）uasset 路径。</summary>
    public string MineAssetPath { get; init; } = "";

    /// <summary>基准侧图提取结果（非蓝图时 IsSupported=false，Document 可为空）。</summary>
    public GraphExtractionResult BaseGraph { get; init; } = new();

    /// <summary>对比侧图提取结果。</summary>
    public GraphExtractionResult MineGraph { get; init; } = new();

    /// <summary>图 diff 结果；仅当两侧均 IsSupported 且调用方完成 Compare 时提供。</summary>
    public GraphDiffResult? GraphDiff { get; init; }

    /// <summary>YAML 对象层语义 diff（旧有 DiffEngine 结果），用于报告头部摘要与完整变更列表。</summary>
    public DiffReport? SemanticDiff { get; init; }

    /// <summary>
    /// S1 结构化快照 payload（<see cref="Presentation.SnapshotBundleBuilder.TryBuild"/> 的产物）。
    /// 可空：null 时报告完全不出现 <c>presentation</c> 键，输出与旧版本一致（additive 契约）。
    /// </summary>
    public IReadOnlyDictionary<string, object?>? Presentation { get; init; }

    /// <summary>额外 warnings（如 CLI/提取阶段降级信息）。</summary>
    public IReadOnlyList<GraphWarning> ExtraWarnings { get; init; } = Array.Empty<GraphWarning>();
}

/// <summary>
/// 生成「单文件自包含」uasset diff HTML 报告（v3：紧凑布局 + 4 tab + 完整语义 diff）。
/// <para>
/// 报告由内嵌资源（Resources/GraphViewer：report-template.html / styles.css / diff.js / app.js）与
/// 内嵌 JSON 数据（&lt;script id="graph-diff-data" type="application/json"&gt;）拼装而成：
/// 零外网依赖、file:// 双击可开；数据中的 "&lt;/" 统一转义为 "&lt;\/" 以避免提前闭合 script。
/// </para>
/// <para>
/// 服务端只生成 header / 降级提示 / 说明面板等静态骨架；概览、语义 diff 列表、节点列表与
/// Node Graph 全部由前端渲染（前端从内嵌 JSON 读取全部数据，语义变更列表不再截断）。
/// 任意一侧 GraphExtractionResult 非蓝图 / 空图时报告仍可生成，图页呈现明确降级提示。
/// 本方法自身不抛异常（除内嵌资源缺失等部署级错误）。
/// </para>
/// </summary>
public static class GraphHtmlReport
{
    /// <summary>内嵌数据 script 的 id（契约 §2.5；测试与验证依赖）。</summary>
    public const string DataScriptId = "graph-diff-data";

    /// <summary>语义 diff 展示值长度上限（契约 §2.2：400 字符，超出标记 valueTruncated）。</summary>
    private const int DisplayValueLength = 400;

    private static readonly Lazy<TemplateAssets> Assets = new(LoadAssets, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>生成完整 HTML 报告字符串。</summary>
    public static string Render(GraphHtmlReportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var assets = Assets.Value;
        var baseGraph = input.BaseGraph ?? new GraphExtractionResult();
        var mineGraph = input.MineGraph ?? new GraphExtractionResult();
        var baseDoc = baseGraph.Document ?? new GraphDocument();
        var mineDoc = mineGraph.Document ?? new GraphDocument();
        var baseStats = GraphStats.FromDocument(baseDoc);
        var mineStats = GraphStats.FromDocument(mineDoc);
        var generatedAt = DateTimeOffset.Now;

        var warnings = CollectWarnings(baseGraph, mineGraph, input.GraphDiff, input.ExtraWarnings);
        var dataJson = SerializeData(input, baseGraph, mineGraph, baseDoc, mineDoc, warnings, generatedAt);
        // 关键：JSON 内嵌到 <script type="application/json"> 时必须把 "</" 转义为 "<\/"（JSON 合法转义），
        // 否则字符串中的 "</script" 会提前闭合脚本块。
        var escapedJson = dataJson.Replace("</", "<\\/", StringComparison.Ordinal);

        var headerMeta = BuildHeaderMeta(
            input, baseGraph, mineGraph, baseDoc, mineDoc, baseStats, mineStats, generatedAt);
        var infoPanel = BuildInfoPanel(baseDoc, mineDoc, warnings, generatedAt);
        var level2Notice = BuildLevelNotice(false, baseGraph, mineGraph, baseStats, mineStats);
        var level3Notice = BuildLevelNotice(true, baseGraph, mineGraph, baseStats, mineStats);
        var title = BuildDocumentTitle(input, baseDoc, mineDoc);
        var sourceBadge = H(DetectSourceLabel(baseDoc, mineDoc));

        var html = assets.Template
            .Replace("{{DOC_TITLE}}", H(title), StringComparison.Ordinal)
            .Replace("{{SOURCE_BADGE}}", sourceBadge, StringComparison.Ordinal)
            .Replace("{{HEADER_META}}", headerMeta, StringComparison.Ordinal)
            .Replace("{{INFO_PANEL}}", infoPanel, StringComparison.Ordinal)
            .Replace("{{LEVEL2_NOTICE}}", level2Notice, StringComparison.Ordinal)
            .Replace("{{LEVEL3_NOTICE}}", level3Notice, StringComparison.Ordinal)
            .Replace("{{STYLES}}", assets.Styles, StringComparison.Ordinal)
            .Replace("{{DIFF_JS}}", assets.DiffJs, StringComparison.Ordinal)
            .Replace("{{APP_JS}}", assets.AppJs, StringComparison.Ordinal)
            .Replace("{{DATA_JSON}}", escapedJson, StringComparison.Ordinal);

        return html;
    }

    // ------------------------------------------------------------------
    // 内嵌资源
    // ------------------------------------------------------------------

    private sealed class TemplateAssets
    {
        public required string Template { get; init; }
        public required string Styles { get; init; }
        public required string DiffJs { get; init; }
        public required string AppJs { get; init; }
    }

    private static TemplateAssets LoadAssets()
    {
        var assembly = typeof(GraphHtmlReport).Assembly;
        return new TemplateAssets
        {
            Template = ReadResource(assembly, "report-template.html"),
            Styles = ReadResource(assembly, "styles.css"),
            DiffJs = ReadResource(assembly, "diff.js"),
            AppJs = ReadResource(assembly, "app.js"),
        };
    }

    private static string ReadResource(Assembly assembly, string fileName)
    {
        var suffix = ".Resources.GraphViewer." + fileName;
        var names = assembly.GetManifestResourceNames();
        var resourceName = names.FirstOrDefault(
            name => name.EndsWith(suffix, StringComparison.Ordinal));
        if (resourceName is null)
        {
            throw new InvalidOperationException(
                $"缺少内嵌资源 Resources/GraphViewer/{fileName}（期望逻辑名以 \"{suffix}\" 结尾）。" +
                $"当前程序集内嵌资源: {string.Join(", ", names.OrderBy(n => n, StringComparer.Ordinal))}");
        }

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"无法打开内嵌资源: {resourceName}");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    // ------------------------------------------------------------------
    // 内嵌 JSON 数据（契约 §2.2 / §2.5）
    // ------------------------------------------------------------------

    private static string SerializeData(
        GraphHtmlReportInput input,
        GraphExtractionResult baseGraph,
        GraphExtractionResult mineGraph,
        GraphDocument baseDoc,
        GraphDocument mineDoc,
        IReadOnlyList<ReportWarning> warnings,
        DateTimeOffset generatedAt)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["schemaVersion"] = GraphConstants.SchemaVersion,
            ["generatedAt"] = generatedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            ["generator"] = "UAssetExporter.GraphHtmlReport",
            ["base"] = BuildSidePayload(input.BaseAssetPath, baseGraph, baseDoc),
            ["mine"] = BuildSidePayload(input.MineAssetPath, mineGraph, mineDoc),
            ["graphSummary"] = BuildGraphSummaryPayload(input.GraphDiff),
            ["semantic"] = BuildSemanticPayload(input.SemanticDiff),
            ["warnings"] = warnings.Select(w => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["side"] = w.Side,
                ["stage"] = w.Stage,
                ["message"] = w.Message,
            }).ToList(),
        };

        // S1 结构化快照（additive）：仅 --format=html 报告由 Program 构建并传入；
        // null 时完全不出现该键，旧报告/旧测试输出保持逐字节等价。
        if (input.Presentation is not null)
            payload["presentation"] = input.Presentation;

        return GraphJson.Serialize(payload);
    }

    private static Dictionary<string, object?> BuildSidePayload(
        string assetPath, GraphExtractionResult result, GraphDocument document)
    {
        var fileName = string.IsNullOrEmpty(document.FileName)
            ? Path.GetFileName(assetPath)
            : document.FileName;
        var effectiveAssetPath = string.IsNullOrEmpty(assetPath) ? document.AssetPath : assetPath;
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["assetPath"] = effectiveAssetPath,
            ["fileName"] = fileName,
            ["isSupported"] = result.IsSupported,
            ["unsupportedReason"] = result.UnsupportedReason,
            ["document"] = BuildCompactDocumentJson(document),
        };
    }

    /// <summary>
    /// 内嵌图文档的紧凑裁剪：保持 GraphDocument 的 camelCase 形状（前端与 GraphJson.Deserialize 兼容），
    /// 只省略「省略等价于默认值」的冗余字段（全 0 的 node size、空 pin 展示字段、false 布尔、空 title/warnings），
    /// 典型 131 节点蓝图的双侧文档可减少约 10%~15% 体积（报告体积目标 §2.4）。
    /// </summary>
    private static JsonNode? BuildCompactDocumentJson(GraphDocument document)
    {
        JsonNode? root = JsonSerializer.SerializeToNode(document, GraphJson.Options);
        if (root is not JsonObject rootObject)
            return root;

        if (rootObject["warnings"] is JsonArray documentWarnings && documentWarnings.Count == 0)
            rootObject.Remove("warnings");

        if (rootObject["graphs"] is not JsonArray graphs)
            return rootObject;

        foreach (var graphNode in graphs)
        {
            if (graphNode is not JsonObject graphObject || graphObject["nodes"] is not JsonArray nodes)
                continue;
            foreach (var node in nodes)
            {
                if (node is not JsonObject nodeObject)
                    continue;
                if (nodeObject["size"] is JsonObject size &&
                    ReadInt(size["w"]) == 0 && ReadInt(size["h"]) == 0)
                {
                    nodeObject.Remove("size");
                }

                if (nodeObject["title"] is JsonValue titleValue && string.IsNullOrEmpty(ReadString(titleValue)))
                    nodeObject.Remove("title");
                if (nodeObject["pins"] is not JsonArray pins)
                    continue;
                foreach (var pin in pins)
                {
                    if (pin is not JsonObject pinObject)
                        continue;
                    RemoveWhenDefault(pinObject, "friendlyName", "");
                    RemoveWhenDefault(pinObject, "containerType", "");
                    RemoveWhenDefault(pinObject, "defaultValue", "");
                    RemoveWhenDefault(pinObject, "defaultObject", "");
                    RemoveWhenDefault(pinObject, "isHidden", false);
                    RemoveWhenDefault(pinObject, "isNotConnectable", false);
                }
            }
        }

        return rootObject;
    }

    private static int ReadInt(JsonNode? node)
    {
        try
        {
            return node is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
    }

    private static string ReadString(JsonValue node)
    {
        try
        {
            return node.TryGetValue<string>(out var text) ? text ?? "" : "";
        }
        catch (InvalidOperationException)
        {
            return "";
        }
    }

    private static void RemoveWhenDefault(JsonObject obj, string key, string defaultValue)
    {
        if (obj[key] is JsonValue value && string.Equals(ReadString(value), defaultValue, StringComparison.Ordinal))
            obj.Remove(key);
    }

    private static void RemoveWhenDefault(JsonObject obj, string key, bool defaultValue)
    {
        if (obj[key] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag == defaultValue)
            obj.Remove(key);
    }

    private static Dictionary<string, object?>? BuildGraphSummaryPayload(GraphDiffResult? graphDiff)
    {
        if (graphDiff is null)
            return null;

        var s = graphDiff.Summary;
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["hasChanges"] = graphDiff.HasChanges,
            ["graphsAdded"] = s.GraphsAdded,
            ["graphsRemoved"] = s.GraphsRemoved,
            ["nodesAdded"] = s.NodesAdded,
            ["nodesRemoved"] = s.NodesRemoved,
            ["nodesPositionChanged"] = s.NodesPositionChanged,
            ["nodesPropertyChanged"] = s.NodesPropertyChanged,
            ["nodesPinChanged"] = s.NodesPinChanged,
            ["nodesLinkChanged"] = s.NodesLinkChanged,
            ["pinsAdded"] = s.PinsAdded,
            ["pinsRemoved"] = s.PinsRemoved,
            ["pinsChanged"] = s.PinsChanged,
            ["linksAdded"] = s.LinksAdded,
            ["linksRemoved"] = s.LinksRemoved,
            // R1 噪声归因（additive）：三个只读计数器不参与 HasChanges/TotalChanges；
            // noise.total 供前端直接展示“噪声 Z”，避免前端重复求和。
            // meaningfulTotal = max(0, TotalChanges - positionOnly)：
            // TotalChanges 中只有 NodesPositionChanged 会把 position-only 节点计入；
            // nameOnly / pinMetadataOnly 对应节点本来就不在任何 legacy 计数字段里，不能再减一次（否则双重扣减）。
            ["noise"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["positionOnly"] = s.NoisePositionOnly,
                ["nameOnly"] = s.NoiseNameOnly,
                ["pinMetadataOnly"] = s.NoisePinMetadataOnly,
                ["total"] = s.NoisePositionOnly + s.NoiseNameOnly + s.NoisePinMetadataOnly,
            },
            ["meaningfulTotal"] = Math.Max(0, s.TotalChanges - s.NoisePositionOnly),
        };
    }

    /// <summary>
    /// 完整语义 diff 载荷：保留既有 summary 字段，并追加全部 Changes + Ignored
    /// （kind=Added/Removed/Changed/Ignored、path/base/mine/binary/valueTruncated）与 counts。
    /// <para>
    /// 报告内嵌一次全量数据即可支持前端「精简 / 完整」切换，无需重新生成报告：
    /// 额外携带 <c>mode</c>（初始模式）、<c>categories</c>（全量分类计数）、
    /// <c>hidden</c>（精简模式隐藏计数）与 <c>concise</c>（精简投影条目 + 计数，
    /// 其中 imports 表已由服务端按值集合比较合成人类可读的新增/删除行）。
    /// </para>
    /// </summary>
    private static Dictionary<string, object?>? BuildSemanticPayload(DiffReport? semantic)
    {
        if (semantic is null)
            return null;

        var summary = semantic.Summary;
        var changes = new List<Dictionary<string, object?>>(semantic.Changes.Count + semantic.Ignored.Count);
        var counts = new int[4]; // added / removed / changed / binary
        foreach (var entry in semantic.Changes)
        {
            changes.Add(BuildChangePayload(entry, "Ignored", ignored: false));
            if (entry.IsBinary)
            {
                counts[3]++;
                continue;
            }

            switch (entry.Kind)
            {
                case ChangeKind.Added:
                    counts[0]++;
                    break;
                case ChangeKind.Removed:
                    counts[1]++;
                    break;
                default:
                    counts[2]++;
                    break;
            }
        }

        foreach (var entry in semantic.Ignored)
            changes.Add(BuildChangePayload(entry, "Ignored", ignored: true));

        // 精简投影：服务端已按 ConciseDiffRules 过滤噪声并用 import 集合差异替代索引漂移。
        var conciseChanges = new List<Dictionary<string, object?>>(semantic.ConciseChanges.Count);
        var conciseCounts = new int[4];
        foreach (var entry in semantic.ConciseChanges)
        {
            conciseChanges.Add(BuildChangePayload(entry, "Ignored", ignored: false));
            if (entry.IsBinary)
            {
                conciseCounts[3]++;
                continue;
            }

            switch (entry.Kind)
            {
                case ChangeKind.Added:
                    conciseCounts[0]++;
                    break;
                case ChangeKind.Removed:
                    conciseCounts[1]++;
                    break;
                default:
                    conciseCounts[2]++;
                    break;
            }
        }

        var hiddenByCategory = new Dictionary<DiffCategory, int>();
        foreach (var entry in semantic.HiddenChanges)
            hiddenByCategory[entry.Category] = hiddenByCategory.TryGetValue(entry.Category, out var hiddenCount)
                ? hiddenCount + 1
                : 1;

        var categories = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var category in new[]
                 {
                     DiffCategory.Semantic, DiffCategory.Imports, DiffCategory.Serialization,
                     DiffCategory.BinaryFallback, DiffCategory.DerivedSaveMetadata, DiffCategory.GraphCovered,
                 })
        {
            categories[DiffCategoryNames.ToJsonName(category)] =
                semantic.CategoryCounts.TryGetValue(category, out var categoryCount) ? categoryCount : 0;
        }

        var hidden = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["total"] = semantic.HiddenCount,
        };
        foreach (var category in new[]
                 {
                     DiffCategory.Imports, DiffCategory.Serialization,
                     DiffCategory.BinaryFallback, DiffCategory.DerivedSaveMetadata, DiffCategory.GraphCovered,
                 })
        {
            hidden[DiffCategoryNames.ToJsonName(category)] =
                hiddenByCategory.TryGetValue(category, out var hiddenCount) ? hiddenCount : 0;
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["hasChanges"] = semantic.HasChanges,
            ["mode"] = DiffModeNames.ToName(semantic.Mode),
            ["summary"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["changed"] = summary.Changed,
                ["added"] = summary.Added,
                ["removed"] = summary.Removed,
                ["ignored"] = summary.Ignored,
                ["binaryChanged"] = summary.BinaryChanged,
                ["sections"] = summary.Sections,
            },
            ["counts"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["added"] = counts[0],
                ["removed"] = counts[1],
                ["changed"] = counts[2],
                ["binary"] = counts[3],
                ["ignored"] = semantic.Ignored.Count,
            },
            ["categories"] = categories,
            ["hidden"] = hidden,
            ["concise"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["counts"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["added"] = conciseCounts[0],
                    ["removed"] = conciseCounts[1],
                    ["changed"] = conciseCounts[2],
                    ["binary"] = conciseCounts[3],
                    ["ignored"] = semantic.Ignored.Count,
                    ["total"] = semantic.ConciseChanges.Count,
                    ["hidden"] = semantic.HiddenCount,
                },
                ["changes"] = conciseChanges,
            },
            ["changes"] = changes,
            ["maxValueLength"] = semantic.MaxValueLength,
        };
    }

    private static Dictionary<string, object?> BuildChangePayload(DiffEntry entry, string ignoredKind, bool ignored)
    {
        var baseTruncated = false;
        var mineTruncated = false;
        var baseText = entry.BaseValue is null ? null : DisplayValue(entry.BaseValue, DisplayValueLength, out baseTruncated);
        var mineText = entry.MineValue is null ? null : DisplayValue(entry.MineValue, DisplayValueLength, out mineTruncated);
        var kind = ignored ? ignoredKind : entry.Kind switch
        {
            ChangeKind.Added => "Added",
            ChangeKind.Removed => "Removed",
            _ => "Changed",
        };

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = kind,
            ["path"] = entry.Path,
            ["base"] = baseText,
            ["mine"] = mineText,
            ["binary"] = entry.IsBinary,
            ["category"] = DiffCategoryNames.ToJsonName(entry.Category),
            ["noise"] = entry.HiddenInConcise,
            ["valueTruncated"] = (entry.BaseValue is not null && baseTruncated) ||
                                  (entry.MineValue is not null && mineTruncated),
        };
    }

    // ------------------------------------------------------------------
    // warnings 收集
    // ------------------------------------------------------------------

    private sealed record ReportWarning(string Side, string Stage, string Message);

    private static IReadOnlyList<ReportWarning> CollectWarnings(
        GraphExtractionResult baseGraph,
        GraphExtractionResult mineGraph,
        GraphDiffResult? graphDiff,
        IReadOnlyList<GraphWarning>? extraWarnings)
    {
        var warnings = new List<ReportWarning>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string side, string stage, string message)
        {
            var key = side + "\u0000" + stage + "\u0000" + message;
            if (!seen.Add(key))
                return;
            warnings.Add(new ReportWarning(side, stage, message));
        }

        void AddSide(string side, GraphExtractionResult result)
        {
            if (!result.IsSupported)
            {
                Add(side, "unsupported",
                    string.IsNullOrWhiteSpace(result.UnsupportedReason)
                        ? "该资产不是蓝图或图解析不受支持，图 diff 降级为无图数据。"
                        : "该资产不是蓝图或图解析不受支持：" + result.UnsupportedReason);
            }

            if (result.Warnings is null)
                return;
            foreach (var warning in result.Warnings)
            {
                if (warning is null)
                    continue;
                Add(side, warning.Stage ?? "", warning.Message ?? "");
            }
        }

        AddSide("base", baseGraph);
        AddSide("mine", mineGraph);

        if (graphDiff?.Warnings is { } graphWarnings)
        {
            foreach (var warning in graphWarnings)
            {
                if (warning is null)
                    continue;
                Add("graph-diff", warning.Stage ?? "", warning.Message ?? "");
            }
        }

        if (extraWarnings is not null)
        {
            foreach (var warning in extraWarnings)
            {
                if (warning is null)
                    continue;
                Add("extra", warning.Stage ?? "", warning.Message ?? "");
            }
        }

        return warnings;
    }

    // ------------------------------------------------------------------
    // Header / 资产卡片 / 说明面板（服务端静态骨架）
    // ------------------------------------------------------------------

    private static string BuildHeaderMeta(
        GraphHtmlReportInput input,
        GraphExtractionResult baseGraph,
        GraphExtractionResult mineGraph,
        GraphDocument baseDoc,
        GraphDocument mineDoc,
        GraphDocumentStats baseStats,
        GraphDocumentStats mineStats,
        DateTimeOffset generatedAt)
    {
        var sb = new StringBuilder(4096);
        sb.AppendLine("<div class=\"asset-bar-inner\">");
        AppendAssetCard(sb, "BASE", "基准", input.BaseAssetPath, baseGraph, baseDoc, baseStats);
        sb.AppendLine("  <span class=\"asset-arrow\" aria-hidden=\"true\">→</span>");
        AppendAssetCard(sb, "MINE", "对比", input.MineAssetPath, mineGraph, mineDoc, mineStats);
        sb.AppendLine("  <div class=\"asset-summary\">");
        sb.Append("    <span class=\"sum\"><span class=\"muted\">语义差异</span> <b id=\"semSummaryVisible\">");
        sb.Append(input.SemanticDiff is { } semantic ? SemanticVisibleCount(semantic) : 0);
        sb.Append("</b>");
        if (input.SemanticDiff is { HiddenCount: > 0 } hiddenSemantic)
        {
            sb.Append("<span class=\"muted\" id=\"semSummaryHidden\">（隐藏 ")
                .Append(hiddenSemantic.HiddenCount)
                .Append(" 条）</span>");
        }

        sb.Append("</span>");
        sb.Append("    <span class=\"sum\"><span class=\"muted\">图差异</span> <b>");
        sb.Append(input.GraphDiff?.Summary.TotalChanges ?? 0);
        sb.Append("</b></span>");
        sb.Append("    <span class=\"sum\"><span class=\"muted\">忽略</span> <b>");
        sb.Append(input.SemanticDiff?.Summary.Ignored ?? 0);
        sb.Append("</b></span>");
        sb.Append("    <span class=\"sum\"><span class=\"muted\">生成</span> <b>");
        sb.Append(H(generatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
        sb.AppendLine("</b></span>");
        sb.AppendLine("  </div>");
        sb.AppendLine("</div>");
        return sb.ToString();
    }

    /// <summary>当前模式下可见的语义差异条数（默认精简；--diff-mode=full 时为全量）。</summary>
    private static int SemanticVisibleCount(DiffReport semantic)
        => semantic.Mode == DiffMode.Full ? semantic.Changes.Count : semantic.ConciseChanges.Count;

    private static void AppendAssetCard(
        StringBuilder sb,
        string role,
        string roleLabel,
        string assetPath,
        GraphExtractionResult result,
        GraphDocument document,
        GraphDocumentStats stats)
    {
        var fileName = string.IsNullOrEmpty(document.FileName)
            ? Path.GetFileName(assetPath)
            : document.FileName;
        var logicalPath = string.IsNullOrEmpty(document.AssetPath)
            ? (string.IsNullOrEmpty(assetPath) ? "(未提供路径)" : assetPath)
            : document.AssetPath;
        var engine = string.IsNullOrEmpty(document.EngineVersion) ? "?" : document.EngineVersion;

        sb.Append("  <div class=\"asset-card\">");
        sb.Append("    <span class=\"asset-role ").Append(role == "BASE" ? "base" : "mine").Append("\">")
            .Append(H(role)).Append(" <span class=\"role-label\">").Append(H(roleLabel)).AppendLine("</span></span>");
        sb.Append("    <div class=\"asset-main\">");
        sb.Append("      <span class=\"asset-file\" title=\"").Append(H(assetPath)).Append("\">")
            .Append(H(string.IsNullOrEmpty(fileName) ? "(未提供文件名)" : fileName)).AppendLine("</span>");
        sb.Append("      <span class=\"asset-path\" title=\"").Append(H(logicalPath)).Append("\">")
            .Append(H(logicalPath)).AppendLine("</span>");
        sb.AppendLine("    </div>");
        sb.Append("    <span class=\"asset-stats\">图 ").Append(stats.Graphs)
            .Append(" · 节点 ").Append(stats.Nodes)
            .Append(" · pin ").Append(stats.Pins)
            .Append(" · 连线 ").Append(stats.DirectedLinks)
            .Append(" · 引擎 ").Append(H(engine)).AppendLine("</span>");
        sb.Append("    <span class=\"badge ").Append(result.IsSupported ? "ok" : "warn").Append("\">")
            .Append(result.IsSupported ? "图解析可用" : "图解析不可用").AppendLine("</span>");
        sb.AppendLine("  </div>");
    }

    private static string BuildInfoPanel(
        GraphDocument baseDoc,
        GraphDocument mineDoc,
        IReadOnlyList<ReportWarning> warnings,
        DateTimeOffset generatedAt)
    {
        var source = DetectSourceLabel(baseDoc, mineDoc);
        var engine = DetectEngineVersion(baseDoc, mineDoc);
        var sb = new StringBuilder(8192);
        sb.AppendLine("<div class=\"info-grid\">");

        sb.AppendLine("  <section class=\"info-block\">");
        sb.AppendLine("    <h4>报告信息</h4>");
        sb.AppendLine("    <ul class=\"fact-list\">");
        sb.Append("      <li><span class=\"muted\">数据来源</span><b>").Append(H(source)).AppendLine("</b></li>");
        sb.Append("      <li><span class=\"muted\">引擎版本</span><b>").Append(H(engine)).AppendLine("</b></li>");
        sb.Append("      <li><span class=\"muted\">生成时间</span><b>")
            .Append(H(generatedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)))
            .AppendLine("</b></li>");
        sb.AppendLine("      <li><span class=\"muted\">报告形态</span><b>单文件 · 离线 · 无外部依赖</b></li>");
        sb.AppendLine("      <li><span class=\"muted\">数据口径</span><b>graph-diff JSON v1 + 语义 diff 全量条目</b></li>");
        sb.AppendLine("      <li><span class=\"muted\">语义 diff 模式</span><b>精简（默认）/ 完整 · 顶部可切换</b></li>");
        sb.AppendLine("    </ul>");
        sb.AppendLine("  </section>");

        sb.AppendLine("  <section class=\"info-block\">");
        sb.Append("    <h4>解析 warnings <span class=\"muted\">(").Append(warnings.Count).AppendLine(")</span></h4>");
        if (warnings.Count == 0)
        {
            sb.AppendLine("    <div class=\"empty-note\">无解析警告：两侧数据均按预期解析。</div>");
        }
        else
        {
            sb.AppendLine("    <ul class=\"warn-list\">");
            foreach (var warning in warnings.Take(200))
            {
                sb.Append("      <li><span class=\"warn-side\">[").Append(H(warning.Side)).Append("]</span><span class=\"warn-stage\">")
                    .Append(H(string.IsNullOrEmpty(warning.Stage) ? "(unknown)" : warning.Stage))
                    .Append("</span><span class=\"warn-msg\">").Append(H(warning.Message)).AppendLine("</span></li>");
            }

            sb.AppendLine("    </ul>");
            if (warnings.Count > 200)
            {
                sb.Append("    <div class=\"empty-note\">仅列出前 200 条，共 ").Append(warnings.Count)
                    .AppendLine(" 条。</div>");
            }
        }

        sb.AppendLine("  </section>");

        sb.AppendLine("  <section class=\"info-block wide\">");
        sb.AppendLine("    <h4>数据来源与已知局限</h4>");
        sb.AppendLine("    <ul class=\"limits-list\">");
        sb.Append("      <li><b>数据来源</b>：").Append(H(source))
            .AppendLine(" —— 离线静态解析 .uasset 中的图结构（节点 / pin / 连线 / tagged properties），不依赖引擎进程。</li>");
        sb.AppendLine("      <li><b>仅支持编辑器保存的 loose .uasset</b>：cooked 包不保留节点 / pin 图数据，图页会降级为无图提示。</li>");
        sb.AppendLine("      <li><b>非蓝图资产</b>（DataTable / 贴图 / 骨骼网格等）：没有 UEdGraph，节点列表与 Node Graph 显示无图数据；语义 diff 仍完整可浏览。</li>");
        sb.AppendLine("      <li><b>节点标题</b>为启发式展示（display-only），不参与 diff 判定；节点位置与属性来自序列化 tagged properties。</li>");
        sb.AppendLine("      <li><b>pin 位置</b>按节点内行序排布（序列化数据不含 pin 像素坐标）；连线按逻辑 endpoint 去重后统计 added / removed。</li>");
        sb.AppendLine("      <li><b>两条 diff 管线</b>：语义 diff 比较 YAML 对象层；图 diff 比较节点 / pin / 连线层。两者计数口径不同、互不替代。</li>");
        sb.AppendLine("      <li><b>精简模式（默认）</b>：隐藏 UE 序列化机制噪声 —— imports 表索引漂移（改为按值集合比较，只列真正新增 / 删除的 import）、");
        sb.AppendLine("        PathSegmentStartIndex / PathSegmentCount 等序列化簿记、二进制兜底 hash（RawSerialHash / RawDataHash / ExtrasHash 等）与");
        sb.AppendLine("        Package.ImportCount / ExportCount / NameCount / RecordedEngineVersion 等存档派生元信息。完整模式展示全量差异，");
        sb.AppendLine("        两种模式的差异存在性与退出码口径完全一致。判据宁可保守：不确定的字段一律保留为语义差异。</li>");
        sb.AppendLine("      <li><b>二进制载荷兜底</b>：Payloads/Hash/Size 等字段属字节级兜底，可能包含序列化噪声，在语义页单独分组标注。</li>");
        sb.Append("      <li><b>版本假设</b>：解析器按引擎版本参数选择布局（本次：").Append(H(engine))
            .AppendLine("），未知版本缺失 CustomVersion 时 fail-open + warning，关键布局不可识别时 fail-closed。</li>");
        sb.AppendLine("    </ul>");
        sb.AppendLine("  </section>");

        sb.AppendLine("</div>");
        return sb.ToString();
    }

    private static string BuildLevelNotice(
        bool level3,
        GraphExtractionResult baseGraph,
        GraphExtractionResult mineGraph,
        GraphDocumentStats baseStats,
        GraphDocumentStats mineStats)
    {
        var baseOk = baseGraph.IsSupported;
        var mineOk = mineGraph.IsSupported;
        if (!baseOk || !mineOk)
        {
            var parts = new List<string>();
            if (!baseOk)
                parts.Add("基准侧：" + UnsupportedReason(baseGraph));
            if (!mineOk)
                parts.Add("对比侧：" + UnsupportedReason(mineGraph));
            var action = level3
                ? "Node Graph 无法渲染"
                : "节点列表可能不完整";
            return Notice("warn",
                "<b>图解析降级</b>：" + H(string.Join("；", parts)) + "。" + action + "；语义 diff 仍完整可浏览。");
        }

        var hasGraphs = baseStats.Graphs > 0 || mineStats.Graphs > 0;
        if (!hasGraphs)
        {
            return Notice("warn",
                "<b>无图数据</b>：两侧图文档均没有可解析的函数图（可能不是蓝图，或为 cooked 包）。" +
                (level3 ? "Node Graph 无法渲染。" : "节点列表没有可显示的内容。") +
                "语义 diff 仍完整可浏览。");
        }

        if (baseStats.Nodes + mineStats.Nodes == 0)
        {
            return Notice("info", level3
                ? "<b>空图</b>：两侧函数图均无节点，Node Graph 渲染空状态（无 pin / 连线可对比）。"
                : "<b>空图</b>：两侧函数图均无节点，节点列表没有节点可显示。");
        }

        if (baseStats.Pins + mineStats.Pins == 0)
        {
            return Notice("info", level3
                ? "<b>数据不足</b>：图文档不含 pin / 连线数据（可能为仅节点模式提取），Node Graph 只渲染节点位置，pin 与连线差异不可见。"
                : "<b>数据不足</b>：图文档不含 pin / 连线数据（可能为仅节点模式提取），节点列表仍可用。");
        }

        return string.Empty;
    }

    private static string Notice(string kind, string htmlBody)
        => "      <div class=\"notice " + kind + "\">" + htmlBody + "</div>\n";

    // ------------------------------------------------------------------
    // 文本 / 值格式化工具
    // ------------------------------------------------------------------

    /// <summary>
    /// 展示值格式化：实现统一委托给 <see cref="ReportValueFormatter"/>（报告 semantic 载荷与
    /// S1 快照 4 元组共用，保证 rawRef 交叉引用逐字符一致）。
    /// </summary>
    private static string DisplayValue(object? value, int maxLength, out bool truncated)
        => ReportValueFormatter.Format(value, maxLength, out truncated);

    private static string BuildDocumentTitle(
        GraphHtmlReportInput input, GraphDocument baseDoc, GraphDocument mineDoc)
    {
        var baseName = FirstNonEmpty(baseDoc.FileName, SafeFileName(input.BaseAssetPath), "base");
        var mineName = FirstNonEmpty(mineDoc.FileName, SafeFileName(input.MineAssetPath), "mine");
        return $"UAsset Blueprint Graph Diff · {baseName} → {mineName}";
    }

    private static string DetectSourceLabel(GraphDocument baseDoc, GraphDocument mineDoc)
    {
        var baseSource = FirstNonEmpty(baseDoc.Source, GraphConstants.SourceStaticExtrasDecoder);
        var mineSource = FirstNonEmpty(mineDoc.Source, GraphConstants.SourceStaticExtrasDecoder);
        return string.Equals(baseSource, mineSource, StringComparison.Ordinal)
            ? baseSource
            : baseSource + " / " + mineSource;
    }

    private static string DetectEngineVersion(GraphDocument baseDoc, GraphDocument mineDoc)
    {
        var baseVersion = FirstNonEmpty(baseDoc.EngineVersion);
        var mineVersion = FirstNonEmpty(mineDoc.EngineVersion);
        if (string.IsNullOrEmpty(baseVersion) && string.IsNullOrEmpty(mineVersion))
            return "?";
        if (string.IsNullOrEmpty(baseVersion))
            return mineVersion;
        if (string.IsNullOrEmpty(mineVersion) || string.Equals(baseVersion, mineVersion, StringComparison.Ordinal))
            return baseVersion;
        return baseVersion + " / " + mineVersion;
    }

    private static string UnsupportedReason(GraphExtractionResult result)
        => string.IsNullOrWhiteSpace(result.UnsupportedReason)
            ? "不是蓝图或图解析不受支持"
            : result.UnsupportedReason!;

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value!;
        }

        return "";
    }

    private static string SafeFileName(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        try
        {
            return Path.GetFileName(path.Trim());
        }
        catch (ArgumentException)
        {
            return path;
        }
    }

    /// <summary>
    /// HTML 文本/属性转义：只转义会破坏结构的 5 个 ASCII 字符，保留 UTF-8 中文原样
    /// （报告 <c>charset=utf-8</c>；也便于测试用字符串断言检查中文降级文案）。
    /// </summary>
    private static string H(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";

        var builder = new StringBuilder(text.Length + 16);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '&':
                    builder.Append("&amp;");
                    break;
                case '<':
                    builder.Append("&lt;");
                    break;
                case '>':
                    builder.Append("&gt;");
                    break;
                case '"':
                    builder.Append("&quot;");
                    break;
                case '\'':
                    builder.Append("&#39;");
                    break;
                default:
                    builder.Append(ch);
                    break;
            }
        }

        return builder.ToString();
    }
}