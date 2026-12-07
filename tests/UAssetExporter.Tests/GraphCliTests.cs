using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace UAssetExporter.Tests;

/// <summary>
/// Round-2 CLI 集成测试（IMPL-CONTRACT §6.4）：直接启动 Debug 版 UAssetExporter.dll，
/// 覆盖 --format=html / 自动 html / 退出码 / 非蓝图降级 / --quiet / --gui 互斥 / 旧 json 冒烟。
/// <para>
/// 与既有 <see cref="CliTests"/> 同一约定：测试读取 <see cref="TestPaths.MainExporterDll"/>
/// （src/UAssetExporter/bin/Debug/net8.0）。<see cref="CliBuildGuard"/> 会在产物缺失或落后于
/// 主工程源码时先执行 <c>dotnet build -c Debug</c>（最多重试 5 次，间隔 3s）。
/// </para>
/// </summary>
public class GraphCliTests
{
    [Fact]
    public void HtmlFormat_PlayerPair_WritesReport_AndExitsCode1()
    {
        using var temp = TemporaryDirectory.Create("graph-cli-player-pair");
        string outputPath = temp.File("player-pair.html");

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.Player1)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.Player2)}",
            "--format=html",
            $"--output={outputPath}");

        // 真实夹具 _1 vs _2 在 YAML 语义层有 CDO 变化 → exit 1（图 diff 为 0）。
        Assert.True(exitCode == 1, $"有语义差异时应退出码 1，实际 {exitCode}。stderr={stderr}");
        Assert.True(string.IsNullOrWhiteSpace(stderr), $"Player 版本对不应有 stderr 警告，实际: {stderr}");
        Assert.Contains("报告已写入:", stdout, StringComparison.Ordinal);
        Assert.Contains("图 diff: 4 图 / 131 节点 / 0 图变化", stdout, StringComparison.Ordinal);

        Assert.True(File.Exists(outputPath), $"--format=html 未写出报告文件: {outputPath}");
        string html = File.ReadAllText(outputPath, Encoding.UTF8);
        Assert.StartsWith("<!doctype html>", html, StringComparison.OrdinalIgnoreCase);

        // v3：四个 tab（overview/semantic/level2/level3）+ 内嵌数据容器保留；零外链。
        ReportTestUtil.AssertFourTabMarkers(html);
        ReportTestUtil.AssertNoExternalReferences(html);
        Assert.True(Encoding.UTF8.GetByteCount(html) < 600 * 1024,
            $"v3 典型报告应 ≤600KB（目标 550KB），实际 {Encoding.UTF8.GetByteCount(html)}B");

        string json = CliBuildGuard.ExtractEmbeddedJson(html);
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.False(root.GetProperty("graphSummary").GetProperty("hasChanges").GetBoolean());
        Assert.Equal(0, root.GetProperty("graphSummary").GetProperty("noise").GetProperty("total").GetInt32());
        Assert.Equal(0, root.GetProperty("graphSummary").GetProperty("meaningfulTotal").GetInt32());
        Assert.Equal(4, root.GetProperty("base").GetProperty("document").GetProperty("graphs").GetArrayLength());

        // 完整语义 diff 载荷：Player 对 = 2 Changed（含 1 条二进制 RawSerialHash）+ 1 Removed。
        JsonElement semantic = root.GetProperty("semantic");
        JsonElement changes = semantic.GetProperty("changes");
        Assert.Equal(3, changes.GetArrayLength());
        ReportTestUtil.AssertSemanticPayloadConsistent(semantic);
        Assert.Equal(1, semantic.GetProperty("counts").GetProperty("binary").GetInt32());
        Assert.Equal(1, semantic.GetProperty("counts").GetProperty("removed").GetInt32());
        Assert.Contains(changes.EnumerateArray(), change =>
            change.GetProperty("binary").GetBoolean()
            && change.GetProperty("path").GetString()!.Contains("RawSerialHash", StringComparison.Ordinal));
    }

    [Fact]
    public void HtmlFormat_SameFile_ExitsCode0()
    {
        using var temp = TemporaryDirectory.Create("graph-cli-same-file");
        string outputPath = temp.File("same-file.html");
        string fixture = TestPaths.RequireFixture(FixtureCatalog.Player1);

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            "diff",
            $"--base={fixture}",
            $"--mine={fixture}",
            "--format=html",
            $"--output={outputPath}");

        Assert.True(exitCode == 0, $"同一文件应退出码 0，实际 {exitCode}。stderr={stderr}");
        Assert.Contains("报告已写入:", stdout, StringComparison.Ordinal);
        Assert.Contains("0 图变化", stdout, StringComparison.Ordinal);
        Assert.True(File.Exists(outputPath));
    }

    [Fact]
    public void HtmlFormat_CameraEmptyGraph_ExitsCode1_WithEmptyStateAndWarnings()
    {
        using var temp = TemporaryDirectory.Create("graph-cli-camera-empty");
        string outputPath = temp.File("camera-empty.html");

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--format=html",
            $"--output={outputPath}");

        // 空图资产：图 diff 0，但 CDO 语义变化 → exit 1（不是图解析失败）。
        Assert.True(exitCode == 1, $"空图资产有语义差异时应退出码 1，实际 {exitCode}。stderr={stderr}");
        Assert.Contains("图 diff: 1 图 / 0 节点 / 0 图变化", stdout, StringComparison.Ordinal);
        Assert.Contains("警告:", stderr, StringComparison.Ordinal);
        Assert.True(File.Exists(outputPath));

        string html = File.ReadAllText(outputPath, Encoding.UTF8);
        Assert.Contains("空图", html, StringComparison.Ordinal);
    }

    [Fact]
    public void HtmlFormat_NonBlueprint_DegradesWithoutCrashing()
    {
        using var temp = TemporaryDirectory.Create("graph-cli-non-blueprint");
        string outputPath = temp.File("datatable.html");

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.ItemsOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.ItemsNew)}",
            "--format=html",
            $"--output={outputPath}");

        // DataTable 非蓝图：报告正常生成、图 diff 降级；退出码只由语义 diff 决定。
        Assert.True(exitCode == 1, $"DT 有语义差异时应退出码 1，实际 {exitCode}。stderr={stderr}");
        Assert.Contains("图 diff: 不可用", stdout, StringComparison.Ordinal);
        Assert.Contains("警告:", stderr, StringComparison.Ordinal);
        Assert.True(File.Exists(outputPath), "非蓝图资产也必须生成可读的 HTML 报告");

        string html = File.ReadAllText(outputPath, Encoding.UTF8);
        Assert.Contains("图解析降级", html, StringComparison.Ordinal);
        Assert.Contains("不是蓝图", html, StringComparison.Ordinal);
        ReportTestUtil.AssertFourTabMarkers(html);

        // 非蓝图资产仍内嵌完整语义 diff（不能只有图降级提示）。
        string json = CliBuildGuard.ExtractEmbeddedJson(html);
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.Equal(JsonValueKind.Null, root.GetProperty("graphSummary").ValueKind);
        JsonElement semantic = root.GetProperty("semantic");
        Assert.True(semantic.GetProperty("changes").GetArrayLength() >= 1, "DT 非蓝图报告应包含完整语义差异");
        ReportTestUtil.AssertSemanticPayloadConsistent(semantic);
    }

    [Fact]
    public void OutputHtmlExtension_WithoutFormat_SelectsHtmlAutomatically()
    {
        using var temp = TemporaryDirectory.Create("graph-cli-auto-html");
        string lowerHtml = temp.File("auto.html");
        string upperHtml = temp.File("auto-upper.HTML");

        var lower = CliBuildGuard.RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            $"--output={lowerHtml}");
        Assert.True(lower.ExitCode == 1, $"自动 html（.html）应保留语义退出码 1，实际 {lower.ExitCode}。stderr={lower.StdErr}");
        Assert.True(File.Exists(lowerHtml));
        Assert.StartsWith("<!doctype html>", File.ReadAllText(lowerHtml, Encoding.UTF8), StringComparison.OrdinalIgnoreCase);

        // 扩展名匹配大小写不敏感（.HTML 同样自动 html）。
        var upper = CliBuildGuard.RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            $"--output={upperHtml}");
        Assert.True(upper.ExitCode == 1, $"自动 html（.HTML）应保留语义退出码 1，实际 {upper.ExitCode}。stderr={upper.StdErr}");
        Assert.True(File.Exists(upperHtml));
        Assert.StartsWith("<!doctype html>", File.ReadAllText(upperHtml, Encoding.UTF8), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HtmlFormat_Quiet_WritesFileWithoutConsoleOutput()
    {
        using var temp = TemporaryDirectory.Create("graph-cli-quiet");
        string outputPath = temp.File("quiet.html");

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--format=html",
            $"--output={outputPath}",
            "--quiet");

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, stdout.Trim());
        Assert.Equal(string.Empty, stderr.Trim());
        Assert.True(File.Exists(outputPath), "--quiet 时报告文件仍应写出");
        Assert.StartsWith("<!doctype html>", File.ReadAllText(outputPath, Encoding.UTF8), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GuiFlag_WithHtmlFormat_ExitsCode2_AndWritesNothing()
    {
        using var temp = TemporaryDirectory.Create("graph-cli-gui-conflict");
        string outputPath = temp.File("should-not-exist.html");

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.ItemsOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.ItemsNew)}",
            "--gui",
            "--format=html",
            $"--output={outputPath}");

        Assert.Equal(2, exitCode);
        Assert.Contains("--gui 不能与", stderr, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(stdout), $"--gui 参数冲突时不应输出报告内容，实际 stdout={stdout}");
        Assert.False(File.Exists(outputPath), "--gui 参数冲突时不应写出报告文件");
    }

    [Fact]
    public void InvalidFormat_ExitsCode2_AndListsHtmlSupport()
    {
        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--format=xml");

        Assert.Equal(2, exitCode);
        Assert.Contains("console|text|markdown|json|html", stderr, StringComparison.Ordinal);
        Assert.True(string.IsNullOrWhiteSpace(stdout), "非法 format 时不应输出报告内容");
    }

    [Fact]
    public void LegacyJsonFormat_SmokeUnchanged()
    {
        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            "diff",
            $"--base={TestPaths.RequireFixture(FixtureCatalog.CameraOld)}",
            $"--mine={TestPaths.RequireFixture(FixtureCatalog.CameraNew)}",
            "--format=json");

        Assert.True(exitCode == 1, $"旧 json 格式有差异时应退出码 1，实际 {exitCode}。stderr={stderr}");
        Assert.True(string.IsNullOrWhiteSpace(stderr), $"旧 json 格式不应在 stderr 输出: {stderr}");

        using var document = JsonDocument.Parse(stdout);
        JsonElement root = document.RootElement;
        Assert.True(root.GetProperty("hasChanges").GetBoolean());
        Assert.True(root.GetProperty("summary").GetProperty("changed").GetInt32() >= 1);
    }

    [Fact]
    public void GraphOnlyChange_DrivesExitCode1()
    {
        // 用临时副本上的真实 NodePosX 字节变异构造“语义 0 / 图 diff 1”的场景：
        // --ignore=** 把语义 diff 全部忽略，退出码只能由图 diff 决定（契约 §2.5）。
        using var temp = TemporaryDirectory.Create("graph-cli-graph-only");
        string sourcePath = TestPaths.RequireFixture(FixtureCatalog.Player1);
        (string mutantPath, _, _, _) = GraphByteMutator.MutateNodePosition(sourcePath, temp, delta: 200);
        string outputPath = temp.File("graph-only.html");

        var (exitCode, stdout, stderr) = CliBuildGuard.RunCli(
            "diff",
            $"--base={sourcePath}",
            $"--mine={mutantPath}",
            "--ignore=**",
            "--format=html",
            $"--output={outputPath}");

        Assert.True(exitCode == 1, $"图 diff 有变化时应退出码 1，实际 {exitCode}。stderr={stderr}");
        Assert.Contains("图 diff: 4 图 / 131 节点 / 1 图变化", stdout, StringComparison.Ordinal);
        Assert.True(File.Exists(outputPath));

        string json = CliBuildGuard.ExtractEmbeddedJson(File.ReadAllText(outputPath, Encoding.UTF8));
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        Assert.False(root.GetProperty("semantic").GetProperty("hasChanges").GetBoolean());
        Assert.True(root.GetProperty("graphSummary").GetProperty("hasChanges").GetBoolean());
        Assert.Equal(1, root.GetProperty("graphSummary").GetProperty("nodesPositionChanged").GetInt32());

        // R1 payload（端到端 CLI 报告）：位置-only 节点归入 noise.positionOnly，
        // meaningfulTotal = max(0, TotalChanges - positionOnly) = 0（该变化只由位置构成）。
        JsonElement graphSummary = root.GetProperty("graphSummary");
        JsonElement noise = graphSummary.GetProperty("noise");
        Assert.Equal(1, noise.GetProperty("positionOnly").GetInt32());
        Assert.Equal(0, noise.GetProperty("nameOnly").GetInt32());
        Assert.Equal(0, noise.GetProperty("pinMetadataOnly").GetInt32());
        Assert.Equal(1, noise.GetProperty("total").GetInt32());
        Assert.Equal(0, graphSummary.GetProperty("meaningfulTotal").GetInt32());
    }
}

