using UAssetExporter.Exporters;
using UAssetExporter.Parsing;

namespace UAssetExporter.Tests;

/// <summary>
/// 安全解析降级路径（fail-closed）测试：
/// <list type="bullet">
/// <item>内存预算保护被触发时：中止剩余导出的语义解析，但整包加载成功、导出仍可用、失败导出保留原始字节 hash；</item>
/// <item>调用方显式追加“不可语义解析类”时：该导出直接按原始字节处理并产生 warning（不抛异常）。</item>
/// </list>
/// </summary>
public class SafeParseDegradationTests
{
    /// <summary>极端预算：任何非空托管堆都会超限，用于稳定触发“中止剩余解析”分支。</summary>
    private static readonly AssetLoadOptions TinyBudgetOptions = new()
    {
        GcIntervalExports = 1,
        SoftMemoryLimitBytes = 0,
        HardMemoryLimitBytes = 1,
    };

    [Fact]
    public void MemoryBudgetExceeded_AbortsRemainingExports_ButLoadStillSucceeds()
    {
        var result = SafeParseTestSupport.LoadFixture(FixtureCatalog.GridChecker, TinyBudgetOptions);

        Assert.True(result.Stats.MemoryBudgetExceeded, "极小预算下应触发内存预算保护");
        Assert.Contains(result.Warnings, warning => warning.Kind == AssetLoadWarningKind.MemoryBudgetExceeded);
        Assert.True(
            result.Stats.ParsedExportCount < result.Stats.ExportCount,
            $"应中止部分导出的语义解析（parsed={result.Stats.ParsedExportCount}/{result.Stats.ExportCount}）");
        Assert.Equal(
            result.Stats.ExportCount - result.Stats.ParsedExportCount,
            result.Stats.RawFallbackExportCount);

        // fail-closed：加载成功、导出器仍能产出 YAML，未解析的导出有原始字节 hash 兜底。
        var data = SafeParseTestSupport.ExportData(result.Asset);
        var exports = SafeParseTestSupport.GetExports(data);
        Assert.Equal(result.Stats.ExportCount, exports.Count);
        Assert.Contains(exports, entry =>
            entry.ContainsKey("RawDataHash") || entry.ContainsKey("RawSerialHash"));

        string yaml = SafeParseTestSupport.ExportYaml(result.Asset);
        Assert.False(string.IsNullOrWhiteSpace(yaml), "预算保护后导出 YAML 不应为空");
    }

    [Fact]
    public void AdditionalRawOnlyClasses_ForcesRawFallbackForRequestedClass()
    {
        var options = new AssetLoadOptions
        {
            AdditionalRawOnlyClasses = new HashSet<string>(StringComparer.Ordinal) { "Texture2D" },
        };

        var result = SafeParseTestSupport.LoadFixture(FixtureCatalog.GridChecker, options);

        Assert.Equal(1, result.Stats.KnownUnparseableExportCount);
        Assert.Equal(result.Stats.ExportCount - 1, result.Stats.ParsedExportCount);
        Assert.Equal(1, result.Stats.RawFallbackExportCount);
        Assert.Equal(0, result.Stats.ParseExceptionCount);
        Assert.False(result.Stats.MemoryBudgetExceeded);

        var warning = Assert.Single(result.Warnings);
        Assert.Equal(AssetLoadWarningKind.KnownUnparseableClass, warning.Kind);
        Assert.Equal("Texture2D", warning.ClassName);

        // 被强制跳过语义解析的 Texture2D 导出仍保留原始字节（导出器输出 RawDataHash）。
        var exports = SafeParseTestSupport.GetExports(SafeParseTestSupport.ExportData(result.Asset));
        var texture = exports.First(entry => SafeParseTestSupport.GetString(entry, "Class") == "Texture2D");
        Assert.True(
            texture.ContainsKey("RawDataHash") || texture.ContainsKey("RawSerialHash"),
            "被跳过语义解析的导出应保留 hash 兜底");
    }

    [Fact]
    public void Load_ReturnsSameExportsCount_AsFullLoadForNormalFixture()
    {
        // 预算保护/降级只影响“语义解析深度”，绝不影响导出表本身（导出数、名称表等包级信息不变）。
        var safe = SafeParseTestSupport.LoadFixture(FixtureCatalog.GridChecker, TinyBudgetOptions);
        var full = new UAssetAPI.UAsset(
            TestPaths.RequireFixture(FixtureCatalog.GridChecker),
            SafeParseTestSupport.Version);

        Assert.Equal(full.Exports.Count, safe.Asset.Exports.Count);
        Assert.Equal(full.Imports.Count, safe.Asset.Imports.Count);
        Assert.Equal(full.GetNameMapIndexList().Count, safe.Asset.GetNameMapIndexList().Count);
    }
}