using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace UAssetExporter.Tests;

/// <summary>
/// CLI 集成测试（契约 §5.8）：直接启动已构建的 Debug 版 UAssetExporter.dll。
/// 依赖测试工程 ProjectReference 产生的 src\UAssetExporter\bin\Debug\net8.0\UAssetExporter.dll。
/// </summary>
public class CliTests
{
    private static readonly TimeSpan CliTimeout = TimeSpan.FromSeconds(120);

    /// <summary>
    /// 子进程 stdout/stderr 编码：.NET 控制台被重定向时按系统 OEM 代码页输出（中文 Windows 为 936）。
    /// 必须注册 CodePages provider 才能解码，否则中文错误信息会变成替换字符。
    /// </summary>
    private static readonly Encoding ConsoleEncoding;

    static CliTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            ConsoleEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException)
        {
            ConsoleEncoding = Encoding.UTF8;
        }
    }

    [Fact]
    public void DiffWithChanges_JsonFormat_ExitsCode1_AndJsonIsValid()
    {
        var (exitCode, stdout, stderr) = RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--format=json");

        Assert.True(exitCode == 1, $"有差异时应退出码 1，实际 {exitCode}。stderr={stderr}");
        Assert.True(string.IsNullOrWhiteSpace(stderr), $"JSON 模式不应在 stderr 输出错误: {stderr}");

        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;

        foreach (var field in new[] { "base", "mine", "hasChanges", "summary", "changes", "ignored" })
        {
            Assert.True(root.TryGetProperty(field, out _), $"JSON 缺少顶层字段 {field}");
        }

        Assert.True(root.GetProperty("hasChanges").GetBoolean());
        Assert.True(root.GetProperty("summary").GetProperty("changed").GetInt32() >= 1);

        var changes = root.GetProperty("changes");
        Assert.True(changes.GetArrayLength() > 0);
        foreach (var change in changes.EnumerateArray())
        {
            foreach (var field in new[] { "path", "kind", "base", "mine", "binary" })
            {
                Assert.True(change.TryGetProperty(field, out _), $"changes[] 缺少字段 {field}");
            }

            var kind = change.GetProperty("kind").GetString();
            Assert.Contains(kind, new[] { "Changed", "Added", "Removed" });
        }
    }

    [Fact]
    public void DiffSameFile_ExitsCode0_WithNoChanges()
    {
        var path = TestPaths.RequireFixture(FixtureCatalog.CameraOld);
        var (exitCode, stdout, stderr) = RunCli(
            "diff",
            $"--base={path}",
            $"--mine={path}",
            "--format=json");

        Assert.True(exitCode == 0, $"同一文件应退出码 0，实际 {exitCode}。stderr={stderr}");
        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        Assert.False(root.GetProperty("hasChanges").GetBoolean());
        Assert.Equal(0, root.GetProperty("changes").GetArrayLength());
    }

    [Fact]
    public void MissingFile_ExitsCode2_WithErrorOnStderr()
    {
        using var temp = TemporaryDirectory.Create("cli-missing");
        var missing = Path.Combine(temp.Path, "not-exist.uasset");
        var (exitCode, stdout, stderr) = RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={missing}",
            "--format=json");

        Assert.Equal(2, exitCode);
        Assert.Contains("not-exist.uasset", stderr);
        Assert.True(string.IsNullOrWhiteSpace(stdout) || !stdout.Contains("{", StringComparison.Ordinal),
            "文件缺失时不应输出 JSON 报告");
    }

    [Fact]
    public void Quiet_ProducesNoOutput_ButKeepsSemanticExitCode()
    {
        var (exitCode, stdout, stderr) = RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--quiet");

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, stdout.Trim());
        Assert.Equal(string.Empty, stderr.Trim());
    }

    [Fact]
    public void TextFormat_HasNoAnsiEscapeSequences()
    {
        var (exitCode, stdout, stderr) = RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--format=text");

        Assert.True(exitCode == 1, $"有差异时应退出码 1，实际 {exitCode}。stderr={stderr}");
        Assert.False(string.IsNullOrWhiteSpace(stdout));
        Assert.DoesNotContain("\u001b", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkdownFormat_HasHeading()
    {
        var (exitCode, stdout, stderr) = RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--format=markdown");

        Assert.True(exitCode == 1, $"有差异时应退出码 1，实际 {exitCode}。stderr={stderr}");
        Assert.Contains("# UAsset Diff", stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OutputOption_WritesReportFile()
    {
        using var temp = TemporaryDirectory.Create("cli-output");
        var outputPath = Path.Combine(temp.Path, "report.json");
        var (exitCode, _, stderr) = RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--format=json",
            $"--output={outputPath}");

        Assert.True(exitCode == 1, $"有差异时应退出码 1，实际 {exitCode}。stderr={stderr}");
        Assert.True(File.Exists(outputPath), $"--output 未写出报告文件: {outputPath}");
        using var doc = JsonDocument.Parse(File.ReadAllText(outputPath));
        Assert.True(doc.RootElement.GetProperty("hasChanges").GetBoolean());
    }

    [Fact]
    public void IgnoreGlob_SuppressesMatchingChanges()
    {
        var (exitCode, stdout, stderr) = RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--format=json",
            "--ignore=DefaultProperties.*");

        Assert.True(exitCode == 1, $"仍有未忽略差异时应退出码 1，实际 {exitCode}。stderr={stderr}");
        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        Assert.True(root.GetProperty("hasChanges").GetBoolean());

        var ignored = root.GetProperty("ignored");
        Assert.True(ignored.GetArrayLength() >= 2, "被 --ignore 命中的 DefaultProperties 差异应进入 ignored");
        Assert.Contains(ignored.EnumerateArray(),
            entry => entry.GetProperty("path").GetString()!.Contains("GlitchPostProcessMaterial", StringComparison.Ordinal));

        foreach (var change in root.GetProperty("changes").EnumerateArray())
        {
            var path = change.GetProperty("path").GetString()!;
            Assert.DoesNotContain("DefaultProperties.", path, StringComparison.Ordinal);
        }

        Assert.True(root.GetProperty("summary").GetProperty("ignored").GetInt32() >= 2);
    }

    [Fact]
    public void IgnoreFile_WithCommentLines_SuppressesAllChanges_ExitCode0()
    {
        using var temp = TemporaryDirectory.Create("cli-ignore-file");
        var ignoreFile = Path.Combine(temp.Path, "ignore-rules.txt");
        File.WriteAllLines(ignoreFile, new[]
        {
            "# 注释行应被忽略",
            string.Empty,
            "**",
        });

        var (exitCode, stdout, stderr) = RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--format=json",
            $"--ignore-file={ignoreFile}");

        Assert.True(exitCode == 0, $"忽略全部差异后应退出码 0，实际 {exitCode}。stderr={stderr}");
        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        Assert.False(root.GetProperty("hasChanges").GetBoolean());
        Assert.Equal(0, root.GetProperty("changes").GetArrayLength());
        Assert.True(root.GetProperty("ignored").GetArrayLength() >= 2);
    }

    [Fact]
    public void IgnoreFile_WithOnlyComments_DoesNotSuppressChanges()
    {
        using var temp = TemporaryDirectory.Create("cli-ignore-file-comments");
        var ignoreFile = Path.Combine(temp.Path, "only-comments.txt");
        File.WriteAllLines(ignoreFile, new[]
        {
            "# 只有注释和空行，不应产生任何忽略规则",
            string.Empty,
            string.Empty,
        });

        var (exitCode, stdout, stderr) = RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--format=json",
            $"--ignore-file={ignoreFile}");

        Assert.True(exitCode == 1, $"无有效忽略规则时应退出码 1，实际 {exitCode}。stderr={stderr}");
        using var doc = JsonDocument.Parse(stdout);
        var root = doc.RootElement;
        Assert.True(root.GetProperty("hasChanges").GetBoolean());
        Assert.Equal(0, root.GetProperty("ignored").GetArrayLength());
    }

    [Fact]
    public void LegacyGuiMode_WithGuiDisabled_ExitsZero_AndFallsBackToTextReport()
    {
        // 不传 --format/--output/--quiet = legacy GUI 模式；UASSET_EXPORTER_DISABLE_GUI=1 时
        // 不拉起外部 GUI，降级输出 text 报告，旧版 Tortoise 兼容语义返回 0（即使有差异）。
        var (exitCode, stdout, stderr) = RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}");

        Assert.True(exitCode == 0, $"legacy GUI 模式应退出码 0，实际 {exitCode}。stderr={stderr}");
        Assert.Contains("UAsset Diff", stdout, StringComparison.Ordinal);
        Assert.Contains("Base YAML:", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportSmallAsset_DefaultWatchdog_DoesNotBreakNormalAssets()
    {
        using var temp = TemporaryDirectory.Create("cli-export-small");
        var outputPath = Path.Combine(temp.Path, "SM_Cube.yaml");
        var (exitCode, stdout, stderr) = RunCli(
            "export",
            $"--asset={TestPaths.RequireFixture(FixtureCatalog.SmCube)}",
            $"--output={outputPath}");

        Assert.True(exitCode == 0, $"小资产（SM_Cube）在默认 watchdog 配置下应导出成功，实际 {exitCode}。stderr={stderr}");
        Assert.True(File.Exists(outputPath));
        var yaml = File.ReadAllText(outputPath);
        Assert.Contains("AssetPath", yaml, StringComparison.Ordinal);

        // 显式设置 watchdog 环境变量后仍应正常工作（默认 600s / >=4096MB 不应误伤小资产）。
        var (exitCode2, _, stderr2) = RunCli(
            new Dictionary<string, string>
            {
                ["UASSET_EXPORTER_TIMEOUT_SECONDS"] = "120",
                ["UASSET_EXPORTER_MAX_MEMORY_MB"] = "8192",
            },
            "export",
            $"--asset={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--output={Path.Combine(temp.Path, "camera.yaml")}");
        Assert.True(exitCode2 == 0, $"设置 watchdog env 后小资产仍应导出成功，实际 {exitCode2}。stderr={stderr2}");
    }

    [Fact]
    public void GuiFlag_WithFormat_ExitsCode2_WithConflictError()
    {
        // T5 Minor 回归：--gui 未接线 → diff agent 修复为“强制 GUI 模式且与报告参数互斥”。
        var (exitCode, stdout, stderr) = RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.ItemsOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.ItemsNew)}",
            "--gui",
            "--format=json");

        Assert.True(exitCode == 2, $"--gui 与 --format 同用应退出码 2，实际 {exitCode}。stderr={stderr}");
        Assert.Contains("--gui 不能与", stderr, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(stdout), $"--gui 参数冲突时不应输出报告内容，实际 stdout={stdout}");
    }

    [Fact]
    public void GuiFlag_WithGuiDisabled_ExitsZero_AndUsesGuiPath()
    {
        // --gui + UASSET_EXPORTER_DISABLE_GUI=1：走 GUI 路径（不拉起外部工具，降级文本报告），
        // legacy 兼容退出码 0；对比报告模式下同对有差异应为 1，证明走的不是报告模式。
        var (guiExitCode, guiStdout, guiStderr) = RunCli(
            new Dictionary<string, string> { ["UASSET_EXPORTER_DISABLE_GUI"] = "1" },
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.ItemsOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.ItemsNew)}",
            "--gui");

        Assert.True(guiExitCode == 0, $"--gui + 禁用外部 GUI 应退出码 0（GUI 路径），实际 {guiExitCode}。stderr={guiStderr}");
        Assert.Contains("Base YAML:", guiStdout, StringComparison.Ordinal);

        var (reportExitCode, _, reportStderr) = RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.ItemsOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.ItemsNew)}",
            "--format=json");
        Assert.True(reportExitCode == 1, $"报告模式对 DT 有差异语料应退出码 1，实际 {reportExitCode}。stderr={reportStderr}");
    }

    [Fact]
    public void GuiFlag_WithOutput_ExitsCode2_AndWritesNothing()
    {
        using var temp = TemporaryDirectory.Create("cli-gui-output-conflict");
        var outputPath = Path.Combine(temp.Path, "should-not-exist.json");

        var (exitCode, stdout, stderr) = RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.ItemsOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.ItemsNew)}",
            "--gui",
            $"--output={outputPath}");

        Assert.True(exitCode == 2, $"--gui 与 --output 同用应退出码 2，实际 {exitCode}。stderr={stderr}");
        Assert.Contains("--gui 不能与", stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(outputPath), $"--gui 参数冲突时不应写出报告文件: {outputPath}");
        Assert.True(string.IsNullOrWhiteSpace(stdout), $"--gui 参数冲突时不应输出报告内容，实际 stdout={stdout}");
    }

    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] arguments)
        => RunCli(environment: null, arguments);

    private static (int ExitCode, string StdOut, string StdErr) RunCli(
        IReadOnlyDictionary<string, string>? environment,
        params string[] arguments)
    {
        // Round-2：Debug 产物缺失/落后于源码时补建（不改变任何旧断言语义）。
        CliBuildGuard.EnsureBuilt();
        Assert.True(File.Exists(TestPaths.MainExporterDll),
            $"未找到 CLI 构建产物: {TestPaths.MainExporterDll}（应先构建主工程/测试工程）");

        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = ConsoleEncoding,
            StandardErrorEncoding = ConsoleEncoding,
        };
        startInfo.ArgumentList.Add(TestPaths.MainExporterDll);
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // 防止 legacy 行为在异常情况下拉起外部 GUI。
        startInfo.Environment["UASSET_EXPORTER_DISABLE_GUI"] = "1";
        if (environment is not null)
        {
            foreach (var pair in environment)
            {
                startInfo.Environment[pair.Key] = pair.Value;
            }
        }

        using var process = Process.Start(startInfo)
                            ?? throw new InvalidOperationException("无法启动 dotnet 进程");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit((int)CliTimeout.TotalMilliseconds))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            throw new Xunit.Sdk.XunitException(
                $"CLI 超时（{CliTimeout.TotalSeconds:0}s）: UAssetExporter.dll {string.Join(' ', arguments)}");
        }

        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();
        return (process.ExitCode, stdout, stderr);
    }
}