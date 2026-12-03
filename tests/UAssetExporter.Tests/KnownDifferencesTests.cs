using System.Globalization;
using UAssetExporter.Diff;

namespace UAssetExporter.Tests;

/// <summary>
/// 三对语料的已知差异（契约 §5.2 / iteration-1.md §1）。
/// 路径格式按契约 B（字典 Parent.Key；全数字 key 写 Parent["key"]；含 Name 列表写 Parent[Name=X]），
/// 但断言用“路径片段包含”而非完全等值，避免过度绑定具体导出器分节。
/// </summary>
public class KnownDifferencesTests
{
    [Fact]
    public void CameraGlitch_MaterialReferenceChanged_And_DesaturationAdded()
    {
        var report = CompareFixtures(FixtureCatalog.CameraOld, FixtureCatalog.CameraNew);

        Assert.True(report.HasChanges);
        Assert.Empty(report.Ignored);

        var changed = FindEntry(report, "GlitchPostProcessMaterial", ChangeKind.Changed);
        Assert.NotNull(changed);
        var baseText = ScalarText(changed!.BaseValue);
        var mineText = ScalarText(changed.MineValue);
        Assert.Contains("M_HurtGlitch", baseText, StringComparison.Ordinal);
        Assert.DoesNotContain("_01", baseText, StringComparison.Ordinal);
        Assert.Contains("M_HurtGlitch_01", mineText, StringComparison.Ordinal);

        var added = FindEntry(report, "DesaturationPostProcessMaterial", ChangeKind.Added);
        Assert.NotNull(added);
        Assert.Contains("M_PP_Desaturation", ScalarText(added!.MineValue), StringComparison.Ordinal);

        Assert.True(report.Summary.Added >= 1, "新增 DesaturationPostProcessMaterial 应计入 added");
        Assert.True(report.Summary.Sections.ContainsKey("DefaultProperties"),
            $"差异应落在 DefaultProperties 段，实际 Sections: {string.Join(", ", report.Summary.Sections.Keys)}");
    }

    [Fact]
    public void Player_EnergySprintDrainChanged_And_SprintRechargeAmountRemoved()
    {
        var report = CompareFixtures(FixtureCatalog.Player1, FixtureCatalog.Player2);

        Assert.True(report.HasChanges);

        var changed = FindEntry(report, "EnergySprintDrain", ChangeKind.Changed);
        Assert.NotNull(changed);
        AssertNumericEqual(changed!.BaseValue, 25m, "EnergySprintDrain 旧值应为 25");
        AssertNumericEqual(changed.MineValue, 10m, "EnergySprintDrain 新值应为 10");

        var removed = FindEntry(report, "SprintRechargeAmount", ChangeKind.Removed);
        Assert.NotNull(removed);
        Assert.True(report.Summary.Removed >= 1);
    }

    [Fact]
    public void Items_MeleeDamageChanged_ForWeaponRow()
    {
        var report = CompareFixtures(FixtureCatalog.ItemsOld, FixtureCatalog.ItemsNew);

        Assert.True(report.HasChanges);

        // 实测：变化行是 "80001"（WeaponType=Melee 的武器行），MeleeDamage 10 -> 30。
        // 注：iteration-1.md §1 写的是 Rows["90001"]，与实际夹具不符（已反馈 lead/verifier）；
        // 这里断言“存在 Rows 下 MeleeDamage 10->30 的变化且行键为 80001”，不依赖导出器分节。
        var changed = report.Changes.FirstOrDefault(entry =>
            entry.Kind == ChangeKind.Changed
            && entry.Path.Contains("MeleeDamage", StringComparison.Ordinal));
        Assert.NotNull(changed);
        Assert.True(changed!.Path.Contains("Rows", StringComparison.OrdinalIgnoreCase),
            $"MeleeDamage 差异应位于 Rows 下，实际路径: {changed.Path}");
        Assert.True(changed.Path.Contains("80001", StringComparison.Ordinal),
            $"实测变化的行键应为 80001，实际路径: {changed.Path}");
        AssertNumericEqual(changed.BaseValue, 10m, "Rows[\"80001\"].MeleeDamage 旧值应为 10");
        AssertNumericEqual(changed.MineValue, 30m, "Rows[\"80001\"].MeleeDamage 新值应为 30");

        // 唯一一条 MeleeDamage 变化（避免导出器把整表都算成变化）
        Assert.Single(report.Changes.Where(entry => entry.Path.Contains("MeleeDamage", StringComparison.Ordinal)));
    }

    private static DiffReport CompareFixtures(string baseFile, string mineFile)
    {
        var baseData = ExportHarness.ExportAssetCached(TestPaths.RequireFixture(baseFile));
        var mineData = ExportHarness.ExportAssetCached(TestPaths.RequireFixture(mineFile));
        return DiffEngine.Compare(baseData, mineData, new DiffOptions());
    }

    internal static DiffEntry? FindEntry(DiffReport report, string pathFragment, ChangeKind kind)
    {
        var matches = report.Changes
            .Where(entry => entry.Kind == kind
                            && entry.Path.Contains(pathFragment, StringComparison.Ordinal))
            .ToList();
        Assert.True(matches.Count > 0,
            $"未找到路径包含 \"{pathFragment}\" 的 {kind} 差异；" +
            $"实际差异前 15 条: {string.Join("; ", report.Changes.Take(15).Select(e => $"{e.Kind} {e.Path}"))}");
        return matches[0];
    }

    internal static string ScalarText(object? value)
    {
        switch (value)
        {
            case null:
                return string.Empty;
            case string text:
                return text;
            case System.Collections.IEnumerable and not string:
                return ExportGraph.Describe(value);
            default:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }
    }

    internal static void AssertNumericEqual(object? value, decimal expected, string message)
    {
        Assert.NotNull(value);
        decimal actual;
        try
        {
            actual = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            throw new Xunit.Sdk.XunitException(
                $"{message}，实际值为非数值: {ExportGraph.Describe(value)} ({value!.GetType().Name})");
        }

        Assert.True(actual == expected, $"{message}，实际 {actual}");
    }
}