using UAssetExporter.Diff;

namespace UAssetExporter.Tests;

/// <summary>
/// 自反性测试（契约 §5.3）：同一资产导出两次后互相比较，必须无差异。
/// 与确定性测试互补：这里经过 DiffEngine，确保导出树没有隐藏的非确定字段。
/// </summary>
public class ReflexivityTests
{
    public static IEnumerable<object[]> AllFixtures => FixtureCatalog.All.Select(n => new object[] { n });

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void CompareAssetWithItself_HasNoChanges(string fixtureFile)
    {
        var path = TestPaths.RequireFixture(fixtureFile);

        var first = ExportHarness.ExportAsset(path);
        var second = ExportHarness.ExportAsset(path);

        var report = DiffEngine.Compare(first, second, new DiffOptions());

        Assert.False(report.HasChanges,
            $"{fixtureFile}: 同一资产两次导出不应有差异，实际 {report.Changes.Count} 条: " +
            string.Join("; ", report.Changes.Take(10).Select(e => $"{e.Kind} {e.Path}")));
        Assert.Empty(report.Changes);
        Assert.Empty(report.Ignored);
        Assert.Equal(0, report.Summary.Changed + report.Summary.Added + report.Summary.Removed);
    }
}