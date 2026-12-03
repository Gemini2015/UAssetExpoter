using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UAssetAPI.UnrealTypes;
using UAssetExporter.BlueprintGraph;

namespace UAssetExporter.Tests;

/// <summary>
/// Round-2 图提取回归测试（IMPL-CONTRACT §6.1）：用 tests/fixtures 真实夹具驱动
/// <see cref="BlueprintGraphExtractor.Extract"/>。基线期望值来自 T1 报告 §3.1/§3.2
/// （本实现提取产物与 POC graph JSON 逐字节一致）。
/// </summary>
public class GraphExtractorTests
{
    [Fact]
    public void PlayerBlueprint_ExtractsExpectedCountsAndMetadata()
    {
        var result = GraphTestData.Extract(FixtureCatalog.Player1);

        Assert.True(result.IsSupported, "BP_Player_10001_1 应被识别为可解析蓝图");
        Assert.Null(result.UnsupportedReason);
        Assert.Equal(GraphConstants.SchemaVersion, result.Document.SchemaVersion);
        Assert.Equal(GraphConstants.SourceStaticExtrasDecoder, result.Document.Source);
        Assert.Equal("5.6", result.Document.EngineVersion);
        Assert.Equal(FixtureCatalog.Player1, result.Document.FileName);
        Assert.False(string.IsNullOrWhiteSpace(result.Document.AssetPath), "Document.AssetPath 不应为空");

        // 验收口径（T1 报告 §3.1）：4 graphs / 131 nodes / 554 pins / 292 directed links。
        GraphDocumentStats stats = result.Stats;
        Assert.Equal(4, stats.Graphs);
        Assert.Equal(131, stats.Nodes);
        Assert.Equal(554, stats.Pins);
        Assert.Equal(292, stats.DirectedLinks);
        Assert.Equal(146, stats.UndirectedLinks);

        // BP_Player 夹具无任何解析 warning（T1 报告 §3.1：ours = POC = 0）。
        Assert.Empty(result.Warnings);
        Assert.Empty(result.Document.Warnings);
    }

    [Fact]
    public void PlayerBlueprint_GraphOrderAndNodeCountsMatchBaseline()
    {
        GraphDocument document = GraphTestData.Extract(FixtureCatalog.Player1).Document;

        Assert.Equal(
            new[] { "AddPitch", "DebugFlashlightPos", "EventGraph", "UserConstructionScript" },
            document.Graphs.Select(graph => graph.Name));

        var nodeCounts = document.Graphs.ToDictionary(
            graph => graph.Name, graph => graph.Nodes.Count, StringComparer.Ordinal);
        Assert.Equal(5, nodeCounts["AddPitch"]);
        Assert.Equal(32, nodeCounts["DebugFlashlightPos"]);
        Assert.Equal(92, nodeCounts["EventGraph"]);
        Assert.Equal(2, nodeCounts["UserConstructionScript"]);

        // 抽查一个节点的 POC 基线字段（T1 报告 §3.2：与 POC 产物逐字节一致）。
        GraphNode? firstCallFunction = document.Graphs
            .SelectMany(graph => graph.Nodes)
            .FirstOrDefault(node => node.ExportName == "K2Node_CallFunction_0");
        Assert.NotNull(firstCallFunction);
        Assert.Equal("K2Node_CallFunction_0", firstCallFunction!.ExportName);
        Assert.Equal(208, firstCallFunction.Position.X);
        Assert.Equal(256, firstCallFunction.Position.Y);
        Assert.Contains("K2Node_CallFunction", firstCallFunction.ClassName, StringComparison.Ordinal);
        Assert.Equal(5, firstCallFunction.Pins.Count);
        Assert.All(
            firstCallFunction.Pins,
            pin => Assert.Contains(
                pin.Direction,
                new[] { GraphConstants.DirectionInput, GraphConstants.DirectionOutput }));
    }

