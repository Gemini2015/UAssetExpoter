using System.Text;
using System.Text.Json;
using UAssetExporter.BlueprintGraph;
using UAssetExporter.BlueprintGraph.Render;
using UAssetExporter.Diff;
using Xunit.Abstractions;

namespace UAssetExporter.Tests;

/// <summary>
/// Round-3 HTML 报告（v3）回归测试（IMPL-CONTRACT §2 / §4）：真实夹具 → 提取 → 图 diff → Render。
/// 断言：四个 tab、内嵌完整语义 diff（semantic.changes/counts 与 DiffReport 一致）、无外部 http(s) 引用、
/// 非蓝图/空图降级文案、交互 DOM 标记、资源与报告体积预算。
/// </summary>
public class GraphHtmlReportTests
{
    /// <summary>典型报告宽容上限（T12 目标 ≤550KB；xUnit 侧按 600KB 软断言，实际值写入测试输出/T13 报告）。</summary>
    private const double MaxReportBytes = 600 * 1024;

    /// <summary>契约 §2.4 硬指标：Resources/GraphViewer 下 JS+CSS+模板总字节 ≤170KB（用户确认：结构化双栏 + S1 快照前端使原 130KB 上限上调到 170KB）。</summary>
    private const long MaxResourceBundleBytes = 170_000;

    private readonly ITestOutputHelper _output;

    public GraphHtmlReportTests(ITestOutputHelper output) => _output = output;

    private static readonly Lazy<PlayerPairReport> PlayerPair =
        new(CreatePlayerPairReport, LazyThreadSafetyMode.ExecutionAndPublication);

