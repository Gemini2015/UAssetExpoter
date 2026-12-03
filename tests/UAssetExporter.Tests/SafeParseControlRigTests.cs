using UAssetAPI;
using UAssetAPI.UnrealTypes;
using UAssetExporter.Diff;
using UAssetExporter.Exporters;
using UAssetExporter.Parsing;

namespace UAssetExporter.Tests;

/// <summary>
/// ControlRig 安全解析回归测试：CR 资产不再触发 UAssetAPI 内存放大，且能产出人类可读的语义 diff。
/// <para>
/// 夹具 tests/fixtures/CR_10003_old.uasset / CR_10003_new.uasset 来自真实版本对 旧版本→新版本。
/// 关键断言：
/// <list type="bullet">
/// <item>RigVMLink/RigHierarchy/RigVM 等“UAssetAPI 无法语义解析”的类按原始字节保留（有 warning、有 hash 兜底）；</item>
/// <item>解析期累计分配被限幅（若跳过逻辑失效，同类资产会分配 ~76–151 GB 垃圾 —— 断言会立刻失败）；</item>
/// <item>其余 ~490/600 个导出正常语义解析，diff 含属性级变化（不是只有 hash 噪声）。</item>
/// </list>
/// </para>
/// </summary>
public class SafeParseControlRigTests
{
    public const string CrOld = "CR_10003_old.uasset";
    public const string CrNew = "CR_10003_new.uasset";

    /// <summary>测试用内存上限：正常路径远低于它；若类跳过逻辑失效，会在此预算内 fail-closed 而不是打爆测试进程。</summary>
    private static readonly AssetLoadOptions BoundedOptions = new()
    {
        GcIntervalExports = 8,
        SoftMemoryLimitBytes = 256L * 1024 * 1024,
        HardMemoryLimitBytes = 1024L * 1024 * 1024,
    };

    [Fact]
    public void CrFixtures_LoadWithSemanticExports_AndKnownClassRawFallbacks()
    {
        var oldResult = SafeParseTestSupport.LoadFixture(CrOld, BoundedOptions);
        var newResult = SafeParseTestSupport.LoadFixture(CrNew, BoundedOptions);

        // 包级结构（导出数来自真实资产）。
        Assert.Equal(558, oldResult.Stats.ExportCount);
        Assert.Equal(676, newResult.Stats.ExportCount);

        // 已知不可解析类：CR_10003 old = 65 RigVMLink + 2 RigHierarchy + 1 RigVM = 68；new = 73 + 2 + 1 = 76。
        Assert.Equal(68, oldResult.Stats.KnownUnparseableExportCount);
        Assert.Equal(76, newResult.Stats.KnownUnparseableExportCount);
        Assert.Equal(0, oldResult.Stats.ParseExceptionCount);
        Assert.Equal(0, newResult.Stats.ParseExceptionCount);
        Assert.Equal(oldResult.Stats.ExportCount - oldResult.Stats.ParsedExportCount, oldResult.Stats.RawFallbackExportCount);
        Assert.Equal(newResult.Stats.ExportCount - newResult.Stats.ParsedExportCount, newResult.Stats.RawFallbackExportCount);

        // 其余导出全部语义解析成功（558-68 / 676-76）。
        Assert.Equal(490, oldResult.Stats.ParsedExportCount);
        Assert.Equal(600, newResult.Stats.ParsedExportCount);

        // 内存预算保护未触发（说明是“已知类跳过”起作用，而不是兜底中止）。
        Assert.False(oldResult.Stats.MemoryBudgetExceeded);
        Assert.False(newResult.Stats.MemoryBudgetExceeded);

        // 分配限幅：跳过逻辑生效时每个 CR 资产约 5–10 MB 累计分配；
        // 若 UAssetAPI 病态解析被真的执行，会分配数十 GB（此断言是核心回归护栏）。
        Assert.True(
            oldResult.Stats.TotalAllocatedBytes < 512L * 1024 * 1024,
            $"CR_10003_old 解析累计分配应 < 512MB，实际 {oldResult.Stats.TotalAllocatedBytes / (1024d * 1024d):F1}MB");
        Assert.True(
            newResult.Stats.TotalAllocatedBytes < 512L * 1024 * 1024,
            $"CR_10003_new 解析累计分配应 < 512MB，实际 {newResult.Stats.TotalAllocatedBytes / (1024d * 1024d):F1}MB");

        // warning 语义：只针对已知类，且类名可读。
        var knownWarnings = oldResult.Warnings
            .Where(warning => warning.Kind == AssetLoadWarningKind.KnownUnparseableClass)
            .ToList();
        Assert.Equal(68, knownWarnings.Count);
        Assert.Contains(knownWarnings, warning => warning.ClassName == "RigVMLink");
        Assert.Contains(knownWarnings, warning => warning.ClassName == "RigHierarchy");
        Assert.Contains(knownWarnings, warning => warning.ClassName == "RigVM");
        Assert.All(knownWarnings, warning => Assert.True(warning.ExportIndex >= 0));

        // 语义数据覆盖：大部分导出条目应带 Properties（不是只有 Name/Class/hash）。
        var oldExports = SafeParseTestSupport.GetExports(SafeParseTestSupport.ExportData(oldResult.Asset));
        Assert.True(
            oldExports.Count(entry => entry.ContainsKey("Properties")) > 400,
            "CR_10003_old 应有 > 400 个导出带语义 Properties");

        // 回退为原始字节的 RigVMLink 仍保留 hash/size 兜底（fail-closed 不丢信息）。
        var rigVMLinkExports = oldExports
            .Where(entry => SafeParseTestSupport.GetString(entry, "Class") == "RigVMLink")
            .ToList();
        Assert.Equal(65, rigVMLinkExports.Count);
        Assert.All(rigVMLinkExports, entry =>
            Assert.True(
                entry.ContainsKey("RawDataHash") || entry.ContainsKey("RawSerialHash"),
                "RigVMLink 回退条目应保留 RawDataHash/RawSerialHash"));
    }