    [Fact]
    public void SameAsset_ExtractedTwice_SerializesIdentically()
    {
        string path = TestPaths.RequireFixture(FixtureCatalog.Player1);

        GraphExtractionResult first = BlueprintGraphExtractor.Extract(path, GraphTestData.Engine);
        GraphExtractionResult second = BlueprintGraphExtractor.Extract(path, GraphTestData.Engine);

        Assert.Equal(GraphJson.Serialize(first.Document), GraphJson.Serialize(second.Document));
        Assert.Equal(GraphJson.SerializeIndented(first.Document), GraphJson.SerializeIndented(second.Document));

        GraphDocument? roundTrip = GraphJson.Deserialize<GraphDocument>(GraphJson.Serialize(first.Document));
        Assert.NotNull(roundTrip);
        Assert.Equal(4, roundTrip!.Graphs.Count);
        Assert.Equal(131, roundTrip.Graphs.Sum(graph => graph.Nodes.Count));
        Assert.Equal(554, roundTrip.Graphs.Sum(graph => graph.Nodes.Sum(node => node.Pins.Count)));
    }

    [Fact]
    public void PlayerExtraction_MatchesPinnedNormalizedJsonDigest()
    {
        // T1 报告 §3.2：SerializeIndented(document) + 一个换行（按平台换行规范化）后与 POC
        // out/BP_Player_10001_1.graph.json 逐字节一致，SHA256 固定。该断言锁定解码输出
        // （字段顺序 / 全部字段值 / GUID 规范化 / warnings）不被无意改变。
        GraphDocument document = GraphTestData.Extract(FixtureCatalog.Player1).Document;

        string json = GraphJson.SerializeIndented(document).Replace("\r\n", "\n", StringComparison.Ordinal);
        string normalized = json.EndsWith("\n", StringComparison.Ordinal) ? json : json + "\n";
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))
            .ToLowerInvariant();

        Assert.Equal("f50f339095047fa990f6f76617b827863c43f4aac4228f9b34502b0d6aefa015", digest);
    }

    [Fact]
    public void IdentityGuids_UseCanonicalLowercaseFormat()
    {
        GraphDocument document = GraphTestData.Extract(FixtureCatalog.Player1).Document;
        var canonical = new Regex(
            "^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$",
            RegexOptions.CultureInvariant);

        int checkedGuids = 0;
        foreach (GraphInfo graph in document.Graphs)
        {
            Assert.Matches(canonical, graph.GraphGuid);
            checkedGuids++;
            foreach (GraphNode node in graph.Nodes)
            {
                Assert.Matches(canonical, node.NodeGuid);
                checkedGuids++;
                foreach (GraphPin pin in node.Pins)
                {
                    Assert.Matches(canonical, pin.PinGuid);
                    checkedGuids++;
                    foreach (GraphPinLink link in pin.Links)
                    {
                        Assert.Matches(canonical, link.NodeGuid);
                        Assert.Matches(canonical, link.PinGuid);
                        checkedGuids += 2;
                    }
                }
            }
        }

        Assert.Equal(document.Graphs.Count + 131 + 554 + (2 * 292), checkedGuids);

        // 序列化键名保持冻结契约的 camelCase（nodeGuid / pinGuid）。
        string json = GraphJson.Serialize(document);
        Assert.Contains("\"nodeGuid\"", json, StringComparison.Ordinal);
        Assert.Contains("\"pinGuid\"", json, StringComparison.Ordinal);
        Assert.Contains("\"graphGuid\"", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FixtureCatalog.CameraOld)]
    [InlineData(FixtureCatalog.CameraNew)]
    public void CameraGlitch_HasOneEmptyGraph_AndSingleFailOpenVersionWarning(string fixtureFile)
    {
        GraphExtractionResult result = GraphTestData.Extract(fixtureFile);

        Assert.True(result.IsSupported, "BP_CameraGlitch 是真实空图资产，应判为可解析（1 图 / 0 节点），不是加载失败");
        Assert.Null(result.UnsupportedReason);
        Assert.Equal(1, result.Stats.Graphs);
        Assert.Equal(0, result.Stats.Nodes);
        Assert.Equal(0, result.Stats.Pins);
        Assert.Equal(0, result.Stats.DirectedLinks);
        Assert.Equal("EventGraph", Assert.Single(result.Document.Graphs).Name);

        // T1 报告 §3.1：CameraGlitch 有 1 条 FReleaseObjectVersion 缺失的 fail-open warning
        // （ours = POC = 1），不得按“空 warning”断言。
        GraphWarning warning = Assert.Single(result.Warnings);
        Assert.Equal("parse-pin", warning.Stage);
        Assert.Contains("FReleaseObjectVersion", warning.Message, StringComparison.Ordinal);
        Assert.Equal(result.Warnings.Count, result.Document.Warnings.Count);
    }

    [Theory]
    [InlineData(FixtureCatalog.ItemsOld)]
    [InlineData(FixtureCatalog.ItemsNew)]
    [InlineData(FixtureCatalog.SmCube)]
    [InlineData(FixtureCatalog.GridChecker)]
    public void NonBlueprintAssets_ReturnUnsupportedWithoutThrowing(string fixtureFile)
    {
        GraphExtractionResult result = GraphTestData.Extract(fixtureFile);

        Assert.False(result.IsSupported, fixtureFile + " 不是蓝图，应返回 IsSupported=false");
        Assert.False(string.IsNullOrWhiteSpace(result.UnsupportedReason), "非蓝图必须给出 UnsupportedReason");
        Assert.Contains("资产不是蓝图", result.UnsupportedReason!, StringComparison.Ordinal);
        Assert.Empty(result.Document.Graphs);
        Assert.Equal(0, result.Stats.Graphs);
        Assert.Equal(0, result.Stats.Nodes);
        Assert.Equal(0, result.Stats.Pins);
        Assert.Equal(0, result.Stats.DirectedLinks);

        // 非蓝图仍可能带 CustomVersion 缺失的 fail-open warning（T1 报告 §6），只要求不抛异常。
        Assert.NotNull(result.Warnings);
    }

    [Fact]
    public void MissingFile_ThrowsFileNotFoundException()
    {
        using var temp = TemporaryDirectory.Create("graph-extract-missing");
        string missing = temp.File("not-exist.uasset");

        // 契约 §1：文件级错误（IO/不存在）允许抛异常，由 CLI 侧降级。
        Assert.Throws<FileNotFoundException>(
            () => BlueprintGraphExtractor.Extract(missing, GraphTestData.Engine));
    }
}

