namespace UAssetExporter.Tests;

/// <summary>
/// 确定性测试（契约 §5.1）：同一夹具独立导出两次，YAML 字节一致。
/// 覆盖全部 8 个夹具（含 RawExport/纹理等此前无 hash 的资产）。
/// </summary>
public class DeterminismTests
{
    public static IEnumerable<object[]> AllFixtures => FixtureCatalog.All.Select(n => new object[] { n });

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void ExportTwice_ProducesByteIdenticalYaml(string fixtureFile)
    {
        var path = TestPaths.RequireFixture(fixtureFile);

        var first = ExportHarness.ExportYaml(path);
        var second = ExportHarness.ExportYaml(path);

        Assert.False(string.IsNullOrWhiteSpace(first), $"{fixtureFile}: 导出 YAML 为空");
        Assert.Equal(first, second, StringComparer.Ordinal);
    }

    [Fact]
    public void Export_ContainsTopLevelAssetIdentity()
    {
        var path = TestPaths.RequireFixture(FixtureCatalog.SmCube);
        var data = ExportHarness.ExportAssetCached(path);

        Assert.True(data.ContainsKey("AssetPath"), "缺少 AssetPath");
        Assert.True(data.ContainsKey("AssetClass"), "缺少 AssetClass");
        Assert.True(data.ContainsKey("EngineVersion"), "缺少 EngineVersion");
    }
}

/// <summary>夹具清单（与 tests/README.md、iteration-1.md §5 一致）。</summary>
internal static class FixtureCatalog
{
    public const string CameraOld = "BP_CameraGlitch_old.uasset";
    public const string CameraNew = "BP_CameraGlitch_new.uasset";
    public const string ItemsOld = "DT_Items_old.uasset";
    public const string ItemsNew = "DT_Items_new.uasset";
    public const string Player1 = "BP_Player_10001_1.uasset";
    public const string Player2 = "BP_Player_10001_2.uasset";
    public const string SmCube = "SM_Cube.uasset";
    public const string GridChecker = "T_GridChecker_A.uasset";

    public static readonly string[] All =
    [
        CameraOld, CameraNew, ItemsOld, ItemsNew, Player1, Player2, SmCube, GridChecker,
    ];
}