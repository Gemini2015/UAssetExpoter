using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetExporter.BlueprintGraph;

namespace UAssetExporter.Tests;

/// <summary>
/// Round-2 图语义 diff 回归测试（IMPL-CONTRACT §6.2）。
/// 覆盖：真实版本对无差异、构造 GraphDocument 变异（位置 / pin 默认值 / 注释 / 连线）与
/// IgnoreNodePositions / IgnoreComments 选项、以及临时副本上的真实字节变异（NodePosX）。
/// </summary>
public class GraphDiffTests
{
    [Fact]
    public void PlayerVersions_ProduceNoGraphDiff()
    {
        GraphDocument baseDocument = GraphTestData.Extract(FixtureCatalog.Player1).Document;
        GraphDocument mineDocument = GraphTestData.Extract(FixtureCatalog.Player2).Document;

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.False(result.HasChanges, "BP_Player_10001_1 vs _2 在节点/pin/连线层应无差异");
        GraphTestData.AssertSummaryEmpty(result.Summary);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void SameDocument_ComparedWithItself_ProducesNoDiff()
    {
        GraphDocument document = GraphTestData.Extract(FixtureCatalog.Player1).Document;
        GraphDocument clone = GraphTestData.CloneDocument(document);

        GraphDiffResult selfResult = GraphDiffEngine.Compare(document, document);
        GraphDiffResult cloneResult = GraphDiffEngine.Compare(document, clone);

        Assert.False(selfResult.HasChanges);
        GraphTestData.AssertSummaryEmpty(selfResult.Summary);
        Assert.False(cloneResult.HasChanges, "JSON 序列化往返（值变为 JsonElement 路径）后也应无差异");
        GraphTestData.AssertSummaryEmpty(cloneResult.Summary);
    }

    [Theory]
    [InlineData(FixtureCatalog.CameraOld, FixtureCatalog.CameraNew)]
    [InlineData(FixtureCatalog.Player1, FixtureCatalog.Player1)]
    public void RealFixturePairs_WithoutGraphChanges_ProduceEmptySummary(string baseFixture, string mineFixture)
    {
        GraphDocument baseDocument = GraphTestData.Extract(baseFixture).Document;
        GraphDocument mineDocument = GraphTestData.Extract(mineFixture).Document;

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.False(result.HasChanges);
        GraphTestData.AssertSummaryEmpty(result.Summary);
    }

    [Fact]
    public void WholeGraphAddRemove_CountsOnlyNodes()
    {
        // 契约口径：整图新增/删除只计 graph 数与节点数，不把该图内 pin/连线计入 pin/link 计数
        // （与 POC viewer diffWholeGraphOnly 一致）。
        GraphDocument baseDocument = BuildDocument(
            graphName: "OnlyInBase",
            graphGuid: "11111111-1111-1111-1111-111111111111",
            nodes:
            [
                ("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", "BaseNodeA"),
                ("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", "BaseNodeB"),
            ]);
        GraphDocument mineDocument = BuildDocument(
            graphName: "OnlyInMine",
            graphGuid: "22222222-2222-2222-2222-222222222222",
            nodes:
            [
                ("cccccccc-cccc-cccc-cccc-cccccccccccc", "MineNodeA"),
                ("dddddddd-dddd-dddd-dddd-dddddddddddd", "MineNodeB"),
                ("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee", "MineNodeC"),
            ]);

        GraphDiffResult removed = GraphDiffEngine.Compare(baseDocument, mineDocument);
        Assert.Equal(1, removed.Summary.GraphsRemoved);
        Assert.Equal(2, removed.Summary.NodesRemoved);
        Assert.Equal(1, removed.Summary.GraphsAdded);
        Assert.Equal(3, removed.Summary.NodesAdded);
        Assert.Equal(0, removed.Summary.PinsAdded);
        Assert.Equal(0, removed.Summary.PinsRemoved);
        Assert.Equal(0, removed.Summary.LinksAdded);
        Assert.Equal(0, removed.Summary.LinksRemoved);
        Assert.Equal(7, removed.Summary.TotalChanges);

        GraphDiffResult added = GraphDiffEngine.Compare(mineDocument, baseDocument);
        Assert.Equal(1, added.Summary.GraphsRemoved);
        Assert.Equal(3, added.Summary.NodesRemoved);
        Assert.Equal(1, added.Summary.GraphsAdded);
        Assert.Equal(2, added.Summary.NodesAdded);
        Assert.Equal(7, added.Summary.TotalChanges);
    }

    [Fact]
    public void ConstructedPositionChange_IsDetected_AndIgnoredByOption()
    {
        GraphDocument baseDocument = GraphTestData.Extract(FixtureCatalog.Player1).Document;
        GraphDocument mineDocument = GraphTestData.CloneDocument(baseDocument);
        GraphNode node = mineDocument.Graphs[0].Nodes[0];
        node.Position.X += 137;
        node.Position.Y -= 11;

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);
        Assert.True(result.HasChanges);
        Assert.Equal(1, result.Summary.NodesPositionChanged);
        Assert.Equal(1, result.Summary.TotalChanges);

        GraphDiffResult ignored = GraphDiffEngine.Compare(
            baseDocument, mineDocument, new GraphDiffOptions { IgnoreNodePositions = true });
        Assert.False(ignored.HasChanges, "IgnoreNodePositions=true 时位置变化应被忽略");
        GraphTestData.AssertSummaryEmpty(ignored.Summary);
    }