    [Fact]
    public void CrFixtures_ProduceHumanReadableSemanticDiff()
    {
        var oldResult = SafeParseTestSupport.LoadFixture(CrOld, BoundedOptions);
        var newResult = SafeParseTestSupport.LoadFixture(CrNew, BoundedOptions);

        var oldData = SafeParseTestSupport.ExportData(oldResult.Asset);
        var newData = SafeParseTestSupport.ExportData(newResult.Asset);
        var report = DiffEngine.Compare(oldData, newData);

        Assert.True(report.HasChanges, "CR_10003 旧版本→新版本 应检出差异（exit=1 的依据）");

        // 人类可读的属性级差异（而非只有 hash 噪声）。
        var propertyChanges = report.Changes
            .Where(entry => entry.Path.Contains(".Properties.", StringComparison.Ordinal))
            .ToList();
        Assert.True(propertyChanges.Count >= 50, $"应至少有 50 条属性级差异，实际 {propertyChanges.Count}");

        // 具体语义变化（真实版本对特征）：
        // pin 类型从 FRotator 改为 FVector、ShoulderLOffset/ROffset 新变量、Rig 节点位置/名称表变化等。
        Assert.Contains(propertyChanges, entry =>
            entry.BaseValue?.ToString() == "FRotator" && entry.MineValue?.ToString() == "FVector");
        Assert.Contains(report.Changes, entry => entry.Path == "DefaultProperties.ShoulderLOffset");

        // 语义差异占主导：二进制兜底差异不应淹没属性差异。
        var binaryChanges = report.Changes.Count(entry => entry.IsBinary);
        Assert.True(
            propertyChanges.Count > binaryChanges,
            $"属性级差异({propertyChanges.Count})应多于二进制兜底差异({binaryChanges})");
    }

    [Fact]
    public void CrFixture_RepeatedLoad_IsDeterministic()
    {
        var first = SafeParseTestSupport.ExportYaml(SafeParseTestSupport.LoadFixture(CrOld).Asset);
        var second = SafeParseTestSupport.ExportYaml(SafeParseTestSupport.LoadFixture(CrOld).Asset);

        Assert.Equal(first, second, StringComparer.Ordinal);
    }

    [Fact]
    public void Load_PathArgument_ThrowsOnEmpty()
    {
        Assert.Throws<ArgumentException>(() => AssetLoader.Load("  ", EngineVersion.VER_UE5_6));
    }
}