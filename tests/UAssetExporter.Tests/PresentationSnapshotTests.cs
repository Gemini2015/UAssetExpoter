using System.IO.Compression;
using System.Text;
using System.Text.Json;
using UAssetExporter.BlueprintGraph.Render;
using UAssetExporter.Diff;
using UAssetExporter.Presentation;
using Xunit.Abstractions;

namespace UAssetExporter.Tests;

/// <summary>
/// P0 S1「结构化快照」测试（契约见 artifacts/tmp/design/impl/impl-structured.md §3.2 / §4.1 / §8）：
/// <list type="bullet">
/// <item>presentation envelope schema + gzip/base64 解码 + SnapshotBundle JSON 形状；</item>
/// <item>实体计数 / 实体键（与前端 S0 path 解析同口径）/ 派生实体跳过 / imports 合成行跳过；</item>
/// <item>marked JSON tree 的变更 4 元组 <c>["@", left, right, rawRef]</c>：rawRef 指向
///       <c>semantic.concise.changes</c> 绝对下标，left/right 与该条目 base/mine 逐字符一致；</item>
/// <item>噪声叶子剔除、单实体 16KB cap、两次构建字节一致；</item>
/// <item>无 presentation 时报告与旧输出等价（additive）；</item>
/// <item>CLI <c>--format=html</c> 集成（ABP/CR 真实夹具对）与报告体积增量预算（≤15%）。</item>
/// </list>
/// 夹具：ABP_10001_old/new（真实 ABP 版本对，R2 图覆盖规则隐藏 71 条 graphCovered 噪声后精简差异为 8 条：
/// 7 条真实 DefaultProperties 变化 + 1 条 imports 集合新增）与 CR_10003_old/new（ControlRig 对，804 条精简差异）。
/// </summary>
public class PresentationSnapshotTests
{
    private const string AbpOld = "ABP_10001_old.uasset";
    private const string AbpNew = "ABP_10001_new.uasset";
    private const string CrOld = "CR_10003_old.uasset";
    private const string CrNew = "CR_10003_new.uasset";

    /// <summary>报告体积增量预算（任务口径：ABP / CR 均 ≤ +15%）。</summary>
    private const double ReportSizeBudgetPercent = 15.0;

    /// <summary>ABP 设计目标：S1 gzip+base64 增量 ≤6KB。</summary>
    private const long AbpPresentationBudgetBytes = 6 * 1024;

    private readonly ITestOutputHelper _output;

    public PresentationSnapshotTests(ITestOutputHelper output) => _output = output;