    [Fact]
    public void ConstructedPinDefaultChange_IsDetected()
    {
        GraphDocument baseDocument = GraphTestData.Extract(FixtureCatalog.Player1).Document;
        GraphDocument mineDocument = GraphTestData.CloneDocument(baseDocument);
        GraphNode node = mineDocument.Graphs
            .SelectMany(graph => graph.Nodes)
            .First(candidate => candidate.Pins.Count > 0);
        GraphPin pin = node.Pins[0];
        pin.DefaultValue += "_mutated";

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        // pin 默认值变化：1 个 pin changed + 1 个节点 pin changed（口径与 POC mutant-default 一致）。
        Assert.Equal(1, result.Summary.PinsChanged);
        Assert.Equal(1, result.Summary.NodesPinChanged);
        Assert.Equal(0, result.Summary.PinsAdded);
        Assert.Equal(0, result.Summary.PinsRemoved);
        Assert.Equal(0, result.Summary.NodesPositionChanged);
        Assert.Equal(2, result.Summary.TotalChanges);
    }

    [Fact]
    public void ConstructedNodeCommentChange_RespectsIgnoreComments()
    {
        GraphDocument baseDocument = GraphTestData.Extract(FixtureCatalog.Player1).Document;
        GraphDocument mineDocument = GraphTestData.CloneDocument(baseDocument);
        GraphNode node = mineDocument.Graphs[0].Nodes[0];
        node.Properties["NodeComment"] = "constructed comment for graph diff regression test";

        GraphDiffResult changed = GraphDiffEngine.Compare(baseDocument, mineDocument);
        Assert.Equal(1, changed.Summary.NodesPropertyChanged);
        Assert.Equal(1, changed.Summary.TotalChanges);

        GraphDiffResult ignored = GraphDiffEngine.Compare(
            baseDocument, mineDocument, new GraphDiffOptions { IgnoreComments = true });
        Assert.False(ignored.HasChanges, "IgnoreComments=true 时 NodeComment 变化应被忽略");
        GraphTestData.AssertSummaryEmpty(ignored.Summary);
    }

    [Fact]
    public void ConstructedLinkRemoval_IsDetected()
    {
        GraphDocument baseDocument = GraphTestData.Extract(FixtureCatalog.Player1).Document;
        GraphDocument mineDocument = GraphTestData.CloneDocument(baseDocument);
        SymmetricLink link = FindSymmetricLink(mineDocument);

        link.SourcePin.Links.Remove(link.Link);
        link.TargetPin.Links.Remove(link.Reciprocal);

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        // 无向逻辑边口径：删除一条双向记录后计 1 条 link removed（不是 2 条）。
        Assert.Equal(1, result.Summary.LinksRemoved);
        Assert.Equal(0, result.Summary.LinksAdded);
        Assert.True(result.Summary.NodesLinkChanged >= 1, "删连线应至少涉及 1 个节点的连线变化");
        Assert.Equal(1 + result.Summary.NodesLinkChanged, result.Summary.TotalChanges);
    }

