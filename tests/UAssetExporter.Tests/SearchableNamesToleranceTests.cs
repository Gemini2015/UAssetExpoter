using UAssetAPI;
using UAssetAPI.UnrealTypes;
using UAssetExporter.Parsing;

namespace UAssetExporter.Tests;

/// <summary>
/// UAssetAPI 1.1.0 SearchableNamesMap 读取缺陷的回归测试。
/// <para>
/// 该段含 2 个及以上 collection 时，<c>new UAsset(path, version)</c> 会因
/// <c>SortedDictionary&lt;FPackageIndex, List&lt;FName&gt;&gt;</c> 默认比较器抛
/// <see cref="ArgumentException"/>（FPackageIndex 未实现 IComparable）；
/// <see cref="AssetLoader"/> 必须照常加载并读出该段。
/// </para>
/// </summary>
public class SearchableNamesToleranceTests
{
    private const EngineVersion Version = EngineVersion.VER_UE5_6;

    [Fact]
    public void Load_AssetWithTwoSearchableNameCollections_ReadsSectionAndExports()
    {
        using var temp = TemporaryDirectory.Create("searchable-names");
        string path = BuildAssetWithSearchableNames(temp.File("DT_Items_searchable.uasset"));

        // 夹具必须真的触发 UAssetAPI 1.1.0 的缺陷，否则本测试覆盖不到容错路径（升级 UAssetAPI 后需同步复核）。
        Assert.Throws<ArgumentException>(() => new UAsset(path, Version));

        var result = AssetLoader.LoadWithDiagnostics(path, Version);

        Assert.Empty(result.Warnings);
        Assert.Equal(result.Stats.ExportCount, result.Stats.ParsedExportCount);
        Assert.Equal(0, result.Stats.RawFallbackExportCount);

        var searchableNames = result.Asset.SearchableNames;
        Assert.NotNull(searchableNames);
        Assert.Equal(2, searchableNames.Count);
        Assert.Equal(new[] { "Probe.Tag" }, NamesOf(searchableNames, 1));
        Assert.Equal(new[] { "Probe.Attr" }, NamesOf(searchableNames, -1));

        string yaml = SafeParseTestSupport.ExportYaml(result.Asset);
        Assert.Contains("Rows:", yaml, StringComparison.Ordinal);
        Assert.DoesNotContain("convert-failed", yaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_AssetWithoutSearchableNames_BehavesLikePlainUAsset()
    {
        string path = TestPaths.RequireFixture(FixtureCatalog.ItemsOld);

        var result = AssetLoader.LoadWithDiagnostics(path, Version);

        Assert.Empty(result.Warnings);
        Assert.Equal(result.Stats.ExportCount, result.Stats.ParsedExportCount);
        Assert.NotNull(result.Asset.SearchableNames);
        Assert.Empty(result.Asset.SearchableNames);
    }

    private static string[] NamesOf(SortedDictionary<FPackageIndex, List<FName>> searchableNames, int rawIndex)
    {
        Assert.True(
            searchableNames.TryGetValue(FPackageIndex.FromRawIndex(rawIndex), out var names),
            $"SearchableNames 缺少 collection {rawIndex}");
        return names!.Select(name => name.ToString()).ToArray();
    }

    /// <summary>
    /// 基于 DT_Items 夹具写出带 2 个 SearchableNames collection 的副本（临时目录内，不改夹具本体）。
    /// 写入用 UAssetAPI 自己的 writer，布局与真实资产一致。
    /// </summary>
    private static string BuildAssetWithSearchableNames(string outputPath)
    {
        var asset = new UAsset(TestPaths.RequireFixture(FixtureCatalog.ItemsOld), Version);
        asset.SearchableNames = new SortedDictionary<FPackageIndex, List<FName>>(
            Comparer<FPackageIndex>.Create(static (left, right) => left.Index.CompareTo(right.Index)))
        {
            [FPackageIndex.FromRawIndex(1)] = new List<FName> { FName.FromString(asset, "Probe.Tag") },
            [FPackageIndex.FromRawIndex(-1)] = new List<FName> { FName.FromString(asset, "Probe.Attr") },
        };

        asset.Write(outputPath);
        return outputPath;
    }
}
