using System.Text.Json;
using System.Text.RegularExpressions;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.UnrealTypes;
using UAssetExporter.BlueprintGraph;
using UAssetExporter.BlueprintGraph.Render;
using UAssetExporter.Diff;
using UAssetExporter.Exporters;

namespace UAssetExporter.Tests;

/// <summary>
/// ABP 动画状态机图与语义 diff 回归测试。
/// <para>
/// 背景：AnimBlueprint 的动画图（AnimationGraph / AnimationStateGraph / AnimationStateMachineGraph /
/// AnimationTransitionGraph）节点类不在 K2Node* / EdGraphNode 规则内，过渡连线（from→to）只存在于
/// 节点 Extras 的 UEdGraphPin 块里，旧导出只能看到 "ExtrasHash changed" 噪声。
/// </para>
/// <para>
/// 夹具：tests/fixtures/ABP_10001_old.uasset（旧版本）与 ABP_10001_new.uasset（新版本），合计约 2.2MB。
/// 受控变异（过渡 pin 块互换 / 状态位置移动）在测试内用 UAssetAPI load+modify+Write 生成到
/// artifacts/tmp/xunit，不修改夹具本体、不新增变异夹具。
/// </para>
/// </summary>
public class AnimGraphTests
{
    private const string OldFixture = "ABP_10001_old.uasset";
    private const string NewFixture = "ABP_10001_new.uasset";

    private static readonly EngineVersion Engine = EngineVersion.VER_UE5_6;

    private const string AnimStateMachineGraphClass = "AnimationStateMachineGraph";
    private const string AnimStateNodeClass = "AnimStateNode";
    private const string AnimStateTransitionNodeClass = "AnimStateTransitionNode";

