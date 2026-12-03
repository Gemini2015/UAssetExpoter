using System.Text.Json;
using UAssetExporter.Diff;

namespace UAssetExporter.Tests;

/// <summary>
/// 忽略规则与格式化输出（契约 §5.7）。用合成导出树验证 DiffEngine/DiffFormatters 的纯逻辑，
/// 不依赖真实资产导出，追求快速稳定。
/// </summary>
public class IgnoreAndFormatTests
{
    [Fact]
    public void Compare_ReportsChangedEntries_WithBinaryClassification()
    {
        var report = DiffEngine.Compare(BaseTree(), MineTree(), new DiffOptions());

        Assert.True(report.HasChanges);
        Assert.Empty(report.Ignored);
        Assert.Equal(3, report.Changes.Count);

        Assert.Equal(new[] { "Alpha", "Beta.Gamma", "Payloads.Trailer" },
            report.Changes.Select(entry => entry.Path).OrderBy(path => path, StringComparer.Ordinal));

        var alpha = report.Changes.Single(entry => entry.Path == "Alpha");
        Assert.Equal(ChangeKind.Changed, alpha.Kind);
        Assert.False(alpha.IsBinary);

        var beta = report.Changes.Single(entry => entry.Path == "Beta.Gamma");
        Assert.Equal(ChangeKind.Changed, beta.Kind);
        Assert.False(beta.IsBinary);

        var payload = report.Changes.Single(entry => entry.Path == "Payloads.Trailer");
        Assert.True(payload.IsBinary, "Payloads.* 差异必须标记为 IsBinary");

        Assert.Equal(3, report.Summary.Changed);
        Assert.Equal(0, report.Summary.Added);
        Assert.Equal(0, report.Summary.Removed);
        Assert.Equal(1, report.Summary.BinaryChanged);
        Assert.Equal(0, report.Summary.Ignored);
        Assert.True(report.Summary.Sections.TryGetValue("Payloads", out var payloadCount));
        Assert.Equal(1, payloadCount);
    }

    [Fact]
    public void IgnorePatterns_MoveMatchedEntriesToIgnored_AndAffectHasChanges()
    {
        var baseTree = BaseTree();
        var mineTree = MineTree();

        var partiallyIgnored = DiffEngine.Compare(baseTree, mineTree, new DiffOptions
        {
            IgnorePatterns = new[] { "Beta", "Payloads" },
        });

        Assert.True(partiallyIgnored.HasChanges);
        Assert.Single(partiallyIgnored.Changes);
        Assert.Equal("Alpha", partiallyIgnored.Changes[0].Path);
        Assert.Equal(2, partiallyIgnored.Ignored.Count);
        Assert.Equal(2, partiallyIgnored.Summary.Ignored);
        Assert.Equal(3, partiallyIgnored.Changes.Count + partiallyIgnored.Ignored.Count);

        var fullyIgnored = DiffEngine.Compare(baseTree, mineTree, new DiffOptions
        {
            IgnorePatterns = new[] { "Alpha", "Beta", "Payloads" },
        });

        Assert.False(fullyIgnored.HasChanges);
        Assert.Empty(fullyIgnored.Changes);
        Assert.Equal(3, fullyIgnored.Ignored.Count);

        var globAll = DiffEngine.Compare(baseTree, mineTree, new DiffOptions
        {
            IgnorePatterns = new[] { "**" },
        });
        Assert.False(globAll.HasChanges, "glob ** 应忽略所有差异");
        Assert.Equal(3, globAll.Ignored.Count);
    }

    [Fact]
    public void IgnorePayloads_IgnoresOnlyBinaryEntries()
    {
        var payloadOnlyBase = new Dictionary<string, object?>
        {
            ["Payloads"] = new Dictionary<string, object?> { ["Trailer"] = "md5[aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa] (4 bytes)" },
        };
        var payloadOnlyMine = new Dictionary<string, object?>
        {
            ["Payloads"] = new Dictionary<string, object?> { ["Trailer"] = "md5[bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb] (4 bytes)" },
        };

        var withoutIgnore = DiffEngine.Compare(payloadOnlyBase, payloadOnlyMine, new DiffOptions());
        Assert.True(withoutIgnore.HasChanges);
        Assert.Equal(1, withoutIgnore.Summary.BinaryChanged);

        var withIgnore = DiffEngine.Compare(payloadOnlyBase, payloadOnlyMine, new DiffOptions { IgnorePayloads = true });
        Assert.False(withIgnore.HasChanges);
        Assert.Empty(withIgnore.Changes);
        Assert.Single(withIgnore.Ignored);
        Assert.Equal(0, withIgnore.Summary.BinaryChanged);

        // 混合树：忽略二进制后非二进制差异仍然保留
        var mixed = DiffEngine.Compare(BaseTree(), MineTree(), new DiffOptions { IgnorePayloads = true });
        Assert.True(mixed.HasChanges);
        Assert.DoesNotContain(mixed.Changes, entry => entry.IsBinary);
        Assert.Contains(mixed.Ignored, entry => entry.Path == "Payloads.Trailer");
    }

