using System.Text;
using System.Text.Json;
using UAssetExporter.BlueprintGraph;
using UAssetExporter.BlueprintGraph.Render;
using UAssetExporter.Diff;

namespace UAssetExporter.Tests;

/// <summary>
/// Round-2 HTML 报告回归测试（IMPL-CONTRACT §6.3）：真实夹具 → 提取 → 图 diff → Render。
/// 断言：两个 tab、内嵌 JSON 可解析且与输入统计一致、无外部 http(s) 引用、
/// 非蓝图/空图降级文案、报告体积预算。
/// </summary>
public class GraphHtmlReportTests
{
    private const string DataScriptMarker = "<script id=\"graph-diff-data\" type=\"application/json\">";

    private const double MaxReportBytes = 2.5 * 1024 * 1024;

    private static readonly Lazy<PlayerPairReport> PlayerPair =
        new(CreatePlayerPairReport, LazyThreadSafetyMode.ExecutionAndPublication);

    [Fact]
    public void Render_PlayerPair_ProducesCompleteHtmlWithTwoTabs()
    {
        string html = PlayerPair.Value.Html;

        Assert.StartsWith("<!doctype html>", html, StringComparison.OrdinalIgnoreCase);
        Assert.True(html.TrimEnd().EndsWith("</html>", StringComparison.OrdinalIgnoreCase), "HTML 报告应以 </html> 结束");
        Assert.Contains("UAsset Blueprint Graph Diff", html, StringComparison.Ordinal);
        Assert.Contains("data-tab=\"level2\"", html, StringComparison.Ordinal);
        Assert.Contains("data-tab=\"level3\"", html, StringComparison.Ordinal);
        Assert.Contains("档 2", html, StringComparison.Ordinal);
        Assert.Contains("档 3", html, StringComparison.Ordinal);
        Assert.Contains(DataScriptMarker, html, StringComparison.Ordinal);
        Assert.Contains(GraphConstants.SourceStaticExtrasDecoder, html, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_PlayerPair_EmbeddedJsonMatchesInputs()
    {
        PlayerPairReport report = PlayerPair.Value;
        string json = ExtractEmbeddedJson(report.Html);

        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        Assert.Equal(GraphConstants.SchemaVersion, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("UAssetExporter.GraphHtmlReport", root.GetProperty("generator").GetString());

        JsonElement baseSide = root.GetProperty("base");
        JsonElement mineSide = root.GetProperty("mine");
        Assert.True(baseSide.GetProperty("isSupported").GetBoolean());
        Assert.True(mineSide.GetProperty("isSupported").GetBoolean());
        Assert.Equal(report.BaseGraph.Document.FileName, baseSide.GetProperty("fileName").GetString());
        Assert.Equal(report.MineGraph.Document.FileName, mineSide.GetProperty("fileName").GetString());

        // 文档统计必须与传入的 GraphExtractionResult 一致（4 graphs / 131 nodes / 554 pins）。
        JsonElement baseDocument = baseSide.GetProperty("document");
        Assert.Equal(report.BaseGraph.Stats.Graphs, baseDocument.GetProperty("graphs").GetArrayLength());
        Assert.Equal(report.BaseGraph.Stats.Nodes, CountNodes(baseDocument));
        Assert.Equal(report.BaseGraph.Stats.Pins, CountPins(baseDocument));
        Assert.Equal(report.MineGraph.Stats.Graphs, mineSide.GetProperty("document").GetProperty("graphs").GetArrayLength());
        Assert.Equal(report.MineGraph.Stats.Nodes, CountNodes(mineSide.GetProperty("document")));
        Assert.Equal(report.MineGraph.Stats.Pins, CountPins(mineSide.GetProperty("document")));

        // 图 diff 摘要为真实版本对的“无图差异”：hasChanges=false 且 13 个字段全 0。
        Assert.False(report.GraphDiff.HasChanges);
        JsonElement graphSummary = root.GetProperty("graphSummary");
        Assert.False(graphSummary.GetProperty("hasChanges").GetBoolean());
        foreach (string field in SummaryFieldNames)
        {
            Assert.Equal(0, graphSummary.GetProperty(field).GetInt32());
        }

        // 语义 diff 摘要必须与传入 DiffReport 一致。
        Assert.NotNull(report.Semantic);
        JsonElement semantic = root.GetProperty("semantic");
        Assert.Equal(report.Semantic.HasChanges, semantic.GetProperty("hasChanges").GetBoolean());
        JsonElement semanticSummary = semantic.GetProperty("summary");
        Assert.Equal(report.Semantic.Summary.Changed, semanticSummary.GetProperty("changed").GetInt32());
        Assert.Equal(report.Semantic.Summary.Added, semanticSummary.GetProperty("added").GetInt32());
        Assert.Equal(report.Semantic.Summary.Removed, semanticSummary.GetProperty("removed").GetInt32());
        Assert.Equal(report.Semantic.Summary.Ignored, semanticSummary.GetProperty("ignored").GetInt32());
        Assert.Equal(report.Semantic.Summary.BinaryChanged, semanticSummary.GetProperty("binaryChanged").GetInt32());
    }

    [Fact]
    public void Render_PlayerPair_EmbeddedJsonCanBeDeserializedByGraphJson()
    {
        string json = ExtractEmbeddedJson(PlayerPair.Value.Html);

        ReportPayload? payload = GraphJson.Deserialize<ReportPayload>(json);

        Assert.NotNull(payload);
        Assert.Equal(GraphConstants.SchemaVersion, payload!.SchemaVersion);
        Assert.NotNull(payload.Base);
        Assert.NotNull(payload.Mine);
        Assert.True(payload.Base!.IsSupported);
        Assert.NotNull(payload.Base.Document);
        Assert.Equal(4, payload.Base.Document!.Graphs.Count);
        Assert.Equal(131, payload.Base.Document.Graphs.Sum(graph => graph.Nodes.Count));
        Assert.Equal(554, payload.Base.Document.Graphs.Sum(graph => graph.Nodes.Sum(node => node.Pins.Count)));
        Assert.NotNull(payload.GraphSummary);
        Assert.False(payload.GraphSummary!.HasChanges);
        Assert.NotNull(payload.Semantic);
        Assert.Contains("\"nodeGuid\"", JsonSerializer.Serialize(payload.Base.Document,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }), StringComparison.Ordinal);
    }

    [Fact]
    public void Render_PlayerPair_HasNoExternalReferences()
    {
        string html = PlayerPair.Value.Html;

        Assert.DoesNotContain("http://", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script src=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<link href=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fetch(", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("XMLHttpRequest", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Render_PlayerPair_StaysUnderSizeBudget()
    {
        string html = PlayerPair.Value.Html;

        int bytes = Encoding.UTF8.GetByteCount(html);
        Assert.True(bytes < MaxReportBytes, $"典型蓝图报告应 < 2.5MB，实际 {bytes} 字节");
        Assert.True(bytes > 200_000, $"真实 131 节点蓝图的报告应包含完整图数据，实际仅 {bytes} 字节");
    }

    [Fact]
    public void Render_NonBlueprint_DegradesWithNotice()
    {
        var unsupported = new GraphExtractionResult
        {
            IsSupported = false,
            UnsupportedReason = "资产不是蓝图（未找到 EdGraph/K2Node 图数据，如 DataTable/SkeletalMesh/StaticMesh/Texture）",
            Document = new GraphDocument(),
        };

        string html = GraphHtmlReport.Render(new GraphHtmlReportInput
        {
            BaseAssetPath = TestPaths.RequireFixture(FixtureCatalog.ItemsOld),
            MineAssetPath = TestPaths.RequireFixture(FixtureCatalog.ItemsNew),
            BaseGraph = unsupported,
            MineGraph = unsupported,
        });

        Assert.Contains("图解析降级", html, StringComparison.Ordinal);
        Assert.Contains("不是蓝图", html, StringComparison.Ordinal);
        Assert.Contains("图解析不可用", html, StringComparison.Ordinal);
        Assert.DoesNotContain("http://", html, StringComparison.OrdinalIgnoreCase);

        string json = ExtractEmbeddedJson(html);
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.False(root.GetProperty("base").GetProperty("isSupported").GetBoolean());
        Assert.False(root.GetProperty("mine").GetProperty("isSupported").GetBoolean());
        Assert.Contains("不是蓝图", root.GetProperty("base").GetProperty("unsupportedReason").GetString()!, StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("graphSummary").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("semantic").ValueKind);
        Assert.Equal(0, root.GetProperty("base").GetProperty("document").GetProperty("graphs").GetArrayLength());
    }

    [Fact]
    public void Render_EmptyGraph_ShowsEmptyStateNotice()
    {
        GraphExtractionResult oldGraph = GraphTestData.Extract(FixtureCatalog.CameraOld);
        GraphExtractionResult newGraph = GraphTestData.Extract(FixtureCatalog.CameraNew);
        GraphDiffResult graphDiff = GraphDiffEngine.Compare(oldGraph.Document, newGraph.Document);
        Assert.False(graphDiff.HasChanges);

        string html = GraphHtmlReport.Render(new GraphHtmlReportInput
        {
            BaseAssetPath = TestPaths.RequireFixture(FixtureCatalog.CameraOld),
            MineAssetPath = TestPaths.RequireFixture(FixtureCatalog.CameraNew),
            BaseGraph = oldGraph,
            MineGraph = newGraph,
            GraphDiff = graphDiff,
        });

        Assert.Contains("<b>空图</b>", html, StringComparison.Ordinal);

        string json = ExtractEmbeddedJson(html);
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        JsonElement baseDocument = root.GetProperty("base").GetProperty("document");
        Assert.Equal(1, baseDocument.GetProperty("graphs").GetArrayLength());
        Assert.Equal(0, CountNodes(baseDocument));
        Assert.Equal(0, CountPins(baseDocument));
        Assert.True(root.GetProperty("base").GetProperty("isSupported").GetBoolean());
        Assert.False(root.GetProperty("graphSummary").GetProperty("hasChanges").GetBoolean());

        // CameraGlitch 两侧各有 1 条 FReleaseObjectVersion fail-open warning（不允许断言 0 条）。
        JsonElement warnings = root.GetProperty("warnings");
        Assert.True(warnings.GetArrayLength() >= 1, "空图报告应保留解析 warnings 面板数据");
        Assert.Contains(
            warnings.EnumerateArray(),
            warning => warning.GetProperty("message").GetString()!.Contains("FReleaseObjectVersion", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------
    // 辅助
    // ------------------------------------------------------------------

    private static readonly string[] SummaryFieldNames =
    [
        "graphsAdded", "graphsRemoved", "nodesAdded", "nodesRemoved", "nodesPositionChanged",
        "nodesPropertyChanged", "nodesPinChanged", "nodesLinkChanged", "pinsAdded", "pinsRemoved",
        "pinsChanged", "linksAdded", "linksRemoved",
    ];

    private static PlayerPairReport CreatePlayerPairReport()
    {
        string basePath = TestPaths.RequireFixture(FixtureCatalog.Player1);
        string minePath = TestPaths.RequireFixture(FixtureCatalog.Player2);

        GraphExtractionResult baseGraph = BlueprintGraphExtractor.Extract(basePath, GraphTestData.Engine);
        GraphExtractionResult mineGraph = BlueprintGraphExtractor.Extract(minePath, GraphTestData.Engine);
        GraphDiffResult graphDiff = GraphDiffEngine.Compare(baseGraph.Document, mineGraph.Document);
        DiffReport semantic = DiffEngine.Compare(
            ExportHarness.ExportAsset(basePath),
            ExportHarness.ExportAsset(minePath),
            new DiffOptions());

        string html = GraphHtmlReport.Render(new GraphHtmlReportInput
        {
            BaseAssetPath = basePath,
            MineAssetPath = minePath,
            BaseGraph = baseGraph,
            MineGraph = mineGraph,
            GraphDiff = graphDiff,
            SemanticDiff = semantic,
        });

        return new PlayerPairReport(html, baseGraph, mineGraph, graphDiff, semantic);
    }

    private static string ExtractEmbeddedJson(string html)
    {
        int start = html.IndexOf(DataScriptMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, "报告缺少内嵌数据 script 标记: " + DataScriptMarker);
        start += DataScriptMarker.Length;
        int end = html.IndexOf("</script>", start, StringComparison.Ordinal);
        Assert.True(end > start, "内嵌数据 script 未正确闭合");
        return html[start..end];
    }

    private static int CountNodes(JsonElement documentElement)
    {
        int count = 0;
        foreach (JsonElement graph in documentElement.GetProperty("graphs").EnumerateArray())
        {
            count += graph.GetProperty("nodes").GetArrayLength();
        }

        return count;
    }

    private static int CountPins(JsonElement documentElement)
    {
        int count = 0;
        foreach (JsonElement graph in documentElement.GetProperty("graphs").EnumerateArray())
        {
            foreach (JsonElement node in graph.GetProperty("nodes").EnumerateArray())
            {
                count += node.GetProperty("pins").GetArrayLength();
            }
        }

        return count;
    }

    private sealed record PlayerPairReport(
        string Html,
        GraphExtractionResult BaseGraph,
        GraphExtractionResult MineGraph,
        GraphDiffResult GraphDiff,
        DiffReport Semantic);

    /// <summary>内嵌 JSON 的强类型视图（camelCase 由 GraphJson.Options 处理）。</summary>
    private sealed class ReportPayload
    {
        public int SchemaVersion { get; set; }
        public string? Generator { get; set; }
        public ReportSide? Base { get; set; }
        public ReportSide? Mine { get; set; }
        public ReportGraphSummary? GraphSummary { get; set; }
        public ReportSemantic? Semantic { get; set; }
        public List<ReportWarning>? Warnings { get; set; }
    }

    private sealed class ReportSide
    {
        public string AssetPath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public bool IsSupported { get; set; }
        public string? UnsupportedReason { get; set; }
        public GraphDocument? Document { get; set; }
    }

    private sealed class ReportGraphSummary
    {
        public bool HasChanges { get; set; }
        public int GraphsAdded { get; set; }
        public int GraphsRemoved { get; set; }
        public int NodesAdded { get; set; }
        public int NodesRemoved { get; set; }
        public int NodesPositionChanged { get; set; }
        public int NodesPropertyChanged { get; set; }
        public int NodesPinChanged { get; set; }
        public int NodesLinkChanged { get; set; }
        public int PinsAdded { get; set; }
        public int PinsRemoved { get; set; }
        public int PinsChanged { get; set; }
        public int LinksAdded { get; set; }
        public int LinksRemoved { get; set; }
    }

    private sealed class ReportSemantic
    {
        public bool HasChanges { get; set; }
        public ReportSemanticSummary? Summary { get; set; }
    }

    private sealed class ReportSemanticSummary
    {
        public int Changed { get; set; }
        public int Added { get; set; }
        public int Removed { get; set; }
        public int Ignored { get; set; }
        public int BinaryChanged { get; set; }
    }

    private sealed class ReportWarning
    {
        public string? Side { get; set; }
        public string? Stage { get; set; }
        public string? Message { get; set; }
    }
}