/// <summary>Round-2 图提取 / 图 diff / HTML 测试的共享入口与断言辅助。</summary>
internal static class GraphTestData
{
    /// <summary>与 CLI 默认 --engine-version=5.6 一致的解析版本。</summary>
    public const EngineVersion Engine = EngineVersion.VER_UE5_6;

    public static GraphExtractionResult Extract(string fixtureFile)
        => BlueprintGraphExtractor.Extract(TestPaths.RequireFixture(fixtureFile), Engine);

    /// <summary>用 JSON 往返克隆 GraphDocument（测试内构造变异样本，绝不修改夹具本体）。</summary>
    public static GraphDocument CloneDocument(GraphDocument document)
    {
        string json = GraphJson.Serialize(document);
        return GraphJson.Deserialize<GraphDocument>(json)
               ?? throw new InvalidOperationException("GraphDocument 序列化往返失败");
    }

    /// <summary>断言冻结的 13 个 GraphDiffSummary 计数字段全为 0。</summary>
    public static void AssertSummaryEmpty(GraphDiffSummary summary)
    {
        Assert.Equal(0, summary.GraphsAdded);
        Assert.Equal(0, summary.GraphsRemoved);
        Assert.Equal(0, summary.NodesAdded);
        Assert.Equal(0, summary.NodesRemoved);
        Assert.Equal(0, summary.NodesPositionChanged);
        Assert.Equal(0, summary.NodesPropertyChanged);
        Assert.Equal(0, summary.NodesPinChanged);
        Assert.Equal(0, summary.NodesLinkChanged);
        Assert.Equal(0, summary.PinsAdded);
        Assert.Equal(0, summary.PinsRemoved);
        Assert.Equal(0, summary.PinsChanged);
        Assert.Equal(0, summary.LinksAdded);
        Assert.Equal(0, summary.LinksRemoved);
        Assert.Equal(0, summary.TotalChanges);
        Assert.False(summary.HasChanges);
    }
}