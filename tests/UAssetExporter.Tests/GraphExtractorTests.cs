using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UAssetAPI.UnrealTypes;
using UAssetExporter.BlueprintGraph;

namespace UAssetExporter.Tests;

/// <summary>
/// Round-2 图提取回归测试（IMPL-CONTRACT §6.1）：用 tests/fixtures 真实夹具驱动
/// <see cref="BlueprintGraphExtractor.Extract"/>。基线期望值来自 T1 报告 §3.1/§3.2；
/// R1 蓝图 diff 噪声治理起，所有图节点的对象引用统一解析为稳定路径，
/// 相应字段值 / digest 口径随 R1 更新（见 PlayerExtraction_MatchesPinnedNormalizedJsonDigest 与
/// PlayerFixture_ObjectReferences_ResolveToStablePaths_AndPairedFixtureHasNoReferenceDiff）。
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
        // 归一化 JSON digest 锁定提取契约：SerializeIndented(document) + 一个换行（按平台换行
        // 规范化）后的 SHA256 固定，任何字段顺序 / 字段值 / GUID 规范化 / warnings 的无意变化
        // 都会被这条断言拦下。
        //
        // R1 蓝图 diff 噪声治理（对象引用解析）后 digest 变了：所有图节点的
        // *Reference.MemberParent / MacroGraphReference.* 等对象引用由裸 package index（如 "-52"）
        // 改为稳定路径（如 /Script/Engine.KismetMathLibrary，见下方引用解析测试），这是有意的
        // 契约升级，不是回归；旧值 f50f339095047fa990f6f76617b827863c43f4aac4228f9b34502b0d6aefa015
        // 对应 R1 之前的产物（与 POC out/BP_Player_10001_1.graph.json 逐字节一致）。
        GraphDocument document = GraphTestData.Extract(FixtureCatalog.Player1).Document;

        string json = GraphJson.SerializeIndented(document).Replace("\r\n", "\n", StringComparison.Ordinal);
        string normalized = json.EndsWith("\n", StringComparison.Ordinal) ? json : json + "\n";
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))
            .ToLowerInvariant();

        Assert.Equal("8b428e3b672effbbe78e82599dfb31c047a0abcd586445764a04545a267e96b2", digest);
    }

    [Fact]
    public void PlayerFixture_ObjectReferences_ResolveToStablePaths_AndPairedFixtureHasNoReferenceDiff()
    {
        // R1 §1：所有图节点的对象引用统一解析为稳定路径（不再输出裸 package index），
        // 否则跨版本重存后导入/导出表重编号会产生大面积伪 propertyChanged。
        GraphDocument baseDocument = GraphTestData.Extract(FixtureCatalog.Player1).Document;
        GraphDocument mineDocument = GraphTestData.Extract(FixtureCatalog.Player2).Document;

        List<(string NodeGuid, string Key, string Value)> baseReferences = CollectReferenceProperties(baseDocument);
        List<(string NodeGuid, string Key, string Value)> mineReferences = CollectReferenceProperties(mineDocument);
        Assert.True(baseReferences.Count >= 50, $"BP_Player_10001_1 应有大量对象引用属性，实际 {baseReferences.Count}");
        Assert.Equal(baseReferences.Count, mineReferences.Count);

        var bareIndexPattern = new Regex(@"^-\d+$", RegexOptions.CultureInvariant);
        foreach ((string nodeGuid, string key, string value) in baseReferences)
        {
            Assert.False(
                bareIndexPattern.IsMatch(value),
                $"节点 {nodeGuid} 的 {key} 仍是裸 package index（{value}），跨版本重存会漂移");
            Assert.StartsWith("/", value); // 稳定路径：/Script/... /Game/... /Engine/...
            Assert.NotEqual("<unresolved>", value);
        }

        // 抽查已知解析结果：K2Node_CallFunction 的 MemberParent 应解析为脚本库路径。
        Assert.Contains(
            baseReferences,
            reference => reference.Key == "FunctionReference.MemberParent"
                         && reference.Value == "/Script/Engine.KismetMathLibrary");

        // 宏图引用同样解析为稳定路径，并驱动 title 启发式（标题不再显示裸索引）。
        GraphNode macroNode = baseDocument.Graphs
            .SelectMany(graph => graph.Nodes)
            .First(node => node.Properties.ContainsKey("MacroGraphReference.MacroGraph"));
        Assert.StartsWith("/Engine/EditorBlueprintResources/StandardMacros", macroNode.Title, StringComparison.Ordinal);
        Assert.All(
            baseDocument.Graphs.SelectMany(graph => graph.Nodes).Select(node => node.Title),
            title => Assert.DoesNotMatch(bareIndexPattern, title));

        // 成对夹具：同一 nodeGuid 下引用字段值完全一致 → 该类属性不再产生伪差异。
        var mineReferenceValues = mineReferences.ToDictionary(
            reference => reference.NodeGuid + "\u0001" + reference.Key,
            reference => reference.Value,
            StringComparer.Ordinal);
        foreach ((string nodeGuid, string key, string value) in baseReferences)
        {
            string lookupKey = nodeGuid + "\u0001" + key;
            Assert.True(mineReferenceValues.TryGetValue(lookupKey, out string? mineValue), $"成对夹具缺少引用字段: {key}");
            Assert.Equal(value, mineValue);
        }

        GraphDiffResult diff = GraphDiffEngine.Compare(baseDocument, mineDocument);
        Assert.Equal(0, diff.Summary.NodesPropertyChanged);
        Assert.False(diff.HasChanges);
    }

    /// <summary>收集节点 tagged properties 中的对象引用字段（*Reference.MemberParent / MacroGraphReference.* 等）。</summary>
    private static List<(string NodeGuid, string Key, string Value)> CollectReferenceProperties(GraphDocument document)
    {
        var references = new List<(string NodeGuid, string Key, string Value)>();
        foreach (GraphInfo graph in document.Graphs)
        {
            foreach (GraphNode node in graph.Nodes)
            {
                foreach ((string key, object? value) in node.Properties)
                {
                    if (value is not string text) continue;
                    if (!ReferencePropertySuffixes.Any(suffix => key.EndsWith(suffix, StringComparison.Ordinal))) continue;
                    references.Add((node.NodeGuid, key, text));
                }
            }
        }

        return references;
    }

    private static readonly string[] ReferencePropertySuffixes =
    [
        ".MemberParent",
        ".MacroGraph",
        ".GraphBlueprint",
        ".DelegateOwnerClass",
        ".TargetType",
    ];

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

    /// <summary>断言冻结的 13 个 GraphDiffSummary 计数字段全为 0，且 R1 三个噪声计数也为 0。</summary>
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
        Assert.Equal(0, summary.NoisePositionOnly);
        Assert.Equal(0, summary.NoiseNameOnly);
        Assert.Equal(0, summary.NoisePinMetadataOnly);
        Assert.Equal(0, summary.TotalChanges);
        Assert.False(summary.HasChanges);
    }
}