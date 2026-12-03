using UAssetAPI;
using UAssetExporter.Exporters;

namespace UAssetExporter.Tests;

/// <summary>
/// 安全解析等价性：对普通资产，两阶段安全解析（<see cref="Parsing.AssetLoader"/>）与旧全量解析
/// （<c>new UAsset(path, version)</c>）必须产出完全一致的导出树 / YAML。
/// <para>
/// 这是“所有资产统一走安全解析”的前提：证明安全解析不是降级路径，而是等价路径。
/// 覆盖 8 个既有夹具（蓝图 / DataTable / StaticMesh / Texture），full 与 minimal 两种细节。
/// CR（ControlRig）语料的全量↔安全对比因全量解析会分配 ~76–151 GB 垃圾，不在单元测试里跑，
/// 证据见 artifacts/tmp/parser/REPORT.md（相同导出树 + 相同 YAML，含 CR_10001/10003 两版）。
/// </para>
/// </summary>
public class SafeParseEquivalenceTests
{
    public static IEnumerable<object[]> AllFixtures => FixtureCatalog.All.Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void SafeLoad_FullDetailYaml_EqualsFullLoad(string fixtureFile)
    {
        AssertEquivalentToFullLoad(fixtureFile, BlueprintDetail.Full);
    }

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void SafeLoad_MinimalDetailYaml_EqualsFullLoad(string fixtureFile)
    {
        AssertEquivalentToFullLoad(fixtureFile, BlueprintDetail.Minimal);
    }

    private static void AssertEquivalentToFullLoad(string fixtureFile, BlueprintDetail detail)
    {
        var path = TestPaths.RequireFixture(fixtureFile);

        var full = new UAsset(path, SafeParseTestSupport.Version);
        var safeResult = Parsing.AssetLoader.LoadWithDiagnostics(path, SafeParseTestSupport.Version);

        Assert.Empty(safeResult.Warnings);
        string fullYaml = SafeParseTestSupport.ExportYaml(full, detail);
        string safeYaml = SafeParseTestSupport.ExportYaml(safeResult.Asset, detail);

        Assert.Equal(fullYaml, safeYaml, StringComparer.Ordinal);
    }
}