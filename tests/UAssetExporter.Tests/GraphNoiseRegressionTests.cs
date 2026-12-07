using System.Text.Json;
using System.Text.RegularExpressions;
using UAssetExporter.BlueprintGraph;

namespace UAssetExporter.Tests;

/// <summary>
/// R1 蓝图 diff 噪声治理回归测试（task-13 §1）：用合成 <see cref="GraphDocument"/>（不依赖真实夹具）
/// 锁定 7 类噪声分类口径，并同时锁定「真实改动不被吞」：
/// <list type="bullet">
/// <item>exportName 漂移（nodeGuid 相同）→ 不算 propertyChanged，只计入 NoiseNameOnly；</item>
/// <item>pin GUID 漂移但 name+direction 相同 → 不算 pinsAdded/Removed；</item>
/// <item>连线双方 GUID 全漂移、逻辑拓扑不变 → linksAdded/linksRemoved = 0；</item>
/// <item>pin defaultValue/defaultObject 的 ""↔"None"、数值文本 "0"↔"0.000000" 归一化等价；</item>
/// <item>pin 显示元数据（friendlyName/isHidden/isNotConnectable）差异 → 只计入 NoisePinMetadataOnly；</item>
/// <item>仅位置变化 → NodesPositionChanged=1 且 NoisePositionOnly=1；</item>
/// <item>CustomPinProperties 数组重排不算差异、元素增删/重复度变化仍是真实差异；</item>
/// <item>真实 pin 值变化、真实 pin 增删、真实连线删除、真实节点增删仍被检出。</item>
/// </list>
/// 不变量：R1 三个噪声计数不参与 HasChanges/TotalChanges（见 GraphContracts.GraphDiffSummary）。
/// </summary>
public class GraphNoiseRegressionTests
{
    // 合成节点 / pin 的稳定 GUID（nodeGuid 相同即视为同一节点；pin GUID 仅用于匹配，不参与语义比较）。
    private const string NodeA = "aaaaaaaa-0000-4000-8000-00000000000a";
    private const string NodeB = "bbbbbbbb-0000-4000-8000-00000000000b";
    private const string NodeC = "cccccccc-0000-4000-8000-00000000000c";

    private const string PinA = "11111111-0000-4000-8000-000000000011";
    private const string PinB = "22222222-0000-4000-8000-000000000021";
    private const string PinC = "33333333-0000-4000-8000-000000000031";

    private const string DriftedPinA = "11111111-0000-4000-8000-000000000012";
    private const string DriftedPinB = "22222222-0000-4000-8000-000000000022";
    private const string DriftedPinC = "33333333-0000-4000-8000-000000000032";

    private const string LinkedEventPinGuid = "44444444-0000-4000-8000-000000000041";
    private const string LinkedCallInputPinGuid = "55555555-0000-4000-8000-000000000051";
    private const string LinkedCallOutputPinGuid = "66666666-0000-4000-8000-000000000061";

    // ------------------------------------------------------------------
    // 1) exportName 漂移：display-only，不产生 propertyChanged
    // ------------------------------------------------------------------

