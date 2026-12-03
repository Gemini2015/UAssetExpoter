using UAssetAPI;
using UAssetAPI.UnrealTypes;
using UAssetExporter.Exporters;
using UAssetExporter.Parsing;

namespace UAssetExporter.Tests;

/// <summary>
/// 安全解析（AssetLoader 两阶段）基础契约测试：
/// 缺失文件/正常资产/统计字段/所有夹具可加载。
/// </summary>
public class SafeParseTests
{
    [Fact]
    public void Load_MissingFile_ThrowsFileNotFoundException()
    {
        var missing = Path.Combine(TestPaths.FixturesDir, "definitely-not-exist.uasset");
        Assert.Throws<FileNotFoundException>(() => AssetLoader.Load(missing, EngineVersion.VER_UE5_6));
    }

    [Fact]
    public void Load_NormalFixture_ParsesAllExportsWithoutWarningsOrFallback()
    {
        var path = TestPaths.RequireFixture(FixtureCatalog.GridChecker);

        var result = AssetLoader.LoadWithDiagnostics(path, EngineVersion.VER_UE5_6);

        Assert.True(result.Stats.UsedSafeParsing);
        Assert.Empty(result.Warnings);
        Assert.Equal(result.Stats.ExportCount, result.Stats.ParsedExportCount);
        Assert.Equal(0, result.Stats.RawFallbackExportCount);
        Assert.Equal(0, result.Stats.KnownUnparseableExportCount);
        Assert.Equal(0, result.Stats.ParseExceptionCount);
        Assert.False(result.Stats.MemoryBudgetExceeded);
    }

    [Fact]
    public void Load_NormalFixture_StatsArePopulated()
    {
        var path = TestPaths.RequireFixture(FixtureCatalog.Player1);

        var result = AssetLoader.LoadWithDiagnostics(path, EngineVersion.VER_UE5_6);

        Assert.True(result.Stats.ExportCount > 100, $"BP_Player 导出数应 > 100，实际 {result.Stats.ExportCount}");
        Assert.True(result.Stats.Phase1Milliseconds >= 0);
        Assert.True(result.Stats.ExportParseMilliseconds >= 0);
        Assert.True(result.Stats.TotalAllocatedBytes > 0, "正常资产解析累计分配应大于 0");
        Assert.True(result.Stats.PeakWorkingSetBytes > 0, "应采样到 WorkingSet 峰值");
        Assert.True(result.Stats.ManagedHeapBytesAfter > 0);
    }

    public static IEnumerable<object[]> AllFixtures => FixtureCatalog.All.Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void Load_AllShippedFixtures_ProducesExportableYaml(string fixtureFile)
    {
        var path = TestPaths.RequireFixture(fixtureFile);

        var result = AssetLoader.LoadWithDiagnostics(path, EngineVersion.VER_UE5_6);
        string yaml = SafeParseTestSupport.ExportYaml(result.Asset, BlueprintDetail.Full);

        Assert.False(string.IsNullOrWhiteSpace(yaml), $"{fixtureFile}: 安全解析后导出 YAML 为空");
        Assert.Empty(result.Warnings);
    }
}

/// <summary>SafeParse* 测试共用的小工具（导出 YAML 与诊断查询）。</summary>
internal static class SafeParseTestSupport
{
    public const EngineVersion Version = EngineVersion.VER_UE5_6;

    /// <summary>用与 CLI 相同的导出器/序列化器把资产转成 YAML。</summary>
    public static string ExportYaml(UAsset asset, BlueprintDetail detail = BlueprintDetail.Full)
    {
        var exporter = AssetExporterFactory.Create(asset);
        var data = exporter.Export(asset, new ExportOptions { BlueprintDetail = detail });
        return ExportSerializer.SerializeYaml(data);
    }

    /// <summary>用与 CLI 相同的导出器把资产转成字典树（供 DiffEngine 直接比较）。</summary>
    public static Dictionary<string, object?> ExportData(UAsset asset, BlueprintDetail detail = BlueprintDetail.Full)
    {
        var exporter = AssetExporterFactory.Create(asset);
        return exporter.Export(asset, new ExportOptions { BlueprintDetail = detail });
    }

    /// <summary>按版本加载夹具（安全解析）。</summary>
    public static AssetLoadResult LoadFixture(string fixtureFile, AssetLoadOptions? options = null)
    {
        var path = TestPaths.RequireFixture(fixtureFile);
        return options is null
            ? AssetLoader.LoadWithDiagnostics(path, Version)
            : AssetLoader.LoadWithDiagnostics(path, Version, options);
    }

    /// <summary>
    /// 从导出树里取导出条目列表：GenericExporter 用 <c>Exports</c>，BlueprintExporter（蓝图/CR）用 <c>OtherExports</c>。
    /// </summary>
    public static IReadOnlyList<Dictionary<string, object?>> GetExports(Dictionary<string, object?> root)
    {
        foreach (var key in new[] { "Exports", "OtherExports" })
        {
            if (root.TryGetValue(key, out var value) && value is List<Dictionary<string, object?>> list)
                return list;
        }

        throw new Xunit.Sdk.XunitException(
            "导出树缺少 Exports/OtherExports（实际顶层键: " + string.Join(",", root.Keys) + "）");
    }

    public static string? GetString(Dictionary<string, object?> entry, string key)
    {
        return entry.TryGetValue(key, out var value) ? value?.ToString() : null;
    }
}