    private static readonly Lazy<DiffFixture> Abp =
        new(() => DiffFixture.Load("abp", AbpOld, AbpNew), LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<CliReport> AbpHtml =
        new(() => CliReport.Run("abp", AbpOld, AbpNew), LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<CliReport> CrHtml =
        new(() => CliReport.Run("cr", CrOld, CrNew), LazyThreadSafetyMode.ExecutionAndPublication);

    // ------------------------------------------------------------------
    // schema / 解码
    // ------------------------------------------------------------------

    [Fact]
    public void Presentation_MatchesSchema_AndBundleDecodes()
    {
        DiffFixture fixture = Abp.Value;
        Assert.NotNull(fixture.Presentation);

        // 直接检查构建器 payload envelope（报告内嵌前形状）。
        IReadOnlyDictionary<string, object?> payload = fixture.Presentation!.Payload;
        Assert.Equal(SnapshotBundleBuilder.SchemaVersion, payload["schemaVersion"]);
        Assert.Equal(SnapshotBundleBuilder.Generator, payload["generator"]);
        Assert.Equal("concise", payload["mode"]);
        Assert.Equal("concise", payload["rawSource"]);

        var snapshots = Assert.IsType<Dictionary<string, object?>>(payload["snapshots"]);
        Assert.Equal(1, snapshots["v"]);
        Assert.Equal("gzip+base64", snapshots["encoding"]);
        Assert.Equal(4, snapshots["entityCount"]);
        Assert.False(string.IsNullOrEmpty(Assert.IsType<string>(snapshots["data"])));

        // 解码 gzip+base64 后是合法 JSON 的 SnapshotBundle。
        string bundleJson = fixture.Presentation.BundleJson;
        using JsonDocument bundle = JsonDocument.Parse(bundleJson);
        JsonElement root = bundle.RootElement;
        Assert.Equal(1, root.GetProperty("v").GetInt32());
        JsonElement entities = root.GetProperty("entities");
        Assert.Equal(4, entities.GetArrayLength());
        Assert.Equal(snapshots["entityCount"], entities.GetArrayLength());

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement entity in entities.EnumerateArray())
        {
            string key = entity.GetProperty("k").GetString()!;
            keys.Add(key);
            string side = entity.GetProperty("s").GetString()!;
            Assert.True(side is "base" or "mine", $"实体 {key} 的 s 非法: {side}");
            Assert.True(entity.TryGetProperty("t", out JsonElement title));
            Assert.Equal(JsonValueKind.String, title.ValueKind);
            Assert.True(entity.GetProperty("n").GetInt32() > 0, $"实体 {key} 的 n 应 > 0");
            Assert.True(entity.TryGetProperty("d", out _), $"实体 {key} 缺少 d");
            Assert.DoesNotContain("Imports[", key, StringComparison.Ordinal);
        }

        // ABP 真实夹具对：R2 图覆盖规则把 node graph 派生噪声（graphCovered 71 条）移出精简视图后，
        // concise 只剩 7 条真实 DefaultProperties 变化 + 1 条 imports 合成行 → 4 个实体。
        // 快照仍然只对「被 concise 触及对象」生成：OtherExports / Graphs 实体不再出现。
        Assert.Equal(4, keys.Count);
        Assert.Contains("DefaultProperties.AnimGraphNode_ControlRig", keys);
        Assert.Contains("DefaultProperties.MouthRotation", keys);
        Assert.Contains("DefaultProperties.__CustomProperty_ShoulderLOffset_1837193B4193504B9C83B6B241907C3C", keys);
        Assert.Contains("DefaultProperties.__CustomProperty_ShoulderROffset_1837193B4193504B9C83B6B241907C3C", keys);
        Assert.All(keys, key => Assert.StartsWith("DefaultProperties.", key, StringComparison.Ordinal));

        SnapshotBuildStats stats = fixture.Presentation.Stats;
        Assert.Equal(8, stats.ConciseChanges);
        Assert.Equal(1, stats.SyntheticImports);
        Assert.Equal(4, stats.EntityGroups);
        Assert.Equal(4, stats.Entities);
        Assert.Equal(7, stats.MarkedLeaves);
        Assert.Equal(0, stats.SkippedDerived);
        Assert.Equal(0, stats.SkippedOversize);
        Assert.True(stats.GzipBytes > 0 && stats.Base64Bytes > stats.GzipBytes);
        _output.WriteLine(
            $"ABP S1: entities={stats.Entities}/{stats.EntityGroups}, nodes={stats.TotalNodes}, " +
            $"bundleJson={stats.BundleJsonBytes}B, gzip={stats.GzipBytes}B, base64={stats.Base64Bytes}B, " +
            $"marked={stats.MarkedLeaves}, build={stats.BuildMilliseconds}ms");
    }

    // ------------------------------------------------------------------
    // rawRef 完整性：4 元组 ↔ semantic.concise.changes
    // ------------------------------------------------------------------

    [Fact]
    public void MarkedTuples_RawRefs_MatchConciseChanges()
    {
        // 注意：ControlRig 走 CLI 的 SafeParse 两阶段解析（AssetLoader），与测试内 UAssetAPI 直读的导出树可能不同，
        // 因此 CR 的 rawRef 完整性在生产链路上验证（Cli_HtmlReport_CrPair_* 用例），这里用 ABP 真实夹具对。
        AssertRawRefIntegrity(Abp.Value, expectedCoveredChanges: 7);
    }

    private void AssertRawRefIntegrity(DiffFixture fixture, int expectedCoveredChanges)
    {
        // 注意：ControlRig 走 CLI 的 SafeParse 两阶段解析（AssetLoader），与测试内 UAssetAPI 直读的导出树可能不同，
        // 因此 CR 的 rawRef 完整性在生产链路上验证（Cli_HtmlReport_CrPair_* 用例），这里用 ABP 真实夹具对。
        string html = RenderHtml(fixture.Report, fixture.Presentation!.Payload);
        using JsonDocument report = ParseEmbeddedJson(html);
        AssertRawRefIntegrity(report.RootElement, expectedCoveredChanges);
    }

    /// <summary>
    /// marked 4 元组 ↔ <c>semantic.concise.changes</c> 完整性校验：
    /// rawRef 是 concise 数组绝对下标、left/right 与该条 base/mine 逐字符一致、kind 语义一致；
    /// 且「应嵌入的变更」全部被标记（跳过 imports 合成行 / 派生实体 / 快照侧不存在的 Removed 叶子）。
    /// </summary>
    private static void AssertRawRefIntegrity(JsonElement reportRoot, int expectedCoveredChanges)
    {
        JsonElement semantic = reportRoot.GetProperty("semantic");
        JsonElement conciseChanges = semantic.GetProperty("concise").GetProperty("changes");

        JsonElement presentation = reportRoot.GetProperty("presentation");
        JsonElement snapshots = presentation.GetProperty("snapshots");
        string bundleJson = DecodeBundle(snapshots);
        using JsonDocument bundle = JsonDocument.Parse(bundleJson);
        JsonElement entities = bundle.RootElement.GetProperty("entities");
        Assert.Equal(snapshots.GetProperty("entityCount").GetInt32(), entities.GetArrayLength());

        var marked = new Dictionary<int, (string? Left, string? Right)>();
        var entitySides = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonElement entity in entities.EnumerateArray())
        {
            string key = entity.GetProperty("k").GetString()!;
            entitySides[key] = entity.GetProperty("s").GetString()!;
            WalkMarkedTree(entity.GetProperty("d"), key, marked);
        }

        Assert.True(marked.Count > 0, "报告应内嵌至少一个变更 4 元组");
        Assert.Equal(expectedCoveredChanges, marked.Count);

        foreach ((int rawRef, (string? left, string? right)) in marked)
        {
            Assert.InRange(rawRef, 0, conciseChanges.GetArrayLength() - 1);
            JsonElement expected = conciseChanges[rawRef];
            string expectedPath = expected.GetProperty("path").GetString()!;
            Assert.DoesNotContain("Imports[", expectedPath, StringComparison.Ordinal);
            Assert.DoesNotContain("AnimBlueprintExtension", expectedPath, StringComparison.Ordinal);
            Assert.DoesNotContain("Name=RigVMModel", expectedPath, StringComparison.Ordinal);

            string? expectedBase = NullableString(expected.GetProperty("base"));
            string? expectedMine = NullableString(expected.GetProperty("mine"));
            Assert.True(expectedBase == left,
                $"rawRef={rawRef} ({expectedPath}) left 与 concise.base 不一致: [{left}] vs [{expectedBase}]");
            Assert.True(expectedMine == right,
                $"rawRef={rawRef} ({expectedPath}) right 与 concise.mine 不一致: [{right}] vs [{expectedMine}]");

            string kind = expected.GetProperty("kind").GetString()!;
            if (kind == "Added")
                Assert.Null(left);
            else if (kind == "Removed")
                Assert.Null(right);
        }

        // 应嵌入的变更集合 = 全部 concise 条目 − imports 合成行 − 派生实体变更 − 快照侧（mine）不存在的 Removed 叶子。
        var expectedRefs = new HashSet<int>();
        int index = 0;
        foreach (JsonElement change in conciseChanges.EnumerateArray())
        {
            string path = change.GetProperty("path").GetString()!;
            string kind = change.GetProperty("kind").GetString()!;
            bool covered = true;
            if (path.StartsWith("Imports[", StringComparison.Ordinal)
                || path.Contains("AnimBlueprintExtension", StringComparison.Ordinal)
                || path.Contains("Name=RigVMModel", StringComparison.Ordinal))
            {
                covered = false;
            }
            else if (kind == "Removed")
            {
                string? entityKey = FindEntityKey(entitySides, path);
                if (entityKey is not null && entitySides[entityKey] == "mine")
                    covered = false; // mine 侧不存在该叶子：4 元组无法落到快照树，留给 S0 变更树展示。
            }

            if (covered)
                expectedRefs.Add(index);
            index++;
        }

        Assert.Equal(expectedRefs.OrderBy(value => value), marked.Keys.OrderBy(value => value));
    }

