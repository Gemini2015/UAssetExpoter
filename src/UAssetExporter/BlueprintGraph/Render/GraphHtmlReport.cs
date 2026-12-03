using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using UAssetExporter.Diff;

namespace UAssetExporter.BlueprintGraph.Render;

/// <summary>
/// HTML 报告渲染输入（冻结契约见 artifacts/blueprint-diff-poc/round2/IMPL-CONTRACT.md §3）。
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

    /// <summary>YAML 对象层语义 diff（旧有 DiffEngine 结果），用于报告头部摘要与变更列表明细。</summary>
    public DiffReport? SemanticDiff { get; init; }

    /// <summary>额外 warnings（如 CLI/提取阶段降级信息）。</summary>
    public IReadOnlyList<GraphWarning> ExtraWarnings { get; init; } = Array.Empty<GraphWarning>();
}

/// <summary>
/// 生成「单文件自包含」蓝图 graph diff HTML 报告。
/// <para>
/// 报告由内嵌资源（Resources/GraphViewer：report-template.html / styles.css / diff.js / app.js）与
/// 内嵌 JSON 数据（&lt;script id="graph-diff-data" type="application/json"&gt;）拼装而成：
/// 零外网依赖、file:// 双击可开；数据中的 "&lt;/" 统一转义为 "&lt;\/" 以避免提前闭合 script。
/// </para>
/// <para>
/// 可用性约定：任意一侧 GraphExtractionResult 非蓝图 / 空图 / 仅节点数据时，档 3 呈现降级提示，
/// 档 2 与语义 diff 摘要尽量保留；本方法自身不抛异常（除非内嵌资源缺失等部署级错误）。
/// </para>
/// </summary>
public static class GraphHtmlReport
{
    /// <summary>内嵌数据 script 的 id（契约 §3）。</summary>
    public const string DataScriptId = "graph-diff-data";

    private const int SemanticChangesLimit = 20;
    private const int SemanticSectionsLimit = 8;
    private const int DisplayValueLength = 180;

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

        var reportMeta = BuildReportMeta(
            input, baseGraph, mineGraph, baseDoc, mineDoc, baseStats, mineStats, generatedAt);
        var reportPanels = BuildReportPanels(
            input, baseGraph, mineGraph, baseDoc, mineDoc, baseStats, mineStats, warnings);
        var level2Notice = BuildLevelNotice(false, baseGraph, mineGraph, baseStats, mineStats);
        var level3Notice = BuildLevelNotice(true, baseGraph, mineGraph, baseStats, mineStats);
        var title = BuildDocumentTitle(input, baseDoc, mineDoc);
        var sourceBadge = H(DetectSourceLabel(baseDoc, mineDoc));

