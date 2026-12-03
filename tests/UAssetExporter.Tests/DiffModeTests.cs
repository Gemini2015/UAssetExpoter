using System.Text.Json;
using UAssetExporter.BlueprintGraph;
using UAssetExporter.BlueprintGraph.Render;
using UAssetExporter.Diff;

namespace UAssetExporter.Tests;

/// <summary>
/// v4「精简 / 完整」语义 diff 模式 + 两栏左右对照 HTML 报告测试。
/// <para>
/// 覆盖：imports 索引漂移按值集合比较、序列化簿记 / 二进制兜底 / 存档派生元信息隐藏、
/// 保守原则（不确定字段保留为语义）、JSON 双模式计数与分类、console/markdown 适配、
/// 两栏 HTML 内嵌全量数据 + 模式切换标记、退出码语义（精简隐藏差异不得让 exit=0）。
/// </para>
/// </summary>
public class DiffModeTests
{
    // ------------------------------------------------------------------
    // Imports：按值集合比较
    // ------------------------------------------------------------------

    [Fact]
    public void Concise_ImportsUseValueSetComparison_NoIndexDrift()
    {
        var baseTree = ImportsTree("/Script/Engine", "/Script/Engine.Actor", "/Script/GamePlay");
        var mineTree = ImportsTree(
            "/Script/CoreUObject.Vector",
            "/Script/Engine",
            "/Script/Engine.Actor",
            "/Script/GamePlay",
            "/Script/UnrealEd.SceneThumbnailInfo");

        var full = DiffEngine.Compare(baseTree, mineTree, new DiffOptions { Mode = DiffMode.Full });
        var concise = DiffEngine.Compare(baseTree, mineTree); // 默认 Concise

        // 原始全量口径不受模式影响：插入一条 import 产生 3 条 changed + 2 条 added 的索引漂移。
        Assert.True(full.HasChanges);
        Assert.True(concise.HasChanges);
        Assert.Equal(5, full.Changes.Count);
        Assert.Equal(5, concise.Changes.Count);
        Assert.All(full.Changes, entry => Assert.Equal(DiffCategory.Imports, entry.Category));
        Assert.All(full.Changes, entry => Assert.True(entry.HiddenInConcise));
        Assert.Equal(5, concise.HiddenCount);

        // 精简投影：只列真正新增的 import 值（按值集合比较，与下标无关）。
        Assert.Equal(2, concise.ConciseChanges.Count);
        Assert.All(concise.ConciseChanges, entry => Assert.Equal(ChangeKind.Added, entry.Kind));
        Assert.All(concise.ConciseChanges, entry => Assert.Equal(DiffCategory.Imports, entry.Category));
        Assert.Contains(concise.ConciseChanges,
            entry => entry.Path == "Imports[+ /Script/CoreUObject.Vector]");
        Assert.Contains(concise.ConciseChanges,
            entry => entry.Path == "Imports[+ /Script/UnrealEd.SceneThumbnailInfo]");
        Assert.DoesNotContain(concise.ConciseChanges, entry => entry.Path.Contains("Imports[0", StringComparison.Ordinal));

        // 完整模式保留历史行为（下标路径），精简模式不再出现索引路径。
        var fullText = DiffFormatters.Format("Synthetic", full, "console");
        Assert.Contains("Imports[0]", fullText, StringComparison.Ordinal);
        var conciseText = DiffFormatters.Format("Synthetic", concise, "console");
        Assert.Contains("Imports[+ /Script/CoreUObject.Vector]", conciseText, StringComparison.Ordinal);
        Assert.DoesNotContain("Imports[0]", conciseText, StringComparison.Ordinal);
        Assert.Contains("imports 索引漂移 5 条", conciseText, StringComparison.Ordinal);
        Assert.Contains("--diff-mode=full", conciseText, StringComparison.Ordinal);
    }