    private static string? FindEntityKey(Dictionary<string, string> entitySides, string path)
    {
        string? best = null;
        foreach (string key in entitySides.Keys)
        {
            if (!path.StartsWith(key, StringComparison.Ordinal))
                continue;
            if (path.Length != key.Length && path[key.Length] != '.' && path[key.Length] != '[' && path[key.Length] != '#')
                continue;
            if (best is null || key.Length > best.Length)
                best = key;
        }

        return best;
    }

    // ------------------------------------------------------------------
    // 噪声 / 派生实体
    // ------------------------------------------------------------------

    [Fact]
    public void Bundle_ExcludesNoiseLeaves_AndDerivedEntities()
    {
        AssertCleanBundle(Abp.Value.Presentation!.BundleJson);

        SnapshotBuildStats stats = Abp.Value.Presentation!.Stats;
        // R2：ABP 精简视图不再包含 graphCovered 变更（AnimBlueprintExtension_* / Graphs[...] / OtherExports[Name=*]），
        // 这些「派生实体」根本不会进入快照构建，因此既无跳过记录，也不会出现在 bundle 里。
        Assert.Equal(0, stats.SkippedDerived);
        Assert.Empty(stats.SkippedDerivedKeys);
        Assert.All(ExtractEntityKeys(Abp.Value.Presentation!.BundleJson), key =>
            Assert.StartsWith("DefaultProperties.", key, StringComparison.Ordinal));
    }