    [Fact]
    public void AddedAndRemovedEntries_AreReported_WithRawValues()
    {
        var baseTree = new Dictionary<string, object?>
        {
            ["RemovedKey"] = "gone",
            ["Stable"] = 1,
        };
        var mineTree = new Dictionary<string, object?>
        {
            ["AddedKey"] = "new",
            ["Stable"] = 1,
            ["NewContainer"] = new Dictionary<string, object?> { ["Child"] = 7 },
        };

        var report = DiffEngine.Compare(baseTree, mineTree, new DiffOptions());

        var removed = report.Changes.Single(entry => entry.Kind == ChangeKind.Removed);
        Assert.Equal("RemovedKey", removed.Path);
        Assert.Equal("gone", removed.BaseValue);
        Assert.Null(removed.MineValue);

        var added = report.Changes.Single(entry => entry.Kind == ChangeKind.Added && entry.Path == "AddedKey");
        Assert.Equal("new", added.MineValue);
        Assert.Null(added.BaseValue);

        Assert.Contains(report.Changes, entry =>
            entry.Kind == ChangeKind.Added &&
            entry.Path == "NewContainer.Child" &&
            Convert.ToInt32(entry.MineValue, System.Globalization.CultureInfo.InvariantCulture) == 7);

        // AddedKey + NewContainer.Child 两条新增；RemovedKey 一条删除
        Assert.Equal(2, report.Summary.Added);
        Assert.Equal(1, report.Summary.Removed);
    }

    [Fact]
    public void NameKeyedList_UsesNameSegmentInPaths()
    {
        var baseTree = new Dictionary<string, object?>
        {
            ["Exports"] = new List<object?>
            {
                new Dictionary<string, object?> { ["Name"] = "E1", ["Value"] = 1 },
                new Dictionary<string, object?> { ["Name"] = "E2", ["Value"] = 2 },
            },
        };
        var mineTree = new Dictionary<string, object?>
        {
            ["Exports"] = new List<object?>
            {
                new Dictionary<string, object?> { ["Name"] = "E1", ["Value"] = 5 },
                new Dictionary<string, object?> { ["Name"] = "E3", ["Value"] = 3 },
            },
        };

        var report = DiffEngine.Compare(baseTree, mineTree, new DiffOptions());

        Assert.Contains(report.Changes, entry => entry.Path.Contains("Exports[Name=E1]", StringComparison.Ordinal));
        Assert.Contains(report.Changes, entry => entry.Path.Contains("Exports[Name=E2]", StringComparison.Ordinal)
                                                 && entry.Kind == ChangeKind.Removed);
        Assert.Contains(report.Changes, entry => entry.Path.Contains("Exports[Name=E3]", StringComparison.Ordinal)
                                                 && entry.Kind == ChangeKind.Added);
    }

