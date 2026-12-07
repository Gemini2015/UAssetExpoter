using System.Text.Json;
using UAssetExporter.Diff;

namespace UAssetExporter.Tests;

/// <summary>
/// R2「图覆盖」（<see cref="DiffCategory.GraphCovered"/>）回归测试。
/// <para>
/// 覆盖三层：
/// <list type="bullet">
/// <item>分类规则逐条正例 / 反例（<see cref="ConciseDiffRules"/> 的图节点导出前缀、图派生统计段、
///       节点引用列表片段、<c>Functions[i]</c> 尾号槽位漂移）——用合成导出树经 <see cref="DiffEngine.Compare"/>
///       断言条目的 <see cref="DiffEntry.Category"/> 与 <see cref="DiffEntry.HiddenInConcise"/>；</item>
/// <item>ABP_10001 真实夹具对端到端：graphCovered 只在精简模式隐藏，完整模式仍可见，
///       <see cref="DiffReport.HasChanges"/> / 原始摘要 / CLI 退出码不变；</item>
/// <item>BP_Player 夹具对：误伤防线（EnergySprintDrain / SprintRechargeAmount 真实变化仍可见）。</item>
/// </list>
/// 判据只看公开契约（<see cref="DiffReport.Changes"/> / <see cref="DiffReport.HiddenChanges"/> /
/// <see cref="DiffReport.CategoryCounts"/> / CLI JSON），不依赖 <see cref="DiffClassification"/> 内部 API。
/// </para>
/// </summary>
public class GraphCoveredClassificationTests
{
    private const string AbpOld = "ABP_10001_old.uasset";
    private const string AbpNew = "ABP_10001_new.uasset";

    // ABP_10001 版本对（R1 口径全量 278 条差异；R2 图覆盖规则再隐藏 71 条 graphCovered，
    // 精简视图 79 → 8 条：7 条真实 DefaultProperties 变化 + 1 条 imports 集合新增）。
    private const int AbpTotalChanges = 278;
    private const int AbpHiddenTotal = 271;
    private const int AbpGraphCovered = 71;
    private const int AbpConciseChanges = 8;

    private static readonly Lazy<DiffReport> AbpConcise = new(
        () => CompareFixtures(AbpOld, AbpNew),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<DiffReport> AbpFull = new(
        () => CompareFixtures(AbpOld, AbpNew, new DiffOptions { Mode = DiffMode.Full }),
        LazyThreadSafetyMode.ExecutionAndPublication);

    // ------------------------------------------------------------------
    // 分类规则：图节点导出对象前缀（OtherExports / Exports 的 Name）
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("OtherExports", "K2Node_CallFunction_4")]
    [InlineData("OtherExports", "K2Node_VariableGet_10")]
    [InlineData("OtherExports", "AnimGraphNode_ControlRig_0")]
    [InlineData("OtherExports", "AnimBlueprintExtension_PropertyAccess_0")]
    [InlineData("OtherExports", "AnimState_0")]
    [InlineData("OtherExports", "EdGraph_0")]
    [InlineData("OtherExports", "EdGraphNode_9")]
    [InlineData("OtherExports", "AnimationGraph_3")]
    [InlineData("OtherExports", "AnimationState_1")]
    [InlineData("Exports", "K2Node_VariableGet_10")]
    public void GraphNodeExportObjectPaths_AreGraphCovered(string section, string exportName)
    {
        DiffReport report = DiffEngine.Compare(
            ExportTree(section, exportName, propertyValue: 1),
            ExportTree(section, exportName, propertyValue: 2));

        DiffEntry entry = Assert.Single(report.Changes);
        Assert.StartsWith(section + "[Name=" + exportName + "]", entry.Path, StringComparison.Ordinal);
        Assert.Equal(DiffCategory.GraphCovered, entry.Category);
        Assert.True(entry.HiddenInConcise, "图节点导出对象差异应在精简模式隐藏（图 diff 已覆盖）");
        Assert.Empty(report.ConciseChanges);
        Assert.True(report.HasChanges, "分类只影响展示：HasChanges 仍按全量差异为 true");
        Assert.Equal(1, report.HiddenCount);
        Assert.Equal(1, report.CategoryCounts[DiffCategory.GraphCovered]);
    }