    [Fact]
    public void ConstructedLinkAddition_IsDetected()
    {
        GraphDocument baseDocument = GraphTestData.Extract(FixtureCatalog.Player1).Document;
        GraphDocument mineDocument = GraphTestData.CloneDocument(baseDocument);
        DisconnectedPair pair = FindDisconnectedNodes(mineDocument);

        pair.SourcePin.Links.Add(new GraphPinLink
        {
            NodeGuid = pair.TargetNode.NodeGuid,
            PinGuid = pair.TargetPin.PinGuid,
        });

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(1, result.Summary.LinksAdded);
        Assert.Equal(0, result.Summary.LinksRemoved);
        Assert.Equal(2, result.Summary.NodesLinkChanged); // 连线两端节点各计 1 次
        Assert.Equal(3, result.Summary.TotalChanges);
    }

    [Fact]
    public void RealByteMutation_NodePosX_IsDetected_AndIgnoredByOption()
    {
        using var temp = TemporaryDirectory.Create("graph-diff-byte-mutant");
        string sourcePath = TestPaths.RequireFixture(FixtureCatalog.Player1);

        // 复制夹具到临时目录，原地改写某个图节点 NodePosX 的 int32（同长度，不动文件其余字节）。
        (string mutantPath, string nodeGuid, int oldX, int newX) =
            GraphByteMutator.MutateNodePosition(sourcePath, temp, delta: 200);

        GraphDocument baseDocument = GraphTestData.Extract(FixtureCatalog.Player1).Document;
        GraphExtractionResult mutant = BlueprintGraphExtractor.Extract(mutantPath, GraphTestData.Engine);
        Assert.True(mutant.IsSupported, "字节变异副本仍应可被提取器解析");

        GraphNode baseNode = baseDocument.Graphs
            .SelectMany(graph => graph.Nodes)
            .Single(node => node.NodeGuid == nodeGuid);
        GraphNode mutantNode = mutant.Document.Graphs
            .SelectMany(graph => graph.Nodes)
            .Single(node => node.NodeGuid == nodeGuid);
        Assert.Equal(oldX, baseNode.Position.X);
        Assert.Equal(newX, mutantNode.Position.X);
        Assert.Equal(baseNode.Position.Y, mutantNode.Position.Y);

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mutant.Document);
        Assert.True(result.HasChanges, "真实字节变异必须被图 diff 检出");
        Assert.Equal(1, result.Summary.NodesPositionChanged);
        Assert.Equal(0, result.Summary.NodesPropertyChanged);
        Assert.Equal(0, result.Summary.NodesPinChanged);
        Assert.Equal(0, result.Summary.NodesLinkChanged);
        Assert.Equal(0, result.Summary.PinsChanged);
        Assert.Equal(0, result.Summary.LinksAdded);
        Assert.Equal(0, result.Summary.LinksRemoved);
        Assert.Equal(1, result.Summary.TotalChanges);