    [Fact]
    public void Concise_ImportsRemovedValues_AreReportedReadably()
    {
        var baseTree = ImportsTree("/Script/Engine", "/Script/Obsolete.Thing");
        var mineTree = ImportsTree("/Script/Engine");

        var report = DiffEngine.Compare(baseTree, mineTree);

        var removed = Assert.Single(report.ConciseChanges);
        Assert.Equal(ChangeKind.Removed, removed.Kind);
        Assert.Equal(DiffCategory.Imports, removed.Category);
        Assert.Equal("Imports[- /Script/Obsolete.Thing]", removed.Path);
        Assert.Equal("/Script/Obsolete.Thing", removed.BaseValue);
        Assert.Null(removed.MineValue);
    }

    // ------------------------------------------------------------------
    // 序列化簿记 / 二进制兜底 / 派生元信息
    // ------------------------------------------------------------------

    [Fact]
    public void Concise_HidesSerializationBookkeeping_KeepsSemanticSiblings()
    {
        var baseTree = PropertyAccessTree(copyType: "Plain", pathSegmentStartIndex: 25, pathSegmentCount: 2);
        var mineTree = PropertyAccessTree(copyType: "Struct", pathSegmentStartIndex: 24, pathSegmentCount: 1);

        var full = DiffEngine.Compare(baseTree, mineTree, new DiffOptions { Mode = DiffMode.Full });
        var concise = DiffEngine.Compare(baseTree, mineTree);

        Assert.Equal(3, full.Changes.Count);
        Assert.Contains(full.Changes,
            entry => entry.Path.EndsWith("PathSegmentStartIndex", StringComparison.Ordinal)
                     && entry.Category == DiffCategory.Serialization);
        Assert.Contains(full.Changes,
            entry => entry.Path.EndsWith("PathSegmentCount", StringComparison.Ordinal)
                     && entry.Category == DiffCategory.Serialization);
        Assert.Equal(2, concise.HiddenCount);
        Assert.Equal(2, concise.CategoryCounts[DiffCategory.Serialization]);

        var kept = Assert.Single(concise.ConciseChanges);
        Assert.Equal(DiffCategory.Semantic, kept.Category);
        Assert.EndsWith("Copies[0].Type", kept.Path, StringComparison.Ordinal);

        var conciseText = DiffFormatters.Format("Synthetic", concise, "console");
        Assert.Contains("序列化簿记 2 条", conciseText, StringComparison.Ordinal);
        Assert.DoesNotContain("PathSegmentStartIndex", conciseText, StringComparison.Ordinal);
    }