/// <summary>
/// CLI 测试公共设施：定位/补齐 Debug 构建产物、启动子进程并解码控制台输出。
/// 与既有 <see cref="CliTests"/> 相同的 Debug 产物约定（契约 §6.4 / T3 报告 §7）。
/// </summary>
internal static class CliBuildGuard
{
    private const int MaxBuildAttempts = 5;

    private static readonly TimeSpan BuildRetryDelay = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan CliTimeout = TimeSpan.FromSeconds(120);

    private static readonly object BuildSync = new();

    private static bool _buildVerified;

    internal static readonly Encoding ConsoleEncoding = CreateConsoleEncoding();

    /// <summary>Debug CLI 产物缺失或落后于主工程源码时，补建一次（并发冲突最多重试 5 次）。</summary>
    internal static void EnsureBuilt()
    {
        lock (BuildSync)
        {
            if (_buildVerified)
            {
                return;
            }

            string dll = TestPaths.MainExporterDll;
            DateTime? newestSource = FindNewestMainProjectSourceUtc();
            if (File.Exists(dll) && (newestSource is null || File.GetLastWriteTimeUtc(dll) >= newestSource.Value))
            {
                _buildVerified = true;
                return;
            }

            BuildDebugProject(dll);
            _buildVerified = true;
        }
    }