        GraphDiffResult ignored = GraphDiffEngine.Compare(
            baseDocument, mutant.Document, new GraphDiffOptions { IgnoreNodePositions = true });
        Assert.False(ignored.HasChanges);
        GraphTestData.AssertSummaryEmpty(ignored.Summary);
    }

    [Fact]
    public void AbpFixturePair_RealControlRigPinAdditions_AreNotSwallowed()
    {
        // R1 降噪 ground truth：ABP_10001 版本对里 ControlRig 节点真实新增 ShoulderLOffset /
        // ShoulderROffset 两个 input pin，并伴随 CustomPinProperties 与连线变化。
        // 这些真实改动必须继续被检出，不得被噪声音量或集合比较口径吞掉。
        const string abpOld = "ABP_10001_old.uasset";
        const string abpNew = "ABP_10001_new.uasset";
        GraphDocument oldDocument = GraphTestData.Extract(abpOld).Document;
        GraphDocument newDocument = GraphTestData.Extract(abpNew).Document;

        GraphDiffResult result = GraphDiffEngine.Compare(oldDocument, newDocument);

        Assert.True(result.HasChanges);
        Assert.Equal(2, result.Summary.PinsAdded);
        Assert.Equal(0, result.Summary.PinsRemoved);
        Assert.Equal(1, result.Summary.NodesPinChanged);
        Assert.Equal(1, result.Summary.NodesPropertyChanged);
        Assert.Equal(2, result.Summary.NodesAdded);
        Assert.Equal(0, result.Summary.NodesRemoved);
        Assert.True(result.Summary.LinksAdded >= 2, $"新增 Shoulder pin 对应连线应被检出，实际 {result.Summary.LinksAdded}");
        Assert.True(result.Summary.NodesLinkChanged >= 1, "新增 pin 的连线变化应计入 nodesLinkChanged");
        Assert.Equal(0, result.Summary.NoisePositionOnly);
        Assert.Equal(0, result.Summary.NoiseNameOnly);
        Assert.Equal(0, result.Summary.NoisePinMetadataOnly);

        // 直接核对提取结果中的真实 pin 增删，避免只依赖汇总计数自洽。
        GraphNode newControlRigNode = newDocument.Graphs
            .SelectMany(graph => graph.Nodes)
            .First(node => node.Pins.Any(pin => pin.Name == "ShoulderLOffset"));
        GraphNode? oldControlRigNode = oldDocument.Graphs
            .SelectMany(graph => graph.Nodes)
            .FirstOrDefault(node => node.NodeGuid == newControlRigNode.NodeGuid);
        Assert.NotNull(oldControlRigNode);

        string shoulderLInput = "ShoulderLOffset|" + GraphConstants.DirectionInput;
        string shoulderRInput = "ShoulderROffset|" + GraphConstants.DirectionInput;
        var oldPinKeys = oldControlRigNode!.Pins
            .Select(pin => pin.Name + "|" + pin.Direction)
            .ToHashSet(StringComparer.Ordinal);
        var newPinKeys = newControlRigNode.Pins
            .Select(pin => pin.Name + "|" + pin.Direction)
            .ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(shoulderLInput, oldPinKeys);
        Assert.DoesNotContain(shoulderRInput, oldPinKeys);
        Assert.Contains(shoulderLInput, newPinKeys);
        Assert.Contains(shoulderRInput, newPinKeys);
    }

    // ------------------------------------------------------------------
    // 构造变异样本的查找辅助
    // ------------------------------------------------------------------

    private sealed record SymmetricLink(
        GraphNode SourceNode,
        GraphPin SourcePin,
        GraphPinLink Link,
        GraphNode TargetNode,
        GraphPin TargetPin,
        GraphPinLink Reciprocal);

    private static SymmetricLink FindSymmetricLink(GraphDocument document)
    {
        foreach (GraphInfo graph in document.Graphs)
        {
            foreach (GraphNode node in graph.Nodes)
            {
                foreach (GraphPin pin in node.Pins)
                {
                    foreach (GraphPinLink link in pin.Links)
                    {
                        GraphNode? targetNode = graph.Nodes.FirstOrDefault(candidate => candidate.NodeGuid == link.NodeGuid);
                        if (targetNode is null)
                        {
                            continue;
                        }

                        GraphPin? targetPin = targetNode.Pins.FirstOrDefault(candidate => candidate.PinGuid == link.PinGuid);
                        if (targetPin is null)
                        {
                            continue;
                        }

                        GraphPinLink? reciprocal = targetPin.Links.FirstOrDefault(
                            candidate => candidate.NodeGuid == node.NodeGuid && candidate.PinGuid == pin.PinGuid);
                        if (reciprocal is null)
                        {
                            continue;
                        }

                        return new SymmetricLink(node, pin, link, targetNode, targetPin, reciprocal);
                    }
                }
            }
        }

        throw new InvalidOperationException("夹具中找不到成对的对称连线，无法构造连线删除变异");
    }

    private sealed record DisconnectedPair(GraphNode SourceNode, GraphPin SourcePin, GraphNode TargetNode, GraphPin TargetPin);

    private static DisconnectedPair FindDisconnectedNodes(GraphDocument document)
    {
        foreach (GraphInfo graph in document.Graphs)
        {
            List<GraphNode> nodes = graph.Nodes.Where(node => node.Pins.Count > 0).ToList();
            foreach (GraphNode source in nodes)
            {
                foreach (GraphNode target in nodes)
                {
                    if (ReferenceEquals(source, target) || source.NodeGuid == target.NodeGuid)
                    {
                        continue;
                    }

                    if (IsConnected(source, target) || IsConnected(target, source))
                    {
                        continue;
                    }

                    return new DisconnectedPair(source, source.Pins[0], target, target.Pins[0]);
                }
            }
        }

        throw new InvalidOperationException("夹具中找不到两个无连线的可连接节点，无法构造连线新增变异");
    }

    private static bool IsConnected(GraphNode from, GraphNode to)
        => from.Pins.Any(pin => pin.Links.Any(link => link.NodeGuid == to.NodeGuid));

    /// <summary>构造只含一张图的最小 GraphDocument（每个节点带 1 个 pin，用于验证整图计数口径）。</summary>
    private static GraphDocument BuildDocument(
        string graphName,
        string graphGuid,
        (string NodeGuid, string ExportName)[] nodes)
    {
        var graph = new GraphInfo { Name = graphName, GraphGuid = graphGuid };
        foreach ((string nodeGuid, string exportName) in nodes)
        {
            var node = new GraphNode
            {
                NodeGuid = nodeGuid,
                ExportName = exportName,
                ClassName = "K2Node_Test",
                Position = new GraphPosition { X = 0, Y = 0 },
            };
            node.Pins.Add(new GraphPin
            {
                PinGuid = nodeGuid,
                Name = "Then",
                Direction = GraphConstants.DirectionOutput,
            });
            graph.Nodes.Add(node);
        }

        var document = new GraphDocument();
        document.Graphs.Add(graph);
        return document;
    }
}

