using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UAssetExporter.Diff;

namespace UAssetExporter.Tests;

/// <summary>
/// Round-3 `--tortoise` 集成测试（IMPL-CONTRACT §1 / §4）：报告位置、stdout 契约、退出码、
/// hash 稳定复用、非蓝图降级、参数互斥与 setup 命令串。
/// <para>
/// 所有 CLI 用例把子进程的 TMP/TEMP 重定向到工作区内临时目录（<see cref="TemporaryDirectory"/>）：
/// 既验证「报告写入 &lt;TEMP&gt;\UAssetExporter\tortoise\&lt;8位hash&gt;\diff.html」契约，
/// 又不污染系统临时目录、避免与其他验证进程共用同一 hash 目录造成串扰（报告按契约会覆盖同路径文件）。
/// </para>
/// </summary>
[SupportedOSPlatform("windows")] // TortoiseDiffSetup 为 Windows 平台 API（注册表/浏览器集成）。
public class TortoiseCliTests
{
    private const string TortoiseReportFileName = "diff.html";

    private static readonly string ReportPrefix = "报告: ";

    // ------------------------------------------------------------------
    // TortoiseDiffSetup.BuildDiffViewerCommand
    // ------------------------------------------------------------------

    [Fact]
    public void BuildDiffViewerCommand_ReturnsTortoiseModeCommandWithPlaceholders()
    {
        string command = TortoiseDiffSetup.BuildDiffViewerCommand(@"C:\X\uassetexporter.exe");

        Assert.Contains("diff", command, StringComparison.Ordinal);
        Assert.Contains("--tortoise", command, StringComparison.Ordinal);
        Assert.Contains("--base %base", command, StringComparison.Ordinal);
        Assert.Contains("--mine %mine", command, StringComparison.Ordinal);
        Assert.Contains("diff --base %base --mine %mine --tortoise", command, StringComparison.Ordinal);
        Assert.StartsWith("\"C:\\X\\uassetexporter.exe\"", command, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildDiffViewerCommand_QuotesExePathWithSpaces()
    {
        string exePath = @"C:\Program Files\UAssetExporter\uassetexporter.exe";
        string command = TortoiseDiffSetup.BuildDiffViewerCommand(exePath);

        // 路径必须整体加引号：Tortoise 直接按命令行拼装，未加引号的空格路径会被拆成多个参数。
        Assert.StartsWith($"\"{exePath}\"", command, StringComparison.Ordinal);
        Assert.Contains("--tortoise", command, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------
    // --tortoise 成功路径
    // ------------------------------------------------------------------

    [Fact]
    public void Tortoise_PlayerPair_WritesCompleteReportUnderTemp_Exit0()
    {
        using var temp = TemporaryDirectory.Create("tortoise-player-pair");
        string basePath = TestPaths.RequireFixture(FixtureCatalog.Player1);
        string minePath = TestPaths.RequireFixture(FixtureCatalog.Player2);

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            RedirectedTempEnvironment(temp.Path),
            "diff",
            $"--base={basePath}",
            $"--mine={minePath}",
            "--tortoise");

        // 契约 §1：Tortoise 模式除参数错误外恒 exit 0（有语义差异也返回 0）。
        Assert.Equal(0, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stderr), $"--tortoise 成功场景不应有 stderr，实际: {stderr}");

        string reportPath = ExtractReportPath(stdout);
        Assert.Equal(ExpectedTortoiseReportPath(temp.Path, basePath, minePath), reportPath, ignoreCase: true);
        AssertReportUnderTortoiseTemp(temp.Path, reportPath);
        Assert.True(File.Exists(reportPath), $"--tortoise 未写出报告文件: {reportPath}");
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(reportPath)!, "diff-error.txt")),
            "成功场景不应出现 diff-error.txt");

        // UTF-8 无 BOM（file:// 直接打开）。
        byte[] head = ReadHead(reportPath, 3);
        Assert.False(head.Length == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF,
            "报告应为 UTF-8 无 BOM");

