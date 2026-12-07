using System.Text.Json;
using UAssetExporter.Diff;

namespace UAssetExporter.Tests;

/// <summary>
/// Round-3 HTML 报告（v3）测试公共断言：稳定标记、外链、完整语义 diff 载荷（semantic.changes / counts）
/// 与交互 DOM 标记。契约见 artifacts/blueprint-diff-poc/round3/IMPL-CONTRACT.md §2。
/// <para>
/// 内嵌 JSON 的展示值上限为 400 字符（超出时 valueTruncated=true，文本为 397 字符 + "..."）。
/// 本类中的断言只依赖报告公开契约，不依赖前端 JS 源码文本格式（资源为压缩产物）。
/// </para>
/// </summary>
internal static class ReportTestUtil
{
    /// <summary>内嵌图/语义数据 script 标记（契约 §2.1 稳定标记，测试与验证依赖）。</summary>
    public const string DataScriptMarker = "<script id=\"graph-diff-data\" type=\"application/json\">";

    /// <summary>语义 diff 展示值长度上限（与 GraphHtmlReport 内部 DisplayValueLength 一致）。</summary>
    public const int DisplayValueLength = 400;

    /// <summary>四个主 tab 的 data-tab 值（概览 / 语义 diff / 节点列表 / Node Graph）。</summary>
    public static readonly string[] ViewTabs = ["overview", "semantic", "level2", "level3"];

    /// <summary>从报告 HTML 中提取内嵌 JSON 文本。</summary>
    public static string ExtractEmbeddedJson(string html)
    {
        int start = html.IndexOf(DataScriptMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, "报告缺少内嵌数据 script 标记: " + DataScriptMarker);
        start += DataScriptMarker.Length;
        int end = html.IndexOf("</script>", start, StringComparison.Ordinal);
        Assert.True(end > start, "内嵌数据 script 未正确闭合");
        return html[start..end];
    }

    /// <summary>解析报告内嵌 JSON（返回 Clause 便于调用方 dispose）。</summary>
    public static JsonDocument ParseEmbeddedJson(string html) => JsonDocument.Parse(ExtractEmbeddedJson(html));

    /// <summary>断言四个 tab 稳定标记与内嵌数据容器存在。</summary>
    public static void AssertFourTabMarkers(string html)
    {
        Assert.Contains(DataScriptMarker, html, StringComparison.Ordinal);
        foreach (string tab in ViewTabs)
        {
            Assert.Contains($"data-tab=\"{tab}\"", html, StringComparison.Ordinal);
        }

        // 档 2/档 3 小标签保留（Round-2 兼容标记）。
        Assert.Contains("档 2", html, StringComparison.Ordinal);
        Assert.Contains("档 3", html, StringComparison.Ordinal);
    }