    /// <summary>
    /// 合成导出树单测：派生 / 编译缓存实体（<c>RigVMModel</c>）默认不嵌（<see cref="SnapshotBuildOptions.ExcludeDerivedEntities"/>），
    /// 关闭选项后可见；同树上的真实语义实体始终保留。
    /// </summary>
    [Fact]
    public void SyntheticDerivedEntity_IsSkipped_UnlessOptionDisabled()
    {
        static Dictionary<string, object?> BuildTree(string compileInput, string mouthRotation)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["AssetPath"] = "/Game/Test/CR_Synthetic",
                ["DefaultProperties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["MouthRotation"] = mouthRotation,
                },
                ["OtherExports"] = new List<object?>
                {
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["Name"] = "RigVMModel",
                        ["Properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            // 不是二进制兜底叶子（CompileHash 不在 *Hash 契约集合内），属于普通语义变更。
                            ["CompileHash"] = compileInput,
                        },
                    },
                },
            };
        }

        var baseRoot = BuildTree("model-old", "rot-old");
        var mineRoot = BuildTree("model-new", "rot-new");
        DiffReport report = DiffEngine.Compare(baseRoot, mineRoot, new DiffOptions());
        Assert.Equal(2, report.ConciseChanges.Count);

        PresentationBuildResult? excluded = SnapshotBundleBuilder.TryBuild(baseRoot, mineRoot, report);
        Assert.NotNull(excluded);
        SnapshotBuildStats stats = excluded!.Stats;
        Assert.Equal(2, stats.EntityGroups);
        Assert.Equal(1, stats.SkippedDerived);
        Assert.Equal("OtherExports[Name=RigVMModel]", Assert.Single(stats.SkippedDerivedKeys));
        Assert.Equal(1, stats.Entities);
        List<string> entityKeys = ExtractEntityKeys(excluded.BundleJson);
        Assert.Equal(new[] { "DefaultProperties.MouthRotation" }, entityKeys);
        Assert.DoesNotContain("RigVMModel", excluded.BundleJson, StringComparison.Ordinal);

        PresentationBuildResult? included = SnapshotBundleBuilder.TryBuild(
            baseRoot, mineRoot, report, new SnapshotBuildOptions { ExcludeDerivedEntities = false });
        Assert.NotNull(included);
        Assert.Equal(0, included!.Stats.SkippedDerived);
        Assert.Equal(2, included.Stats.Entities);
        Assert.Contains("RigVMModel", included.BundleJson, StringComparison.Ordinal);
    }

    /// <summary>
    /// 合成导出树单测：语义叶子保留 + 4 元组标记；序列化簿记 / 二进制兜底 / Package 派生元信息等噪声叶子全部剔除；
    /// 同时覆盖 <c>Package</c>（顶层段实体）与 <c>OtherExports[identity]</c>（身份段实体）两种实体键形态。
    /// </summary>
    [Fact]
    public void SyntheticTrees_PruneNoiseLeaves_AndKeepMarkedSemanticLeaves()
    {
        static Dictionary<string, object?> BuildTree(string hash, int importCount, string objectVersion, int x)
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["AssetPath"] = "/Game/Test/ABP_Synthetic",
                ["Package"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["ImportCount"] = importCount,
                    ["ObjectVersion"] = objectVersion,
                },
                ["OtherExports"] = new List<object?>
                {
                    new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["Name"] = "NodeA",
                        ["Class"] = "K2Node_CallFunction",
                        ["RawSerialHash"] = hash,
                        ["ExtrasSize"] = 42,
                        ["Properties"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["X"] = x,
                            ["PathSegmentStartIndex"] = 3,
                            ["PathSegmentCount"] = 1,
                        },
                    },
                },
                ["Payloads"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["Trailer"] = hash,
                },
            };
        }

        var baseRoot = BuildTree("md5[aaa]", importCount: 10, objectVersion: "VER_1", x: 1);
        var mineRoot = BuildTree("md5[bbb]", importCount: 11, objectVersion: "VER_2", x: 2);
        DiffReport report = DiffEngine.Compare(baseRoot, mineRoot, new DiffOptions());
        Assert.True(report.HasChanges);

        PresentationBuildResult? result = SnapshotBundleBuilder.TryBuild(baseRoot, mineRoot, report);
        Assert.NotNull(result);
        string bundleJson = result!.BundleJson;
        Assert.Contains("\"@\"", bundleJson, StringComparison.Ordinal);
        Assert.Contains("\"X\"", bundleJson, StringComparison.Ordinal);
        Assert.Contains("\"ObjectVersion\":[\"@\",\"VER_1\",\"VER_2\",", bundleJson, StringComparison.Ordinal);

        // 噪声叶子：序列化簿记 / 二进制兜底 / Package 派生元信息。
        foreach (string noise in new[]
                 {
                     "\"RawSerialHash\"", "\"ExtrasSize\"", "\"PathSegmentStartIndex\"", "\"PathSegmentCount\"",
                     "\"ImportCount\"", "\"Payloads\"", "\"Trailer\"",
                 })
        {
            Assert.DoesNotContain(noise, bundleJson, StringComparison.Ordinal);
        }

        // Package 实体（顶层段实体键）与 OtherExports 身份段实体键。
        Assert.Contains("{\"k\":\"Package\"", bundleJson, StringComparison.Ordinal);
        Assert.Contains("OtherExports[Name=NodeA]", bundleJson, StringComparison.Ordinal);
    }

    private static void AssertCleanBundle(string bundleJson)
    {
        // 精简模式隐藏的噪声不得被 S1 快照带回（契约 §3.2 / §7 R6）。
        foreach (string noise in new[]
                 {
                     "\"RawSerialHash\"", "\"RawSerialSize\"", "\"ExtrasHash\"", "\"ExtrasSize\"",
                     "\"RawDataHash\"", "\"RawDataSize\"", "\"PathSegmentStartIndex\"", "\"PathSegmentCount\"",
                     "\"Payloads\"",
                 })
        {
            Assert.DoesNotContain(noise, bundleJson, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("\"RigVMModel\"", bundleJson, StringComparison.Ordinal);
        Assert.DoesNotContain("AnimBlueprintExtension", bundleJson, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // 单实体 cap
    // ------------------------------------------------------------------

    [Fact]
    public void EntityCap_SkipsOversizeEntities_AndKeepsSmallOnes()
    {
        DiffFixture fixture = Abp.Value;
        const int cap = 1024;
        PresentationBuildResult? capped = SnapshotBundleBuilder.TryBuild(
            fixture.BaseRoot, fixture.MineRoot, fixture.Report, new SnapshotBuildOptions { MaxEntityBytes = cap });
        Assert.NotNull(capped);

        SnapshotBuildStats stats = capped!.Stats;
        Assert.Equal(4, stats.EntityGroups);
        // R2 后 concise 只剩 4 个 DefaultProperties 实体；ControlRig 结构体实体超过 cap，其余 3 个小实体保留。
        Assert.Equal(3, stats.Entities);
        Assert.True(stats.Entities < stats.EntityGroups);
        Assert.Equal(1, stats.SkippedOversize);
        Assert.Equal("DefaultProperties.AnimGraphNode_ControlRig", Assert.Single(stats.SkippedOversizeKeys));
        Assert.DoesNotContain("DefaultProperties.AnimGraphNode_ControlRig", ExtractEntityKeys(capped.BundleJson));

        using JsonDocument bundle = JsonDocument.Parse(capped.BundleJson);
        foreach (JsonElement entity in bundle.RootElement.GetProperty("entities").EnumerateArray())
        {
            int treeBytes = Encoding.UTF8.GetByteCount(entity.GetProperty("d").GetRawText());
            Assert.True(treeBytes <= cap, $"实体 {entity.GetProperty("k").GetString()} d = {treeBytes}B 超过 cap {cap}");
        }

        // 小实体（DefaultProperties 简单属性 / 自定义属性）仍保留。
        List<string> keys = ExtractEntityKeys(capped.BundleJson);
        Assert.Contains("DefaultProperties.MouthRotation", keys);
        Assert.Contains("DefaultProperties.__CustomProperty_ShoulderLOffset_1837193B4193504B9C83B6B241907C3C", keys);
        Assert.Contains("DefaultProperties.__CustomProperty_ShoulderROffset_1837193B4193504B9C83B6B241907C3C", keys);
    }

    private static List<string> ExtractEntityKeys(string bundleJson)
    {
        using JsonDocument bundle = JsonDocument.Parse(bundleJson);
        var keys = new List<string>();
        foreach (JsonElement entity in bundle.RootElement.GetProperty("entities").EnumerateArray())
            keys.Add(entity.GetProperty("k").GetString()!);
        return keys;
    }

    // ------------------------------------------------------------------
    // 确定性
    // ------------------------------------------------------------------

    [Fact]
    public void Build_IsDeterministic_AcrossRunsAndFreshExports()
    {
        DiffFixture fixture = Abp.Value;
        PresentationBuildResult first = fixture.Presentation!;
        PresentationBuildResult second = SnapshotBundleBuilder.TryBuild(fixture.BaseRoot, fixture.MineRoot, fixture.Report)!;
        Assert.Equal(first.BundleJson, second.BundleJson, StringComparer.Ordinal);
        Assert.Equal(SnapshotData(first), SnapshotData(second), StringComparer.Ordinal);

        // 独立两次导出（不复用缓存）后再次构建：字节仍一致（导出树本身也是确定性的）。
        string basePath = TestPaths.RequireFixture(AbpOld);
        string minePath = TestPaths.RequireFixture(AbpNew);
        var freshBase = ExportHarness.ExportAsset(basePath);
        var freshMine = ExportHarness.ExportAsset(minePath);
        DiffReport freshReport = DiffEngine.Compare(freshBase, freshMine, new DiffOptions());
        PresentationBuildResult fresh = SnapshotBundleBuilder.TryBuild(freshBase, freshMine, freshReport)!;

        Assert.Equal(first.BundleJson, fresh.BundleJson, StringComparer.Ordinal);
        Assert.Equal(first.Stats.Entities, fresh.Stats.Entities);
    }

    // ------------------------------------------------------------------
    // additive：无 presentation 时报告与旧输出等价；无变更时不输出
    // ------------------------------------------------------------------

    [Fact]
    public void Report_WithoutPresentation_IsByteEquivalent_AndOmitsKey()
    {
        DiffFixture fixture = Abp.Value;
        var input = new GraphHtmlReportInput { SemanticDiff = fixture.Report };
        string withoutPresentation = GraphHtmlReport.Render(input);
        string withPresentation = RenderHtml(fixture.Report, fixture.Presentation!.Payload);

        using JsonDocument oldDocument = ParseEmbeddedJson(withoutPresentation);
        using JsonDocument newDocument = ParseEmbeddedJson(withPresentation);
        JsonElement oldRoot = oldDocument.RootElement;
        JsonElement newRoot = newDocument.RootElement;

        Assert.False(oldRoot.TryGetProperty("presentation", out _), "未传 Presentation 时不应出现 presentation 键");
        Assert.Equal(
            new[] { "schemaVersion", "generatedAt", "generator", "base", "mine", "graphSummary", "semantic", "warnings" },
            oldRoot.EnumerateObject().Select(property => property.Name).ToArray());

        Assert.True(newRoot.TryGetProperty("presentation", out _), "传入 Presentation 时应输出 presentation 键");

        // 除 presentation 外，两段 JSON 的 semantic / warnings 载荷逐字符相同（additive 契约）。
        Assert.Equal(oldRoot.GetProperty("semantic").GetRawText(), newRoot.GetProperty("semantic").GetRawText());
        Assert.Equal(oldRoot.GetProperty("warnings").GetRawText(), newRoot.GetProperty("warnings").GetRawText());

        // 无变更（同一资产自比较）时不构建 presentation。
        string camera = TestPaths.RequireFixture(FixtureCatalog.CameraOld);
        var root = ExportHarness.ExportAssetCached(camera);
        DiffReport noChanges = DiffEngine.Compare(root, root, new DiffOptions());
        Assert.False(noChanges.HasChanges);
        Assert.Null(SnapshotBundleBuilder.TryBuild(root, root, noChanges));
    }

    // ------------------------------------------------------------------
    // --format=html CLI 集成（真实夹具对）
    // ------------------------------------------------------------------

    [Fact]
    public void Cli_HtmlReport_EmbedsDecodablePresentation()
    {
        CliReport abp = AbpHtml.Value;
        Assert.Equal(1, abp.ExitCode);
        Assert.True(File.Exists(abp.OutputPath), $"CLI 未写出报告: {abp.OutputPath}");

        using JsonDocument document = ParseEmbeddedJson(abp.Html);
        JsonElement root = document.RootElement;
        Assert.True(root.TryGetProperty("presentation", out JsonElement presentation));

        Assert.Equal(SnapshotBundleBuilder.SchemaVersion, presentation.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(SnapshotBundleBuilder.Generator, presentation.GetProperty("generator").GetString());
        Assert.Equal("concise", presentation.GetProperty("mode").GetString());
        Assert.Equal("concise", presentation.GetProperty("rawSource").GetString());

        JsonElement snapshots = presentation.GetProperty("snapshots");
        Assert.Equal(1, snapshots.GetProperty("v").GetInt32());
        Assert.Equal("gzip+base64", snapshots.GetProperty("encoding").GetString());
        int entityCount = snapshots.GetProperty("entityCount").GetInt32();
        Assert.Equal(4, entityCount);

        string bundleJson = DecodeBundle(snapshots);
        using JsonDocument bundle = JsonDocument.Parse(bundleJson);
        Assert.Equal(1, bundle.RootElement.GetProperty("v").GetInt32());
        Assert.Equal(entityCount, bundle.RootElement.GetProperty("entities").GetArrayLength());
        Assert.Contains("DefaultProperties.AnimGraphNode_ControlRig", bundleJson, StringComparison.Ordinal);
        Assert.Contains("[\"@\",", bundleJson, StringComparison.Ordinal);
        Assert.DoesNotContain("AnimBlueprintExtension", bundleJson, StringComparison.Ordinal);
        // graphCovered 变更只在完整模式可见，不属于精简快照实体。
        Assert.DoesNotContain("OtherExports[Name=", bundleJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_HtmlReport_CrPair_PresentationAndBudget()
    {
        CliReport cr = CrHtml.Value;
        Assert.Equal(1, cr.ExitCode);
        using JsonDocument report = ParseEmbeddedJson(cr.Html);
        JsonElement root = report.RootElement;
        JsonElement presentation = root.GetProperty("presentation");
        JsonElement snapshots = presentation.GetProperty("snapshots");
        int entityCount = snapshots.GetProperty("entityCount").GetInt32();
        Assert.True(entityCount >= 140, $"CR 对实体数应 ≥140，实际 {entityCount}");
        Assert.True(entityCount <= 160, $"CR 对实体数应 ≤160，实际 {entityCount}");

        string bundleJson = DecodeBundle(snapshots);
        using JsonDocument bundle = JsonDocument.Parse(bundleJson);
        JsonElement entities = bundle.RootElement.GetProperty("entities");
        Assert.Equal(entityCount, entities.GetArrayLength());
        Assert.Contains("OtherExports[Name=CR_10003]", bundleJson, StringComparison.Ordinal);
        Assert.Contains("[\"@\",", bundleJson, StringComparison.Ordinal);

        // 噪声叶子（精简模式隐藏的字段）不得被 S1 带回；派生实体（RigVMModel 编译缓存）不嵌。
        foreach (string noise in new[]
                 {
                     "\"RawSerialHash\"", "\"RawSerialSize\"", "\"RawDataHash\"", "\"RawDataSize\"",
                     "\"PathSegmentStartIndex\"", "\"PathSegmentCount\"", "\"Payloads\"", "\"RigVMModel\"",
                 })
        {
            Assert.DoesNotContain(noise, bundleJson, StringComparison.Ordinal);
        }

        // rawRef 完整性：marked 4 元组 ↔ semantic.concise.changes（CR 走生产链路 SafeParse，与 CLI 输出同一份数据）。
        // CR_10003 对：804 条 concise 中 1 条 imports 合成行 + 7 条 mine 侧不存在的 Removed 叶子 +
        // 1 条 RigVMModel 派生实体变更 = 795（R2 图覆盖规则额外隐藏了 8 条节点引用槽位噪声，不再计入 marked）。
        AssertRawRefIntegrity(root, expectedCoveredChanges: 795);

        // R2：图覆盖分类在 CR 对里隐藏 8 条 `.Properties.Nodes[...]` 节点引用槽位噪声（812 → 804）。
        JsonElement semantic = root.GetProperty("semantic");
        Assert.Equal(8, semantic.GetProperty("categories").GetProperty("graphCovered").GetInt32());
        Assert.Equal(8, semantic.GetProperty("hidden").GetProperty("graphCovered").GetInt32());
        Assert.Equal(804, semantic.GetProperty("concise").GetProperty("changes").GetArrayLength());

        // 体积增量预算（任务口径 ≤15%；设计目标 CR ≤10KB，见 REPORT 风险记录）。
        double percent = ComputePresentationSizeIncreasePercent(cr.Html, out long deltaBytes, out long baseBytes);
        _output.WriteLine(
            $"CR S1: entities={entityCount}, base64={snapshots.GetProperty("data").GetString()!.Length}B, " +
            $"报告 base={baseBytes}B, presentation=+{deltaBytes}B, 增量={percent:0.00}%");
        Assert.True(percent <= ReportSizeBudgetPercent,
            $"CR 报告增量应在 {ReportSizeBudgetPercent}% 内，实际 {percent:0.00}%（+{deltaBytes}B / {baseBytes}B）");
        Assert.True(percent > 0, "presentation 应带来正的体积增量");
    }

    [Fact]
    public void Cli_HtmlReport_AbpPair_SizeIncreaseWithinBudget()
    {
        CliReport abp = AbpHtml.Value;
        double percent = ComputePresentationSizeIncreasePercent(abp.Html, out long deltaBytes, out long baseBytes);
        _output.WriteLine($"ABP 报告体积: base={baseBytes}B, presentation=+{deltaBytes}B, 增量={percent:0.00}%");
        Assert.True(percent <= ReportSizeBudgetPercent,
            $"ABP 报告增量应在 {ReportSizeBudgetPercent}% 内，实际 {percent:0.00}%（+{deltaBytes}B / {baseBytes}B）");
        Assert.True(deltaBytes <= AbpPresentationBudgetBytes,
            $"ABP S1 增量应 ≤6KB（设计目标），实际 +{deltaBytes}B");
    }

    // ------------------------------------------------------------------
    // --tortoise 链路也带 presentation（与 --format=html 共用 BuildHtmlReportContent）
    // ------------------------------------------------------------------

    [Fact]
    public void Cli_TortoiseReport_EmbedsDecodablePresentation()
    {
        using var temp = TemporaryDirectory.Create("presentation-tortoise");
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["TMP"] = temp.Path,
            ["TEMP"] = temp.Path,
        };

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            environment,
            "diff",
            $"--base={TestPaths.RequireFixture(AbpOld)}",
            $"--mine={TestPaths.RequireFixture(AbpNew)}",
            "--tortoise");

        // Tortoise 模式除参数错误外恒 exit 0（有语义差异也返回 0）。
        Assert.Equal(0, exitCode);
        Assert.Contains("报告:", stdout, StringComparison.Ordinal);
        string? reportPath = Directory.EnumerateFiles(temp.Path, "diff.html", SearchOption.AllDirectories)
            .FirstOrDefault();
        Assert.NotNull(reportPath);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(reportPath)!, "diff-error.txt")),
            $"Tortoise 成功场景不应写 diff-error.txt（stderr={stderr}）");

        string html = File.ReadAllText(reportPath!, Encoding.UTF8);
        using JsonDocument document = ParseEmbeddedJson(html);
        JsonElement root = document.RootElement;
        Assert.True(root.TryGetProperty("presentation", out JsonElement presentation),
            "--tortoise 报告也应内嵌 presentation（与 --format=html 共用构建链路）");
        Assert.Equal("concise", presentation.GetProperty("rawSource").GetString());
        JsonElement snapshots = presentation.GetProperty("snapshots");
        Assert.Equal(4, snapshots.GetProperty("entityCount").GetInt32());
        using JsonDocument bundle = JsonDocument.Parse(DecodeBundle(snapshots));
        Assert.Equal(4, bundle.RootElement.GetProperty("entities").GetArrayLength());
    }

    // ------------------------------------------------------------------
    // --format=json 输出不变（presentation 只进 HTML 报告）
    // ------------------------------------------------------------------

    [Fact]
    public void Cli_JsonFormat_HasNoPresentation()
    {
        var (exitCode, stdout, _) = CliBuildGuard.RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--format=json");

        Assert.Equal(1, exitCode);
        Assert.DoesNotContain("\"presentation\"", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("snapshots", stdout, StringComparison.Ordinal);

        using JsonDocument document = JsonDocument.Parse(stdout);
        JsonElement root = document.RootElement;
        Assert.True(root.GetProperty("hasChanges").GetBoolean());
        Assert.True(root.GetProperty("changes").GetArrayLength() >= 1);
        Assert.True(root.GetProperty("summary").GetProperty("changed").GetInt32() >= 1);
        Assert.False(root.TryGetProperty("presentation", out _));
    }

    // ------------------------------------------------------------------
    // 真实 CLI 报告的无 presentation 等价性（--ignore=** 使 concise 投影为空 → 不输出 presentation）
    // ------------------------------------------------------------------

    [Fact]
    public void Cli_Report_WithoutPresentation_KeepsOldPayloadShape()
    {
        using var temp = TemporaryDirectory.Create("presentation-ignore-all");
        string outputPath = temp.File("ignored.html");
        string basePath = TestPaths.RequireFixture(FixtureCatalog.CameraOld);
        string minePath = TestPaths.RequireFixture(FixtureCatalog.CameraNew);

        var (exitCode, _, _) = CliBuildGuard.RunCli(
            "diff",
            $"--base={basePath}",
            $"--mine={minePath}",
            "--ignore=**",
            "--format=html",
            $"--output={outputPath}");

        // --ignore=** 把语义差异全部归入 Ignored；图 diff 为 0 → 退出码 0。
        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(outputPath));
        string html = File.ReadAllText(outputPath, Encoding.UTF8);
        using JsonDocument document = ParseEmbeddedJson(html);
        JsonElement root = document.RootElement;

        // 旧报告形态：8 个顶层键，无 presentation。
        Assert.Equal(
            new[] { "schemaVersion", "generatedAt", "generator", "base", "mine", "graphSummary", "semantic", "warnings" },
            root.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.False(root.TryGetProperty("presentation", out _),
            "--ignore=** 后 concise 为空，真实 CLI 报告不应出现 presentation");

        JsonElement semantic = root.GetProperty("semantic");
        Assert.False(semantic.GetProperty("hasChanges").GetBoolean());
        Assert.Equal(0, semantic.GetProperty("concise").GetProperty("changes").GetArrayLength());

        DiffReport expected = DiffEngine.Compare(
            ExportHarness.ExportAssetCached(basePath),
            ExportHarness.ExportAssetCached(minePath),
            new DiffOptions { IgnorePatterns = new[] { "**" } });
        Assert.False(expected.HasChanges);
        Assert.True(expected.Ignored.Count > 0, "相机版本对应有被忽略的语义差异");
        ReportTestUtil.AssertSemanticPayloadMatchesDiffReport(semantic, expected);
    }

    // ------------------------------------------------------------------
    // --diff-mode=full 下 rawRef 仍指向同一份 semantic.concise.changes
    // ------------------------------------------------------------------

    [Fact]
    public void Cli_FullDiffMode_RawRefsStillPointToConciseChanges()
    {
        CliReport concise = AbpHtml.Value;
        CliReport full = CliReport.Run("abp-full", AbpOld, AbpNew, "--diff-mode=full");

        using JsonDocument conciseDocument = ParseEmbeddedJson(concise.Html);
        using JsonDocument fullDocument = ParseEmbeddedJson(full.Html);
        JsonElement conciseRoot = conciseDocument.RootElement;
        JsonElement fullRoot = fullDocument.RootElement;

        Assert.Equal("concise", conciseRoot.GetProperty("semantic").GetProperty("mode").GetString());
        Assert.Equal("full", fullRoot.GetProperty("semantic").GetProperty("mode").GetString());

        // 完整模式内嵌的 concise 投影（rawRef 基准）与精简模式逐字符一致；presentation 也字节一致。
        Assert.Equal(
            conciseRoot.GetProperty("semantic").GetProperty("concise").GetRawText(),
            fullRoot.GetProperty("semantic").GetProperty("concise").GetRawText());
        Assert.Equal(
            conciseRoot.GetProperty("presentation").GetProperty("snapshots").GetProperty("data").GetString(),
            fullRoot.GetProperty("presentation").GetProperty("snapshots").GetProperty("data").GetString());

        // 报告内嵌的 semantic.changes 始终是全量数据（两种模式都内嵌），--diff-mode 只改变默认展示模式；
        // 因此 rawRef 在两种模式下都指向同一份 semantic.concise.changes。
        Assert.Equal(
            conciseRoot.GetProperty("semantic").GetProperty("changes").GetArrayLength(),
            fullRoot.GetProperty("semantic").GetProperty("changes").GetArrayLength());
        AssertRawRefIntegrity(fullRoot, expectedCoveredChanges: 7);
    }

    // ------------------------------------------------------------------
    // 公共设施
    // ------------------------------------------------------------------

    private sealed record DiffFixture(
        Dictionary<string, object?> BaseRoot,
        Dictionary<string, object?> MineRoot,
        DiffReport Report,
        PresentationBuildResult? Presentation)
    {
        public static DiffFixture Load(string label, string oldFixture, string newFixture)
        {
            string basePath = TestPaths.RequireFixture(oldFixture);
            string minePath = TestPaths.RequireFixture(newFixture);
            var baseRoot = ExportHarness.ExportAssetCached(basePath);
            var mineRoot = ExportHarness.ExportAssetCached(minePath);
            DiffReport report = DiffEngine.Compare(baseRoot, mineRoot, new DiffOptions());
            PresentationBuildResult? presentation = SnapshotBundleBuilder.TryBuild(baseRoot, mineRoot, report);
            if (presentation is null)
                throw new InvalidOperationException($"{label}: S1 presentation 构建失败（应成功）");
            return new DiffFixture(baseRoot, mineRoot, report, presentation);
        }
    }

    private sealed record CliReport(string Html, string OutputPath, int ExitCode)
    {
        public static CliReport Run(string label, string oldFixture, string newFixture, params string[] extraArguments)
        {
            string directory = TestPaths.CreateTempDirectory("presentation-" + label);
            string outputPath = Path.Combine(directory, label + ".html");
            var arguments = new List<string>
            {
                "diff",
                $"--base={TestPaths.RequireFixture(oldFixture)}",
                $"--mine={TestPaths.RequireFixture(newFixture)}",
                "--format=html",
                $"--output={outputPath}",
            };
            arguments.AddRange(extraArguments);
            var (exitCode, _, _) = CliBuildGuard.RunCli(arguments.ToArray());
            if (!File.Exists(outputPath))
                throw new InvalidOperationException($"{label}: CLI 未写出 HTML 报告 {outputPath}");
            string html = File.ReadAllText(outputPath, Encoding.UTF8);
            return new CliReport(html, outputPath, exitCode);
        }
    }

    private static string RenderHtml(DiffReport report, IReadOnlyDictionary<string, object?>? presentation)
    {
        return GraphHtmlReport.Render(new GraphHtmlReportInput
        {
            SemanticDiff = report,
            Presentation = presentation,
        });
    }

    private static string DecodeBundle(JsonElement snapshots)
    {
        byte[] gzipBytes = Convert.FromBase64String(snapshots.GetProperty("data").GetString()!);
        using var input = new MemoryStream(gzipBytes);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static JsonDocument ParseEmbeddedJson(string html) => ReportTestUtil.ParseEmbeddedJson(html);

    private static string? NullableString(JsonElement element)
        => element.ValueKind == JsonValueKind.Null ? null : element.GetString();

    /// <summary>
    /// 报告体积增量：presentation 是 payload 最后一个键（语义段之后），从内嵌 JSON 中剥离它即可得到旧报告体积。
    /// 返回增量百分比（相对不含 presentation 的报告字节数）。
    /// </summary>
    private static double ComputePresentationSizeIncreasePercent(string html, out long deltaBytes, out long baseBytes)
    {
        string embedded = ReportTestUtil.ExtractEmbeddedJson(html);
        int index = embedded.IndexOf("\"presentation\":", StringComparison.Ordinal);
        Assert.True(index > 0, "内嵌 JSON 缺少 presentation 段");
        Assert.EndsWith("}", embedded, StringComparison.Ordinal);
        string deltaText = embedded[(index - 1)..^1]; // 前导逗号 + presentation 对象（不含根对象闭合符）

        long htmlBytes = Encoding.UTF8.GetByteCount(html);
        deltaBytes = Encoding.UTF8.GetByteCount(deltaText);
        baseBytes = htmlBytes - deltaBytes;
        Assert.True(baseBytes > 0);
        return deltaBytes * 100.0 / baseBytes;
    }

    /// <summary>递归遍历 marked JSON tree，收集变更 4 元组 rawRef/left/right。</summary>
    private static void WalkMarkedTree(
        JsonElement node,
        string path,
        Dictionary<int, (string? Left, string? Right)> marked)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Array:
                if (node.GetArrayLength() == 4
                    && node[0].ValueKind == JsonValueKind.String
                    && node[0].GetString() == "@")
                {
                    int rawRef = node[3].GetInt32();
                    Assert.True(marked.TryAdd(rawRef, (NullableString(node[1]), NullableString(node[2]))),
                        $"rawRef={rawRef} 在快照中被标记了两次（path={path}）");
                    return;
                }

                int index = 0;
                foreach (JsonElement item in node.EnumerateArray())
                {
                    WalkMarkedTree(item, path + "[" + index + "]", marked);
                    index++;
                }

                return;

            case JsonValueKind.Object:
                foreach (JsonProperty property in node.EnumerateObject())
                    WalkMarkedTree(property.Value, path + "." + property.Name, marked);
                return;
        }
    }

    private static string SnapshotData(PresentationBuildResult result)
        => (string)((Dictionary<string, object?>)result.Payload["snapshots"]!)["data"]!;
}