        string html = File.ReadAllText(reportPath, Encoding.UTF8);
        Assert.StartsWith("<!doctype html>", html, StringComparison.OrdinalIgnoreCase);
        ReportTestUtil.AssertFourTabMarkers(html);
        ReportTestUtil.AssertNoExternalReferences(html);

        using JsonDocument document = ReportTestUtil.ParseEmbeddedJson(html);
        JsonElement root = document.RootElement;
        JsonElement semantic = root.GetProperty("semantic");
        Assert.Equal(3, semantic.GetProperty("changes").GetArrayLength());
        ReportTestUtil.AssertSemanticPayloadConsistent(semantic);
        Assert.False(root.GetProperty("graphSummary").GetProperty("hasChanges").GetBoolean());

        long bytes = new FileInfo(reportPath).Length;
        Assert.True(bytes > 200_000, $"典型蓝图 --tortoise 报告应包含完整图数据，实际 {bytes}B");
        Assert.True(bytes < 600 * 1024, $"典型报告应 ≤600KB（目标 550KB），实际 {bytes}B");
    }

    [Fact]
    public void Tortoise_SameAssetPairTwice_ReportsToSamePath()
    {
        using var temp = TemporaryDirectory.Create("tortoise-repeat");
        string basePath = TestPaths.RequireFixture(FixtureCatalog.Player1);
        string minePath = TestPaths.RequireFixture(FixtureCatalog.Player2);
        IReadOnlyDictionary<string, string> environment = RedirectedTempEnvironment(temp.Path);

        var first = CliBuildGuard.RunCli(environment, "diff", $"--base={basePath}", $"--mine={minePath}", "--tortoise");
        Assert.Equal(0, first.ExitCode);
        string firstPath = ExtractReportPath(first.StdOut);
        Assert.True(File.Exists(firstPath));

        var second = CliBuildGuard.RunCli(environment, "diff", $"--base={basePath}", $"--mine={minePath}", "--tortoise");
        Assert.Equal(0, second.ExitCode);
        string secondPath = ExtractReportPath(second.StdOut);

        // hash 只由 base+mine 绝对路径决定：同资产对重复 diff 覆盖同一文件，避免 %TEMP% 膨胀。
        Assert.Equal(firstPath, secondPath, ignoreCase: true);
        Assert.Equal(ExpectedTortoiseReportPath(temp.Path, basePath, minePath), secondPath, ignoreCase: true);
        Assert.True(File.Exists(secondPath));
        Assert.StartsWith("<!doctype html>", File.ReadAllText(secondPath, Encoding.UTF8), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Tortoise_NonBlueprint_WritesDegradedReport_Exit0()
    {
        using var temp = TemporaryDirectory.Create("tortoise-non-blueprint");
        string basePath = TestPaths.RequireFixture(FixtureCatalog.ItemsOld);
        string minePath = TestPaths.RequireFixture(FixtureCatalog.ItemsNew);

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            RedirectedTempEnvironment(temp.Path),
            "diff",
            $"--base={basePath}",
            $"--mine={minePath}",
            "--tortoise");

        Assert.Equal(0, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stderr), $"--tortoise 非蓝图降级不应有 stderr，实际: {stderr}");

        string reportPath = ExtractReportPath(stdout);
        Assert.Equal(ExpectedTortoiseReportPath(temp.Path, basePath, minePath), reportPath, ignoreCase: true);
        AssertReportUnderTortoiseTemp(temp.Path, reportPath);
        Assert.True(File.Exists(reportPath));

        string html = File.ReadAllText(reportPath, Encoding.UTF8);
        // 非蓝图：图页明确降级，但完整语义 diff 仍必须可浏览（契约 §0.3 / §2.5）。
        Assert.Contains("图解析降级", html, StringComparison.Ordinal);
        Assert.Contains("不是蓝图", html, StringComparison.Ordinal);
        Assert.Contains("图解析不可用", html, StringComparison.Ordinal);
        ReportTestUtil.AssertFourTabMarkers(html);

        DiffReport expected = DiffEngine.Compare(
            ExportHarness.ExportAsset(basePath),
            ExportHarness.ExportAsset(minePath),
            new DiffOptions());
        Assert.True(expected.HasChanges, "DT_Items_old → _new 应存在语义差异");

        using JsonDocument document = ReportTestUtil.ParseEmbeddedJson(html);
        JsonElement root = document.RootElement;
        Assert.Equal(JsonValueKind.Null, root.GetProperty("graphSummary").ValueKind);
        JsonElement semantic = root.GetProperty("semantic");
        Assert.Equal(expected.Changes.Count + expected.Ignored.Count, semantic.GetProperty("changes").GetArrayLength());
        ReportTestUtil.AssertSemanticPayloadMatchesDiffReport(semantic, expected);
    }

    [Fact]
    public void Tortoise_SameFile_Exit0_WithNoSemanticChanges()
    {
        using var temp = TemporaryDirectory.Create("tortoise-same-file");
        string fixture = TestPaths.RequireFixture(FixtureCatalog.Player1);

        var (exitCode, stdout, _) = CliBuildGuard.RunCli(
            RedirectedTempEnvironment(temp.Path),
            "diff",
            $"--base={fixture}",
            $"--mine={fixture}",
            "--tortoise");

        Assert.Equal(0, exitCode);
        string reportPath = ExtractReportPath(stdout);
        Assert.True(File.Exists(reportPath));

        using JsonDocument document = ReportTestUtil.ParseEmbeddedJson(File.ReadAllText(reportPath, Encoding.UTF8));
        JsonElement root = document.RootElement;
        Assert.False(root.GetProperty("semantic").GetProperty("hasChanges").GetBoolean());
        Assert.Equal(0, root.GetProperty("semantic").GetProperty("changes").GetArrayLength());
        Assert.False(root.GetProperty("graphSummary").GetProperty("hasChanges").GetBoolean());
    }

    // ------------------------------------------------------------------
    // 参数互斥（exit 2 且无报告副作用）
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("--format=html")]
    [InlineData("--quiet")]
    [InlineData("--gui")]
    public void Tortoise_ConflictsWithReportOrGuiOptions_Exit2_NoReportSideEffect(string conflictingOption)
    {
        using var temp = TemporaryDirectory.Create("tortoise-conflict");
        string basePath = TestPaths.RequireFixture(FixtureCatalog.CameraOld);
        string minePath = TestPaths.RequireFixture(FixtureCatalog.CameraNew);

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            RedirectedTempEnvironment(temp.Path),
            "diff",
            $"--base={basePath}",
            $"--mine={minePath}",
            "--tortoise",
            conflictingOption);

        Assert.Equal(2, exitCode);
        Assert.Contains("--tortoise 不能与", stderr, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(stdout), $"参数冲突时不应输出报告路径，实际 stdout={stdout}");

        // 无副作用：不生成报告目录/文件（子进程 TEMP 已重定向到临时目录，可精确断言）。
        string expectedPath = ExpectedTortoiseReportPath(temp.Path, basePath, minePath);
        Assert.False(File.Exists(expectedPath), $"参数冲突时不应生成报告: {expectedPath}");
        Assert.False(Directory.Exists(Path.GetDirectoryName(expectedPath)!),
            $"参数冲突时不应创建报告目录: {Path.GetDirectoryName(expectedPath)}");
    }

    [Fact]
    public void Tortoise_ConflictsWithOutput_Exit2_NoReportSideEffect()
    {
        using var temp = TemporaryDirectory.Create("tortoise-conflict-output");
        string basePath = TestPaths.RequireFixture(FixtureCatalog.CameraOld);
        string minePath = TestPaths.RequireFixture(FixtureCatalog.CameraNew);
        string outputPath = temp.File("should-not-exist.json");

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            RedirectedTempEnvironment(temp.Path),
            "diff",
            $"--base={basePath}",
            $"--mine={minePath}",
            "--tortoise",
            $"--output={outputPath}");

        Assert.Equal(2, exitCode);
        Assert.Contains("--tortoise 不能与", stderr, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(stdout), $"参数冲突时不应输出报告路径，实际 stdout={stdout}");
        Assert.False(File.Exists(outputPath), $"--output 参数冲突时不应写出报告文件: {outputPath}");
        Assert.False(File.Exists(ExpectedTortoiseReportPath(temp.Path, basePath, minePath)),
            "参数冲突时不应生成 --tortoise 报告");
    }

    // ------------------------------------------------------------------
    // 帮助 / 参数错误
    // ------------------------------------------------------------------

    [Fact]
    public void Help_ListsTortoiseMode()
    {
        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli("--help");

        Assert.Equal(0, exitCode);
        Assert.True(string.IsNullOrWhiteSpace(stderr), $"--help 不应写 stderr，实际: {stderr}");
        Assert.Contains("--tortoise", stdout, StringComparison.Ordinal);
        Assert.Contains("%TEMP%", stdout, StringComparison.Ordinal);
        Assert.Contains("TortoiseSVN", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Tortoise_MissingFile_ExitsCode2_WithoutTouchingTemp()
    {
        using var temp = TemporaryDirectory.Create("tortoise-missing-file");
        string basePath = TestPaths.RequireFixture(FixtureCatalog.Player1);
        string missingPath = temp.File("not-exist.uasset");

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            RedirectedTempEnvironment(temp.Path),
            "diff",
            $"--base={basePath}",
            $"--mine={missingPath}",
            "--tortoise");

        // 资产缺失属参数错误（契约 §1）：exit 2，且不创建任何报告/错误文件。
        Assert.Equal(2, exitCode);
        Assert.Contains("not-exist.uasset", stderr, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(stdout), $"参数错误时不应输出报告路径，实际 stdout={stdout}");
        Assert.False(Directory.Exists(Path.Combine(temp.Path, "UAssetExporter")),
            "参数错误时不应在 %TEMP% 下创建任何 UAssetExporter 目录");
    }

    // ------------------------------------------------------------------
    // 辅助
    // ------------------------------------------------------------------

    /// <summary>把子进程的 TMP/TEMP 重定向到工作区内临时目录（确定性 + 不污染系统 %TEMP%）。</summary>
    private static IReadOnlyDictionary<string, string> RedirectedTempEnvironment(string tempRoot)
        => new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TMP"] = tempRoot,
            ["TEMP"] = tempRoot,
        };

    /// <summary>与 Program.GetTortoiseReportDirectory 同算法的期望报告路径（独立实现交叉验证）。</summary>
    private static string ExpectedTortoiseReportPath(string tempRoot, string basePath, string minePath)
    {
        string seed = Path.GetFullPath(basePath) + "\n" + Path.GetFullPath(minePath);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..8].ToLowerInvariant();
        return Path.Combine(tempRoot, "UAssetExporter", "tortoise", hash, TortoiseReportFileName);
    }

    private static void AssertReportUnderTortoiseTemp(string tempRoot, string reportPath)
    {
        string reportRoot = Path.Combine(Path.GetFullPath(tempRoot), "UAssetExporter", "tortoise");
        Assert.StartsWith(reportRoot, Path.GetFullPath(reportPath), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(TortoiseReportFileName, Path.GetFileName(reportPath), ignoreCase: true);

        string hashDirectory = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(reportPath))!).Name;
        Assert.Matches("^[0-9a-f]{8}$", hashDirectory);
    }

    /// <summary>从 stdout 提取 `报告: &lt;path&gt;` 行（Tortoise 模式 stdout 契约）。</summary>
    private static string ExtractReportPath(string stdout)
    {
        foreach (string rawLine in stdout.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (line.StartsWith(ReportPrefix, StringComparison.Ordinal))
            {
                string path = line[ReportPrefix.Length..].Trim();
                Assert.False(string.IsNullOrEmpty(path), "`报告:` 行缺少路径");
                return path;
            }
        }

        throw new Xunit.Sdk.XunitException("stdout 未包含 `报告: <path>` 行: " + stdout);
    }

    private static byte[] ReadHead(string path, int count)
    {
        using var stream = File.OpenRead(path);
        var buffer = new byte[count];
        int read = 0;
        while (read < count)
        {
            int current = stream.Read(buffer, read, count - read);
            if (current == 0)
            {
                break;
            }

            read += current;
        }

        return read == count ? buffer : buffer[..read];
    }
}