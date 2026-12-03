using System.Globalization;
using System.Text.RegularExpressions;

namespace UAssetExporter.Tests;

/// <summary>
/// 新字段存在性（契约 §5.6 / 契约 A）：Package、Imports、ExtrasHash、RawDataHash/RawSerialHash、Payloads。
/// 断言尽量宽松：只要求“某处存在该字段且格式/尺寸合理”，不绑定具体导出器分节。
/// </summary>
public class NewFieldsTests
{
    private static readonly Regex HashOnly = new(@"^md5\[[0-9a-f]{32}\]$", RegexOptions.CultureInvariant);
    private static readonly Regex PayloadHash = new(@"^md5\[[0-9a-f]{32}\] \((\d+) bytes\)$", RegexOptions.CultureInvariant);

    public static IEnumerable<object[]> AllFixtures => FixtureCatalog.All.Select(n => new object[] { n });

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void AllFixtures_HavePackageAndImports(string fixtureFile)
    {
        var data = ExportHarness.ExportAssetCached(TestPaths.RequireFixture(fixtureFile));

        var package = ExportGraph.GetDictionary(data, "Package");
        Assert.NotNull(package);
        foreach (var key in new[]
                 {
                     "RecordedEngineVersion", "ObjectVersion", "ObjectVersionUE5",
                     "PackageFlags", "ImportCount", "ExportCount",
                 })
        {
            Assert.True(package!.ContainsKey(key), $"{fixtureFile}: Package 缺少字段 {key}");
        }

        var imports = ExportGraph.GetList(data, "Imports");
        Assert.NotNull(imports);
        Assert.NotEmpty(imports!);
    }

    [Fact]
    public void SmCube_ExposesRawDataAndRawSerialHashes()
    {
        var data = ExportHarness.ExportAssetCached(TestPaths.RequireFixture(FixtureCatalog.SmCube));

        // RawExport（SM_Cube 主网格、FbxStaticMeshImportData_0）→ RawDataHash/RawDataSize
        var rawDataNodes = ExportGraph.FindNodesWithKey(data, "RawDataHash");
        Assert.NotEmpty(rawDataNodes);
        foreach (var (path, node) in rawDataNodes)
        {
            var hash = ExportGraph.GetString(node, "RawDataHash");
            Assert.NotNull(hash);
            Assert.Matches(HashOnly, hash!);

            var size = ExportGraph.GetInt64(node, "RawDataSize");
            Assert.NotNull(size);
            Assert.True(size > 0, $"{path}: RawDataSize 应大于 0，实际 {size}");
        }

        var meshNode = rawDataNodes
            .Select(n => n.Node)
            .FirstOrDefault(n => ExportGraph.GetString(n, "Name") == "SM_Cube");
        Assert.NotNull(meshNode);
        Assert.True(ExportGraph.GetInt64(meshNode!, "RawDataSize") is > 1000,
            "SM_Cube 主网格 RawDataSize 应显著大于 0（本次 3397 字节）");

        // NormalExport 且 Data/Extras 为空（如 SceneThumbnailInfo_0）→ RawSerialHash/RawSerialSize 兜底
        var rawSerialNodes = ExportGraph.FindNodesWithKey(data, "RawSerialHash");
        Assert.NotEmpty(rawSerialNodes);
        foreach (var (path, node) in rawSerialNodes)
        {
            var hash = ExportGraph.GetString(node, "RawSerialHash");
            Assert.NotNull(hash);
            Assert.Matches(HashOnly, hash!);
            var size = ExportGraph.GetInt64(node, "RawSerialSize");
            Assert.NotNull(size);
            Assert.True(size > 0, $"{path}: RawSerialSize 应大于 0");
        }
    }

    [Fact]
    public void SmCube_ExposesExtrasHashAndPayloads()
    {
        var data = ExportHarness.ExportAssetCached(TestPaths.RequireFixture(FixtureCatalog.SmCube));

        var extrasNodes = ExportGraph.FindNodesWithKey(data, "ExtrasHash");
        Assert.NotEmpty(extrasNodes);
        foreach (var (path, node) in extrasNodes)
        {
            var hash = ExportGraph.GetString(node, "ExtrasHash");
            Assert.NotNull(hash);
            Assert.Matches(HashOnly, hash!);
            var size = ExportGraph.GetInt64(node, "ExtrasSize");
            Assert.NotNull(size);
            Assert.True(size > 0, $"{path}: ExtrasSize 应大于 0");
        }

        var payloads = ExportGraph.GetDictionary(data, "Payloads");
        Assert.NotNull(payloads);
        Assert.True(payloads!.ContainsKey("Trailer"), "SM_Cube 的 Payloads 应包含 Trailer（1084 字节）");
        var trailer = Assert.IsType<string>(payloads["Trailer"]);
        Assert.Matches(PayloadHash, trailer);
        Assert.Equal(1084L, ParsePayloadSize(trailer));
        Assert.True(payloads.ContainsKey("AdditionalFiles"), "SM_Cube 的 Payloads 应包含 AdditionalFiles（4 字节）");
        Assert.Contains("(4 bytes)", Assert.IsType<string>(payloads["AdditionalFiles"]));
    }

    [Fact]
    public void GridChecker_ExposesAdditionalFilesPayload()
    {
        var data = ExportHarness.ExportAssetCached(TestPaths.RequireFixture(FixtureCatalog.GridChecker));

        var payloads = ExportGraph.GetDictionary(data, "Payloads");
        Assert.NotNull(payloads);
        Assert.True(payloads!.ContainsKey("AdditionalFiles"),
            "T_GridChecker_A 的纹理内联数据位于 package AdditionalFiles（2876 字节），必须出现在 Payloads.AdditionalFiles");
        var additional = Assert.IsType<string>(payloads["AdditionalFiles"]);
        Assert.Matches(PayloadHash, additional);
        Assert.Equal(2876L, ParsePayloadSize(additional));
    }

    [Fact]
    public void Player_EmitsExtrasHashFallback()
    {
        // 蓝图导出器（OtherExports/Components）也要输出兜底字段：K2Node_* 的 Extras 很大。
        var data = ExportHarness.ExportAssetCached(TestPaths.RequireFixture(FixtureCatalog.Player1));

        var extrasNodes = ExportGraph.FindNodesWithKey(data, "ExtrasHash");
        Assert.NotEmpty(extrasNodes);
        Assert.Contains(extrasNodes, n => ExportGraph.GetInt64(n.Node, "ExtrasSize") is > 0);
    }

    private static long ParsePayloadSize(string payload)
    {
        var match = PayloadHash.Match(payload);
        Assert.True(match.Success, $"Payload 格式不符合契约: {payload}");
        return long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }
}