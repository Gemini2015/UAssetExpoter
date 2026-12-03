using System.Diagnostics;

namespace UAssetExporter.Tests;

/// <summary>
/// ControlRig CLI 端到端测试（本轮验收核心）：
/// <c>diff --format=console</c> 对真实 CR 版本对必须 exit=1、输出人类可读语义差异，且在 10 秒内完成。
/// <para>
/// 历史背景：CR 资产走 UAssetAPI 全量解析时 WorkingSet 会涨到 9 GB+ 被看门狗以 exit=2 杀掉；
/// 本用例守护安全解析修复后的用户可见行为（退出码 / 语义内容 / 耗时）。
/// 内存峰值本身由 artifacts/tmp/parser/run-diff.ps1 外部采样（进程内断言 WorkingSet 不稳定）。
/// </para>
/// </summary>
public class SafeParseControlRigCliTests
{
    private static readonly TimeSpan MaxRuntime = TimeSpan.FromSeconds(10);

    [Fact]
    public void CrDiff_ConsoleFormat_ExitsOne_WithHumanReadableChanges_WithinTimeBudget()
    {
        // 先确保 Debug CLI 产物是最新的，避免把构建耗时算进 10s 预算。
        CliBuildGuard.EnsureBuilt();
        string basePath = TestPaths.RequireFixture(SafeParseControlRigTests.CrOld);
        string minePath = TestPaths.RequireFixture(SafeParseControlRigTests.CrNew);

        var stopwatch = Stopwatch.StartNew();
        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            "diff",
            $"--base={basePath}",
            $"--mine={minePath}",
            "--format=console");
        stopwatch.Stop();

        Assert.Equal(1, exitCode);
        Assert.True(
            stopwatch.Elapsed < MaxRuntime,
            $"CR diff 应在 {MaxRuntime.TotalSeconds:0}s 内完成，实际 {stopwatch.Elapsed.TotalSeconds:F1}s");

        // 语义内容（不是只有 hash 噪声）：属性级路径 + 具体值变化 + 新增/删除/修改分组。
        Assert.Contains("UAsset Diff", stdout, StringComparison.Ordinal);
        Assert.Contains("DefaultProperties.ShoulderLOffset", stdout, StringComparison.Ordinal);
        Assert.Contains(".Properties.", stdout, StringComparison.Ordinal);
        Assert.Contains(" -> ", stdout, StringComparison.Ordinal);

        // 原始字节兜底的导出要有 warning（RigVMLink 等 UAssetAPI 无法语义解析的类）。
        Assert.Contains("警告", stderr, StringComparison.Ordinal);
        Assert.Contains("RigVMLink", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("内存超限", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void CrDiff_JsonFormat_ExitsOne_WithSemanticChanges()
    {
        CliBuildGuard.EnsureBuilt();
        string basePath = TestPaths.RequireFixture(SafeParseControlRigTests.CrOld);
        string minePath = TestPaths.RequireFixture(SafeParseControlRigTests.CrNew);

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            "diff",
            $"--base={basePath}",
            $"--mine={minePath}",
            "--format=json");

        Assert.Equal(1, exitCode);
        Assert.False(string.IsNullOrWhiteSpace(stdout));
        Assert.Contains("\"hasChanges\"", stdout, StringComparison.Ordinal);
        Assert.True(
            stdout.Contains("DefaultProperties.ShoulderLOffset", StringComparison.Ordinal)
            || stdout.Contains(".Properties.", StringComparison.Ordinal),
            "JSON 报告应包含语义差异路径");
        Assert.DoesNotContain("内存超限", stderr, StringComparison.Ordinal);
    }
}