    internal static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] arguments)
        => RunCli(environment: null, arguments);

    /// <summary>
    /// 启动 CLI 子进程（可附加环境变量，用于 --tortoise 重定向 %TEMP% 等）。
    /// 固定注入 <c>UASSET_EXPORTER_DISABLE_GUI=1</c>，避免任何用例拉起外部 GUI（契约 §6）。
    /// </summary>
    internal static (int ExitCode, string StdOut, string StdErr) RunCli(
        IReadOnlyDictionary<string, string>? environment,
        params string[] arguments)
    {
        EnsureBuilt();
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
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // 防止 legacy 行为在异常情况下拉起外部 GUI（与既有 CliTests 一致）。
        startInfo.Environment["UASSET_EXPORTER_DISABLE_GUI"] = "1";
        if (environment is not null)
        {
            foreach (KeyValuePair<string, string> pair in environment)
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

        return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    internal static string ExtractEmbeddedJson(string html) => ReportTestUtil.ExtractEmbeddedJson(html);

    private static void BuildDebugProject(string expectedDll)
    {
        string project = Path.Combine(TestPaths.RepoRoot, "src", "UAssetExporter", "UAssetExporter.csproj");
        Exception? lastError = null;
        for (int attempt = 1; attempt <= MaxBuildAttempts; attempt++)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                startInfo.ArgumentList.Add("build");
                startInfo.ArgumentList.Add(project);
                startInfo.ArgumentList.Add("-c");
                startInfo.ArgumentList.Add("Debug");
                startInfo.ArgumentList.Add("--nologo");
                startInfo.ArgumentList.Add("-v");
                startInfo.ArgumentList.Add("quiet");

                using var process = Process.Start(startInfo)
                                    ?? throw new InvalidOperationException("无法启动 dotnet build");
                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                var stderrTask = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(180_000))
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (InvalidOperationException)
                    {
                    }

                    throw new TimeoutException("dotnet build -c Debug 超时（180s）");
                }

                string stdout = stdoutTask.GetAwaiter().GetResult();
                string stderr = stderrTask.GetAwaiter().GetResult();
                if (process.ExitCode == 0 && File.Exists(expectedDll))
                {
                    return;
                }

                lastError = new InvalidOperationException(
                    $"dotnet build -c Debug 失败 (exit {process.ExitCode}): {stdout} {stderr}");
            }
            catch (Exception exception) when (exception is not Xunit.Sdk.XunitException)
            {
                lastError = exception;
            }

            if (attempt < MaxBuildAttempts)
            {
                Thread.Sleep(BuildRetryDelay);
            }
        }

        throw new InvalidOperationException($"无法获得可用的 Debug 版 CLI 构建产物: {expectedDll}", lastError);
    }

    private static DateTime? FindNewestMainProjectSourceUtc()
    {
        string sourceRoot = Path.Combine(TestPaths.RepoRoot, "src", "UAssetExporter");
        if (!Directory.Exists(sourceRoot))
        {
            return null;
        }

        string binSegment = Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar;
        string objSegment = Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar;
        DateTime? newest = null;
        foreach (string file in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
        {
            if (file.Contains(binSegment, StringComparison.OrdinalIgnoreCase)
                || file.Contains(objSegment, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string extension = Path.GetExtension(file);
            if (!extension.Equals(".cs", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".html", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".js", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".css", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            DateTime writeTime = File.GetLastWriteTimeUtc(file);
            if (newest is null || writeTime > newest.Value)
            {
                newest = writeTime;
            }
        }

        return newest;
    }

    private static Encoding CreateConsoleEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            // 子进程 stdout/stderr 被重定向时按系统 OEM 代码页（中文 Windows = 936）输出中文。
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch (Exception exception) when (exception is NotSupportedException or ArgumentException)
        {
            return Encoding.UTF8;
        }
    }
}