    [Fact]
    public void Render_PlayerPair_ProducesCompleteHtmlWithFourTabs()
    {
        string html = PlayerPair.Value.Html;

        Assert.StartsWith("<!doctype html>", html, StringComparison.OrdinalIgnoreCase);
        Assert.True(html.TrimEnd().EndsWith("</html>", StringComparison.OrdinalIgnoreCase), "HTML 报告应以 </html> 结束");
        Assert.Contains("UAsset Blueprint Graph Diff", html, StringComparison.Ordinal);
        ReportTestUtil.AssertFourTabMarkers(html);
        Assert.Contains(GraphConstants.SourceStaticExtrasDecoder, html, StringComparison.Ordinal);

        // 说明/局限折叠面板入口与 noscript 提示保留（契约 §2.1 / §2.5）。
        Assert.Contains("id=\"infoBtn\"", html, StringComparison.Ordinal);
        Assert.Contains("<noscript>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Render_PlayerPair_EmbeddedJsonMatchesInputs()
    {
        PlayerPairReport report = PlayerPair.Value;
        string json = ReportTestUtil.ExtractEmbeddedJson(report.Html);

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

        // R1 噪声口径 payload：无差异版本对的三类噪声与 total 均为 0；meaningfulTotal 与 legacy 口径一致。
        JsonElement noise = graphSummary.GetProperty("noise");
        Assert.Equal(0, noise.GetProperty("positionOnly").GetInt32());
        Assert.Equal(0, noise.GetProperty("nameOnly").GetInt32());
        Assert.Equal(0, noise.GetProperty("pinMetadataOnly").GetInt32());
        Assert.Equal(0, noise.GetProperty("total").GetInt32());
        Assert.Equal(0, graphSummary.GetProperty("meaningfulTotal").GetInt32());

        // 语义 diff 摘要仍按 DiffEngine 原始口径（含 binary；不要与 counts 混用）断言。
        Assert.NotNull(report.Semantic);
        JsonElement semantic = root.GetProperty("semantic");
        Assert.Equal(report.Semantic.HasChanges, semantic.GetProperty("hasChanges").GetBoolean());
        JsonElement semanticSummary = semantic.GetProperty("summary");
        Assert.Equal(report.Semantic.Summary.Changed, semanticSummary.GetProperty("changed").GetInt32());
        Assert.Equal(report.Semantic.Summary.Added, semanticSummary.GetProperty("added").GetInt32());
        Assert.Equal(report.Semantic.Summary.Removed, semanticSummary.GetProperty("removed").GetInt32());
        Assert.Equal(report.Semantic.Summary.Ignored, semanticSummary.GetProperty("ignored").GetInt32());
        Assert.Equal(report.Semantic.Summary.BinaryChanged, semanticSummary.GetProperty("binaryChanged").GetInt32());
        Assert.Equal(report.Semantic.MaxValueLength, semantic.GetProperty("maxValueLength").GetInt32());
    }

    [Fact]
    public void Render_PlayerPair_EmbeddedSemanticChangesCoverAllEntries()
    {
        PlayerPairReport report = PlayerPair.Value;
        DiffReport semanticReport = report.Semantic;

        using JsonDocument document = ReportTestUtil.ParseEmbeddedJson(report.Html);
        JsonElement semantic = document.RootElement.GetProperty("semantic");
        JsonElement changes = semantic.GetProperty("changes");
        JsonElement counts = semantic.GetProperty("counts");

        // 完整语义 diff：全部 Changes + Ignored，不截断（契约 §2.2 硬要求）。
        Assert.Equal(semanticReport.Changes.Count + semanticReport.Ignored.Count, changes.GetArrayLength());
        Assert.True(changes.GetArrayLength() > 0, "Player 版本对应包含语义差异条目");

        // Player 版本对已知口径：2 Changed（其中 1 条二进制 RawSerialHash）+ 1 Removed；
        // counts 为语义页分组口径（binary 不计入 changed），summary 为 DiffEngine 原始口径。
        Assert.Equal(0, counts.GetProperty("added").GetInt32());
        Assert.Equal(1, counts.GetProperty("removed").GetInt32());
        Assert.Equal(1, counts.GetProperty("changed").GetInt32());
        Assert.Equal(1, counts.GetProperty("binary").GetInt32());
        Assert.Equal(0, counts.GetProperty("ignored").GetInt32());
        Assert.Equal(2, semantic.GetProperty("summary").GetProperty("changed").GetInt32());
        Assert.Equal(1, semantic.GetProperty("summary").GetProperty("binaryChanged").GetInt32());

        JsonElement binaryEntry = Assert.Single(
            changes.EnumerateArray().Where(change => change.GetProperty("binary").GetBoolean()).ToList());
        Assert.Equal("Changed", binaryEntry.GetProperty("kind").GetString());
        Assert.Contains("RawSerialHash", binaryEntry.GetProperty("path").GetString(), StringComparison.Ordinal);
        Assert.False(binaryEntry.GetProperty("valueTruncated").GetBoolean(), "真实夹具展示值未超过 400 字符上限");

        // 逐条 path/kind/binary/null 语义与 DiffReport 完全一致 + counts 分类自洽。
        ReportTestUtil.AssertSemanticPayloadMatchesDiffReport(semantic, semanticReport);
    }

    [Fact]
    public void Render_PlayerPair_EmbeddedJsonCanBeDeserializedByGraphJson()
    {
        string json = ReportTestUtil.ExtractEmbeddedJson(PlayerPair.Value.Html);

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
        Assert.NotNull(payload.GraphSummary.Noise);
        Assert.Equal(0, payload.GraphSummary.Noise!.PositionOnly);
        Assert.Equal(0, payload.GraphSummary.Noise.NameOnly);
        Assert.Equal(0, payload.GraphSummary.Noise.PinMetadataOnly);
        Assert.Equal(0, payload.GraphSummary.Noise.Total);
        Assert.Equal(0, payload.GraphSummary.MeaningfulTotal);
        Assert.NotNull(payload.Semantic);
        Assert.NotNull(payload.Semantic!.Summary);

        // 新增字段可被反序列化（前端/校验脚本同口径）。
        Assert.NotNull(payload.Semantic.Changes);
        Assert.Equal(3, payload.Semantic.Changes!.Count);
        Assert.NotNull(payload.Semantic.Counts);
        Assert.Equal(1, payload.Semantic.Counts!.Binary);
        Assert.Equal(160, payload.Semantic.MaxValueLength);
        Assert.Contains("\"nodeGuid\"", JsonSerializer.Serialize(payload.Base.Document,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }), StringComparison.Ordinal);
    }

    [Fact]
    public void Render_GraphSummary_ExposesNoiseCountersAndMeaningfulTotalFormula()
    {
        // R1 payload 口径（task-10 §6 / lead 确认）：
        //   graphSummary.noise.{positionOnly,nameOnly,pinMetadataOnly,total}
        //   graphSummary.meaningfulTotal = max(0, TotalChanges - positionOnly)
        // 只扣 positionOnly：nameOnly / pinMetadataOnly 对应节点本就不在 legacy 计数字段里，
        // 不能再扣一次（否则双重扣减）。
        var noisySummary = new GraphDiffSummary
        {
            NodesPositionChanged = 2,
            NodesPropertyChanged = 1,
            NoisePositionOnly = 2,
            NoiseNameOnly = 3,
            NoisePinMetadataOnly = 4,
        };
        int legacyTotal = noisySummary.TotalChanges;
        Assert.Equal(3, legacyTotal);

        using JsonDocument noisyDocument = ReportTestUtil.ParseEmbeddedJson(GraphHtmlReport.Render(
            new GraphHtmlReportInput
            {
                GraphDiff = new GraphDiffResult { Summary = noisySummary },
            }));
        JsonElement noisyGraphSummary = noisyDocument.RootElement.GetProperty("graphSummary");
        Assert.True(noisyGraphSummary.GetProperty("hasChanges").GetBoolean());
        Assert.Equal(2, noisyGraphSummary.GetProperty("nodesPositionChanged").GetInt32());
        Assert.Equal(1, noisyGraphSummary.GetProperty("nodesPropertyChanged").GetInt32());
        Assert.Equal(
            Math.Max(0, legacyTotal - noisySummary.NoisePositionOnly),
            noisyGraphSummary.GetProperty("meaningfulTotal").GetInt32());
        Assert.Equal(1, noisyGraphSummary.GetProperty("meaningfulTotal").GetInt32());

        JsonElement noise = noisyGraphSummary.GetProperty("noise");
        Assert.Equal(2, noise.GetProperty("positionOnly").GetInt32());
        Assert.Equal(3, noise.GetProperty("nameOnly").GetInt32());
        Assert.Equal(4, noise.GetProperty("pinMetadataOnly").GetInt32());
        Assert.Equal(9, noise.GetProperty("total").GetInt32());

        // 纯噪声（不落在任何 legacy 字段）时 hasChanges=false，meaningfulTotal 必须钳制为 0。
        var noiseOnlySummary = new GraphDiffSummary
        {
            NoiseNameOnly = 3,
            NoisePinMetadataOnly = 4,
        };
        using JsonDocument noiseOnlyDocument = ReportTestUtil.ParseEmbeddedJson(GraphHtmlReport.Render(
            new GraphHtmlReportInput
            {
                GraphDiff = new GraphDiffResult { Summary = noiseOnlySummary },
            }));
        JsonElement noiseOnlyGraphSummary = noiseOnlyDocument.RootElement.GetProperty("graphSummary");
        Assert.False(noiseOnlyGraphSummary.GetProperty("hasChanges").GetBoolean());
        Assert.Equal(0, noiseOnlyGraphSummary.GetProperty("meaningfulTotal").GetInt32());
        Assert.Equal(7, noiseOnlyGraphSummary.GetProperty("noise").GetProperty("total").GetInt32());
    }

    [Fact]
    public void Render_PlayerPair_HasNoExternalReferences()
    {
        string html = PlayerPair.Value.Html;

        ReportTestUtil.AssertNoExternalReferences(html);
    }

    [Fact]
    public void Render_PlayerPair_HasInteractionMarkers()
    {
        string html = PlayerPair.Value.Html;

        ReportTestUtil.AssertInteractionMarkers(html);
    }

    [Fact]
    public void Render_PlayerPair_StaysUnderSizeBudget()
    {
        string html = PlayerPair.Value.Html;

        int bytes = Encoding.UTF8.GetByteCount(html);
        _output.WriteLine($"典型报告（BP_Player_10001_1 → _2）字节数: {bytes}（上限 {MaxReportBytes:0}）");
        Assert.True(bytes < MaxReportBytes, $"典型蓝图报告应 < {MaxReportBytes:0}B（目标 550KB），实际 {bytes} 字节");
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
        ReportTestUtil.AssertFourTabMarkers(html);
        ReportTestUtil.AssertNoExternalReferences(html);

        string json = ReportTestUtil.ExtractEmbeddedJson(html);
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
    public void Render_NonBlueprint_EmbedsCompleteSemanticChanges()
    {
        // 完整 uasset diff 覆盖非蓝图资产：只有语义 diff 可浏览，图页明确降级（契约 §0.3 / §2.5）。
        string basePath = TestPaths.RequireFixture(FixtureCatalog.ItemsOld);
        string minePath = TestPaths.RequireFixture(FixtureCatalog.ItemsNew);
        DiffReport semanticReport = DiffEngine.Compare(
            ExportHarness.ExportAsset(basePath),
            ExportHarness.ExportAsset(minePath),
            new DiffOptions());
        Assert.True(semanticReport.HasChanges);

        var unsupported = new GraphExtractionResult
        {
            IsSupported = false,
            UnsupportedReason = "资产不是蓝图（未找到 EdGraph/K2Node 图数据，如 DataTable/SkeletalMesh/StaticMesh/Texture）",
            Document = new GraphDocument(),
        };

        string html = GraphHtmlReport.Render(new GraphHtmlReportInput
        {
            BaseAssetPath = basePath,
            MineAssetPath = minePath,
            BaseGraph = unsupported,
            MineGraph = unsupported,
            SemanticDiff = semanticReport,
        });

        Assert.Contains("图解析降级", html, StringComparison.Ordinal);
        Assert.Contains("图解析不可用", html, StringComparison.Ordinal);
        ReportTestUtil.AssertFourTabMarkers(html);

        using JsonDocument document = ReportTestUtil.ParseEmbeddedJson(html);
        JsonElement root = document.RootElement;
        JsonElement semantic = root.GetProperty("semantic");
        JsonElement changes = semantic.GetProperty("changes");
        Assert.Equal(JsonValueKind.Null, root.GetProperty("graphSummary").ValueKind);
        Assert.Equal(semanticReport.Changes.Count + semanticReport.Ignored.Count, changes.GetArrayLength());
        Assert.True(changes.GetArrayLength() >= 1, "DT 非蓝图资产也必须内嵌完整语义差异");
        ReportTestUtil.AssertSemanticPayloadMatchesDiffReport(semantic, semanticReport);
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
        ReportTestUtil.AssertFourTabMarkers(html);

        string json = ReportTestUtil.ExtractEmbeddedJson(html);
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

    [Fact]
    public void Render_SyntheticSemantic_EncodesIgnoredBinaryAndTruncatedValues()
    {
        // 真实夹具展示值都 <400 字符，无法覆盖 valueTruncated；用合成 DiffReport 精确校验编码契约。
        string longBase = new string('A', 500);
        string longMine = new string('B', 450);
        var changes = new List<DiffEntry>
        {
            new("Synthetic.Added", ChangeKind.Added, null, "new-value", false),
            new("Synthetic.Binary", ChangeKind.Changed, "hash-old", "hash-new", true),
            new("Synthetic.Changed", ChangeKind.Changed, 1, 2, false),
            new("Synthetic.Long", ChangeKind.Changed, longBase, longMine, false),
            new("Synthetic.Removed", ChangeKind.Removed, "old-value", null, false),
        };
        var ignored = new List<DiffEntry>
        {
            new("Ignored.DefaultProperty", ChangeKind.Changed, "base", "mine", false),
        };
        var summary = new DiffSummary
        {
            Changed = 3,
            Added = 1,
            Removed = 1,
            Ignored = 1,
            BinaryChanged = 1,
            Sections = new SortedDictionary<string, int>(StringComparer.Ordinal) { ["Synthetic"] = 5 },
        };
        var semanticReport = new DiffReport(changes, ignored, summary);
        Assert.Equal(160, semanticReport.MaxValueLength);

        var unsupported = new GraphExtractionResult
        {
            IsSupported = false,
            UnsupportedReason = "测试夹具：非蓝图",
            Document = new GraphDocument(),
        };

        string html = GraphHtmlReport.Render(new GraphHtmlReportInput
        {
            BaseAssetPath = TestPaths.RequireFixture(FixtureCatalog.ItemsOld),
            MineAssetPath = TestPaths.RequireFixture(FixtureCatalog.ItemsNew),
            BaseGraph = unsupported,
            MineGraph = unsupported,
            SemanticDiff = semanticReport,
        });
        Assert.Contains("图解析降级", html, StringComparison.Ordinal);

        using JsonDocument document = ReportTestUtil.ParseEmbeddedJson(html);
        JsonElement semantic = document.RootElement.GetProperty("semantic");
        JsonElement counts = semantic.GetProperty("counts");
        JsonElement summaryJson = semantic.GetProperty("summary");
        Assert.Equal(6, semantic.GetProperty("changes").GetArrayLength());

        // counts = 语义页分组口径：非二进制 added/removed/changed + 二进制 + ignored。
        Assert.Equal(1, counts.GetProperty("added").GetInt32());
        Assert.Equal(1, counts.GetProperty("removed").GetInt32());
        Assert.Equal(2, counts.GetProperty("changed").GetInt32());
        Assert.Equal(1, counts.GetProperty("binary").GetInt32());
        Assert.Equal(1, counts.GetProperty("ignored").GetInt32());

        // summary = DiffEngine 原始口径（含 binary）与 counts 不混用。
        Assert.Equal(3, summaryJson.GetProperty("changed").GetInt32());
        Assert.Equal(1, summaryJson.GetProperty("added").GetInt32());
        Assert.Equal(1, summaryJson.GetProperty("removed").GetInt32());
        Assert.Equal(1, summaryJson.GetProperty("ignored").GetInt32());
        Assert.Equal(1, summaryJson.GetProperty("binaryChanged").GetInt32());

        ReportTestUtil.AssertSemanticPayloadMatchesDiffReport(semantic, semanticReport);

        // 超长值：展示值截断到 400 字符（397+“...”）并标记 valueTruncated。
        JsonElement longEntry = FindChange(semantic, "Synthetic.Long");
        Assert.True(longEntry.GetProperty("valueTruncated").GetBoolean());
        Assert.Equal(ReportTestUtil.DisplayValueLength, longEntry.GetProperty("base").GetString()!.Length);
        Assert.Equal(ReportTestUtil.DisplayValueLength, longEntry.GetProperty("mine").GetString()!.Length);
        Assert.EndsWith("...", longEntry.GetProperty("base").GetString(), StringComparison.Ordinal);
        Assert.EndsWith("...", longEntry.GetProperty("mine").GetString(), StringComparison.Ordinal);

        // Added 的 base 为 null、Removed 的 mine 为 null；Ignored 条目统一 kind=Ignored。
        Assert.Equal(JsonValueKind.Null, FindChange(semantic, "Synthetic.Added").GetProperty("base").ValueKind);
        Assert.Equal(JsonValueKind.Null, FindChange(semantic, "Synthetic.Removed").GetProperty("mine").ValueKind);
        JsonElement ignoredEntry = FindChange(semantic, "Ignored.DefaultProperty");
        Assert.Equal("Ignored", ignoredEntry.GetProperty("kind").GetString());
        Assert.False(ignoredEntry.GetProperty("binary").GetBoolean());
    }

    [Fact]
    public void Render_ResourceBundle_StaysUnderSizeBudget()
    {
        string directory = TestPaths.GraphViewerResourcesDir;
        string[] files = ["app.js", "diff.js", "styles.css", "report-template.html"];

        long total = 0;
        foreach (string file in files)
        {
            string path = Path.Combine(directory, file);
            Assert.True(File.Exists(path), $"缺少内嵌资源源文件: {path}");
            var info = new FileInfo(path);
            Assert.True(info.Length > 0, $"内嵌资源为空: {path}");
            total += info.Length;
        }

        _output.WriteLine($"Resources/GraphViewer 4 个资源总字节: {total}（上限 {MaxResourceBundleBytes}）");
        Assert.True(total <= MaxResourceBundleBytes,
            $"Resources/GraphViewer 下 app.js+diff.js+styles.css+report-template.html 总计应 ≤170000B（结构化双栏 + S1 快照前端），实际 {total}B");

        // 压缩后资源仍应包含可运行前端脚本量级（防止资源被误清空但断言仍通过）。
        Assert.True(total > 50_000, $"内嵌资源总字节明显偏小（压缩后仍应有前端脚本），实际 {total}B");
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

    private static JsonElement FindChange(JsonElement semantic, string path)
    {
        foreach (JsonElement change in semantic.GetProperty("changes").EnumerateArray())
        {
            if (string.Equals(change.GetProperty("path").GetString(), path, StringComparison.Ordinal))
            {
                return change;
            }
        }

        throw new Xunit.Sdk.XunitException($"semantic.changes 中找不到路径 {path}");
    }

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

        // ---- R1 噪声口径（additive）----
        public ReportGraphSummaryNoise? Noise { get; set; }
        public int MeaningfulTotal { get; set; }
    }

    private sealed class ReportGraphSummaryNoise
    {
        public int PositionOnly { get; set; }
        public int NameOnly { get; set; }
        public int PinMetadataOnly { get; set; }
        public int Total { get; set; }
    }

    private sealed class ReportSemantic
    {
        public bool HasChanges { get; set; }
        public ReportSemanticSummary? Summary { get; set; }
        public List<ReportSemanticChange>? Changes { get; set; }
        public ReportSemanticCounts? Counts { get; set; }
        public int MaxValueLength { get; set; }
    }

    private sealed class ReportSemanticSummary
    {
        public int Changed { get; set; }
        public int Added { get; set; }
        public int Removed { get; set; }
        public int Ignored { get; set; }
        public int BinaryChanged { get; set; }
    }

    private sealed class ReportSemanticChange
    {
        public string? Kind { get; set; }
        public string? Path { get; set; }
        public string? Base { get; set; }
        public string? Mine { get; set; }
        public bool Binary { get; set; }
        public bool ValueTruncated { get; set; }
    }

    private sealed class ReportSemanticCounts
    {
        public int Added { get; set; }
        public int Removed { get; set; }
        public int Changed { get; set; }
        public int Binary { get; set; }
        public int Ignored { get; set; }
    }

    private sealed class ReportWarning
    {
        public string? Side { get; set; }
        public string? Stage { get; set; }
        public string? Message { get; set; }
    }
}