    // ------------------------------------------------------------------
    // 分类规则：图派生统计段 Graphs[
    // ------------------------------------------------------------------

    [Fact]
    public void GraphDerivedStatisticsPaths_AreGraphCovered()
    {
        DiffReport report = DiffEngine.Compare(
            Synthetic(("Graphs", GraphList(nodeCount: 1))),
            Synthetic(("Graphs", GraphList(nodeCount: 2))));

        DiffEntry entry = Assert.Single(report.Changes);
        Assert.Equal("Graphs[Name=EventGraph].NodeCount", entry.Path);
        Assert.Equal(DiffCategory.GraphCovered, entry.Category);
        Assert.True(entry.HiddenInConcise);
    }

    // ------------------------------------------------------------------
    // 分类规则：模板导出上的节点引用列表 .Properties.Nodes[
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("AnimGraph")]
    [InlineData("CustomGraph_0")]
    public void GraphNodeReferenceListPaths_AreGraphCovered(string exportName)
    {
        // AnimGraph 同时命中导出名前缀；CustomGraph_0 只能靠 .Properties.Nodes[ 片段命中，
        // 因此本 Theory 同时覆盖「规则优先级」与「纯片段规则」。
        DiffReport report = DiffEngine.Compare(
            NodeListTree(exportName, thirdNodeValue: 3),
            NodeListTree(exportName, thirdNodeValue: 4));

        DiffEntry entry = Assert.Single(report.Changes);
        Assert.Equal("OtherExports[Name=" + exportName + "].Properties.Nodes[2]", entry.Path);
        Assert.Equal(DiffCategory.GraphCovered, entry.Category);
        Assert.True(entry.HiddenInConcise);
    }

    // ------------------------------------------------------------------
    // 分类规则：Functions[i] 导出名尾号槽位漂移
    // ------------------------------------------------------------------

    [Fact]
    public void FunctionsTrailingSlotDrift_IsGraphCovered()
    {
        DiffReport report = DiffEngine.Compare(
            FunctionsTree("InpActEvt_X_K2Node_InputDebugKeyEvent_13"),
            FunctionsTree("InpActEvt_X_K2Node_InputDebugKeyEvent_6"));

        DiffEntry entry = Assert.Single(report.Changes);
        Assert.Equal("Functions[4]", entry.Path);
        Assert.Equal(DiffCategory.GraphCovered, entry.Category);
        Assert.True(entry.HiddenInConcise);
        Assert.Equal("InpActEvt_X_K2Node_InputDebugKeyEvent_13", entry.BaseValue);
        Assert.Equal("InpActEvt_X_K2Node_InputDebugKeyEvent_6", entry.MineValue);
    }

    [Fact]
    public void FunctionsMultiDigitSlotDrift_IsGraphCovered()
    {
        DiffReport report = DiffEngine.Compare(
            FunctionsTree("Actor_Blueprint_Tick_123"),
            FunctionsTree("Actor_Blueprint_Tick_7"));

        DiffEntry entry = Assert.Single(report.Changes);
        Assert.Equal(DiffCategory.GraphCovered, entry.Category);
    }

    [Theory]
    [InlineData("InpActEvt_X_K2Node_InputDebugKeyEvent_13", "InpActEvt_Y_K2Node_InputDebugKeyEvent_13")] // 真实改名
    [InlineData("Actor_Blueprint_Tick_13", "Actor_Blueprint_Update_13")] // 真实改名
    [InlineData("Foo1", "Foo2")] // 末尾是数字但没有 _<数字> 槽位
    public void FunctionsRealRename_StaysSemantic(string baseName, string mineName)
    {
        DiffReport report = DiffEngine.Compare(FunctionsTree(baseName), FunctionsTree(mineName));

        DiffEntry entry = Assert.Single(report.Changes);
        Assert.Equal(DiffCategory.Semantic, entry.Category);
        Assert.False(entry.HiddenInConcise);
        Assert.Single(report.ConciseChanges);
    }

    [Fact]
    public void FunctionsAddRemove_StaysSemantic()
    {
        // 删除/新增函数是真实语义变化（一侧值为 null，不满足「两侧都是字符串」的尾号漂移前提）。
        var baseFunctions = new List<object?> { "A", "B", "C", "D", "OldFunction_1" };
        var mineFunctions = new List<object?> { "A", "B", "C", "D" };
        DiffReport report = DiffEngine.Compare(
            Synthetic(("Functions", baseFunctions)),
            Synthetic(("Functions", mineFunctions)));

        DiffEntry entry = Assert.Single(report.Changes);
        Assert.Equal(ChangeKind.Removed, entry.Kind);
        Assert.Equal("Functions[4]", entry.Path);
        Assert.Equal(DiffCategory.Semantic, entry.Category);
        Assert.False(entry.HiddenInConcise);

        DiffReport addedReport = DiffEngine.Compare(
            Synthetic(("Functions", mineFunctions)),
            Synthetic(("Functions", baseFunctions)));
        DiffEntry added = Assert.Single(addedReport.Changes);
        Assert.Equal(ChangeKind.Added, added.Kind);
        Assert.Equal(DiffCategory.Semantic, added.Category);
    }

    // ------------------------------------------------------------------
    // 反例：真实语义字段不得被图覆盖规则误伤（保守原则）
    // ------------------------------------------------------------------

    [Fact]
    public void SemanticFields_AreNotClassifiedAsGraphCovered()
    {
        AssertSemantic(
            "DefaultProperties.AnimGraphNode_ControlRig.DestPropertyNames[8]",
            DefaultPropertiesDestPropertyNamesTree(oldValue: "OldName"),
            DefaultPropertiesDestPropertyNamesTree(oldValue: "ShoulderLOffset"));

        AssertSemantic(
            "Components[Name=EnergyComponent].Properties.EnergySprintDrain",
            EnergyComponentTree(drain: 25.0),
            EnergyComponentTree(drain: 10.0));

        AssertSemantic(
            "OtherExports[Name=BorderSlot_1].Properties.Content",
            BorderSlotTree(content: "OldBrush"),
            BorderSlotTree(content: "NewBrush"));

        AssertSemantic(
            "Package.ObjectVersion",
            Synthetic(("Package", new Dictionary<string, object?> { ["ObjectVersion"] = "522" })),
            Synthetic(("Package", new Dictionary<string, object?> { ["ObjectVersion"] = "523" })));
    }

    private static void AssertSemantic(
        string expectedPath,
        Dictionary<string, object?> baseRoot,
        Dictionary<string, object?> mineRoot)
    {
        DiffReport report = DiffEngine.Compare(baseRoot, mineRoot);
        DiffEntry entry = Assert.Single(report.Changes);
        Assert.Equal(expectedPath, entry.Path);
        Assert.Equal(DiffCategory.Semantic, entry.Category);
        Assert.False(entry.HiddenInConcise);
        DiffEntry visible = Assert.Single(report.ConciseChanges);
        Assert.Equal(expectedPath, visible.Path);
        Assert.Equal(0, report.HiddenCount);
        Assert.Equal(1, report.CategoryCounts[DiffCategory.Semantic]);
    }

    // ------------------------------------------------------------------
    // 规则可配置关闭
    // ------------------------------------------------------------------

    [Fact]
    public void GraphCoveredRules_CanBeDisabled()
    {
        // 关闭尾号槽位规则：Functions 尾号漂移退回语义。
        var noFunctionsRule = new ConciseDiffRules { ClassifyFunctionsSlotNoise = false };
        DiffReport functionsReport = DiffEngine.Compare(
            FunctionsTree("InpActEvt_X_K2Node_InputDebugKeyEvent_13"),
            FunctionsTree("InpActEvt_X_K2Node_InputDebugKeyEvent_6"),
            new DiffOptions { Rules = noFunctionsRule });
        Assert.Equal(DiffCategory.Semantic, Assert.Single(functionsReport.Changes).Category);

        // 清空图节点导出前缀：K2Node_* 退回语义（其余规则保持默认）。
        var noNodePrefixes = new ConciseDiffRules { GraphNodeExportPrefixes = Array.Empty<string>() };
        DiffReport nodeReport = DiffEngine.Compare(
            ExportTree("OtherExports", "K2Node_CallFunction_4", propertyValue: 1),
            ExportTree("OtherExports", "K2Node_CallFunction_4", propertyValue: 2),
            new DiffOptions { Rules = noNodePrefixes });
        Assert.Equal(DiffCategory.Semantic, Assert.Single(nodeReport.Changes).Category);

        // 清空图派生统计前缀：Graphs[...] 退回语义。
        var noGraphSections = new ConciseDiffRules { GraphSectionPrefixes = Array.Empty<string>() };
        DiffReport graphReport = DiffEngine.Compare(
            Synthetic(("Graphs", GraphList(nodeCount: 1))),
            Synthetic(("Graphs", GraphList(nodeCount: 2))),
            new DiffOptions { Rules = noGraphSections });
        Assert.Equal(DiffCategory.Semantic, Assert.Single(graphReport.Changes).Category);

        // 关闭节点引用列表片段：非前缀导出名的 .Properties.Nodes[...] 退回语义。
        var noNodeList = new ConciseDiffRules { GraphNodeListPathFragment = null };
        DiffReport nodeListReport = DiffEngine.Compare(
            NodeListTree("CustomGraph_0", thirdNodeValue: 3),
            NodeListTree("CustomGraph_0", thirdNodeValue: 4),
            new DiffOptions { Rules = noNodeList });
        Assert.Equal(DiffCategory.Semantic, Assert.Single(nodeListReport.Changes).Category);

        // 关闭一条规则不影响其它规则：清空 Graphs 前缀后 K2Node_* 仍是图覆盖。
        DiffReport mixed = DiffEngine.Compare(
            Synthetic(
                ("Graphs", GraphList(nodeCount: 1)),
                ("OtherExports", ExportList("K2Node_CallFunction_4", propertyValue: 1))),
            Synthetic(
                ("Graphs", GraphList(nodeCount: 2)),
                ("OtherExports", ExportList("K2Node_CallFunction_4", propertyValue: 2))),
            new DiffOptions { Rules = noGraphSections });
        Assert.Equal(2, mixed.Changes.Count);
        Assert.Equal(1, mixed.Changes.Count(entry => entry.Category == DiffCategory.Semantic));
        Assert.Equal(1, mixed.Changes.Count(entry => entry.Category == DiffCategory.GraphCovered));
    }

    // ------------------------------------------------------------------
    // 分类 JSON / 展示名契约
    // ------------------------------------------------------------------

    [Fact]
    public void GraphCoveredCategoryNames_AreStable()
    {
        Assert.Equal("graphCovered", DiffCategoryNames.ToJsonName(DiffCategory.GraphCovered));
        Assert.Equal("图覆盖", DiffCategoryNames.ToDisplayName(DiffCategory.GraphCovered));

        Assert.True(DiffCategoryNames.TryParseJsonName("graphCovered", out DiffCategory parsed));
        Assert.Equal(DiffCategory.GraphCovered, parsed);
        Assert.True(DiffCategoryNames.TryParseJsonName("  GRAPHCOVERED ", out parsed));
        Assert.Equal(DiffCategory.GraphCovered, parsed);

        Assert.False(DiffCategoryNames.TryParseJsonName("noise", out parsed));
        Assert.Equal(DiffCategory.Semantic, parsed);
    }

    // ------------------------------------------------------------------
    // ABP_10001 端到端：精简隐藏 / 完整可见 / HasChanges 与摘要口径不变
    // ------------------------------------------------------------------

    [Fact]
    public void AbpPair_ConciseHidesGraphCovered_ButKeepsRealDefaultPropertyChanges()
    {
        DiffReport report = AbpConcise.Value;

        // 全量口径（与 R1 一致）：278 条差异，HasChanges 不受分类影响。
        Assert.True(report.HasChanges);
        Assert.Equal(AbpTotalChanges, report.Changes.Count);
        Assert.Equal(AbpHiddenTotal, report.HiddenCount);
        Assert.Equal(AbpConciseChanges, report.ConciseChanges.Count);

        // 分类计数自洽：全量条数 = 各分类之和；隐藏条数 = 非语义分类之和。
        Assert.Equal(report.Changes.Count, report.CategoryCounts.Values.Sum());
        Assert.Equal(AbpGraphCovered, report.CategoryCounts[DiffCategory.GraphCovered]);
        Assert.Equal(7, report.CategoryCounts[DiffCategory.Semantic]);
        Assert.Equal(57, report.CategoryCounts[DiffCategory.Imports]);
        Assert.Equal(48, report.CategoryCounts[DiffCategory.Serialization]);
        Assert.Equal(92, report.CategoryCounts[DiffCategory.BinaryFallback]);
        Assert.Equal(3, report.CategoryCounts[DiffCategory.DerivedSaveMetadata]);

        // 隐藏分解：graphCovered 是 R2 新增的隐藏来源，其余与 R1 一致。
        Assert.Equal(71, report.HiddenChanges.Count(entry => entry.Category == DiffCategory.GraphCovered));
        Assert.Equal(57, report.HiddenChanges.Count(entry => entry.Category == DiffCategory.Imports));
        Assert.Equal(48, report.HiddenChanges.Count(entry => entry.Category == DiffCategory.Serialization));
        Assert.Equal(92, report.HiddenChanges.Count(entry => entry.Category == DiffCategory.BinaryFallback));
        Assert.Equal(3, report.HiddenChanges.Count(entry => entry.Category == DiffCategory.DerivedSaveMetadata));

        // 精简视图：只剩真实 DefaultProperties 变化 + imports 集合新增。
        Assert.All(report.ConciseChanges, entry => Assert.False(entry.HiddenInConcise));
        Assert.All(report.ConciseChanges,
            entry => Assert.True(entry.Category is DiffCategory.Semantic or DiffCategory.Imports));
        Assert.Equal(7, report.ConciseChanges.Count(entry => entry.Category == DiffCategory.Semantic));
        Assert.Single(report.ConciseChanges.Where(entry => entry.Category == DiffCategory.Imports));

        // 真实语义变化仍在：ControlRig 新增 Shoulder 引用 / 自定义属性 / MouthRotation 删除。
        var concisePaths = report.ConciseChanges.Select(entry => entry.Path).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("DefaultProperties.AnimGraphNode_ControlRig.DestPropertyNames[8]", concisePaths);
        Assert.Contains("DefaultProperties.AnimGraphNode_ControlRig.DestPropertyNames[9]", concisePaths);
        Assert.Contains("DefaultProperties.AnimGraphNode_ControlRig.SourcePropertyNames[8]", concisePaths);
        Assert.Contains("DefaultProperties.AnimGraphNode_ControlRig.SourcePropertyNames[9]", concisePaths);
        Assert.Contains("DefaultProperties.MouthRotation", concisePaths);
        Assert.Contains(
            "DefaultProperties.__CustomProperty_ShoulderLOffset_1837193B4193504B9C83B6B241907C3C", concisePaths);
        Assert.Contains(
            "DefaultProperties.__CustomProperty_ShoulderROffset_1837193B4193504B9C83B6B241907C3C", concisePaths);
        Assert.Contains("Imports[+ /Script/CoreUObject.Vector]", concisePaths);

        // 图覆盖噪声不得出现在精简视图（这些差异在图 diff / Node Graph 里有更准确的呈现）。
        Assert.DoesNotContain(report.ConciseChanges, entry => entry.Category == DiffCategory.GraphCovered);
        Assert.DoesNotContain(report.ConciseChanges,
            entry => entry.Path.StartsWith("OtherExports[", StringComparison.Ordinal));
        Assert.DoesNotContain(report.ConciseChanges,
            entry => entry.Path.StartsWith("Graphs[", StringComparison.Ordinal));

        // 精简摘要按展示口径统计；原始摘要仍是全量口径（退出码只看后者）。
        Assert.Equal(7, report.ConciseSummary.Added);
        Assert.Equal(1, report.ConciseSummary.Removed);
        Assert.Equal(0, report.ConciseSummary.Changed);

        // 图覆盖的 5 类来源都在真实夹具上命中（合计 = 71），避免只测合成样本。
        var graphCovered = report.HiddenChanges
            .Where(entry => entry.Category == DiffCategory.GraphCovered)
            .Select(entry => entry.Path)
            .ToList();
        Assert.Equal(71, graphCovered.Count);
        Assert.Equal(32, graphCovered.Count(path => path.Contains("AnimBlueprintExtension_", StringComparison.Ordinal)));
        Assert.Equal(24, graphCovered.Count(path => path.Contains("AnimGraphNode_", StringComparison.Ordinal)));
        Assert.Equal(12, graphCovered.Count(path => path.Contains("K2Node_", StringComparison.Ordinal)));
        Assert.Equal(2, graphCovered.Count(path => path.Contains(".Properties.Nodes[", StringComparison.Ordinal)));
        Assert.Equal(1, graphCovered.Count(path => path.StartsWith("Graphs[", StringComparison.Ordinal)));
        Assert.Contains("Graphs[Name=ExecuteUbergraph_ABP_10001].NodeCount", graphCovered);
        Assert.Contains("OtherExports[Name=AnimGraph].Properties.Nodes[23]", graphCovered);
    }

    [Fact]
    public void AbpPair_FullMode_KeepsGraphCoveredVisible_AndSummaryUnchanged()
    {
        DiffReport concise = AbpConcise.Value;
        DiffReport full = AbpFull.Value;

        // 完整模式 / 精简模式只是同一份全量差异的不同展示投影：原始差异与原始摘要必须逐项一致。
        Assert.Equal(DiffMode.Full, full.Mode);
        Assert.Equal(DiffMode.Concise, concise.Mode);
        Assert.Equal(concise.Changes.Count, full.Changes.Count);
        Assert.Equal(concise.Summary.Changed, full.Summary.Changed);
        Assert.Equal(concise.Summary.Added, full.Summary.Added);
        Assert.Equal(concise.Summary.Removed, full.Summary.Removed);
        Assert.Equal(concise.Summary.BinaryChanged, full.Summary.BinaryChanged);
        Assert.Equal(concise.Summary.Ignored, full.Summary.Ignored);
        Assert.Equal(concise.Summary.Sections, full.Summary.Sections);
        Assert.Equal(concise.CategoryCounts[DiffCategory.GraphCovered], full.CategoryCounts[DiffCategory.GraphCovered]);

        // 锁定原始摘要关键字段（分类前后口径不变；R2 只新增展示分类）。
        Assert.Equal(196, full.Summary.Changed);
        Assert.Equal(81, full.Summary.Added);
        Assert.Equal(1, full.Summary.Removed);
        Assert.Equal(92, full.Summary.BinaryChanged);

        // 完整模式展示全量差异：graphCovered 条目仍可见且分类正确。
        Assert.Equal(AbpTotalChanges, full.DisplayChanges.Count);
        var graphCovered = full.DisplayChanges
            .Where(entry => entry.Category == DiffCategory.GraphCovered)
            .ToList();
        Assert.Equal(AbpGraphCovered, graphCovered.Count);
        Assert.All(graphCovered, entry => Assert.True(entry.HiddenInConcise));
        Assert.Contains(graphCovered, entry => entry.Path == "Graphs[Name=ExecuteUbergraph_ABP_10001].NodeCount"
                                               && entry.Kind == ChangeKind.Changed);
        Assert.Contains(graphCovered, entry => entry.Path.StartsWith(
            "OtherExports[Name=AnimGraphNode_ControlRig_0]", StringComparison.Ordinal));
        Assert.Contains(graphCovered, entry => entry.Path.StartsWith(
            "OtherExports[Name=AnimBlueprintExtension_PropertyAccess_0]", StringComparison.Ordinal));
        Assert.Contains(graphCovered, entry => entry.Path.StartsWith(
            "OtherExports[Name=K2Node_VariableGet_10,Owner=AnimGraph]", StringComparison.Ordinal));
    }

    [Fact]
    public void AbpPair_CliJson_KeepsSummaryAndExitCode_WhileConciseChangesShrink()
    {
        string basePath = TestPaths.RequireFixture(AbpOld);
        string minePath = TestPaths.RequireFixture(AbpNew);

        var concise = CliBuildGuard.RunCli(
            "diff", $"--base={basePath}", $"--mine={minePath}", "--format=json");
        Assert.True(concise.ExitCode == 1,
            $"精简模式有差异时退出码应为 1（分类只影响展示），实际 {concise.ExitCode}。stderr={concise.StdErr}");

        using JsonDocument conciseDocument = JsonDocument.Parse(concise.StdOut);
        JsonElement conciseRoot = conciseDocument.RootElement;
        Assert.True(conciseRoot.GetProperty("hasChanges").GetBoolean());
        Assert.Equal("concise", conciseRoot.GetProperty("diffMode").GetString());

        // 原始 summary 是全量口径：行数 278（= 196 changed + 81 added + 1 removed），binaryChanged 92。
        JsonElement summary = conciseRoot.GetProperty("summary");
        Assert.Equal(196, summary.GetProperty("changed").GetInt32());
        Assert.Equal(81, summary.GetProperty("added").GetInt32());
        Assert.Equal(1, summary.GetProperty("removed").GetInt32());
        Assert.Equal(92, summary.GetProperty("binaryChanged").GetInt32());
        Assert.Equal(0, summary.GetProperty("ignored").GetInt32());

        // 分类计数 / 隐藏分解都带 graphCovered 键，且数值与 DiffReport 一致。
        Assert.Equal(AbpGraphCovered, conciseRoot.GetProperty("categories").GetProperty("graphCovered").GetInt32());
        JsonElement hidden = conciseRoot.GetProperty("hidden");
        Assert.Equal(AbpHiddenTotal, hidden.GetProperty("total").GetInt32());
        Assert.Equal(AbpGraphCovered, hidden.GetProperty("graphCovered").GetInt32());

        // 精简模式 changes = DisplayChanges（8 条），不含 graphCovered。
        JsonElement conciseChanges = conciseRoot.GetProperty("changes");
        Assert.Equal(AbpConciseChanges, conciseChanges.GetArrayLength());
        Assert.DoesNotContain(conciseChanges.EnumerateArray(),
            change => change.GetProperty("category").GetString() == "graphCovered");

        // counts.concise 是精简投影计数：7 added + 1 removed，无 binary。
        JsonElement conciseCounts = conciseRoot.GetProperty("counts").GetProperty("concise");
        Assert.Equal(7, conciseCounts.GetProperty("added").GetInt32());
        Assert.Equal(1, conciseCounts.GetProperty("removed").GetInt32());
        Assert.Equal(0, conciseCounts.GetProperty("changed").GetInt32());
        Assert.Equal(0, conciseCounts.GetProperty("binary").GetInt32());

        // 完整模式：退出码相同、summary / categories / hidden 原始口径逐字符一致，changes 是全量 278 条。
        var full = CliBuildGuard.RunCli(
            "diff", $"--base={basePath}", $"--mine={minePath}", "--format=json", "--diff-mode=full");
        Assert.True(full.ExitCode == 1,
            $"完整模式有差异时退出码应为 1，实际 {full.ExitCode}。stderr={full.StdErr}");

        using JsonDocument fullDocument = JsonDocument.Parse(full.StdOut);
        JsonElement fullRoot = fullDocument.RootElement;
        Assert.Equal("full", fullRoot.GetProperty("diffMode").GetString());
        Assert.Equal(
            conciseRoot.GetProperty("summary").GetRawText(),
            fullRoot.GetProperty("summary").GetRawText());
        Assert.Equal(
            conciseRoot.GetProperty("categories").GetRawText(),
            fullRoot.GetProperty("categories").GetRawText());
        Assert.Equal(
            conciseRoot.GetProperty("hidden").GetRawText(),
            fullRoot.GetProperty("hidden").GetRawText());
        Assert.Equal(
            conciseRoot.GetProperty("counts").GetProperty("concise").GetRawText(),
            fullRoot.GetProperty("counts").GetProperty("concise").GetRawText());

        JsonElement fullChanges = fullRoot.GetProperty("changes");
        Assert.Equal(AbpTotalChanges, fullChanges.GetArrayLength());
        Assert.Contains(fullChanges.EnumerateArray(), change =>
            change.GetProperty("category").GetString() == "graphCovered"
            && change.GetProperty("path").GetString() == "Graphs[Name=ExecuteUbergraph_ABP_10001].NodeCount"
            && change.GetProperty("noise").GetBoolean());
    }

    // ------------------------------------------------------------------
    // BP_Player 夹具对：图覆盖规则不得吞掉 Components 下的真实语义变化
    // ------------------------------------------------------------------

    [Fact]
    public void PlayerPair_ConciseChangesRemainEnergySprintDrainAndSprintRechargeAmount()
    {
        DiffReport report = CompareFixtures(
            "BP_Player_10001_1.uasset", "BP_Player_10001_2.uasset");

        Assert.True(report.HasChanges);
        Assert.Equal(3, report.Changes.Count);
        Assert.Equal(2, report.ConciseChanges.Count);
        Assert.Equal(1, report.HiddenCount);

        Assert.Contains(report.ConciseChanges, entry =>
            entry.Path == "Components[Name=EnergyComponent].Properties.EnergySprintDrain"
            && entry.Category == DiffCategory.Semantic
            && entry.Kind == ChangeKind.Changed
            && Convert.ToInt32(entry.BaseValue) == 25
            && Convert.ToInt32(entry.MineValue) == 10);
        Assert.Contains(report.ConciseChanges, entry =>
            entry.Path == "Components[Name=EnergyComponent].Properties.SprintRechargeAmount"
            && entry.Category == DiffCategory.Semantic
            && entry.Kind == ChangeKind.Removed);

        Assert.Equal(2, report.CategoryCounts[DiffCategory.Semantic]);
        Assert.False(report.CategoryCounts.TryGetValue(DiffCategory.GraphCovered, out _),
            "BP_Player 版本对不含图覆盖噪声，不得误分类");
        Assert.Equal(1, report.HiddenChanges.Count(entry => entry.Category == DiffCategory.BinaryFallback));
    }

    // ------------------------------------------------------------------
    // 合成导出树辅助
    // ------------------------------------------------------------------

    private static DiffReport CompareFixtures(string oldFixture, string newFixture, DiffOptions? options = null)
    {
        var baseRoot = ExportHarness.ExportAssetCached(TestPaths.RequireFixture(oldFixture));
        var mineRoot = ExportHarness.ExportAssetCached(TestPaths.RequireFixture(newFixture));
        return DiffEngine.Compare(baseRoot, mineRoot, options ?? new DiffOptions());
    }

    private static Dictionary<string, object?> Synthetic(params (string Key, object? Value)[] entries)
    {
        var tree = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["AssetPath"] = "/Game/Test/Synthetic",
        };
        foreach (var (key, value) in entries)
            tree[key] = value;
        return tree;
    }

    /// <summary><c>OtherExports[Name=&lt;exportName&gt;].Properties.X</c> 两侧取值不同的最小导出树。</summary>
    private static Dictionary<string, object?> ExportTree(string section, string exportName, int propertyValue)
    {
        return Synthetic((section, ExportList(exportName, propertyValue)));
    }

    private static List<object?> ExportList(string exportName, int propertyValue)
    {
        return new List<object?>
        {
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Name"] = exportName,
                ["Class"] = "K2Node_CallFunction",
                ["Properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["X"] = propertyValue,
                },
            },
        };
    }

    private static List<object?> GraphList(int nodeCount)
    {
        return new List<object?>
        {
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Name"] = "EventGraph",
                ["Type"] = "EdGraph",
                ["FunctionFlags"] = 0,
                ["NodeCount"] = nodeCount,
            },
        };
    }

    private static Dictionary<string, object?> NodeListTree(string exportName, int thirdNodeValue)
    {
        return Synthetic(("OtherExports", new List<object?>
        {
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Name"] = exportName,
                ["Properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["Nodes"] = new List<object?> { "NodeA", "NodeB", thirdNodeValue },
                },
            },
        }));
    }

    /// <summary>Functions 列表（导出器输出为函数导出名列表）：第 0..3 项相同，第 4 项不同。</summary>
    private static Dictionary<string, object?> FunctionsTree(string lastFunctionExportName)
    {
        return Synthetic(("Functions", new List<object?>
        {
            "AnimGraph", "AddPitch", "AddYaw", "EventGraph", lastFunctionExportName,
        }));
    }

    private static Dictionary<string, object?> DefaultPropertiesDestPropertyNamesTree(string oldValue)
    {
        return Synthetic(("DefaultProperties", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["AnimGraphNode_ControlRig"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["DestPropertyNames"] = new List<object?>
                {
                    "Prop0", "Prop1", "Prop2", "Prop3", "Prop4", "Prop5", "Prop6", "Prop7", oldValue,
                },
            },
        }));
    }

    private static Dictionary<string, object?> EnergyComponentTree(double drain)
    {
        return Synthetic(("Components", new List<object?>
        {
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Name"] = "EnergyComponent",
                ["Properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["EnergySprintDrain"] = drain,
                },
            },
        }));
    }

    private static Dictionary<string, object?> BorderSlotTree(string content)
    {
        return Synthetic(("OtherExports", new List<object?>
        {
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Name"] = "BorderSlot_1",
                ["Properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["Content"] = content,
                },
            },
        }));
    }
}