        var html = assets.Template
            .Replace("{{DOC_TITLE}}", H(title), StringComparison.Ordinal)
            .Replace("{{SOURCE_BADGE}}", sourceBadge, StringComparison.Ordinal)
            .Replace("{{REPORT_META}}", reportMeta, StringComparison.Ordinal)
            .Replace("{{REPORT_PANELS}}", reportPanels, StringComparison.Ordinal)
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
    // 内嵌 JSON 数据（契约 §3）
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
            ["document"] = document,
        };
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
        };
    }

    private static Dictionary<string, object?>? BuildSemanticPayload(DiffReport? semantic)
    {
        if (semantic is null)
            return null;

        var summary = semantic.Summary;
        var changes = new List<Dictionary<string, object?>>();
        foreach (var entry in semantic.Changes)
        {
            if (entry.IsBinary)
                continue;
            if (changes.Count >= SemanticChangesLimit)
                break;
            changes.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["path"] = entry.Path,
                ["kind"] = KindName(entry.Kind),
                ["baseValue"] = DisplayValue(entry.BaseValue, DisplayValueLength),
                ["mineValue"] = DisplayValue(entry.MineValue, DisplayValueLength),
            });
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["hasChanges"] = semantic.HasChanges,
            ["summary"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["changed"] = summary.Changed,
                ["added"] = summary.Added,
                ["removed"] = summary.Removed,
                ["ignored"] = summary.Ignored,
                ["binaryChanged"] = summary.BinaryChanged,
                ["sections"] = summary.Sections,
            },
            ["changes"] = changes,
            ["maxValueLength"] = semantic.MaxValueLength,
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
    // Header / 摘要面板 HTML
    // ------------------------------------------------------------------

    private static string BuildReportMeta(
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

        sb.AppendLine("<div class=\"asset-pair\">");
        AppendAssetCard(sb, "基准 BASE", input.BaseAssetPath, baseGraph, baseDoc, baseStats);
        sb.AppendLine("  <div class=\"asset-arrow\">→</div>");
        AppendAssetCard(sb, "对比 MINE", input.MineAssetPath, mineGraph, mineDoc, mineStats);
        sb.AppendLine("</div>");

        // 数据来源 / 引擎版本 / 生成时间
        sb.AppendLine("<div class=\"report-facts\">");
        sb.Append("  <span class=\"fact\"><span class=\"muted\">数据来源</span> <b>");
        sb.Append(H(DetectSourceLabel(baseDoc, mineDoc)));
        sb.AppendLine("</b></span>");
        sb.Append("  <span class=\"fact\"><span class=\"muted\">引擎版本</span> <b>");
        sb.Append(H(DetectEngineVersion(baseDoc, mineDoc)));
        sb.AppendLine("</b></span>");
        sb.Append("  <span class=\"fact\"><span class=\"muted\">生成时间</span> <b>");
        sb.Append(H(generatedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)));
        sb.AppendLine("</b></span>");
        sb.AppendLine("  <span class=\"fact\"><span class=\"muted\">报告形态</span> <b>单文件 · 离线 · 无外部依赖</b></span>");
        sb.AppendLine("  <span class=\"fact\"><span class=\"muted\">数据口径</span> <b>graph-diff JSON v1</b></span>");
        sb.AppendLine("</div>");

        // 语义 diff 摘要 + 图 diff 摘要
        sb.AppendLine("<div class=\"report-summary\">");
        sb.AppendLine("  <span class=\"sum-label\">语义 diff</span>");
        if (input.SemanticDiff is { } semantic)
        {
            var s = semantic.Summary;
            AppendSumChip(sb, "changed", "变更", s.Changed);
            AppendSumChip(sb, "added", "新增", s.Added);
            AppendSumChip(sb, "removed", "删除", s.Removed);
            AppendSumChip(sb, "", "忽略", s.Ignored);
            AppendSumChip(sb, "binary", "二进制", s.BinaryChanged);
        }
        else
        {
            sb.AppendLine("  <span class=\"sum-chip zero\">未提供（仅图 diff）</span>");
        }

        sb.AppendLine("  <span class=\"sum-sep\"></span>");
        sb.AppendLine("  <span class=\"sum-label\">图 diff</span>");
        var graphSummary = input.GraphDiff?.Summary;
        if (graphSummary is not null)
        {
            var total = GraphSummaryTotal(graphSummary);
            sb.Append("  <span class=\"sum-chip graph\">图 <b>+");
            sb.Append(graphSummary.GraphsAdded);
            sb.Append(" / −");
            sb.Append(graphSummary.GraphsRemoved);
            sb.AppendLine("</b></span>");
            if (total == 0)
            {
                sb.AppendLine("  <span class=\"sum-chip ok\">无图差异</span>");
            }
            else
            {
                AppendSumChip(sb, "added", "节点 +", graphSummary.NodesAdded);
                AppendSumChip(sb, "removed", "节点 −", graphSummary.NodesRemoved);
                AppendSumChip(sb, "moved", "移动", graphSummary.NodesPositionChanged);
                AppendSumChip(sb, "prop", "属性", graphSummary.NodesPropertyChanged);
                AppendSumChip(sb, "pin", "pin", graphSummary.PinsAdded + graphSummary.PinsRemoved + graphSummary.PinsChanged);
                AppendSumChip(sb, "link", "连线", graphSummary.LinksAdded + graphSummary.LinksRemoved);
            }
        }
        else
        {
            sb.AppendLine("  <span class=\"sum-chip zero\">未提供图 diff 摘要（下方统计条由内置 diff 引擎计算）</span>");
        }

        sb.AppendLine("</div>");

        return sb.ToString();
    }

    private static void AppendAssetCard(
        StringBuilder sb,
        string role,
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
        var sourceLabel = string.IsNullOrWhiteSpace(document.Source)
            ? GraphConstants.SourceStaticExtrasDecoder
            : document.Source;

        sb.AppendLine("  <div class=\"asset-card\">");
        sb.AppendLine("    <div class=\"asset-card-head\">");
        sb.Append("      <span class=\"asset-role\">").Append(H(role)).AppendLine("</span>");
        sb.Append("      <span class=\"kind-badge kind-real\">").Append(H(sourceLabel)).AppendLine("</span>");
        if (result.IsSupported)
        {
            sb.AppendLine("      <span class=\"kind-badge kind-ok\">图解析可用</span>");
        }
        else
        {
            sb.AppendLine("      <span class=\"kind-badge kind-warn\">图解析不可用</span>");
        }

        sb.AppendLine("    </div>");
        sb.Append("    <div class=\"asset-file\" title=\"").Append(H(assetPath)).Append("\">")
            .Append(H(string.IsNullOrEmpty(fileName) ? "(未提供文件名)" : fileName)).AppendLine("</div>");
        sb.Append("    <div class=\"asset-path\" title=\"").Append(H(logicalPath)).Append("\">")
            .Append(H(logicalPath)).AppendLine("</div>");
        sb.Append("    <div class=\"asset-side-stats\">图 ").Append(stats.Graphs)
            .Append(" · 节点 ").Append(stats.Nodes)
            .Append(" · pin ").Append(stats.Pins)
            .Append(" · 有向连线 ").Append(stats.DirectedLinks)
            .Append(" · 无向连线 ").Append(stats.UndirectedLinks)
            .Append(" · 引擎 ").Append(H(string.IsNullOrEmpty(document.EngineVersion) ? "?" : document.EngineVersion))
            .AppendLine("</div>");
        sb.AppendLine("  </div>");
    }

    private static void AppendSumChip(StringBuilder sb, string cssClass, string label, int value)
    {
        sb.Append("  <span class=\"sum-chip");
        if (!string.IsNullOrEmpty(cssClass))
            sb.Append(' ').Append(cssClass);
        if (value == 0)
            sb.Append(" zero");
        sb.Append("\">").Append(H(label)).Append(" <b>").Append(value).AppendLine("</b></span>");
    }

    private static string BuildReportPanels(
        GraphHtmlReportInput input,
        GraphExtractionResult baseGraph,
        GraphExtractionResult mineGraph,
        GraphDocument baseDoc,
        GraphDocument mineDoc,
        GraphDocumentStats baseStats,
        GraphDocumentStats mineStats,
        IReadOnlyList<ReportWarning> warnings)
    {
        var sb = new StringBuilder(8192);
        AppendSemanticPanel(sb, input.SemanticDiff);
        sb.AppendLine();
        AppendWarningsPanel(sb, warnings);
        sb.AppendLine();
        AppendLimitsPanel(sb, baseDoc, mineDoc);
        return sb.ToString();
    }

    private static void AppendSemanticPanel(StringBuilder sb, DiffReport? semantic)
    {
        sb.AppendLine("<details class=\"report-details\" id=\"semanticPanel\">");
        if (semantic is null)
        {
            sb.AppendLine("  <summary><span class=\"details-title\">语义 diff 摘要</span> <span class=\"details-meta\">未提供</span></summary>");
            sb.AppendLine("  <div class=\"details-body\"><div class=\"details-empty\">本次报告未提供 YAML 对象层语义 diff 数据（仅图 diff 模式）。</div></div>");
            sb.AppendLine("</details>");
            return;
        }

        var summary = semantic.Summary;
        sb.Append("  <summary><span class=\"details-title\">语义 diff 摘要</span> <span class=\"details-meta\">变更 ")
            .Append(summary.Changed)
            .Append(" · 新增 ").Append(summary.Added)
            .Append(" · 删除 ").Append(summary.Removed)
            .Append(" · 忽略 ").Append(summary.Ignored)
            .Append(" · 二进制 ").Append(summary.BinaryChanged)
            .AppendLine("</span></summary>");
        sb.AppendLine("  <div class=\"details-body\">");

        var sections = summary.Sections
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Take(SemanticSectionsLimit)
            .ToList();
        if (sections.Count > 0)
        {
            sb.AppendLine("    <table class=\"section-table\"><thead><tr><th>顶层路径段</th><th>差异数</th></tr></thead><tbody>");
            foreach (var pair in sections)
            {
                sb.Append("      <tr><td class=\"key\">").Append(H(pair.Key))
                    .Append("</td><td class=\"num\">").Append(pair.Value).AppendLine("</td></tr>");
            }

            sb.AppendLine("    </tbody></table>");
        }

        var changes = semantic.Changes.Where(entry => !entry.IsBinary).Take(SemanticChangesLimit).ToList();
        if (changes.Count == 0)
        {
            sb.AppendLine("    <div class=\"details-empty\">没有非 binary 的变更路径（可能只有二进制载荷兜底字段变化）。</div>");
        }
        else
        {
            sb.Append("    <table class=\"change-table\"><thead><tr><th>路径</th><th>种类</th><th>基准值</th><th>对比值</th></tr></thead><tbody>");
            sb.AppendLine();
            foreach (var entry in changes)
            {
                var kind = KindName(entry.Kind);
                sb.Append("      <tr><td class=\"path\" title=\"").Append(H(entry.Path)).Append("\">")
                    .Append(H(entry.Path)).Append("</td><td class=\"kind-").Append(H(kind)).Append("\">")
                    .Append(H(KindLabel(entry.Kind))).Append("</td><td class=\"val\">")
                    .Append(H(DisplayValue(entry.BaseValue, DisplayValueLength))).Append("</td><td class=\"val val-changed\">")
                    .Append(H(DisplayValue(entry.MineValue, DisplayValueLength))).AppendLine("</td></tr>");
            }

            sb.AppendLine("    </tbody></table>");
            sb.Append("    <div class=\"details-empty\">仅展示前 ").Append(SemanticChangesLimit)
                .AppendLine(" 条非 binary 变更路径；完整清单请使用 console / text / json 报告格式。</div>");
        }

        sb.AppendLine("  </div>");
        sb.AppendLine("</details>");
    }

    private static void AppendWarningsPanel(StringBuilder sb, IReadOnlyList<ReportWarning> warnings)
    {
        sb.AppendLine("<details class=\"report-details\" id=\"warningsPanel\">");
        sb.Append("  <summary><span class=\"details-title\">解析 warnings</span> <span class=\"details-meta\">")
            .Append(warnings.Count).AppendLine(" 条</span></summary>");
        sb.AppendLine("  <div class=\"details-body\">");
        if (warnings.Count == 0)
        {
            sb.AppendLine("    <div class=\"details-empty\">无解析警告：两侧图文档均按预期解析。</div>");
        }
        else
        {
            sb.AppendLine("    <ul class=\"warn-list\">");
            foreach (var warning in warnings)
            {
                sb.Append("      <li><span class=\"warn-side\">[").Append(H(warning.Side)).Append("]</span><span class=\"warn-stage\">")
                    .Append(H(string.IsNullOrEmpty(warning.Stage) ? "(unknown)" : warning.Stage))
                    .Append("</span><span class=\"warn-msg\">").Append(H(warning.Message)).AppendLine("</span></li>");
            }

            sb.AppendLine("    </ul>");
        }

        sb.AppendLine("  </div>");
        sb.AppendLine("</details>");
    }

    private static void AppendLimitsPanel(StringBuilder sb, GraphDocument baseDoc, GraphDocument mineDoc)
    {
        var source = DetectSourceLabel(baseDoc, mineDoc);
        var engine = DetectEngineVersion(baseDoc, mineDoc);
        sb.AppendLine("<details class=\"report-details\" id=\"limitsPanel\">");
        sb.AppendLine("  <summary><span class=\"details-title\">数据来源与已知局限</span></summary>");
        sb.AppendLine("  <div class=\"details-body\"><ul class=\"limits-list\">");
        sb.Append("    <li><b>数据来源</b>：").Append(H(source))
            .AppendLine(" —— 离线静态解析 .uasset 中的图结构（节点 / pin / 连线 / tagged properties），不依赖引擎进程。</li>");
        sb.AppendLine("    <li><b>仅支持编辑器保存的 loose .uasset</b>：cooked 包不保留节点 / pin 图数据，报告会降级为无图提示（档 3 显示降级原因）。</li>");
        sb.AppendLine("    <li><b>非蓝图资产</b>（DataTable / 贴图 / 骨骼网格等）：没有 UEdGraph，档 2 / 档 3 显示“无图数据”，语义 diff 摘要仍正常展示。</li>");
        sb.AppendLine("    <li><b>节点标题</b>为启发式展示（display-only），不参与 diff 判定；节点位置与属性来自序列化 tagged properties。</li>");
        sb.AppendLine("    <li><b>pin 位置</b>按节点内行序排布（序列化数据不含 pin 像素坐标）；连线按逻辑 endpoint 去重后统计 added / removed。</li>");
        sb.AppendLine("    <li><b>两条 diff 管线</b>：语义 diff 比较 YAML 对象层；图 diff 比较节点 / pin / 连线层。两者计数口径不同、互不替代。</li>");
        sb.Append("    <li><b>版本假设</b>：解析器按引擎版本参数选择布局（本次：").Append(H(engine))
            .AppendLine("），未知版本缺失 CustomVersion 时 fail-open + warning，关键布局不可识别时 fail-closed。</li>");
        sb.AppendLine("  </ul></div>");
        sb.AppendLine("</details>");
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
                ? "档 3 node graph 无法渲染"
                : "档 2 节点列表可能不完整";
            return Notice("warn",
                "<b>图解析降级</b>：" + H(string.Join("；", parts)) + "。" + action + "；语义 diff 摘要仍正常展示。");
        }

        var hasGraphs = baseStats.Graphs > 0 || mineStats.Graphs > 0;
        if (!hasGraphs)
        {
            return Notice("warn",
                "<b>无图数据</b>：两侧图文档均没有可解析的函数图（可能不是蓝图，或为 cooked 包）。" +
                (level3 ? "档 3 无法渲染 node graph。" : "档 2 没有可显示的节点列表。") +
                "语义 diff 摘要仍正常展示。");
        }

        if (baseStats.Nodes + mineStats.Nodes == 0)
        {
            return Notice("info", level3
                ? "<b>空图</b>：两侧函数图均无节点，档 3 渲染空状态（无 pin / 连线可对比）。"
                : "<b>空图</b>：两侧函数图均无节点，档 2 没有节点可显示。");
        }

        if (baseStats.Pins + mineStats.Pins == 0)
        {
            return Notice("info", level3
                ? "<b>数据不足</b>：图文档不含 pin / 连线数据（可能为仅节点模式提取），档 3 只渲染节点位置，pin 与连线差异不可见。"
                : "<b>数据不足</b>：图文档不含 pin / 连线数据（可能为仅节点模式提取），档 2 节点列表仍可用。");
        }

        return string.Empty;
    }

    private static string Notice(string kind, string htmlBody)
        => "      <div class=\"degrade-note " + kind + "\">" + htmlBody + "</div>\n";

    // ------------------------------------------------------------------
    // 文本 / 值格式化工具
    // ------------------------------------------------------------------

    private static int GraphSummaryTotal(GraphDiffSummary summary)
        => summary.GraphsAdded + summary.GraphsRemoved + summary.NodesAdded + summary.NodesRemoved +
           summary.NodesPositionChanged + summary.NodesPropertyChanged + summary.NodesPinChanged +
           summary.NodesLinkChanged + summary.PinsAdded + summary.PinsRemoved + summary.PinsChanged +
           summary.LinksAdded + summary.LinksRemoved;

    private static string KindName(ChangeKind kind) => kind switch
    {
        ChangeKind.Added => "added",
        ChangeKind.Removed => "removed",
        _ => "changed",
    };

    private static string KindLabel(ChangeKind kind) => kind switch
    {
        ChangeKind.Added => "新增",
        ChangeKind.Removed => "删除",
        _ => "变更",
    };

    private static string DisplayValue(object? value, int maxLength)
    {
        string text;
        switch (value)
        {
            case null:
                return "(null)";
            case string s:
                text = s;
                break;
            case bool b:
                text = b ? "true" : "false";
                break;
            case IFormattable formattable:
                try
                {
                    text = formattable.ToString(null, CultureInfo.InvariantCulture) ?? "";
                }
                catch (FormatException)
                {
                    text = formattable.ToString() ?? "";
                }

                break;
            default:
                try
                {
                    text = JsonSerializer.Serialize(value, GraphJson.Options);
                }
                catch (NotSupportedException)
                {
                    text = value.ToString() ?? value.GetType().Name;
                }

                break;
        }

        return Truncate(EscapeLineBreaks(text), maxLength);
    }

    private static string EscapeLineBreaks(string text)
    {
        if (text.IndexOf('\r') < 0 && text.IndexOf('\n') < 0 && text.IndexOf('\t') < 0)
            return text;
        return text.Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);
    }

    private static string Truncate(string text, int maxLength)
    {
        if (maxLength <= 0 || text.Length <= maxLength)
            return text;
        if (maxLength <= 3)
            return text[..maxLength];
        return text[..(maxLength - 3)] + "...";
    }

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
    /// （报告 <c>charset=utf-8</c>；也便于 T4 用字符串断言检查中文降级文案）。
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