    /// <summary>断言单文件报告零外链（契约 §2.1 / §2.4）。</summary>
    public static void AssertNoExternalReferences(string html)
    {
        Assert.DoesNotContain("http://", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script src=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<link href=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fetch(", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("XMLHttpRequest", html, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 断言交互 DOM 标记存在：上一处/下一处、聚焦变更、节点搜索、语义搜索/过滤、
    /// 复制路径、说明/局限入口与键盘提示（契约 §2.3 / §4 第 5 项）；
    /// 并覆盖 v4 两栏语义对照 + 精简/完整模式切换标记。
    /// </summary>
    public static void AssertInteractionMarkers(string html)
    {
        // 模板/前端实际使用的稳定 id（T12 报告 §9 给出）。
        string[] elementIds =
        [
            "prevChange", "nextChange", "changeIdx", "focusChanges", "fitView",
            "search3", "semSearch", "semChips", "hideBinary", "infoBtn",
            // v4：精简/完整模式切换 + 两栏对照表头/说明条
            "diffModeToggle", "semDlHead", "semModeNote",
        ];
        foreach (string elementId in elementIds)
        {
            Assert.Contains($"id=\"{elementId}\"", html, StringComparison.Ordinal);
        }

        // 语义条目复制路径按钮与分组行类名（由 app.js 渲染）。
        Assert.Contains("copy-btn", html, StringComparison.Ordinal);
        Assert.Contains("sem-row", html, StringComparison.Ordinal);

        // v4：两栏对照 DOM 类名与值内差异高亮标记（由 app.js 渲染）。
        Assert.Contains("dl-row", html, StringComparison.Ordinal);
        Assert.Contains("dl-side", html, StringComparison.Ordinal);
        Assert.Contains("dl-del", html, StringComparison.Ordinal);
        Assert.Contains("dl-ins", html, StringComparison.Ordinal);
        Assert.Contains("data-diff-mode=\"concise\"", html, StringComparison.Ordinal);
        Assert.Contains("data-diff-mode=\"full\"", html, StringComparison.Ordinal);
        // 模式选择用 localStorage 记住（切换不重新生成报告）。
        Assert.Contains("localStorage", html, StringComparison.Ordinal);

        // 用户可见文案（上一处/下一处变更、聚焦变更、看全图、节点搜索、说明/局限、二进制分组提示）。
        string[] labels =
        [
            "上一处", "下一处", "聚焦变更", "看全图", "搜索节点", "复制路径",
            "说明 / 局限", "仅非二进制", "字节级兜底", "已截断", "显示更多",
            // v4：精简/完整模式与两栏对照说明
            "精简", "完整", "切换到完整模式", "左右两栏",
        ];
        foreach (string label in labels)
        {
            Assert.Contains(label, html, StringComparison.Ordinal);
        }

        // 键盘提示：1-4 切页 / +- 缩放 / 0 全图 / F 聚焦变更 / [ ] 上下一处 / Esc / 搜索。
        Assert.Contains("1-4 切页", html, StringComparison.Ordinal);
        Assert.Contains("Esc 清除", html, StringComparison.Ordinal);
        Assert.Contains("上/下一处", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// 断言 semantic 载荷自洽：counts 分组口径与 changes 逐条分类一致、ignored 段落在末尾、
    /// summary 保持 DiffEngine 原始口径（不能与 counts 混用）、truncated 标记与展示长度一致。
    /// </summary>
    public static void AssertSemanticPayloadConsistent(JsonElement semantic)
    {
        JsonElement changes = semantic.GetProperty("changes");
        JsonElement counts = semantic.GetProperty("counts");
        JsonElement summary = semantic.GetProperty("summary");

        int added = 0;
        int removed = 0;
        int changed = 0;
        int binary = 0;
        int ignored = 0;
        int index = 0;
        int changeCount = changes.GetArrayLength();
        foreach (JsonElement change in changes.EnumerateArray())
        {
            string kind = change.GetProperty("kind").GetString()!;
            bool isBinary = change.GetProperty("binary").GetBoolean();
            bool isIgnoredSegment = kind == "Ignored";

            // Changes 在前、Ignored 在后（kind=Ignored 只出现在忽略段）。
            if (isIgnoredSegment)
            {
                Assert.True(index >= changeCount - counts.GetProperty("ignored").GetInt32(),
                    $"kind=Ignored 条目应集中在 changes 末尾（index={index}, total={changeCount}）");
                ignored++;
            }
            else
            {
                if (isBinary)
                {
                    binary++;
                }
                else
                {
                    switch (kind)
                    {
                        case "Added":
                            added++;
                            break;
                        case "Removed":
                            removed++;
                            break;
                        case "Changed":
                            changed++;
                            break;
                        default:
                            Assert.Fail($"changes[{index}].kind 非法: {kind}");
                            break;
                    }
                }
            }

            AssertValueTruncationFlag(change, index);
            index++;
        }

        Assert.Equal(changeCount, added + removed + changed + binary + ignored);
        Assert.Equal(added, counts.GetProperty("added").GetInt32());
        Assert.Equal(removed, counts.GetProperty("removed").GetInt32());
        Assert.Equal(changed, counts.GetProperty("changed").GetInt32());
        Assert.Equal(binary, counts.GetProperty("binary").GetInt32());
        Assert.Equal(ignored, counts.GetProperty("ignored").GetInt32());

        // summary 为 DiffEngine 原始口径：含 binary 的 kind 计数；counts 为语义页分组口径（排除 binary/ignored）。
        Assert.Equal(summary.GetProperty("ignored").GetInt32(), ignored);
        Assert.Equal(summary.GetProperty("binaryChanged").GetInt32(), binary);
        Assert.True(summary.GetProperty("added").GetInt32() >= added, "summary.added 应 >= counts.added（原始口径含 binary）");
        Assert.True(summary.GetProperty("removed").GetInt32() >= removed, "summary.removed 应 >= counts.removed");
        Assert.True(summary.GetProperty("changed").GetInt32() >= changed, "summary.changed 应 >= counts.changed（原始口径含 binary）");
        Assert.Equal(
            summary.GetProperty("added").GetInt32() + summary.GetProperty("removed").GetInt32() + summary.GetProperty("changed").GetInt32(),
            changeCount - ignored);
    }

    /// <summary>
    /// 断言 semantic 载荷与 DiffReport 完全一致：数量 = Changes.Count + Ignored.Count、
    /// 逐条 path/kind/binary/category/noise 与 null 值语义一致、summary/sections/maxValueLength 使用原始口径；
    /// 并校验 v4 精简投影（concise.changes / concise.counts / hidden / categories）。
    /// </summary>
    public static void AssertSemanticPayloadMatchesDiffReport(JsonElement semantic, DiffReport report)
    {
        Assert.Equal(report.HasChanges, semantic.GetProperty("hasChanges").GetBoolean());
        Assert.Equal(DiffModeNames.ToName(report.Mode), semantic.GetProperty("mode").GetString());

        JsonElement summary = semantic.GetProperty("summary");
        Assert.Equal(report.Summary.Changed, summary.GetProperty("changed").GetInt32());
        Assert.Equal(report.Summary.Added, summary.GetProperty("added").GetInt32());
        Assert.Equal(report.Summary.Removed, summary.GetProperty("removed").GetInt32());
        Assert.Equal(report.Summary.Ignored, summary.GetProperty("ignored").GetInt32());
        Assert.Equal(report.Summary.BinaryChanged, summary.GetProperty("binaryChanged").GetInt32());

        JsonElement sections = summary.GetProperty("sections");
        Assert.Equal(report.Summary.Sections.Count, sections.EnumerateObject().Count());
        foreach ((string section, int expectedCount) in report.Summary.Sections)
        {
            Assert.True(sections.TryGetProperty(section, out JsonElement sectionValue),
                $"summary.sections 缺少顶层路径段 {section}");
            Assert.Equal(expectedCount, sectionValue.GetInt32());
        }

        Assert.Equal(report.MaxValueLength, semantic.GetProperty("maxValueLength").GetInt32());

        JsonElement changes = semantic.GetProperty("changes");
        Assert.Equal(report.Changes.Count + report.Ignored.Count, changes.GetArrayLength());

        int index = 0;
        foreach (DiffEntry entry in report.Changes.Concat(report.Ignored))
        {
            bool ignored = index >= report.Changes.Count;
            JsonElement change = changes[index];
            Assert.Equal(entry.Path, change.GetProperty("path").GetString());
            Assert.Equal(ExpectedKind(entry, ignored), change.GetProperty("kind").GetString());
            Assert.Equal(entry.IsBinary, change.GetProperty("binary").GetBoolean());
            Assert.Equal(DiffCategoryNames.ToJsonName(entry.Category), change.GetProperty("category").GetString());
            Assert.Equal(entry.HiddenInConcise, change.GetProperty("noise").GetBoolean());
            AssertSerializedValue(change.GetProperty("base"), entry.BaseValue, index, "base");
            AssertSerializedValue(change.GetProperty("mine"), entry.MineValue, index, "mine");
            index++;
        }

        AssertSemanticPayloadConsistent(semantic);
        AssertSemanticConcisePayload(semantic, report);
    }

    /// <summary>
    /// v4：断言精简投影与分类元数据自洽 ——
    /// <c>categories</c> = 全量分类计数、<c>concise.changes</c> 与 <see cref="DiffReport.ConciseChanges"/> 一一对应、
    /// <c>hidden</c> 计数与 <see cref="DiffReport.HiddenChanges"/> 一致（两种模式数据一次内嵌，前端切换不重新生成）。
    /// </summary>
    public static void AssertSemanticConcisePayload(JsonElement semantic, DiffReport report)
    {
        JsonElement categories = semantic.GetProperty("categories");
        foreach (DiffCategory category in Enum.GetValues<DiffCategory>())
        {
            int expected = report.CategoryCounts.TryGetValue(category, out int count) ? count : 0;
            Assert.Equal(expected, categories.GetProperty(DiffCategoryNames.ToJsonName(category)).GetInt32());
        }

        JsonElement hidden = semantic.GetProperty("hidden");
        Assert.Equal(report.HiddenCount, hidden.GetProperty("total").GetInt32());
        foreach (DiffCategory category in new[]
                 {
                     DiffCategory.Imports, DiffCategory.Serialization,
                     DiffCategory.BinaryFallback, DiffCategory.DerivedSaveMetadata,
                     DiffCategory.GraphCovered,
                 })
        {
            int expected = report.HiddenChanges.Count(entry => entry.Category == category);
            Assert.Equal(expected, hidden.GetProperty(DiffCategoryNames.ToJsonName(category)).GetInt32());
        }

        JsonElement concise = semantic.GetProperty("concise");
        JsonElement conciseChanges = concise.GetProperty("changes");
        Assert.Equal(report.ConciseChanges.Count, conciseChanges.GetArrayLength());
        for (int i = 0; i < report.ConciseChanges.Count; i++)
        {
            DiffEntry entry = report.ConciseChanges[i];
            JsonElement change = conciseChanges[i];
            Assert.Equal(entry.Path, change.GetProperty("path").GetString());
            Assert.Equal(ExpectedKind(entry, ignored: false), change.GetProperty("kind").GetString());
            Assert.Equal(DiffCategoryNames.ToJsonName(entry.Category), change.GetProperty("category").GetString());
            Assert.False(change.GetProperty("noise").GetBoolean(), "精简投影中不应出现 noise 条目");
        }

        JsonElement conciseCounts = concise.GetProperty("counts");
        Assert.Equal(report.ConciseChanges.Count, conciseCounts.GetProperty("total").GetInt32());
        Assert.Equal(report.HiddenCount, conciseCounts.GetProperty("hidden").GetInt32());
        Assert.Equal(report.ConciseSummary.Added, conciseCounts.GetProperty("added").GetInt32());
        Assert.Equal(report.ConciseSummary.Removed, conciseCounts.GetProperty("removed").GetInt32());
        Assert.Equal(report.ConciseSummary.Ignored, conciseCounts.GetProperty("ignored").GetInt32());
    }

    /// <summary>按 GraphHtmlReport 的 kind 映射（Ignored 段统一为 Ignored，其余按 ChangeKind）。</summary>
    public static string ExpectedKind(DiffEntry entry, bool ignored)
    {
        if (ignored)
        {
            return "Ignored";
        }

        return entry.Kind switch
        {
            ChangeKind.Added => "Added",
            ChangeKind.Removed => "Removed",
            _ => "Changed",
        };
    }

    private static void AssertSerializedValue(JsonElement value, object? expectedValue, int index, string side)
    {
        if (expectedValue is null)
        {
            Assert.Equal(JsonValueKind.Null, value.ValueKind);
            return;
        }

        Assert.Equal(JsonValueKind.String, value.ValueKind);
        Assert.True(value.GetString()!.Length <= DisplayValueLength,
            $"changes[{index}].{side} 展示值不应超过 {DisplayValueLength} 字符");
    }

    private static void AssertValueTruncationFlag(JsonElement change, int index)
    {
        JsonElement baseValue = change.GetProperty("base");
        JsonElement mineValue = change.GetProperty("mine");
        bool valueTruncated = change.GetProperty("valueTruncated").GetBoolean();

        bool baseTruncated = IsDisplayTruncated(baseValue);
        bool mineTruncated = IsDisplayTruncated(mineValue);
        Assert.True(valueTruncated == (baseTruncated || mineTruncated),
            $"changes[{index}].valueTruncated={valueTruncated} 与展示值截断状态不一致（base={baseTruncated}, mine={mineTruncated}）");

        Assert.True(DisplayLength(baseValue) <= DisplayValueLength, $"changes[{index}].base 展示值超长");
        Assert.True(DisplayLength(mineValue) <= DisplayValueLength, $"changes[{index}].mine 展示值超长");
    }

    private static int DisplayLength(JsonElement value)
        => value.ValueKind == JsonValueKind.String ? value.GetString()!.Length : 0;

    /// <summary>截断后的展示文本固定为 400 字符且以 "..." 结尾（GraphHtmlReport.DisplayValue）。</summary>
    private static bool IsDisplayTruncated(JsonElement value)
        => value.ValueKind == JsonValueKind.String
           && value.GetString() is { Length: DisplayValueLength } text
           && text.EndsWith("...", StringComparison.Ordinal);
}