    [Fact]
    public void ExportNameDrift_IsNameOnlyNoise_NotAPropertyChange()
    {
        GraphDocument baseDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput),
            CreatePin(PinB, "then", GraphConstants.DirectionOutput)));
        GraphDocument mineDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_7", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput),
            CreatePin(PinB, "then", GraphConstants.DirectionOutput)));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        // ExportName 是导出表对象名（重存会漂移）：不得计入 propertyChanged 或任何 legacy 计数。
        Assert.Equal(0, result.Summary.NodesPropertyChanged);
        Assert.False(result.HasChanges);
        Assert.Equal(0, result.Summary.TotalChanges);
        AssertNoise(result.Summary, positionOnly: 0, nameOnly: 1, pinMetadataOnly: 0);
    }

    // ------------------------------------------------------------------
    // 2) pin GUID 漂移：name+direction 兜底匹配，不算 pinsAdded/Removed
    // ------------------------------------------------------------------

    [Fact]
    public void PinGuidDrift_SameNameAndDirection_DoesNotLookLikePinAddRemove()
    {
        GraphDocument baseDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput),
            CreatePin(PinB, "then", GraphConstants.DirectionOutput)));
        GraphDocument mineDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(DriftedPinA, "execute", GraphConstants.DirectionInput),
            CreatePin(DriftedPinB, "then", GraphConstants.DirectionOutput)));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(0, result.Summary.PinsAdded);
        Assert.Equal(0, result.Summary.PinsRemoved);
        Assert.Equal(0, result.Summary.PinsChanged);
        Assert.Equal(0, result.Summary.NodesPinChanged);
        Assert.False(result.HasChanges);
        AssertNoise(result.Summary, positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0);
    }

    // ------------------------------------------------------------------
    // 3) 连线双方 GUID 全漂移、逻辑拓扑不变：linksAdded/linksRemoved = 0
    // ------------------------------------------------------------------

    [Fact]
    public void LinkGuidDrift_LogicalTopologyUnchanged_ProducesNoLinkDiff()
    {
        GraphDocument baseDocument = CreateLinkedDocument();
        GraphDocument mineDocument = CreateLinkedDocument(
            eventOutputPinGuid: DriftedPinA,
            callInputPinGuid: DriftedPinB,
            callOutputPinGuid: DriftedPinC);

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(0, result.Summary.LinksAdded);
        Assert.Equal(0, result.Summary.LinksRemoved);
        Assert.Equal(0, result.Summary.NodesLinkChanged);
        Assert.False(result.HasChanges);
        Assert.Equal(0, result.Summary.TotalChanges);
        AssertNoise(result.Summary, positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0);
        Assert.Empty(result.Warnings);
    }

    // ------------------------------------------------------------------
    // 4) 引脚值归一化：""/"None" 等价，纯数值文本按数值等价
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("", "None")]
    [InlineData("None", "")]
    [InlineData("0", "0.000000")]
    [InlineData("1.0", "1")]
    [InlineData("1e3", "1000")]
    [InlineData(" 0 ", "0")]
    public void EquivalentPinValueTexts_ProduceNoSemanticDiff(string baseText, string mineText)
    {
        // defaultValue 与 defaultObject 共用同一归一化口径（""/"None" 等价、纯数值文本按数值比较）。
        GraphDocument baseDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "Value", GraphConstants.DirectionInput, baseText, baseText)));
        GraphDocument mineDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "Value", GraphConstants.DirectionInput, mineText, mineText)));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(0, result.Summary.PinsChanged);
        Assert.Equal(0, result.Summary.NodesPinChanged);
        Assert.False(result.HasChanges);
        AssertNoise(result.Summary, positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0);
    }

    [Theory]
    [InlineData("", "1")]
    [InlineData("1", "0")]
    [InlineData("25", "10")]
    [InlineData("0", "0.5")]
    public void RealPinValueChange_IsStillDetected_AndNotClassifiedAsNoise(string baseText, string mineText)
    {
        GraphDocument baseDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "Value", GraphConstants.DirectionInput, baseText)));
        GraphDocument mineDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "Value", GraphConstants.DirectionInput, mineText)));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        // 真实语义变化：pin changed + 节点 pinChanged（口径与 POC 一致），不得归入任何噪声类别。
        Assert.Equal(1, result.Summary.PinsChanged);
        Assert.Equal(1, result.Summary.NodesPinChanged);
        Assert.Equal(2, result.Summary.TotalChanges);
        Assert.True(result.HasChanges);
        AssertNoise(result.Summary, positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0);
    }

    // ------------------------------------------------------------------
    // 5) pin 显示元数据差异：只计入 NoisePinMetadataOnly
    // ------------------------------------------------------------------

    [Fact]
    public void PinDisplayMetadataOnly_IsPinMetadataNoise()
    {
        GraphDocument baseDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput)));
        GraphDocument mineDocument = GraphTestData.CloneDocument(baseDocument);
        GraphPin minePin = FindPin(FindNode(mineDocument, NodeA), "execute");
        minePin.FriendlyName = "Execute (deprecated)";
        minePin.IsHidden = true;
        minePin.IsNotConnectable = true;

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        // 显示元数据不参与语义 pin 比较：无 legacy 计数，只归入 pin 元数据噪声。
        Assert.Equal(0, result.Summary.PinsChanged);
        Assert.Equal(0, result.Summary.NodesPinChanged);
        Assert.Equal(0, result.Summary.NodesPropertyChanged);
        Assert.False(result.HasChanges);
        Assert.Equal(0, result.Summary.TotalChanges);
        AssertNoise(result.Summary, positionOnly: 0, nameOnly: 0, pinMetadataOnly: 1);
    }

    [Fact]
    public void PinTypeCategoryChange_IsSemanticChange()
    {
        // Category/SubCategory 来自 UEdGraphPin.PinType（类型类别），pin 类型变化必须是真实改动。
        GraphDocument baseDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "Value", GraphConstants.DirectionInput)));
        GraphDocument mineDocument = GraphTestData.CloneDocument(baseDocument);
        GraphPin minePin = FindPin(FindNode(mineDocument, NodeA), "Value");
        minePin.Category = "Flow Control";
        minePin.SubCategory = "Advanced";

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(1, result.Summary.PinsChanged);
        Assert.Equal(1, result.Summary.NodesPinChanged);
        Assert.True(result.HasChanges);
        AssertNoise(result.Summary, positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0);
    }

    // ------------------------------------------------------------------
    // 6) 位置-only（以及位置 + display-only 名称漂移）
    // ------------------------------------------------------------------

    [Fact]
    public void PositionOnly_IsCountedAsPositionNoise()
    {
        GraphDocument baseDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput)));
        GraphDocument mineDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 237, 189,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput)));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(1, result.Summary.NodesPositionChanged);
        Assert.Equal(1, result.Summary.TotalChanges);
        Assert.True(result.HasChanges, "位置变化仍是 raw 差异（exit 语义不变）");
        Assert.Equal(0, result.Summary.NodesPropertyChanged);
        Assert.Equal(0, result.Summary.NodesPinChanged);
        Assert.Equal(0, result.Summary.NodesLinkChanged);
        AssertNoise(result.Summary, positionOnly: 1, nameOnly: 0, pinMetadataOnly: 0);
    }

    [Fact]
    public void PositionAndExportNameDrift_IsAttributedToPositionNoiseOnly()
    {
        GraphDocument baseDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput)));
        GraphDocument mineDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_7", "K2Node_CallFunction", 140, 260,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput)));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        // 一个匹配节点最多归入一类噪声：位置变化优先，display-only 的 ExportName 差异不再单独计数。
        Assert.Equal(1, result.Summary.NodesPositionChanged);
        Assert.Equal(1, result.Summary.TotalChanges);
        AssertNoise(result.Summary, positionOnly: 1, nameOnly: 0, pinMetadataOnly: 0);
    }

    // ------------------------------------------------------------------
    // 7) CustomPinProperties 按集合（多重集）比较
    // ------------------------------------------------------------------

    [Fact]
    public void CustomPinPropertiesReordered_ProducesNoDiff()
    {
        GraphDocument baseDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput)));
        GraphDocument mineDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput)));
        FindNode(baseDocument, NodeA).Properties["CustomPinProperties"] =
            CreatePinProperties("ShoulderLOffset", "ShoulderROffset");
        FindNode(mineDocument, NodeA).Properties["CustomPinProperties"] =
            CreatePinProperties("ShoulderROffset", "ShoulderLOffset");

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(0, result.Summary.NodesPropertyChanged);
        Assert.False(result.HasChanges);
        AssertNoise(result.Summary, positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0);
    }

    [Fact]
    public void CustomPinPropertiesReordered_AfterJsonRoundTrip_ProducesNoDiff()
    {
        // JSON 往返后 Properties 值会变成 JsonElement（报告/持久化路径）：集合比较也必须稳定。
        GraphDocument document = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput)));
        FindNode(document, NodeA).Properties["CustomPinProperties"] =
            CreatePinProperties("ShoulderLOffset", "ShoulderROffset");

        GraphDocument baseDocument = GraphTestData.CloneDocument(document);
        GraphDocument mineDocument = GraphTestData.CloneDocument(document);
        FindNode(mineDocument, NodeA).Properties["CustomPinProperties"] =
            JsonSerializer.SerializeToElement(CreatePinProperties("ShoulderROffset", "ShoulderLOffset"));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(0, result.Summary.NodesPropertyChanged);
        Assert.False(result.HasChanges);
        AssertNoise(result.Summary, positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0);
    }

    [Fact]
    public void CustomPinPropertiesElementAddedOrRemoved_IsARealPropertyChange()
    {
        GraphDocument baseDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput)));
        GraphDocument mineDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput)));
        FindNode(baseDocument, NodeA).Properties["CustomPinProperties"] =
            CreatePinProperties("ShoulderLOffset", "ShoulderROffset");
        FindNode(mineDocument, NodeA).Properties["CustomPinProperties"] =
            CreatePinProperties("ShoulderLOffset", "ShoulderROffset", "ElbowOffset");

        GraphDiffResult added = GraphDiffEngine.Compare(baseDocument, mineDocument);
        Assert.Equal(1, added.Summary.NodesPropertyChanged);
        Assert.Equal(1, added.Summary.TotalChanges);
        Assert.True(added.HasChanges, "CustomPinProperties 元素新增是真实差异（ABP 真实改动口径）");
        AssertNoise(added.Summary, positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0);

        GraphDiffResult removed = GraphDiffEngine.Compare(mineDocument, baseDocument);
        Assert.Equal(1, removed.Summary.NodesPropertyChanged);
        Assert.True(removed.HasChanges, "CustomPinProperties 元素删除同样不得被吞");
    }

    [Fact]
    public void CustomPinPropertiesDuplicateMultiplicityChanged_IsARealPropertyChange()
    {
        // 多重集语义：元素总个数不变但重复次数变化，仍必须报告为真实差异。
        GraphDocument baseDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput)));
        GraphDocument mineDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput)));
        FindNode(baseDocument, NodeA).Properties["CustomPinProperties"] =
            CreatePinProperties("Stable", "Stable", "Reordered");
        FindNode(mineDocument, NodeA).Properties["CustomPinProperties"] =
            CreatePinProperties("Stable", "Reordered", "Reordered");

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(1, result.Summary.NodesPropertyChanged);
        Assert.True(result.HasChanges);
    }

    // ------------------------------------------------------------------
    // 噪声与真实改动的组合口径 + 真实改动不被吞
    // ------------------------------------------------------------------

    [Fact]
    public void AllThreeNoiseKinds_AreAttributedIndependently()
    {
        GraphDocument baseDocument = CreateDocument(
            CreateNode(NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
                CreatePin(PinA, "execute", GraphConstants.DirectionInput)),
            CreateNode(NodeB, "K2Node_CallFunction_5", "K2Node_CallFunction", 300, 200,
                CreatePin(PinB, "execute", GraphConstants.DirectionInput)),
            CreateNode(NodeC, "K2Node_CallFunction_6", "K2Node_CallFunction", 500, 200,
                CreatePin(PinC, "execute", GraphConstants.DirectionInput)));
        GraphDocument mineDocument = CreateDocument(
            CreateNode(NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 137, 200,
                CreatePin(PinA, "execute", GraphConstants.DirectionInput)),
            CreateNode(NodeB, "K2Node_CallFunction_9", "K2Node_CallFunction", 300, 200,
                CreatePin(PinB, "execute", GraphConstants.DirectionInput)),
            CreateNode(NodeC, "K2Node_CallFunction_6", "K2Node_CallFunction", 500, 200,
                CreatePin(PinC, "execute", GraphConstants.DirectionInput)));
        FindPin(FindNode(mineDocument, NodeC), "execute").FriendlyName = "Execute";

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(1, result.Summary.NodesPositionChanged);
        Assert.Equal(1, result.Summary.TotalChanges);
        Assert.Equal(0, result.Summary.NodesPropertyChanged);
        Assert.Equal(0, result.Summary.NodesPinChanged);
        Assert.Equal(0, result.Summary.NodesLinkChanged);
        AssertNoise(result.Summary, positionOnly: 1, nameOnly: 1, pinMetadataOnly: 1);
    }

    [Fact]
    public void NoiseAttribution_DoesNotMaskRealChangesInSiblingNodes()
    {
        GraphDocument baseDocument = CreateDocument(
            CreateNode(NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
                CreatePin(PinA, "execute", GraphConstants.DirectionInput)),
            CreateNode(NodeB, "K2Node_CallFunction_5", "K2Node_CallFunction", 300, 200,
                CreatePin(PinB, "Value", GraphConstants.DirectionInput, "0")));
        GraphDocument mineDocument = CreateDocument(
            CreateNode(NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
                CreatePin(PinA, "execute", GraphConstants.DirectionInput)),
            CreateNode(NodeB, "K2Node_CallFunction_5", "K2Node_CallFunction", 300, 200,
                CreatePin(PinB, "Value", GraphConstants.DirectionInput, "25")));
        FindPin(FindNode(mineDocument, NodeA), "execute").FriendlyName = "Execute";

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(1, result.Summary.PinsChanged);
        Assert.Equal(1, result.Summary.NodesPinChanged);
        Assert.Equal(2, result.Summary.TotalChanges);
        Assert.True(result.HasChanges);
        AssertNoise(result.Summary, positionOnly: 0, nameOnly: 0, pinMetadataOnly: 1);
    }

    [Fact]
    public void RealPinAddition_IsStillDetected()
    {
        GraphDocument baseDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput)));
        GraphDocument mineDocument = CreateDocument(CreateNode(
            NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
            CreatePin(PinA, "execute", GraphConstants.DirectionInput),
            CreatePin(PinB, "bEnabled", GraphConstants.DirectionInput)));

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        Assert.Equal(1, result.Summary.PinsAdded);
        Assert.Equal(0, result.Summary.PinsRemoved);
        Assert.Equal(1, result.Summary.NodesPinChanged);
        Assert.Equal(2, result.Summary.TotalChanges);
        Assert.True(result.HasChanges, "真实引脚新增不得被吞（ABP ControlRig 真实改动口径）");
        AssertNoise(result.Summary, positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0);
    }

    [Fact]
    public void RealLinkRemoval_IsStillDetected()
    {
        GraphDocument baseDocument = CreateLinkedDocument();
        GraphDocument mineDocument = GraphTestData.CloneDocument(baseDocument);
        FindPin(FindNode(mineDocument, NodeA), "Then").Links.Clear();
        FindPin(FindNode(mineDocument, NodeB), "execute").Links.Clear();

        GraphDiffResult result = GraphDiffEngine.Compare(baseDocument, mineDocument);

        // 无向逻辑边口径：双向两条记录删掉后只计 1 条 link removed；两端节点各计一次连线变化。
        Assert.Equal(1, result.Summary.LinksRemoved);
        Assert.Equal(0, result.Summary.LinksAdded);
        Assert.Equal(2, result.Summary.NodesLinkChanged);
        Assert.Equal(3, result.Summary.TotalChanges);
        Assert.True(result.HasChanges, "真实连线删除不得被吞");
        AssertNoise(result.Summary, positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0);
    }

    [Fact]
    public void RealNodeAddAndRemove_AreStillDetected()
    {
        GraphDocument baseDocument = CreateDocument(
            CreateNode(NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
                CreatePin(PinA, "execute", GraphConstants.DirectionInput)),
            CreateNode(NodeB, "K2Node_CallFunction_5", "K2Node_CallFunction", 300, 200,
                CreatePin(PinB, "execute", GraphConstants.DirectionInput)));
        GraphDocument addedDocument = CreateDocument(
            CreateNode(NodeA, "K2Node_CallFunction_4", "K2Node_CallFunction", 100, 200,
                CreatePin(PinA, "execute", GraphConstants.DirectionInput)),
            CreateNode(NodeB, "K2Node_CallFunction_5", "K2Node_CallFunction", 300, 200,
                CreatePin(PinB, "execute", GraphConstants.DirectionInput)),
            CreateNode(NodeC, "K2Node_CallFunction_6", "K2Node_CallFunction", 500, 200,
                CreatePin(PinC, "execute", GraphConstants.DirectionInput)));

        GraphDiffResult added = GraphDiffEngine.Compare(baseDocument, addedDocument);
        Assert.Equal(1, added.Summary.NodesAdded);
        Assert.Equal(0, added.Summary.NodesRemoved);
        Assert.Equal(1, added.Summary.TotalChanges);
        Assert.True(added.HasChanges, "真实节点新增不得被吞");
        AssertNoise(added.Summary, positionOnly: 0, nameOnly: 0, pinMetadataOnly: 0);

        GraphDiffResult removed = GraphDiffEngine.Compare(addedDocument, baseDocument);
        Assert.Equal(1, removed.Summary.NodesRemoved);
        Assert.Equal(0, removed.Summary.NodesAdded);
        Assert.Equal(1, removed.Summary.TotalChanges);
        Assert.True(removed.HasChanges, "真实节点删除不得被吞");
    }

    // ------------------------------------------------------------------
    // 合成 GraphDocument 构造辅助
    // ------------------------------------------------------------------

    private static GraphDocument CreateDocument(params GraphNode[] nodes)
    {
        var graph = new GraphInfo
        {
            Name = "EventGraph",
            ClassName = "EdGraph",
            GraphGuid = "99999999-0000-4000-8000-000000000099",
        };
        graph.Nodes.AddRange(nodes);

        var document = new GraphDocument
        {
            AssetPath = "/Game/Tests/BP_NoiseRegression",
            FileName = "BP_NoiseRegression.uasset",
            EngineVersion = "5.6",
        };
        document.Graphs.Add(graph);
        return document;
    }

    private static GraphNode CreateNode(
        string nodeGuid,
        string exportName,
        string className,
        int x,
        int y,
        params GraphPin[] pins)
    {
        var node = new GraphNode
        {
            NodeGuid = nodeGuid,
            ExportName = exportName,
            ClassName = className,
            Position = new GraphPosition { X = x, Y = y },
        };
        node.Pins.AddRange(pins);
        return node;
    }

    private static GraphPin CreatePin(
        string pinGuid,
        string name,
        string direction,
        string defaultValue = "",
        string defaultObject = "")
    {
        return new GraphPin
        {
            PinGuid = pinGuid,
            Name = name,
            Direction = direction,
            DefaultValue = defaultValue,
            DefaultObject = defaultObject,
        };
    }

    /// <summary>造一条「事件节点 → 函数节点」的对称连线（双向各 1 条 link 记录，与真实解码产物一致）。</summary>
    private static GraphDocument CreateLinkedDocument(
        string eventNodeGuid = NodeA,
        string eventOutputPinGuid = LinkedEventPinGuid,
        string callNodeGuid = NodeB,
        string callInputPinGuid = LinkedCallInputPinGuid,
        string callOutputPinGuid = LinkedCallOutputPinGuid)
    {
        GraphNode eventNode = CreateNode(eventNodeGuid, "K2Node_Event_0", "K2Node_Event", 0, 0);
        GraphPin eventOutputPin = CreatePin(eventOutputPinGuid, "Then", GraphConstants.DirectionOutput);
        eventNode.Pins.Add(eventOutputPin);

        GraphNode callNode = CreateNode(callNodeGuid, "K2Node_CallFunction_0", "K2Node_CallFunction", 300, 0);
        GraphPin callInputPin = CreatePin(callInputPinGuid, "execute", GraphConstants.DirectionInput);
        GraphPin callOutputPin = CreatePin(callOutputPinGuid, "then", GraphConstants.DirectionOutput);
        callNode.Pins.Add(callInputPin);
        callNode.Pins.Add(callOutputPin);

        eventOutputPin.Links.Add(new GraphPinLink { NodeGuid = callNodeGuid, PinGuid = callInputPinGuid });
        callInputPin.Links.Add(new GraphPinLink { NodeGuid = eventNodeGuid, PinGuid = eventOutputPinGuid });
        return CreateDocument(eventNode, callNode);
    }

    private static GraphNode FindNode(GraphDocument document, string nodeGuid)
    {
        return document.Graphs.SelectMany(graph => graph.Nodes).Single(node => node.NodeGuid == nodeGuid);
    }

    private static GraphPin FindPin(GraphNode node, string pinName)
    {
        return node.Pins.Single(pin => pin.Name == pinName);
    }

    /// <summary>合成 CustomPinProperties 数组元素（结构化对象，模拟 UE 的 pin 配置 struct）。</summary>
    private static List<Dictionary<string, object?>> CreatePinProperties(params string[] propertyNames)
    {
        return propertyNames.Select(name => new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["PropertyName"] = name,
            ["bVisible"] = true,
        }).ToList();
    }

    private static void AssertNoise(GraphDiffSummary summary, int positionOnly, int nameOnly, int pinMetadataOnly)
    {
        Assert.Equal(positionOnly, summary.NoisePositionOnly);
        Assert.Equal(nameOnly, summary.NoiseNameOnly);
        Assert.Equal(pinMetadataOnly, summary.NoisePinMetadataOnly);
    }
}