    [Fact]
    public void ConsoleAndMarkdown_GroupBinaryPayloadChangesSeparately()
    {
        var baseTree = new Dictionary<string, object?> { ["Alpha"] = 1, ["Payloads"] = new Dictionary<string, object?>() };
        var mineTree = new Dictionary<string, object?> { ["Alpha"] = 2, ["Payloads"] = new Dictionary<string, object?>() };
        var basePayloads = (Dictionary<string, object?>)baseTree["Payloads"]!;
        var minePayloads = (Dictionary<string, object?>)mineTree["Payloads"]!;
        for (var i = 0; i < 12; i++)
        {
            var key = $"Hash{i:D2}";
            basePayloads[key] = $"md5[{new string('a', 32)}] ({i} bytes)";
            minePayloads[key] = $"md5[{new string('b', 32)}] ({i} bytes)";
        }

        var report = DiffEngine.Compare(baseTree, mineTree, new DiffOptions { Mode = DiffMode.Full });
        Assert.Equal(12, report.Summary.BinaryChanged);
        // Summary.Changed 包含 binary 的 Changed 条目（格式化时 binary 单独分组）。
        Assert.Equal(13, report.Summary.Changed);

        // 完整模式：二进制载荷变更单独分组展示（历史行为，由 --diff-mode=full 触发）。
        var console = DiffFormatters.Format("Synthetic", report, "console");
        Assert.Contains("* Binary payload changes (12)", console, StringComparison.Ordinal);
        Assert.Contains("more (use --format=json", console, StringComparison.Ordinal);
        Assert.Contains("~ Changed (1)", console, StringComparison.Ordinal);
        // 二进制变更不能混进普通 Changed 分节（分组后普通节只统计非 binary）。
        Assert.DoesNotContain("~ Changed (12)", console, StringComparison.Ordinal);

        var markdown = DiffFormatters.Format("Synthetic", report, "markdown");
        Assert.Contains("## Changed (1)", markdown, StringComparison.Ordinal);
        Assert.Contains("## Binary payload changes (12)", markdown, StringComparison.Ordinal);
        Assert.Contains("more (use --format=json", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void NameKeyedList_UsesOwnerAndNameIdentity()
    {
        var baseTree = new Dictionary<string, object?>
        {
            ["Exports"] = new List<object?>
            {
                new Dictionary<string, object?> { ["Name"] = "Node", ["Owner"] = "FuncA", ["Value"] = 1 },
                new Dictionary<string, object?> { ["Name"] = "Node", ["Owner"] = "FuncB", ["Value"] = 2 },
            },
        };
        var mineTree = new Dictionary<string, object?>
        {
            ["Exports"] = new List<object?>
            {
                new Dictionary<string, object?> { ["Name"] = "Node", ["Owner"] = "FuncA", ["Value"] = 10 },
                new Dictionary<string, object?> { ["Name"] = "Node", ["Owner"] = "FuncB", ["Value"] = 20 },
            },
        };

        var report = DiffEngine.Compare(baseTree, mineTree, new DiffOptions());

        Assert.Equal(2, report.Summary.Changed);
        Assert.Equal(0, report.Summary.Added + report.Summary.Removed);
        Assert.Contains(report.Changes, entry =>
            entry.Path.Contains("Name=Node,Owner=FuncA", StringComparison.Ordinal) &&
            entry.Kind == ChangeKind.Changed);
        Assert.Contains(report.Changes, entry =>
            entry.Path.Contains("Name=Node,Owner=FuncB", StringComparison.Ordinal) &&
            entry.Kind == ChangeKind.Changed);
    }

    [Fact]
    public void DuplicateIdentityElements_GetOccurrenceSuffix()
    {
        var baseTree = new Dictionary<string, object?>
        {
            ["Exports"] = new List<object?>
            {
                new Dictionary<string, object?> { ["Name"] = "Node", ["Owner"] = "FuncA", ["Value"] = 1 },
                new Dictionary<string, object?> { ["Name"] = "Node", ["Owner"] = "FuncA", ["Value"] = 2 },
            },
        };
        var mineTree = new Dictionary<string, object?>
        {
            ["Exports"] = new List<object?>
            {
                new Dictionary<string, object?> { ["Name"] = "Node", ["Owner"] = "FuncA", ["Value"] = 10 },
                new Dictionary<string, object?> { ["Name"] = "Node", ["Owner"] = "FuncA", ["Value"] = 20 },
            },
        };

        var report = DiffEngine.Compare(baseTree, mineTree, new DiffOptions());

        Assert.Equal(2, report.Summary.Changed);
        Assert.Equal(0, report.Summary.Added + report.Summary.Removed);
        // 同一身份键的重复元素追加 #2，保证路径唯一。
        Assert.Contains(report.Changes, entry => entry.Path.Contains("Name=Node,Owner=FuncA#2", StringComparison.Ordinal));
    }

    [Fact]
    public void JsonFormat_HasContractShape()
    {
        var report = DiffEngine.Compare(BaseTree(), MineTree(), new DiffOptions { Mode = DiffMode.Full });
        var json = DiffFormatters.Format("Synthetic", report, "json",
            basePath: @"C:\base.uasset", minePath: @"C:\mine.uasset");

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        foreach (var field in new[] { "base", "mine", "hasChanges", "summary", "changes", "ignored" })
        {
            Assert.True(root.TryGetProperty(field, out _), $"JSON 缺少顶层字段 {field}");
        }

        Assert.Equal(@"C:\base.uasset", root.GetProperty("base").GetString());
        Assert.Equal(@"C:\mine.uasset", root.GetProperty("mine").GetString());
        Assert.True(root.GetProperty("hasChanges").GetBoolean());

        var summary = root.GetProperty("summary");
        foreach (var field in new[] { "changed", "added", "removed", "ignored", "binaryChanged" })
        {
            Assert.True(summary.TryGetProperty(field, out _), $"summary 缺少字段 {field}");
        }

        Assert.Equal(3, summary.GetProperty("changed").GetInt32());
        Assert.Equal(1, summary.GetProperty("binaryChanged").GetInt32());

        var changes = root.GetProperty("changes");
        Assert.Equal(3, changes.GetArrayLength());
        var kinds = new List<string>();
        foreach (var change in changes.EnumerateArray())
        {
            foreach (var field in new[] { "path", "kind", "base", "mine", "binary" })
            {
                Assert.True(change.TryGetProperty(field, out _), $"changes[] 缺少字段 {field}");
            }

            kinds.Add(change.GetProperty("kind").GetString()!);
        }

        Assert.All(kinds, kind => Assert.Contains(kind, new[] { "Changed", "Added", "Removed" }));
        Assert.Equal(0, root.GetProperty("ignored").GetArrayLength());
    }

    [Fact]
    public void MarkdownFormat_HasHeadingAndSections()
    {
        var report = DiffEngine.Compare(BaseTree(), MineTree(), new DiffOptions { Mode = DiffMode.Full });
        var markdown = DiffFormatters.Format("Synthetic", report, "markdown");

        Assert.Contains("# UAsset Diff", markdown, StringComparison.Ordinal);
        Assert.Contains("## Changed", markdown, StringComparison.Ordinal);
        Assert.Contains("```", markdown, StringComparison.Ordinal);
        Assert.Contains("Payloads.Trailer", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void TextFormat_HasNoAnsiEscapes_AndNoDiffMessage()
    {
        var report = DiffEngine.Compare(BaseTree(), MineTree(), new DiffOptions { Mode = DiffMode.Full });
        var text = DiffFormatters.Format("Synthetic", report, "text");

        // 用 Ordinal 比较：xunit 2.5.3 的默认 culture 比较会把控制字符当作可忽略字符（U+001B 会误报）。
        Assert.DoesNotContain("\u001b", text, StringComparison.Ordinal);
        Assert.Contains("Payloads.Trailer", text, StringComparison.Ordinal);
        Assert.Contains("Alpha", text, StringComparison.Ordinal);

        var identical = DiffEngine.Compare(BaseTree(), BaseTree(), new DiffOptions());
        var noDiffText = DiffFormatters.Format("Synthetic", identical, "text");
        Assert.Contains("No differences.", noDiffText, StringComparison.Ordinal);
        Assert.False(identical.HasChanges);

        var noDiffJson = DiffFormatters.Format("Synthetic", identical, "json");
        using var document = JsonDocument.Parse(noDiffJson);
        Assert.False(document.RootElement.GetProperty("hasChanges").GetBoolean());
        Assert.Equal(0, document.RootElement.GetProperty("changes").GetArrayLength());
    }

    [Fact]
    public void UnsupportedFormat_ThrowsArgumentException()
    {
        var report = DiffEngine.Compare(BaseTree(), MineTree(), new DiffOptions());
        Assert.Throws<ArgumentException>(() => DiffFormatters.Format("Synthetic", report, "not-a-format"));
        Assert.Throws<ArgumentException>(() => DiffFormatters.Format("not-a-format", report));
    }

    private static Dictionary<string, object?> BaseTree() => new()
    {
        ["AssetPath"] = "/Game/Test/Asset",
        ["AssetClass"] = "StaticMesh",
        ["Alpha"] = 1,
        ["Beta"] = new Dictionary<string, object?>
        {
            ["Gamma"] = 10,
            ["Delta"] = "stable",
        },
        ["Payloads"] = new Dictionary<string, object?>
        {
            ["Trailer"] = "md5[11111111111111111111111111111111] (4 bytes)",
        },
    };

    private static Dictionary<string, object?> MineTree() => new()
    {
        ["AssetPath"] = "/Game/Test/Asset",
        ["AssetClass"] = "StaticMesh",
        ["Alpha"] = 2,
        ["Beta"] = new Dictionary<string, object?>
        {
            ["Gamma"] = 20,
            ["Delta"] = "stable",
        },
        ["Payloads"] = new Dictionary<string, object?>
        {
            ["Trailer"] = "md5[22222222222222222222222222222222] (4 bytes)",
        },
    };
}