    /// <summary>图提取结果只读共享（单个测试文件内按需一次提取；xunit 同一类内测试串行）。</summary>
    private static readonly Lazy<GraphExtractionResult> OldGraph = new(
        () => BlueprintGraphExtractor.Extract(TestPaths.RequireFixture(OldFixture), Engine),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<GraphExtractionResult> NewGraph = new(
        () => BlueprintGraphExtractor.Extract(TestPaths.RequireFixture(NewFixture), Engine),
        LazyThreadSafetyMode.ExecutionAndPublication);

    // ------------------------------------------------------------------
    // 1) 图提取覆盖动画图 + 动画节点 pin/连线
    // ------------------------------------------------------------------

    [Fact]
    public void AnimBlueprint_GraphExtraction_CoversAnimationGraphsNodesAndLinks()
    {
        GraphExtractionResult result = NewGraph.Value;
        Assert.True(result.IsSupported, "ABP_10001 应被识别为可解析的 AnimBlueprint");
        Assert.Null(result.UnsupportedReason);

        GraphDocument document = result.Document;
        GraphDocumentStats stats = result.Stats;

        // 验收口径：anim 图不能只识别出 1 图/21 节点（EventGraph），至少 4 图/100+ 节点。
        Assert.True(stats.Graphs >= 4, "至少识别 4 个图，实际 " + stats.Graphs);
        Assert.True(stats.Nodes >= 100, "至少识别 100 个节点，实际 " + stats.Nodes);
        Assert.Equal(60, stats.Graphs);       // 1 AnimGraph + 22 StateGraph + 1 StateMachineGraph + 35 TransitionGraph + 1 EventGraph
        Assert.Equal(277, stats.Nodes);
        Assert.Equal(529, stats.Pins);
        Assert.Equal(450, stats.DirectedLinks);

        var classCounts = document.Graphs
            .GroupBy(graph => graph.ClassName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        Assert.Equal(1, classCounts["AnimationGraph"]);
        Assert.Equal(22, classCounts["AnimationStateGraph"]);
        Assert.Equal(1, classCounts[AnimStateMachineGraphClass]);
        Assert.Equal(35, classCounts["AnimationTransitionGraph"]);
        Assert.Equal(1, classCounts["EdGraph"]);

        // 35 个过渡图导出名都叫 "Transition"：图名必须唯一（按外层 AnimStateTransitionNode 限定），
        // 否则图 diff 会按下标错配、产生伪差异。
        Assert.Equal(
            document.Graphs.Count,
            document.Graphs.Select(graph => graph.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(document.Graphs, graph => graph.Name.StartsWith("Transition (AnimStateTransitionNode_", StringComparison.Ordinal));

        GraphInfo machineGraph = Assert.Single(
            document.Graphs.Where(graph => graph.ClassName == AnimStateMachineGraphClass));
        Assert.Equal("Locomotion", machineGraph.Name);
        Assert.Equal(60, machineGraph.Nodes.Count);
        Assert.Equal(22, machineGraph.Nodes.Count(node => node.ClassName == AnimStateNodeClass));
        Assert.Equal(35, machineGraph.Nodes.Count(node => node.ClassName == AnimStateTransitionNodeClass));
        Assert.Equal(2, machineGraph.Nodes.Count(node => node.ClassName == "AnimStateAliasNode"));
        Assert.Equal(1, machineGraph.Nodes.Count(node => node.ClassName == "AnimStateEntryNode"));

        // 过渡节点：2 个隐藏 pin（Transition In/Out），各带 1 条连线（from→to 拓扑的唯一来源）。
        var transitions = machineGraph.Nodes.Where(node => node.ClassName == AnimStateTransitionNodeClass).ToList();
        Assert.All(transitions, transition =>
        {
            Assert.Equal(2, transition.Pins.Count);
            Assert.All(transition.Pins, pin => Assert.Single(pin.Links));
        });

        // 动画节点 tagged properties 的对象引用已解析为稳定路径（跨版本重编号不会产生伪差异）。
        GraphInfo animGraph = Assert.Single(document.Graphs.Where(graph => graph.ClassName == "AnimationGraph"));
        Assert.Equal(25, animGraph.Nodes.Count);
        GraphNode sequencePlayer = document.Graphs
            .Where(graph => graph.ClassName == "AnimationStateGraph")
            .SelectMany(graph => graph.Nodes)
            .First(node => node.ClassName == "AnimGraphNode_SequencePlayer");
        Assert.True(sequencePlayer.Properties.TryGetValue("Node.Sequence", out object? sequencePath));
        Assert.StartsWith("/Game/", Assert.IsType<string>(sequencePath), StringComparison.Ordinal);

        // 唯一 warning 是「重名图已按外层节点名限定」的说明；不得有 pin 解码失败。
        GraphWarning warning = Assert.Single(result.Warnings);
        Assert.Equal("parse-graph", warning.Stage);
        Assert.Contains("重名图", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Warnings, item => item.Message.Contains("pin 解码失败", StringComparison.Ordinal));

        // 同一资产两次提取必须逐字节一致（确定性契约）。
        GraphExtractionResult again = BlueprintGraphExtractor.Extract(TestPaths.RequireFixture(NewFixture), Engine);
        Assert.Equal(GraphJson.Serialize(document), GraphJson.Serialize(again.Document));
    }

    // ------------------------------------------------------------------
    // 2) 默认（minimal）导出树包含状态机语义节
    // ------------------------------------------------------------------

    [Fact]
    public void AnimBlueprint_MinimalExport_ContainsReadableStateMachineSemantics()
    {
        Assert.Equal(BlueprintDetail.Minimal, new ExportOptions().BlueprintDetail);
        Dictionary<string, object?> export = ExportHarness.ExportAssetCached(TestPaths.RequireFixture(NewFixture));

        Assert.True(export.ContainsKey("StateMachines"), "默认 minimal 模式必须输出 StateMachines 语义节");
        var machines = Assert.IsType<List<Dictionary<string, object?>>>(export["StateMachines"]);
        Dictionary<string, object?> locomotion = Assert.Single(machines);

        Assert.Equal("Locomotion", locomotion["Name"]);
        Assert.Equal(AnimStateMachineGraphClass, locomotion["Class"]);
        Assert.Equal("AnimGraphNode_StateMachine_0", locomotion["Node"]);
        Assert.Equal("NormalLocomotion", locomotion["EntryState"]);

        var states = Assert.IsType<List<Dictionary<string, object?>>>(locomotion["States"]);
        Assert.Equal(22, states.Count);
        Dictionary<string, object?> normalLocomotion = states.Single(state => (string)state["Name"]! == "NormalLocomotion");
        Assert.Equal(160, normalLocomotion["NodePosX"]);
        Assert.Equal(-32, normalLocomotion["NodePosY"]);
        var animationNodes = Assert.IsType<List<Dictionary<string, object?>>>(normalLocomotion["AnimationNodes"]);
        Assert.Contains(animationNodes, node =>
            node.TryGetValue("Title", out object? title) && (string?)title == "BS_10001_Idle_Walk_Run_Turn");

        var transitions = Assert.IsType<List<Dictionary<string, object?>>>(locomotion["Transitions"]);
        Assert.Equal(35, transitions.Count);
        Dictionary<string, object?> transition0 = transitions.Single(
            transition => (string)transition["Name"]! == "AnimStateTransitionNode_0");
        Assert.Equal("NormalLocomotion", transition0["From"]);
        Assert.Equal("NormalTurn", transition0["To"]);
        var ruleGraph = Assert.IsType<Dictionary<string, object?>>(transition0["RuleGraph"]);
        Assert.Equal("AnimationTransitionGraph", ruleGraph["Class"]);
        Assert.NotEmpty(Assert.IsType<List<Dictionary<string, object?>>>(ruleGraph["Nodes"]));

        var aliases = Assert.IsType<List<Dictionary<string, object?>>>(locomotion["Aliases"]);
        Assert.Equal(2, aliases.Count);
        Assert.Contains(aliases, alias => ((List<object?>)alias["AliasedStates"]!).Count > 1);

        // 语义提取无降级 warning（pin 块全部可解）。
        Assert.False(export.ContainsKey("StateMachineWarnings"));
        Assert.False(export.ContainsKey("StateMachineError"));
    }

    // ------------------------------------------------------------------
    // 3) 真实版本对（旧版本→新版本，状态机实际未改）：不得产生状态机伪差异
    // ------------------------------------------------------------------

    [Fact]
    public void RealVersionPair_ProducesNoStateMachinePseudoDiff()
    {
        string oldPath = TestPaths.RequireFixture(OldFixture);
        string newPath = TestPaths.RequireFixture(NewFixture);
        Dictionary<string, object?> baseRoot = ExportHarness.ExportAssetCached(oldPath);
        Dictionary<string, object?> mineRoot = ExportHarness.ExportAssetCached(newPath);

        // 两侧语义节逐字节一致：状态机（机器名/状态/from→to/规则节点/位置/ErrorMsg）没有真实变化。
        Assert.Equal(
            GraphJson.Serialize(baseRoot["StateMachines"]),
            GraphJson.Serialize(mineRoot["StateMachines"]));

        DiffReport report = DiffEngine.Compare(baseRoot, mineRoot);
        Assert.True(report.HasChanges, "真实版本对存在语义变化（ControlRig 自定义 pin 等），用于证明比较管线非空转");
        List<DiffEntry> stateMachineChanges = report.Changes
            .Where(entry => entry.Path.StartsWith("StateMachines", StringComparison.Ordinal))
            .ToList();
        Assert.Empty(stateMachineChanges);

        // 图提取侧：60 个图（含 35 个过渡图）按唯一名稳定匹配；状态机 Locomotion 图节点/pin/连线完全一致。
        GraphDocument baseDocument = OldGraph.Value.Document;
        GraphDocument mineDocument = NewGraph.Value.Document;
        Assert.Equal(
            baseDocument.Graphs.Select(graph => graph.Name),
            mineDocument.Graphs.Select(graph => graph.Name));

        GraphInfo baseMachine = baseDocument.Graphs.Single(graph => graph.ClassName == AnimStateMachineGraphClass);
        GraphInfo mineMachine = mineDocument.Graphs.Single(graph => graph.ClassName == AnimStateMachineGraphClass);
        Assert.Equal(GraphJson.Serialize(baseMachine), GraphJson.Serialize(mineMachine));

        // 图 diff：无图增删、无节点删除；真实变化是 AnimGraph 新增 2 个 K2Node_VariableGet（ControlRig 新属性）。
        GraphDiffResult graphDiff = GraphDiffEngine.Compare(baseDocument, mineDocument);
        Assert.True(graphDiff.HasChanges);
        Assert.Equal(0, graphDiff.Summary.GraphsAdded);
        Assert.Equal(0, graphDiff.Summary.GraphsRemoved);
        Assert.Equal(0, graphDiff.Summary.NodesRemoved);
        Assert.Equal(2, graphDiff.Summary.NodesAdded);
        Assert.Equal(0, graphDiff.Summary.NodesPositionChanged);
    }

    // ------------------------------------------------------------------
    // 4) 受控变异：交换两个过渡节点的 pin/连线块 → 默认模式语义 diff 报 from→to 变化
    // ------------------------------------------------------------------

    [Fact]
    public void TransitionLinkSwapMutant_IsDetectedInMinimalSemanticDiff()
    {
        using TemporaryDirectory temp = TemporaryDirectory.Create("anim-transition-swap");
        string mutantPath = CreateTransitionLinkSwapMutant(temp);

        Dictionary<string, object?> baseRoot = ExportHarness.ExportAssetCached(TestPaths.RequireFixture(NewFixture));
        Dictionary<string, object?> mutantRoot = ExportHarness.ExportAsset(mutantPath);
        DiffReport report = DiffEngine.Compare(baseRoot, mutantRoot);

        Assert.True(report.HasChanges, "交换过渡 pin 块后默认模式必须检出差异");
        List<DiffEntry> stateMachineChanges = report.Changes
            .Where(entry => entry.Path.StartsWith("StateMachines", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(stateMachineChanges);
        Assert.All(stateMachineChanges, entry => Assert.False(entry.IsBinary, "状态机变化必须是语义条目，不能退化为 ExtrasHash"));

        // 两个被交换的过渡节点：from/to 及目标状态 nodeGuid 都发生互换。
        AssertTransitionSwap(stateMachineChanges, "AnimStateTransitionNode_0", "NormalLocomotion", "CrouchLocomotion");
        AssertTransitionSwap(stateMachineChanges, "AnimStateTransitionNode_1", "CrouchLocomotion", "NormalLocomotion");
        Assert.Contains(stateMachineChanges, entry =>
            entry.Path == "StateMachines[Name=Locomotion].Transitions[Name=AnimStateTransitionNode_0].To");
        Assert.Contains(stateMachineChanges, entry =>
            entry.Path == "StateMachines[Name=Locomotion].Transitions[Name=AnimStateTransitionNode_0].ToNodeGuid");
    }

    // ------------------------------------------------------------------
    // 5) 受控变异：状态 NodePosX 移动 → 语义节检出新位置
    // ------------------------------------------------------------------

    [Fact]
    public void StatePositionMutant_IsDetectedInStateMachineSemantics()
    {
        using TemporaryDirectory temp = TemporaryDirectory.Create("anim-state-position");
        string mutantPath = CreateStatePositionMutant(temp);

        Dictionary<string, object?> baseRoot = ExportHarness.ExportAssetCached(TestPaths.RequireFixture(NewFixture));
        Dictionary<string, object?> mutantRoot = ExportHarness.ExportAsset(mutantPath);
        DiffReport report = DiffEngine.Compare(baseRoot, mutantRoot);

        Assert.True(report.HasChanges);
        DiffEntry positionChange = Assert.Single(report.Changes.Where(entry =>
            entry.Path == "StateMachines[Name=Locomotion].States[Name=EnterTumble].NodePosX"));
        Assert.False(positionChange.IsBinary);
        Assert.Equal(1392, positionChange.BaseValue);
        Assert.Equal(1492, positionChange.MineValue);
    }

    // ------------------------------------------------------------------
    // 6) HTML 报告：图 diff 覆盖动画图 + 语义载荷含状态机过渡变化
    // ------------------------------------------------------------------

    [Fact]
    public void HtmlReport_EmbedsAnimGraphsAndShowsTransitionLinkChange()
    {
        using TemporaryDirectory temp = TemporaryDirectory.Create("anim-html-swap");
        string mutantPath = CreateTransitionLinkSwapMutant(temp);

        GraphExtractionResult baseGraph = NewGraph.Value;
        GraphExtractionResult mutantGraph = BlueprintGraphExtractor.Extract(mutantPath, Engine);
        Assert.True(mutantGraph.IsSupported);
        GraphDiffResult graphDiff = GraphDiffEngine.Compare(baseGraph.Document, mutantGraph.Document);

        // 交换过渡 pin 块 = 连线拓扑变化；图 diff 必须能看到 pin/连线级差异。
        Assert.True(graphDiff.HasChanges, "HTML 报告的图 diff 必须覆盖动画过渡图的连线变化");
        Assert.Equal(0, graphDiff.Summary.GraphsAdded);
        Assert.Equal(0, graphDiff.Summary.GraphsRemoved);
        Assert.True(
            graphDiff.Summary.NodesLinkChanged > 0
            || graphDiff.Summary.LinksAdded + graphDiff.Summary.LinksRemoved > 0,
            "过渡 pin 块交换应产生连线变化，实际 summary: " + GraphJson.Serialize(graphDiff.Summary));

        DiffReport semanticReport = DiffEngine.Compare(
            ExportHarness.ExportAssetCached(TestPaths.RequireFixture(NewFixture)),
            ExportHarness.ExportAsset(mutantPath));

        string html = GraphHtmlReport.Render(new GraphHtmlReportInput
        {
            BaseAssetPath = TestPaths.RequireFixture(NewFixture),
            MineAssetPath = mutantPath,
            BaseGraph = baseGraph,
            MineGraph = mutantGraph,
            GraphDiff = graphDiff,
            SemanticDiff = semanticReport,
        });

        using JsonDocument document = ReportTestUtil.ParseEmbeddedJson(html);
        JsonElement root = document.RootElement;
        JsonElement baseDocument = root.GetProperty("base").GetProperty("document");
        JsonElement graphs = baseDocument.GetProperty("graphs");
        Assert.Equal(60, graphs.GetArrayLength());
        Assert.Equal(277, CountNodes(graphs));
        Assert.True(
            graphs.EnumerateArray().Any(graph => graph.GetProperty("name").GetString() == "Locomotion"),
            "HTML 内嵌图文档必须包含 AnimationStateMachineGraph 'Locomotion'");

        Assert.True(root.GetProperty("graphSummary").GetProperty("hasChanges").GetBoolean());
        JsonElement changes = root.GetProperty("semantic").GetProperty("changes");
        Assert.Contains(
            changes.EnumerateArray(),
            change => change.GetProperty("path").GetString()?.StartsWith(
                "StateMachines[Name=Locomotion].Transitions[Name=AnimStateTransitionNode_0].From",
                StringComparison.Ordinal) == true);
    }

    // ------------------------------------------------------------------
    // 夹具/变异构造
    // ------------------------------------------------------------------

    private static void AssertTransitionSwap(
        IReadOnlyList<DiffEntry> changes, string transitionNodeName, string expectedBaseFrom, string expectedMineFrom)
    {
        string prefix = "StateMachines[Name=Locomotion].Transitions[Name=" + transitionNodeName + "]";
        DiffEntry from = Assert.Single(changes.Where(entry => entry.Path == prefix + ".From"));
        Assert.Equal(expectedBaseFrom, from.BaseValue);
        Assert.Equal(expectedMineFrom, from.MineValue);

        DiffEntry to = Assert.Single(changes.Where(entry => entry.Path == prefix + ".To"));
        Assert.NotNull(to.BaseValue);
        Assert.NotNull(to.MineValue);
        Assert.NotEqual(to.BaseValue, to.MineValue);
    }

    /// <summary>
    /// 复制夹具到临时目录，并交换 AnimStateTransitionNode_0 / _1 的 Extras（444 字节 pin/连线块）：
    /// 等价于在编辑器里把两条过渡的连线接反/重接。两个节点 Extras 尺寸相同，交换后包仍可写回与读回。
    /// </summary>
    private static string CreateTransitionLinkSwapMutant(TemporaryDirectory temp)
    {
        string source = TestPaths.RequireFixture(NewFixture);
        string output = temp.File("ABP_10001_transition_swap.uasset");
        var asset = new UAsset(source, Engine);

        Export? transition0 = FindExport(asset, AnimStateTransitionNodeClass, "AnimStateTransitionNode_0");
        Export? transition1 = FindExport(asset, AnimStateTransitionNodeClass, "AnimStateTransitionNode_1");
        Assert.NotNull(transition0);
        Assert.NotNull(transition1);

        byte[]? extras0 = transition0!.Extras;
        byte[]? extras1 = transition1!.Extras;
        Assert.NotNull(extras0);
        Assert.NotNull(extras1);
        Assert.Equal(extras0!.Length, extras1!.Length);

        transition0.Extras = extras1;
        transition1.Extras = extras0;
        asset.Write(output);
        return output;
    }

    /// <summary>复制夹具到临时目录，并把状态节点 AnimStateNode_0 的 NodePosX 从 1392 改为 1492。</summary>
    private static string CreateStatePositionMutant(TemporaryDirectory temp)
    {
        string source = TestPaths.RequireFixture(NewFixture);
        string output = temp.File("ABP_10001_state_position.uasset");
        var asset = new UAsset(source, Engine);

        Export? stateNode = FindExport(asset, AnimStateNodeClass, "AnimStateNode_0");
        Assert.NotNull(stateNode);
        var normalExport = Assert.IsType<NormalExport>(stateNode);
        Assert.NotNull(normalExport.Data);

        PropertyData? nodePosX = normalExport.Data!.FirstOrDefault(property =>
            SafePropertyName(property) == "NodePosX");
        var intProperty = Assert.IsType<IntPropertyData>(nodePosX);
        Assert.Equal(1392, intProperty.Value);

        intProperty.Value = 1492;
        asset.Write(output);
        return output;
    }

    private static Export? FindExport(UAsset asset, string className, string exportName)
    {
        foreach (Export export in asset.Exports)
        {
            if (export == null) continue;
            if (SafeExportName(export) != exportName) continue;
            if (SafeClassName(asset, export) != className) continue;
            return export;
        }

        return null;
    }

    private static string SafeExportName(Export export)
    {
        try
        {
            return export.ObjectName?.ToString() ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static string SafeClassName(UAsset asset, Export export)
    {
        try
        {
            if (export.ClassIndex == null) return string.Empty;
            if (export.ClassIndex.IsImport())
                return export.ClassIndex.ToImport(asset)?.ObjectName.ToString() ?? string.Empty;
            if (export.ClassIndex.IsExport())
                return export.ClassIndex.ToExport(asset)?.ObjectName.ToString() ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }

        return string.Empty;
    }

    private static string SafePropertyName(PropertyData property)
    {
        try
        {
            return property.Name?.ToString() ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static int CountNodes(JsonElement graphs)
    {
        int count = 0;
        foreach (JsonElement graph in graphs.EnumerateArray())
        {
            count += graph.GetProperty("nodes").GetArrayLength();
        }

        return count;
    }
}