/// <summary>
/// 在临时目录复制真实夹具并做 1 处「同长度」字节变异（NodePosX int32 + delta），
/// 用于验证 GraphDiffEngine 对真实字节变化的检出。不依赖 artifacts/ 下的 POC mutant：
/// 位置由 UAssetAPI 的导出范围 + tagged property 布局现场定位（与 POC mutator 同一策略）。
/// </summary>
internal static class GraphByteMutator
{
    private const string PositionPropertyName = "NodePosX";

    public static (string MutantPath, string NodeGuid, int OldX, int NewX) MutateNodePosition(
        string sourceFixturePath, TemporaryDirectory temp, int delta)
    {
        GraphExtractionResult extracted = BlueprintGraphExtractor.Extract(sourceFixturePath, GraphTestData.Engine);
        var asset = new UAsset(sourceFixturePath, GraphTestData.Engine);
        byte[] original = File.ReadAllBytes(sourceFixturePath);

        foreach (GraphNode node in extracted.Document.Graphs.SelectMany(graph => graph.Nodes))
        {
            int exportIndex = FindExportIndex(asset, node.ExportName);
            if (exportIndex < 0)
            {
                continue;
            }

            if (asset.Exports[exportIndex] is not NormalExport export || export.Data is null)
            {
                continue;
            }

            IntPropertyData? positionProperty = export.Data
                .OfType<IntPropertyData>()
                .FirstOrDefault(property => property.Name?.ToString() == PositionPropertyName);
            if (positionProperty is null)
            {
                continue;
            }

            int oldX = positionProperty.Value;
            int newX = oldX + delta;
            if (newX == oldX)
            {
                continue;
            }

            long? valueOffset = LocateInt32Value(original, asset, export, positionProperty, oldX);
            if (valueOffset is null)
            {
                continue;
            }

            byte[] mutated = (byte[])original.Clone();
            BitConverter.GetBytes(newX).CopyTo(mutated, (int)valueOffset.Value);
            string mutantPath = temp.File("mutant-posx-" + Path.GetFileName(sourceFixturePath));
            File.WriteAllBytes(mutantPath, mutated);
            return (mutantPath, node.NodeGuid, oldX, newX);
        }

        throw new InvalidOperationException($"无法为夹具 {sourceFixturePath} 构造 NodePosX 字节变异副本");
    }

