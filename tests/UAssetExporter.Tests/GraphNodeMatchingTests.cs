using UAssetExporter.BlueprintGraph;

namespace UAssetExporter.Tests;

/// <summary>
/// R2 图 diff 节点多趟匹配回归测试（<see cref="GraphDiffEngine"/> 的
/// nodeGuid → exportName → className+position → className+title）。
/// <para>
/// 背景：R1 后真实资产重存会让 nodeGuid 与导出名（<c>K2Node_CallFunction_4</c> → <c>_7</c>）
/// 同时漂移，旧实现按 GUID / 导出名两趟匹配会把这些「同一节点」误判为 nodesAdded/nodesRemoved。
/// 本文件用合成 <see cref="GraphDocument"/> 对逐趟覆盖匹配优先级与兜底，并守住「真实节点增删仍被检出」。
/// </para>
/// </summary>
public class GraphNodeMatchingTests
{
    // ------------------------------------------------------------------
    // 第 3 趟：className + position（GUID 与导出名同时漂移）
    // ------------------------------------------------------------------

    [Fact]
    public void GuidAndExportNameDrift_SameClassAndPosition_ProducesNoNodeAddRemove()
    {
        GraphDocument baseDocument = Document(
            Node(
                "11111111-1111-1111-1111-111111111111", "K2Node_Event_0", "K2Node_Event", "Event BeginPlay",
                100, 200, Pin("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", "then", GraphConstants.DirectionOutput,
                    Link("22222222-2222-2222-2222-222222222222", "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"))),
            Node(
                "22222222-2222-2222-2222-222222222222", "K2Node_CallFunction_1", "K2Node_CallFunction", "Print String",
                300, 400, Pin("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", "execute", GraphConstants.DirectionInput,
                    Link("11111111-1111-1111-1111-111111111111", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"))));

        // 重存：所有 GUID / 导出名都变了，但节点类型与位置不变。
        GraphDocument mineDocument = Document(
            Node(
                "33333333-3333-3333-3333-333333333333", "K2Node_Event_7", "K2Node_Event", "Event BeginPlay",
                100, 200, Pin("cccccccc-cccc-cccc-cccc-cccccccccccc", "then", GraphConstants.DirectionOutput,
                    Link("44444444-4444-4444-4444-444444444444", "dddddddd-dddd-dddd-dddd-dddddddddddd"))),
            Node(
                "44444444-4444-4444-4444-444444444444", "K2Node_CallFunction_9", "K2Node_CallFunction", "Print String",
                300, 400, Pin("dddddddd-dddd-dddd-dddd-dddddddddddd", "execute", GraphConstants.DirectionInput,
                    Link("33333333-3333-3333-3333-333333333333", "cccccccc-cccc-cccc-cccc-cccccccccccc"))));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(0, result.Summary.NodesAdded);
        Assert.Equal(0, result.Summary.NodesRemoved);
        Assert.Equal(0, result.Summary.GraphsAdded);
        Assert.Equal(0, result.Summary.GraphsRemoved);
        Assert.Equal(0, result.Summary.LinksAdded);
        Assert.Equal(0, result.Summary.LinksRemoved);
        Assert.Equal(0, result.Summary.NodesLinkChanged);
        Assert.False(result.HasChanges, "2 个节点应通过 className+position 配对，不产生伪 nodesAdded/Removed");
        Assert.Equal(0, result.Summary.TotalChanges);

        // ExportName 是 display-only：仅导出名漂移计入既有噪声口径（不参与 HasChanges）。
        Assert.Equal(2, result.Summary.NoiseNameOnly);
    }

    // ------------------------------------------------------------------
    // 第 4 趟：className + title（位置也漂移的最后兜底）
    // ------------------------------------------------------------------

    [Fact]
    public void GuidExportNameAndPositionDrift_SameClassAndTitle_MatchesByTitleFallback()
    {
        GraphDocument baseDocument = Document(
            Node("11111111-1111-1111-1111-111111111111", "K2Node_Event_0", "K2Node_Event", "Event BeginPlay", 100, 200),
            Node("22222222-2222-2222-2222-222222222222", "K2Node_CallFunction_1", "K2Node_CallFunction", "Print String", 300, 400));

        // GUID / 导出名 / 位置全部漂移，只剩 className+title 可对齐。
        GraphDocument mineDocument = Document(
            Node("33333333-3333-3333-3333-333333333333", "K2Node_Event_7", "K2Node_Event", "Event BeginPlay", 500, 600),
            Node("44444444-4444-4444-4444-444444444444", "K2Node_CallFunction_9", "K2Node_CallFunction", "Print String", 700, 800));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(0, result.Summary.NodesAdded);
        Assert.Equal(0, result.Summary.NodesRemoved);
        // 配对后位置差异按既有口径计入 nodesPositionChanged（真实差异），而不是新增/删除节点。
        Assert.Equal(2, result.Summary.NodesPositionChanged);
        Assert.Equal(2, result.Summary.NoisePositionOnly);
        Assert.Equal(2, result.Summary.TotalChanges);
        Assert.True(result.HasChanges);
        Assert.Empty(result.Warnings);
    }

    // ------------------------------------------------------------------
    // 第 1 / 2 趟：GUID 优先、exportName 次之（不会被后两趟抢走）
    // ------------------------------------------------------------------

    [Fact]
    public void StableGuid_TakesPriority_AndExportNameDriftStaysDisplayOnlyNoise()
    {
        GraphDocument baseDocument = Document(
            Node("11111111-1111-1111-1111-111111111111", "K2Node_Event_0", "K2Node_Event", "Event BeginPlay", 100, 200));
        GraphDocument mineDocument = Document(
            Node("11111111-1111-1111-1111-111111111111", "K2Node_Event_42", "K2Node_Event", "Event BeginPlay", 100, 200));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.False(result.HasChanges);
        Assert.Equal(0, result.Summary.NodesAdded);
        Assert.Equal(0, result.Summary.NodesRemoved);
        Assert.Equal(1, result.Summary.NoiseNameOnly);
    }

    [Fact]
    public void MissingGuid_MatchesByExportNamePass_WithoutNodeAddRemove()
    {
        // GUID 缺失（空）时该节点不参与第 1 趟；class+position 与 class+title 都不匹配，
        // 只有 exportName 相同，因此只能走第 2 趟。
        GraphDocument baseDocument = Document(
            Node(string.Empty, "K2Node_Event_0", "K2Node_Event", "Base Title", 100, 200));
        GraphDocument mineDocument = Document(
            Node(string.Empty, "K2Node_Event_0", "K2Node_Event", "Mine Title", 500, 600));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(0, result.Summary.NodesAdded);
        Assert.Equal(0, result.Summary.NodesRemoved);
        Assert.Equal(1, result.Summary.NodesPositionChanged);
        Assert.Equal(1, result.Summary.TotalChanges);
    }

    // ------------------------------------------------------------------
    // 真实节点增删不得被多趟兜底吞掉
    // ------------------------------------------------------------------

    [Fact]
    public void RealNodeAdditionAndRemoval_AreStillDetected()
    {
        GraphDocument baseDocument = Document(
            Node("11111111-1111-1111-1111-111111111111", "K2Node_Event_0", "K2Node_Event", "Event BeginPlay", 0, 0),
            Node("22222222-2222-2222-2222-222222222222", "K2Node_Branch_1", "K2Node_Branch", "Branch", 10, 10));

        // 删除 Branch，新增 IfThenElse（类型/标题/位置都与被删节点不同）。
        GraphDocument mineDocument = Document(
            Node("11111111-1111-1111-1111-111111111111", "K2Node_Event_0", "K2Node_Event", "Event BeginPlay", 0, 0),
            Node("33333333-3333-3333-3333-333333333333", "K2Node_IfThenElse_2", "K2Node_IfThenElse", "If Then Else", 20, 20));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.True(result.HasChanges);
        Assert.Equal(1, result.Summary.NodesAdded);
        Assert.Equal(1, result.Summary.NodesRemoved);
        Assert.Equal(0, result.Summary.NodesPositionChanged);
        Assert.Equal(0, result.Summary.NoiseNameOnly);
        Assert.Equal(2, result.Summary.TotalChanges);
    }

    [Fact]
    public void SameClassSameTitleDuplicateNodes_ArePairedByBaseOrder()
    {
        // 兜底身份（className+title）不唯一时按 base 出现顺序配对：同类型同标题的两个节点
        // 即使 GUID 漂移，也不应退化成 nodesAdded/nodesRemoved。
        GraphDocument baseDocument = Document(
            Node("11111111-1111-1111-1111-111111111111", "K2Node_Comment_0", "K2Node_Comment", "Comment", 100, 100),
            Node("22222222-2222-2222-2222-222222222222", "K2Node_Comment_1", "K2Node_Comment", "Comment", 200, 200));
        GraphDocument mineDocument = Document(
            Node("33333333-3333-3333-3333-333333333333", "K2Node_Comment_7", "K2Node_Comment", "Comment", 300, 300),
            Node("44444444-4444-4444-4444-444444444444", "K2Node_Comment_8", "K2Node_Comment", "Comment", 400, 400));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(0, result.Summary.NodesAdded);
        Assert.Equal(0, result.Summary.NodesRemoved);
        Assert.Equal(2, result.Summary.NodesPositionChanged);
        Assert.Equal(2, result.Summary.TotalChanges);
        // base 侧重复兜底身份保留 warning（不参与 HasChanges）；配对仍按 base 出现顺序确定性完成。
        Assert.Contains(result.Warnings,
            warning => warning.Message.Contains("重复节点身份", StringComparison.Ordinal)
                       && warning.Message.Contains("classtitle:", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------
    // 合成 GraphDocument 辅助
    // ------------------------------------------------------------------

    private static GraphDocument Document(params GraphNode[] nodes)
    {
        var graph = new GraphInfo
        {
            Name = "EventGraph",
            ClassName = "EdGraph",
            GraphGuid = "99999999-9999-9999-9999-999999999999",
        };
        graph.Nodes.AddRange(nodes);

        var document = new GraphDocument
        {
            AssetPath = "/Game/Test/BP_Synthetic",
            FileName = "BP_Synthetic.uasset",
        };
        document.Graphs.Add(graph);
        return document;
    }

    private static GraphNode Node(
        string nodeGuid,
        string exportName,
        string className,
        string title,
        int x,
        int y,
        params GraphPin[] pins)
    {
        var node = new GraphNode
        {
            NodeGuid = nodeGuid,
            ExportName = exportName,
            ClassName = className,
            Title = title,
            Position = new GraphPosition { X = x, Y = y },
            Size = new GraphSize { W = 0, H = 0 },
        };
        node.Pins.AddRange(pins);
        return node;
    }

    private static GraphPin Pin(string pinGuid, string name, string direction, params GraphPinLink[] links)
    {
        var pin = new GraphPin
        {
            PinGuid = pinGuid,
            Name = name,
            FriendlyName = name,
            Direction = direction,
            Category = "exec",
            SubCategory = string.Empty,
            ContainerType = string.Empty,
            DefaultValue = string.Empty,
            DefaultObject = string.Empty,
        };
        pin.Links.AddRange(links);
        return pin;
    }

    private static GraphPinLink Link(string nodeGuid, string pinGuid)
    {
        return new GraphPinLink { NodeGuid = nodeGuid, PinGuid = pinGuid };
    }
}