    [Fact]
    public void Concise_HidesBinaryFallback_ButKeepsHasChangesAndCounts()
    {
        var baseTree = BinaryTree("md5[aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa]", 10, "md5[11111111111111111111111111111111]");
        var mineTree = BinaryTree("md5[bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb]", 11, "md5[22222222222222222222222222222222]");

        var full = DiffEngine.Compare(baseTree, mineTree, new DiffOptions { Mode = DiffMode.Full });
        var concise = DiffEngine.Compare(baseTree, mineTree);

        Assert.Equal(3, full.Changes.Count);
        Assert.All(full.Changes, entry => Assert.True(entry.IsBinary));
        Assert.All(full.Changes, entry => Assert.Equal(DiffCategory.BinaryFallback, entry.Category));

        Assert.True(concise.HasChanges, "二进制差异被隐藏后 HasChanges 仍必须为 true（退出码语义不变）");
        Assert.Empty(concise.ConciseChanges);
        Assert.Equal(3, concise.HiddenCount);
        Assert.Equal(0, concise.ConciseSummary.BinaryChanged);

        // console 精简模式：明确说明全部差异属于序列化机制噪声，并提示完整模式。
        var text = DiffFormatters.Format("Synthetic", concise, "console");
        Assert.Contains("没有需要展示的用户语义差异", text, StringComparison.Ordinal);
        Assert.Contains("二进制兜底 3 条", text, StringComparison.Ordinal);
        Assert.Contains("Summary: 0 changed, 0 added, 0 removed, 0 binary", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Binary payload changes", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Concise_HidesDerivedPackageMetadata_ButKeepsVersionFields()
    {
        var baseTree = PackageTree("5.6.1-44394996", importCount: 11, exportCount: 4, objectVersion: "522");
        var mineTree = PackageTree("0.0.0-0", importCount: 13, exportCount: 5, objectVersion: "523");

        var full = DiffEngine.Compare(baseTree, mineTree, new DiffOptions { Mode = DiffMode.Full });
        var concise = DiffEngine.Compare(baseTree, mineTree);

        Assert.Equal(4, full.Changes.Count);
        Assert.Equal(3, concise.HiddenCount);
        Assert.Equal(3, concise.CategoryCounts[DiffCategory.DerivedSaveMetadata]);

        // 保守原则：ObjectVersion 仍算语义（可能代表引擎升级），PackageFlags 同理。
        var kept = Assert.Single(concise.ConciseChanges);
        Assert.Equal("Package.ObjectVersion", kept.Path);
        Assert.Equal(DiffCategory.Semantic, kept.Category);
    }

    [Fact]
    public void Concise_IsConfigurable_UnknownFieldsStaySemantic()
    {
        var baseTree = new Dictionary<string, object?>
        {
            ["Custom"] = new Dictionary<string, object?>
            {
                ["BookkeepIndex"] = 1,
                ["PathSegmentStartIndex"] = 5,
            },
        };
        var mineTree = new Dictionary<string, object?>
        {
            ["Custom"] = new Dictionary<string, object?>
            {
                ["BookkeepIndex"] = 2,
                ["PathSegmentStartIndex"] = 6,
            },
        };

        // 默认规则：只把 PathSegmentStartIndex 视为簿记；BookkeepIndex 是未知字段 → 保留为语义。
        var defaults = DiffEngine.Compare(baseTree, mineTree);
        Assert.Single(defaults.ConciseChanges);
        Assert.EndsWith("BookkeepIndex", defaults.ConciseChanges[0].Path, StringComparison.Ordinal);

        // 自定义规则：把 BookkeepIndex 也加入序列化簿记 → 精简模式下两条都隐藏。
        var rules = new ConciseDiffRules
        {
            SerializationLeafNames = new HashSet<string>(StringComparer.Ordinal)
            {
                "PathSegmentStartIndex", "BookkeepIndex",
            },
        };
        var configured = DiffEngine.Compare(baseTree, mineTree, new DiffOptions { Rules = rules });
        Assert.Empty(configured.ConciseChanges);
        Assert.Equal(2, configured.HiddenCount);
    }

    // ------------------------------------------------------------------
    // JSON / console 双模式口径
    // ------------------------------------------------------------------

    [Fact]
    public void JsonFormat_CarriesBothModeCountsCategoriesAndHiddenBreakdown()
    {
        var baseTree = ImportsTree("/Script/Engine");
        var mineTree = ImportsTree("/Script/Engine", "/Script/CoreUObject.Vector");
        baseTree["Package"] = new Dictionary<string, object?> { ["ImportCount"] = 1 };
        mineTree["Package"] = new Dictionary<string, object?> { ["ImportCount"] = 2 };

        var report = DiffEngine.Compare(baseTree, mineTree);
        var json = DiffFormatters.Format("Synthetic", report, "json");

        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.Equal("concise", root.GetProperty("diffMode").GetString());
        Assert.True(root.GetProperty("hasChanges").GetBoolean());

        // summary = 全量原始口径；counts.full / counts.concise = 两种模式计数。
        Assert.Equal(1, root.GetProperty("summary").GetProperty("added").GetInt32());
        JsonElement counts = root.GetProperty("counts");
        Assert.Equal(1, counts.GetProperty("full").GetProperty("added").GetInt32());
        Assert.Equal(1, counts.GetProperty("full").GetProperty("changed").GetInt32());
        Assert.Equal(1, counts.GetProperty("concise").GetProperty("added").GetInt32());

        JsonElement categories = root.GetProperty("categories");
        Assert.Equal(1, categories.GetProperty("imports").GetInt32());
        Assert.Equal(1, categories.GetProperty("derivedSaveMetadata").GetInt32());
        Assert.Equal(0, categories.GetProperty("semantic").GetInt32());

        JsonElement hidden = root.GetProperty("hidden");
        Assert.Equal(2, hidden.GetProperty("total").GetInt32());
        Assert.Equal(1, hidden.GetProperty("imports").GetInt32());
        Assert.Equal(1, hidden.GetProperty("derivedSaveMetadata").GetInt32());

        JsonElement changes = root.GetProperty("changes");
        Assert.Equal(1, changes.GetArrayLength());
        JsonElement change = changes[0];
        Assert.Equal("imports", change.GetProperty("category").GetString());
        Assert.False(change.GetProperty("noise").GetBoolean());
        Assert.StartsWith("Imports[+ /Script/CoreUObject.Vector]", change.GetProperty("path").GetString());
    }

    [Fact]
    public void Format_AdaptsToMode_WithHiddenSummary()
    {
        var baseTree = ImportsTree("/Script/Engine");
        var mineTree = ImportsTree("/Script/Engine", "/Script/CoreUObject.Vector");

        var concise = DiffEngine.Compare(baseTree, mineTree);
        var full = DiffEngine.Compare(baseTree, mineTree, new DiffOptions { Mode = DiffMode.Full });

        var conciseMarkdown = DiffFormatters.FormatMarkdown(concise);
        Assert.Contains("精简模式：已隐藏", conciseMarkdown, StringComparison.Ordinal);
        Assert.Contains("Imports[+ /Script/CoreUObject.Vector]", conciseMarkdown, StringComparison.Ordinal);
        Assert.DoesNotContain("Imports[1", conciseMarkdown, StringComparison.Ordinal);

        var fullMarkdown = DiffFormatters.FormatMarkdown(full);
        Assert.DoesNotContain("精简模式：已隐藏", fullMarkdown, StringComparison.Ordinal);
        Assert.Contains("Imports[1]", fullMarkdown, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // HTML 报告：两栏对照 + 内嵌双模式数据 + 切换控件
    // ------------------------------------------------------------------

    [Fact]
    public void HtmlReport_EmbedsBothModesAndTwoColumnToggleMarkers()
    {
        var baseTree = ImportsTree("/Script/Engine");
        var mineTree = ImportsTree("/Script/Engine", "/Script/CoreUObject.Vector");
        var report = DiffEngine.Compare(baseTree, mineTree);
        string html = RenderForSemantic(report);

        ReportTestUtil.AssertFourTabMarkers(html);
        ReportTestUtil.AssertInteractionMarkers(html);
        ReportTestUtil.AssertNoExternalReferences(html);

        using JsonDocument document = ReportTestUtil.ParseEmbeddedJson(html);
        JsonElement semantic = document.RootElement.GetProperty("semantic");
        Assert.Equal("concise", semantic.GetProperty("mode").GetString());
        Assert.Equal(1, semantic.GetProperty("concise").GetProperty("changes").GetArrayLength());
        Assert.Equal(1, semantic.GetProperty("concise").GetProperty("counts").GetProperty("added").GetInt32());
        Assert.Equal(1, semantic.GetProperty("hidden").GetProperty("total").GetInt32());
        Assert.Equal(1, semantic.GetProperty("categories").GetProperty("imports").GetInt32());
        // 内嵌 JSON 一次包含全量 + 精简两种模式，前端切换无需重新生成报告。
        Assert.Equal(1, semantic.GetProperty("changes").GetArrayLength());
        ReportTestUtil.AssertSemanticPayloadMatchesDiffReport(semantic, report);

        // 稳定标记：自定义模式切换控件 + 两栏表头（语义 tab 内）。
        Assert.Contains("<div class=\"seg diff-mode\" id=\"diffModeToggle\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"semDlHead\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"semModeNote\"", html, StringComparison.Ordinal);
        Assert.Contains("左栏：旧版本（base）", html, StringComparison.Ordinal);
        // 词级高亮与同步滚动布局类名（由压缩后的 app.js / styles.css 提供）。
        Assert.Contains("dl-ins", html, StringComparison.Ordinal);
        Assert.Contains("dl-del", html, StringComparison.Ordinal);
        Assert.Contains("同步滚动", html, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // CLI：--diff-mode
    // ------------------------------------------------------------------

    [Fact]
    public void Cli_DefaultModeIsConcise_FullShowsMoreChanges_BothExit1()
    {
        string basePath = TestPaths.RequireFixture(FixtureCatalog.CameraOld);
        string minePath = TestPaths.RequireFixture(FixtureCatalog.CameraNew);

        var concise = CliBuildGuard.RunCli("diff", $"--base={basePath}", $"--mine={minePath}", "--format=json");
        Assert.True(concise.ExitCode == 1, $"精简模式有差异时退出码应为 1，实际 {concise.ExitCode}。stderr={concise.StdErr}");
        using (JsonDocument conciseDoc = JsonDocument.Parse(concise.StdOut))
        {
            JsonElement root = conciseDoc.RootElement;
            Assert.Equal("concise", root.GetProperty("diffMode").GetString());
            Assert.True(root.GetProperty("hasChanges").GetBoolean());
            // CameraGlitch 已知口径：全量 9 条 → 精简 5 条（2 语义 added + 1 changed + 2 import 集合 added）。
            Assert.Equal(9, root.GetProperty("changes").GetArrayLength() is 5 ? 9 : -1);
            JsonElement counts = root.GetProperty("counts");
            Assert.Equal(6, counts.GetProperty("full").GetProperty("added").GetInt32());
            Assert.Equal(4, counts.GetProperty("concise").GetProperty("added").GetInt32());
            Assert.Equal(2, counts.GetProperty("full").GetProperty("binary").GetInt32());
            Assert.Equal(0, counts.GetProperty("concise").GetProperty("binary").GetInt32());
            Assert.Equal(6, root.GetProperty("hidden").GetProperty("total").GetInt32());
            Assert.Equal(2, root.GetProperty("hidden").GetProperty("imports").GetInt32());
            Assert.Equal(2, root.GetProperty("hidden").GetProperty("derivedSaveMetadata").GetInt32());
            Assert.Contains(root.GetProperty("changes").EnumerateArray(),
                change => change.GetProperty("path").GetString()!.StartsWith("Imports[+ ", StringComparison.Ordinal));
        }

        var full = CliBuildGuard.RunCli("diff", $"--base={basePath}", $"--mine={minePath}", "--format=json",
            "--diff-mode=full");
        Assert.True(full.ExitCode == 1, $"完整模式有差异时退出码应同为 1，实际 {full.ExitCode}。stderr={full.StdErr}");
        using (JsonDocument fullDoc = JsonDocument.Parse(full.StdOut))
        {
            JsonElement root = fullDoc.RootElement;
            Assert.Equal("full", root.GetProperty("diffMode").GetString());
            Assert.Equal(9, root.GetProperty("changes").GetArrayLength());
            Assert.Contains(root.GetProperty("changes").EnumerateArray(),
                change => change.GetProperty("path").GetString() == "Package.ImportCount");
        }
    }

    [Fact]
    public void Cli_ConciseHidesAllNoise_StillExitCode1()
    {
        // 语义差异全部 --ignore；剩余全量差异都是精简模式会隐藏的噪声（imports 漂移 / 二进制 / 派生元信息）。
        // 退出码必须仍为 1（与完整模式一致），不能在精简模式下退化为 0。
        string basePath = TestPaths.RequireFixture(FixtureCatalog.CameraOld);
        string minePath = TestPaths.RequireFixture(FixtureCatalog.CameraNew);

        var result = CliBuildGuard.RunCli(
            "diff",
            $"--base={basePath}",
            $"--mine={minePath}",
            "--format=json",
            "--ignore=DefaultProperties.*",
            "--ignore=Imports*",
            "--ignore=OtherExports[Name=SceneThumbnailInfo_0].Class");

        Assert.True(result.ExitCode == 1,
            $"精简模式隐藏的差异不得让退出码变 0（应与完整模式一致），实际 {result.ExitCode}。stderr={result.StdErr}");
        using JsonDocument document = JsonDocument.Parse(result.StdOut);
        JsonElement root = document.RootElement;
        Assert.True(root.GetProperty("hasChanges").GetBoolean());
        Assert.Equal(0, root.GetProperty("changes").GetArrayLength());
        Assert.Equal(4, root.GetProperty("hidden").GetProperty("total").GetInt32());
    }

    [Fact]
    public void Cli_InvalidDiffMode_ExitCode2()
    {
        string basePath = TestPaths.RequireFixture(FixtureCatalog.CameraOld);
        var result = CliBuildGuard.RunCli(
            "diff",
            $"--base={basePath}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--format=json",
            "--diff-mode=bogus");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("--diff-mode", result.StdErr, StringComparison.Ordinal);
        Assert.Contains("concise|full", result.StdErr, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(result.StdOut));
    }

    [Fact]
    public void Help_ListsDiffModeOption()
    {
        var result = CliBuildGuard.RunCli("--help");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("--diff-mode=<mode>", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("concise|full", result.StdOut, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // 合成数据 / 辅助
    // ------------------------------------------------------------------

    private static Dictionary<string, object?> ImportsTree(params string[] imports)
    {
        return new Dictionary<string, object?>
        {
            ["AssetPath"] = "/Game/Test/Asset",
            ["Imports"] = imports.Select(value => (object?)value).ToList(),
        };
    }

    private static Dictionary<string, object?> PropertyAccessTree(
        string copyType, int pathSegmentStartIndex, int pathSegmentCount)
    {
        return new Dictionary<string, object?>
        {
            ["Subsystem"] = new Dictionary<string, object?>
            {
                ["Library"] = new Dictionary<string, object?>
                {
                    ["DestPaths"] = new List<object?>
                    {
                        new Dictionary<string, object?>
                        {
                            ["PathSegmentStartIndex"] = pathSegmentStartIndex,
                            ["PathSegmentCount"] = pathSegmentCount,
                        },
                    },
                    ["Copies"] = new List<object?>
                    {
                        new Dictionary<string, object?> { ["Type"] = copyType },
                    },
                },
            },
        };
    }

    private static Dictionary<string, object?> BinaryTree(string rawSerialHash, int rawDataSize, string trailer)
    {
        return new Dictionary<string, object?>
        {
            ["Exports"] = new List<object?>
            {
                new Dictionary<string, object?>
                {
                    ["Name"] = "E1",
                    ["RawSerialHash"] = rawSerialHash,
                    ["RawDataSize"] = rawDataSize,
                },
            },
            ["Payloads"] = new Dictionary<string, object?>
            {
                ["Trailer"] = trailer,
            },
        };
    }

    private static Dictionary<string, object?> PackageTree(
        string recordedEngineVersion, int importCount, int exportCount, string objectVersion)
    {
        return new Dictionary<string, object?>
        {
            ["Package"] = new Dictionary<string, object?>
            {
                ["RecordedEngineVersion"] = recordedEngineVersion,
                ["ObjectVersion"] = objectVersion,
                ["PackageFlags"] = "PKG_None",
                ["ImportCount"] = importCount,
                ["ExportCount"] = exportCount,
            },
        };
    }

    private static string RenderForSemantic(DiffReport report)
    {
        var unsupported = new GraphExtractionResult
        {
            IsSupported = false,
            UnsupportedReason = "测试夹具：非蓝图",
            Document = new GraphDocument(),
        };

        return GraphHtmlReport.Render(new GraphHtmlReportInput
        {
            BaseAssetPath = TestPaths.RequireFixture(FixtureCatalog.ItemsOld),
            MineAssetPath = TestPaths.RequireFixture(FixtureCatalog.ItemsNew),
            BaseGraph = unsupported,
            MineGraph = unsupported,
            SemanticDiff = report,
        });
    }
}