    private static long? LocateInt32Value(
        byte[] data, UAsset asset, NormalExport export, PropertyData positionProperty, int value)
    {
        long rangeStart = Math.Max(0, export.SerialOffset);
        long rangeEnd = Math.Min(data.Length, export.SerialOffset + export.SerialSize);
        if (rangeEnd - rangeStart < 4)
        {
            return null;
        }

        var propertyNames = new HashSet<string>(
            export.Data.Select(property => property.Name?.ToString() ?? string.Empty),
            StringComparer.Ordinal);
        int nameCount = asset.GetNameMapIndexList().Count;

        byte[] pattern = BitConverter.GetBytes(value);
        var candidates = new List<long>();
        for (long offset = rangeStart; offset <= rangeEnd - 4; offset++)
        {
            int index = (int)offset;
            if (data[index] != pattern[0] || data[index + 1] != pattern[1]
                || data[index + 2] != pattern[2] || data[index + 3] != pattern[3])
            {
                continue;
            }

            if (LooksLikePropertyTagFollows(data, index + 4, asset, nameCount, propertyNames))
            {
                candidates.Add(offset);
            }
        }

        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        // 同一 int32 值可能在导出数据里出现多次：NodePosX 后面通常紧跟 NodePosY / NodeGuid 等
        // 节点字段，用“紧随的 next tag 名字”消歧（与 POC mutator 的策略一致）。
        var preferred = candidates
            .Where(offset => ReadNameAtIndex(data, (int)offset + 4, asset, nameCount) is
                "NodePosY" or "NodeGuid" or "NodeWidth" or "NodeHeight" or "NodeComment")
            .ToList();
        if (preferred.Count == 1)
        {
            return preferred[0];
        }

        if (candidates.Count > 0)
        {
            // 多个候选且无法消歧：交给调用方尝试下一个节点，绝不猜测补丁位置。
            return null;
        }

        // 回退：FPropertyTag 头之后即属性值；验证值等于预期才采用。
        foreach (int headerSize in new[] { 25, 24 })
        {
            long fallback = positionProperty.Offset + headerSize;
            if (fallback >= 0 && fallback + 4 <= data.Length
                && BitConverter.ToInt32(data, (int)fallback) == value)
            {
                return fallback;
            }
        }

        return null;
    }

    private static bool LooksLikePropertyTagFollows(
        byte[] data, int offset, UAsset asset, int nameCount, HashSet<string> propertyNames)
    {
        if (offset + 24 > data.Length)
        {
            return false;
        }

        string name = ReadNameAtIndex(data, offset, asset, nameCount);
        string type = ReadNameAtIndex(data, offset + 8, asset, nameCount);
        if (name.Length == 0 || type.Length == 0)
        {
            return false;
        }

        if (name.Contains('<') || type.Contains('<'))
        {
            return false;
        }

        return propertyNames.Contains(name) && type.EndsWith("Property", StringComparison.Ordinal);
    }

    private static string ReadNameAtIndex(byte[] data, int offset, UAsset asset, int nameCount)
    {
        if (offset + 8 > data.Length)
        {
            return string.Empty;
        }

        int index = BitConverter.ToInt32(data, offset);
        int number = BitConverter.ToInt32(data, offset + 4);
        if (index < 0 || index >= nameCount || number != 0)
        {
            return string.Empty;
        }

        try
        {
            string name = asset.GetNameReference(index).ToString();
            return name == "None" ? string.Empty : name;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static int FindExportIndex(UAsset asset, string exportName)
    {
        for (int i = 0; i < asset.Exports.Count; i++)
        {
            if (asset.Exports[i]?.ObjectName?.ToString() == exportName)
            {
                return i;
            }
        }

        return -1;
    }
}