using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DocoptNet;
using UAssetAPI;
using UAssetAPI.UnrealTypes;
using UAssetExporter;
using UAssetExporter.BlueprintGraph;
using UAssetExporter.BlueprintGraph.Render;
using UAssetExporter.Diff;
using UAssetExporter.Exporters;
using UAssetExporter.Parsing;
using UAssetExporter.Presentation;

const string usage = @"UAssetExporter - 将 UE .uasset 文件转换为可读格式，并对两个资产做语义化 diff

Usage:
  UAssetExporter setup
  UAssetExporter export --asset=<path> --output=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
  UAssetExporter diff --base=<path> --mine=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
                      [--format=<format>] [--output=<path>] [--quiet] [--gui] [--tortoise]
                      [--diff-mode=<mode>] [--ignore=<glob>...] [--ignore-file=<path>] [--ignore-payloads]
  UAssetExporter -h | --help

Commands:
  setup     注册为 TortoiseSVN/TortoiseGit 的 .uasset / .umap diff 工具
  export    将 .uasset 文件导出为 YAML 格式
  diff      比较两个 .uasset 文件的差异（默认 GUI 模式退出码恒为 0；报告模式返回 0/1/2：1=语义 diff 或图 diff 有变化）

Options:
  -h --help                     显示帮助
  --asset=<path>                uasset 文件路径
  --output=<path>               export: 输出 YAML 路径；diff: 报告输出路径（不启动 GUI）；
                                未显式给 --format 时，以 .html/.htm 结尾自动使用 html 格式
  --base=<path>                 旧版本 uasset 文件路径
  --mine=<path>                 新版本 uasset 文件路径
  --blueprint-detail=<level>    蓝图详细程度: minimal|full [default: minimal]
  --engine-version=<ver>        UE 版本: 5.0-5.6 [default: 5.6]
  --format=<format>             diff 报告格式: console|text|markdown|json|html（不启动 GUI，退出码 0/1/2）；
                                html 为单文件自包含可视化报告（默认结构化双栏语义 diff + 图 diff；
                                「平铺两栏」保留为高级切换视图）
  --quiet                       diff 只返回退出码，不输出报告内容
  --gui                         diff 强制使用外部 GUI diff 工具（不能与 --format/--output/--quiet 同时使用；legacy GUI 退出码恒为 0）
  --tortoise                    diff 的 TortoiseSVN/TortoiseGit 集成模式：生成完整 HTML 报告并用默认浏览器打开
                                （写入 %TEMP%\UAssetExporter\tortoise\<8位路径hash>\diff.html；除参数错误 exit 2 外退出码恒为 0；
                                不能与 --format/--output/--quiet/--gui 同时使用；设置环境变量 UASSET_EXPORTER_DISABLE_GUI=1/true
                                时不打开浏览器、只生成报告）
  --ignore=<glob>               diff 忽略规则 glob（仅作用于 YAML 语义 diff、不影响图 diff；可重复，* 段内任意字符、? 段内单字符）
  --ignore-file=<path>          diff 忽略规则文件（仅作用于 YAML 语义 diff；每行一条，# 开头为注释）
  --ignore-payloads             diff 忽略所有二进制载荷兜底差异（仅作用于 YAML 语义 diff）
  --diff-mode=<mode>            diff 语义差异展示模式: concise|full [default: concise]
                                concise=隐藏 UE 序列化机制噪声（imports 索引漂移 / PathSegment 簿记 /
                                二进制兜底 hash / 存档派生元信息），只展示用户语义差异；
                                full=全量展示（历史行为）。只影响报告展示，不影响退出码：
                                两种模式下只要存在任一原始差异，退出码同为 1。

Parser watchdog（仅 export/diff 解析阶段启用；--help/setup 不启用）:
  UASSET_EXPORTER_TIMEOUT_SECONDS  解析超时秒数（默认 600；大资产可提高）
  UASSET_EXPORTER_MAX_MEMORY_MB    解析内存上限 MB（默认 max(4096, 70% 可用内存)；大资产可提高）

安全解析（Parsing/ 两阶段逐导出，ControlRig 等病态资产保护）:
  UASSET_EXPORTER_PARSE_GC_INTERVAL    每多少个导出检查一次托管堆（默认 32）
  UASSET_EXPORTER_PARSE_SOFT_LIMIT_MB  托管堆软上限 MB（默认 1536，超过先强制 GC）
  UASSET_EXPORTER_PARSE_HARD_LIMIT_MB  托管堆硬上限 MB（默认 3072，仍超过则中止剩余导出的语义解析并保留原始字节）
  UASSET_EXPORTER_RAW_ONLY_CLASSES     追加只按原始字节处理的导出类名（逗号分隔，如 RigVM 未知子类）
";

IDictionary<string, ValueObject> arguments;
try
{
    arguments = new Docopt().Apply(
        usage,
        args.Length == 0 ? new[] { "setup" } : args,
        exit: false,
        version: null,
        help: true)!;
}
catch (DocoptExitException exception)
{
    // -h/--help：docopt 以异常携带帮助文本，打印后正常退出。
    WriteLineWithTrailingNewline(exception.Message);
    return 0;
}
catch (DocoptInputErrorException exception)
{
    Console.Error.WriteLine(exception.Message);
    Console.Error.WriteLine("参数错误：请使用 --help 查看用法。");
    return 2;
}
catch (DocoptLanguageErrorException exception)
{
    Console.Error.WriteLine($"错误: 命令行参数定义无效: {exception.Message}");
    return 2;
}
catch (DocoptBaseException exception)
{
    Console.Error.WriteLine($"错误: 命令行解析失败: {exception.Message}");
    return 2;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"错误: 命令行解析失败: {DescribeException(exception)}");
    return 2;
}

if (arguments is null)
{
    Console.Error.WriteLine("错误: 命令行解析失败（无结果）。");
    return 2;
}

if (IsCommand(arguments, "setup"))
    return TortoiseDiffSetup.Run();

if (IsCommand(arguments, "export"))
    return RunExport(arguments);

if (IsCommand(arguments, "diff"))
    return RunDiff(arguments);

Console.Error.WriteLine("错误: 未指定命令。请使用 --help 查看用法。");
return 2;

static bool IsCommand(IDictionary<string, ValueObject> arguments, string command)
{
    return arguments.TryGetValue(command, out var value) && value is not null && value.IsTrue;
}

static bool GetFlag(IDictionary<string, ValueObject> arguments, string key)
{
    return arguments.TryGetValue(key, out var value) && value is not null && value.IsTrue;
}

static string? GetString(IDictionary<string, ValueObject> arguments, string key)
{
    if (!arguments.TryGetValue(key, out var value) || value is null)
        return null;

    var text = value.ToString();
    return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

static IReadOnlyList<string> GetStringList(IDictionary<string, ValueObject> arguments, string key)
{
    var result = new List<string>();
    if (!arguments.TryGetValue(key, out var value) || value is null)
        return result;

    if (!value.IsList)
    {
        var single = value.ToString();
        if (!string.IsNullOrWhiteSpace(single))
            result.Add(single.Trim());
        return result;
    }

    foreach (var item in value.AsList)
    {
        var text = item?.ToString();
        if (!string.IsNullOrWhiteSpace(text))
            result.Add(text.Trim());
    }

    return result;
}

static int RunExport(IDictionary<string, ValueObject> arguments)
{
    var assetPath = GetString(arguments, "--asset");
    var outputPath = GetString(arguments, "--output");
    if (assetPath is null || outputPath is null)
    {
        Console.Error.WriteLine("错误: export 需要 --asset=<path> 与 --output=<path>。");
        return 1;
    }

    if (!File.Exists(assetPath))
    {
        Console.Error.WriteLine($"错误: 找不到文件 {assetPath}");
        return 1;
    }

    var blueprintDetail = GetString(arguments, "--blueprint-detail") ?? "minimal";
    var engineVersion = GetString(arguments, "--engine-version") ?? "5.6";
    var exportOptions = new ExportOptions
    {
        BlueprintDetail = ParseBlueprintDetail(blueprintDetail),
    };

    Dictionary<string, object?> data;
    // 解析阶段看门狗：超时/内存超限时直接 stderr 报错并 exit 2（防止不支持的包拖爆内存）。
    try
    {
        using var watchdog = new ParseWatchdog($"解析资产 {assetPath}");
        data = ExportAsset(assetPath, ParseEngineVersionOrDefault(engineVersion), exportOptions);
    }
    catch (Exception exception)
    {
        WriteError("导出失败", exception);
        return 1;
    }

    try
    {
        var yaml = ExportSerializer.SerializeYaml(data);

        var outputDirectory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outputDirectory) && !Directory.Exists(outputDirectory))
            Directory.CreateDirectory(outputDirectory);

        File.WriteAllText(outputPath, yaml);
        Console.WriteLine($"已导出: {outputPath}");
        return 0;
    }
    catch (Exception exception)
    {
        WriteError("导出失败", exception);
        return 1;
    }
}

static int RunDiff(IDictionary<string, ValueObject> arguments)
{
    var basePath = GetString(arguments, "--base");
    var minePath = GetString(arguments, "--mine");
    if (basePath is null || minePath is null)
    {
        Console.Error.WriteLine("错误: diff 需要 --base=<path> 与 --mine=<path>。");
        return 2;
    }

    if (!File.Exists(basePath))
    {
        Console.Error.WriteLine($"错误: 找不到文件 {basePath}");
        return 2;
    }

    if (!File.Exists(minePath))
    {
        Console.Error.WriteLine($"错误: 找不到文件 {minePath}");
        return 2;
    }

    var blueprintDetail = GetString(arguments, "--blueprint-detail") ?? "minimal";
    if (!IsValidBlueprintDetail(blueprintDetail))
    {
        Console.Error.WriteLine($"错误: 不支持的 --blueprint-detail \"{blueprintDetail}\"，支持: minimal|full。");
        return 2;
    }

    var engineVersion = GetString(arguments, "--engine-version") ?? "5.6";
    if (!TryParseEngineVersion(engineVersion, out var ueVersion))
    {
        Console.Error.WriteLine($"错误: 不支持的 --engine-version \"{engineVersion}\"，支持: 5.0-5.6。");
        return 2;
    }

    var format = GetString(arguments, "--format");
    var outputPath = GetString(arguments, "--output");
    if (format is not null)
    {
        format = format.ToLowerInvariant();
        if (format is not ("console" or "text" or "markdown" or "json" or "html"))
        {
            Console.Error.WriteLine($"错误: 不支持的 --format \"{format}\"，支持: console|text|markdown|json|html。");
            return 2;
        }
    }
    else if (outputPath is not null && HasHtmlExtension(outputPath))
    {
        // 契约 §2：未显式给 --format、--output 以 .html/.htm 结尾时自动按 html 报告处理。
        format = "html";
    }

    var quiet = GetFlag(arguments, "--quiet");
    var gui = GetFlag(arguments, "--gui");
    var tortoise = GetFlag(arguments, "--tortoise");
    var ignorePayloads = GetFlag(arguments, "--ignore-payloads");

    // --tortoise 固定“生成 HTML 报告 + 默认浏览器打开”，与其它报告/GUI 参数互斥：明确报错而不是静默忽略。
    if (tortoise)
    {
        var conflictingOptions = new List<string>();
        if (format is not null)
            conflictingOptions.Add("--format");
        if (outputPath is not null)
            conflictingOptions.Add("--output");
        if (quiet)
            conflictingOptions.Add("--quiet");
        if (gui)
            conflictingOptions.Add("--gui");

        if (conflictingOptions.Count > 0)
        {
            Console.Error.WriteLine(
                $"错误: --tortoise 不能与 --format/--output/--quiet/--gui 同时使用（冲突参数：{string.Join("、", conflictingOptions)}）：" +
                "--tortoise 固定生成 HTML 报告并用默认浏览器打开。");
            return 2;
        }
    }

    // --gui 强制外部 GUI 模式，与报告模式参数互斥：明确报错而不是静默忽略（docopt 本身接受任意组合）。
    if (gui && (format is not null || outputPath is not null || quiet))
    {
        Console.Error.WriteLine(
            "错误: --gui 不能与 --format/--output/--quiet 同时使用：--gui 强制外部 GUI diff 模式，报告模式请去掉 --gui。");
        return 2;
    }

    // 报告模式：指定 --format / --output / --quiet 时绝不启动 GUI；仅 --gui 时走 GUI 模式。
    var reportMode = format is not null || outputPath is not null || quiet;

    var ignorePatterns = new List<string>(GetStringList(arguments, "--ignore"));
    var ignoreFile = GetString(arguments, "--ignore-file");
    if (ignoreFile is not null)
    {
        if (!File.Exists(ignoreFile))
        {
            Console.Error.WriteLine($"错误: 找不到忽略规则文件 {ignoreFile}");
            return 2;
        }

        try
        {
            ignorePatterns.AddRange(ReadIgnorePatterns(ignoreFile));
        }
        catch (Exception exception)
        {
            WriteError($"读取忽略规则文件失败 ({ignoreFile})", exception);
            return 2;
        }
    }

    var exportOptions = new ExportOptions
    {
        BlueprintDetail = ParseBlueprintDetail(blueprintDetail),
    };

    // --diff-mode：语义差异展示模式（默认 concise；只影响报告展示，不影响退出码/差异存在性口径）。
    var diffModeText = GetString(arguments, "--diff-mode") ?? "concise";
    if (!DiffModeNames.TryParse(diffModeText, out var diffMode))
    {
        Console.Error.WriteLine($"错误: 不支持的 --diff-mode \"{diffModeText}\"，支持: concise|full。");
        return 2;
    }

    // --tortoise：TortoiseSVN/TortoiseGit 集成入口。资产解析/报告生成级异常在此内部兜底（写 diff-error.txt 后 exit 0），
    // 参数错误（文件缺失、非法 --blueprint-detail/--engine-version、忽略规则文件缺失等）仍在上方按 exit 2 返回。
    if (tortoise)
        return RunTortoiseDiff(basePath, minePath, ueVersion, exportOptions, ignorePatterns, ignorePayloads, diffMode);

    Dictionary<string, object?> baseRoot;
    // 解析阶段看门狗：每个文件单独计时，超时/内存超限时直接 stderr 报错并 exit 2。
    try
    {
        using var watchdog = new ParseWatchdog($"解析资产 {basePath}");
        baseRoot = ExportAsset(basePath, ueVersion, exportOptions);
    }
    catch (Exception exception)
    {
        WriteError($"无法解析资产 {basePath}", exception);
        return 2;
    }

    Dictionary<string, object?> mineRoot;
    try
    {
        using var watchdog = new ParseWatchdog($"解析资产 {minePath}");
        mineRoot = ExportAsset(minePath, ueVersion, exportOptions);
    }
    catch (Exception exception)
    {
        WriteError($"无法解析资产 {minePath}", exception);
        return 2;
    }

    if (!reportMode && (ignorePatterns.Count > 0 || ignorePayloads || ignoreFile is not null))
    {
        Console.Error.WriteLine(
            "提示: --ignore/--ignore-file/--ignore-payloads 仅在报告模式（--format/--output/--quiet）下生效；GUI 模式将忽略这些规则。");
    }

    DiffReport report;
    try
    {
        // GUI 模式只写原始 YAML 交给外部工具，忽略规则不参与；此时按无忽略规则统计退出码。
        // --diff-mode 只影响报告模式与 GUI 降级文本的展示；差异存在性/退出码始终按全量口径。
        report = DiffEngine.Compare(baseRoot, mineRoot, new DiffOptions
        {
            IgnorePatterns = reportMode ? ignorePatterns : Array.Empty<string>(),
            IgnorePayloads = reportMode && ignorePayloads,
            Mode = diffMode,
        });
    }
    catch (Exception exception)
    {
        WriteError("比较导出对象失败", exception);
        return 2;
    }

    if (!reportMode)
        return RunGuiDiff(basePath, minePath, baseRoot, mineRoot, report);

    var reportFormat = format ?? (outputPath is not null ? "text" : "console");
    if (reportFormat == "html")
        return RunHtmlReportMode(report, outputPath, quiet, basePath, minePath, ueVersion, baseRoot, mineRoot);

    return RunReportMode(report, reportFormat, outputPath, quiet, basePath, minePath);
}

static int RunGuiDiff(
    string basePath,
    string minePath,
    Dictionary<string, object?> baseRoot,
    Dictionary<string, object?> mineRoot,
    DiffReport report)
{
    string baseYamlPath;
    string mineYamlPath;
    try
    {
        (baseYamlPath, mineYamlPath) = WriteTempYamlFiles(basePath, minePath, baseRoot, mineRoot);
    }
    catch (Exception exception)
    {
        WriteError("写入临时 YAML 文件失败", exception);
        return 2;
    }

    Console.WriteLine($"Base YAML: {baseYamlPath}");
    Console.WriteLine($"Mine YAML: {mineYamlPath}");

    var launched = false;
    if (!IsExternalGuiDisabled())
    {
        try
        {
            launched = DiffToolFinder.LaunchDiff(baseYamlPath, mineYamlPath);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"警告: 启动 GUI diff 工具失败: {DescribeException(exception)}");
        }
    }

    if (!launched)
    {
        Console.Error.WriteLine("提示: 未找到可用的 GUI diff 工具（TortoiseSVN/TortoiseGit/VS Code），已降级为文本报告。");
        Console.Out.Write(DiffFormatters.FormatText(report, basePath: basePath, minePath: minePath));
    }

    // legacy GUI 模式保持旧版 Tortoise 兼容：成功拉起 GUI 或已降级输出报告均返回 0。
    return 0;
}

static int RunReportMode(
    DiffReport report,
    string format,
    string? outputPath,
    bool quiet,
    string basePath,
    string minePath)
{
    string content;
    try
    {
        content = DiffFormatters.Format(null, report, format, basePath, minePath);
    }
    catch (Exception exception)
    {
        WriteError("生成 diff 报告失败", exception);
        return 2;
    }

    if (outputPath is not null)
    {
        try
        {
            var outputDirectory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDirectory) && !Directory.Exists(outputDirectory))
                Directory.CreateDirectory(outputDirectory);

            File.WriteAllText(outputPath, content);
        }
        catch (Exception exception)
        {
            WriteError($"写入报告文件失败 ({outputPath})", exception);
            return 2;
        }

        if (!quiet)
            Console.WriteLine($"报告已写入: {outputPath}");
    }
    else if (!quiet)
    {
        Console.Out.Write(content);
    }

    return report.HasChanges ? 1 : 0;
}

/// <summary>--output 是否以 .html/.htm 结尾（用于未给 --format 时自动选择 html 报告）。</summary>
static bool HasHtmlExtension(string path)
{
    return path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".htm", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// --format=html：在既有语义 diff 结果之上追加图提取 / 图 diff，并生成单文件自包含 HTML 报告。
/// 退出码：生成/写入致命错误 2；语义 diff 或图 diff 有变化 1；全部无变化 0。
/// 图提取失败按契约降级为 warning，不使命令失败。
/// </summary>
static int RunHtmlReportMode(
    DiffReport report,
    string? outputPath,
    bool quiet,
    string basePath,
    string minePath,
    EngineVersion ueVersion,
    IReadOnlyDictionary<string, object?> baseRoot,
    IReadOnlyDictionary<string, object?> mineRoot)
{
    (string Html, GraphDiffResult? GraphDiff, GraphExtractionResult BaseGraph, GraphExtractionResult MineGraph, List<string> DegradationWarnings) built;
    try
    {
        built = BuildHtmlReportContent(report, basePath, minePath, ueVersion, baseRoot, mineRoot);
    }
    catch (Exception exception)
    {
        WriteError("生成 HTML 报告失败", exception);
        return 2;
    }

    var html = built.Html;
    if (outputPath is not null)
    {
        try
        {
            var outputDirectory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDirectory) && !Directory.Exists(outputDirectory))
                Directory.CreateDirectory(outputDirectory);

            File.WriteAllText(outputPath, html, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception exception)
        {
            WriteError($"写入 HTML 报告文件失败 ({outputPath})", exception);
            return 2;
        }
    }

    if (!quiet)
    {
        var summaryLine = FormatGraphSummaryLine(built.GraphDiff, built.BaseGraph, built.MineGraph);
        if (outputPath is not null)
        {
            Console.WriteLine($"报告已写入: {outputPath}");
            Console.WriteLine(summaryLine);
        }
        else
        {
            // 无 --output 时 HTML 本体写 stdout（可重定向保存）；摘要/警告走 stderr，避免污染报告内容。
            Console.Out.Write(html);
            Console.Error.WriteLine(summaryLine);
        }

        foreach (var warning in built.DegradationWarnings)
            Console.Error.WriteLine($"警告: {warning}");

        var parseWarningCount = built.BaseGraph.Warnings.Count
            + built.MineGraph.Warnings.Count
            + (built.GraphDiff?.Warnings.Count ?? 0);
        if (parseWarningCount > 0)
            Console.Error.WriteLine($"警告: 图提取/图 diff 共 {parseWarningCount} 条解析警告（详见 HTML 报告）。");
    }

    return report.HasChanges || (built.GraphDiff?.HasChanges ?? false) ? 1 : 0;
}

/// <summary>
/// --format=html 与 --tortoise 共用的报告内容构建：图提取（失败降级 warning）→ 两侧均支持才图 diff →
/// S1 结构化快照（fail-safe，失败/无实体时省略 presentation）→ GraphHtmlReport.Render。
/// 渲染级异常向上抛，由调用方决定语义（报告模式 exit 2；--tortoise 写 diff-error.txt 后 exit 0）。
/// </summary>
static (string Html, GraphDiffResult? GraphDiff, GraphExtractionResult BaseGraph, GraphExtractionResult MineGraph, List<string> DegradationWarnings) BuildHtmlReportContent(
    DiffReport report,
    string basePath,
    string minePath,
    EngineVersion ueVersion,
    IReadOnlyDictionary<string, object?> baseRoot,
    IReadOnlyDictionary<string, object?> mineRoot)
{
    var extraWarnings = new List<GraphWarning>();
    var degradationWarnings = new List<string>();

    var baseGraph = ExtractGraphForReport("基准侧", basePath, ueVersion, extraWarnings, degradationWarnings);
    var mineGraph = ExtractGraphForReport("对比侧", minePath, ueVersion, extraWarnings, degradationWarnings);

    GraphDiffResult? graphDiff = null;
    if (baseGraph.IsSupported && mineGraph.IsSupported)
    {
        try
        {
            graphDiff = GraphDiffEngine.Compare(baseGraph.Document, mineGraph.Document);
        }
        catch (Exception exception)
        {
            var message = "图 diff 计算失败（已降级为无图 diff）: " + DescribeException(exception);
            extraWarnings.Add(new GraphWarning("graph-diff", message));
            degradationWarnings.Add(message);
        }
    }

    var html = GraphHtmlReport.Render(new GraphHtmlReportInput
    {
        BaseAssetPath = basePath,
        MineAssetPath = minePath,
        BaseGraph = baseGraph,
        MineGraph = mineGraph,
        GraphDiff = graphDiff,
        SemanticDiff = report,
        Presentation = BuildPresentationPayload(report, baseRoot, mineRoot),
        ExtraWarnings = extraWarnings,
    });

    return (html, graphDiff, baseGraph, mineGraph, degradationWarnings);
}

/// <summary>
/// S1 结构化快照 payload 构建（fail-safe）：任何异常/无可嵌入实体时返回 null → 报告不出现 presentation，
/// 退出码与差分结果不受影响。性能目标 &lt;20ms/对（纯内存树，不重新解析资产）。
/// </summary>
static IReadOnlyDictionary<string, object?>? BuildPresentationPayload(
    DiffReport report,
    IReadOnlyDictionary<string, object?> baseRoot,
    IReadOnlyDictionary<string, object?> mineRoot)
{
    try
    {
        return SnapshotBundleBuilder.TryBuild(baseRoot, mineRoot, report)?.Payload;
    }
    catch (Exception exception)
    {
        // S1 是纯展示增强：构建失败按缺省处理（与上一轮 presentation fail-safe 契约一致）。
        // 输出一条可诊断警告（不影响 exit code/差分结果），避免"展开完整对象为什么没有"无法排查。
        Console.Error.WriteLine(
            "警告: 结构化快照(presentation)构建失败，已降级为仅结构化变更树：" + DescribeException(exception));
        return null;
    }
}

/// <summary>提取单侧图文档：独立 ParseWatchdog + 独立 try/catch，失败降级为 warning（不使命令失败）。</summary>
static GraphExtractionResult ExtractGraphForReport(
    string sideLabel,
    string assetPath,
    EngineVersion ueVersion,
    List<GraphWarning> extraWarnings,
    List<string> degradationWarnings)
{
    try
    {
        using var watchdog = new ParseWatchdog($"解析资产 {assetPath}");
        var result = BlueprintGraphExtractor.Extract(assetPath, ueVersion);
        if (!result.IsSupported)
        {
            var reason = string.IsNullOrWhiteSpace(result.UnsupportedReason)
                ? "不是蓝图或图解析不受支持"
                : result.UnsupportedReason!;
            degradationWarnings.Add($"{sideLabel}图解析不可用（图 diff 已降级）：{reason}");
        }

        return result;
    }
    catch (Exception exception)
    {
        var message = DescribeException(exception);
        extraWarnings.Add(new GraphWarning("extract", $"{sideLabel}图提取失败（已降级为无图数据）：{message}"));
        degradationWarnings.Add($"{sideLabel}图提取失败（已降级为无图数据）：{message}");
        return new GraphExtractionResult
        {
            IsSupported = false,
            UnsupportedReason = "图提取失败：" + message,
        };
    }
}

/// <summary>非 quiet 时控制台输出的一行图摘要（契约 §2.7 示例格式）。</summary>
static string FormatGraphSummaryLine(
    GraphDiffResult? graphDiff,
    GraphExtractionResult baseGraph,
    GraphExtractionResult mineGraph)
{
    if (graphDiff is null)
    {
        if (baseGraph.IsSupported && mineGraph.IsSupported)
            return "图 diff: 不可用（图 diff 计算失败，已降级为无图差异）";

        var reason = !baseGraph.IsSupported ? baseGraph.UnsupportedReason : mineGraph.UnsupportedReason;
        return "图 diff: 不可用（非蓝图或图解析不受支持）"
            + (string.IsNullOrWhiteSpace(reason) ? "" : $"：{reason}");
    }

    // 两侧都支持时以对比侧（mine）统计为主；退化时用可用的一侧。
    var stats = mineGraph.IsSupported ? mineGraph.Stats : baseGraph.Stats;
    return $"图 diff: {stats.Graphs} 图 / {stats.Nodes} 节点 / {graphDiff.Summary.TotalChanges} 图变化";
}

/// <summary>
/// --tortoise：TortoiseSVN/TortoiseGit 的 diff viewer 入口（生成完整 HTML 报告并用默认浏览器打开）。
/// 报告固定写入 <c>%TEMP%\UAssetExporter\tortoise\&lt;base+mine 绝对路径 SHA256 前 8 位小写&gt;\diff.html</c>，
/// 同一资产对重复运行覆盖同一路径；<c>UASSET_EXPORTER_DISABLE_GUI=1/true</c> 时只写文件不打开浏览器。
/// 退出码：参数错误已由外层 RunDiff 按 2 返回；进入本函数后恒为 0（含无差异、图降级、打开失败、资产解析/报告生成失败）。
/// </summary>
static int RunTortoiseDiff(
    string basePath,
    string minePath,
    EngineVersion ueVersion,
    ExportOptions exportOptions,
    IReadOnlyList<string> ignorePatterns,
    bool ignorePayloads,
    DiffMode diffMode)
{
    var reportDirectory = GetTortoiseReportDirectory(basePath, minePath);
    var reportPath = Path.Combine(reportDirectory, "diff.html");

    string html;
    try
    {
        Dictionary<string, object?> baseRoot;
        using (var watchdog = new ParseWatchdog($"解析资产 {basePath}"))
            baseRoot = ExportAsset(basePath, ueVersion, exportOptions);

        Dictionary<string, object?> mineRoot;
        using (var watchdog = new ParseWatchdog($"解析资产 {minePath}"))
            mineRoot = ExportAsset(minePath, ueVersion, exportOptions);

        // --tortoise 属报告模式：与 --format=html 一致地应用 --ignore 规则（Tortoise 不会传这些参数，手工场景可选）。
        // --diff-mode 决定 HTML 报告的默认展示模式（报告内仍内嵌全量数据，前端可一键切换）。
        var report = DiffEngine.Compare(baseRoot, mineRoot, new DiffOptions
        {
            IgnorePatterns = ignorePatterns,
            IgnorePayloads = ignorePayloads,
            Mode = diffMode,
        });

        html = BuildHtmlReportContent(report, basePath, minePath, ueVersion, baseRoot, mineRoot).Html;
    }
    catch (Exception exception)
    {
        // 契约 §1：资产解析/报告生成级错误也按 0 处理——写 diff-error.txt 并尝试打开，不抛未捕获异常。
        WriteTortoiseError(reportDirectory, reportPath, basePath, minePath, "生成 HTML 报告失败", exception);
        return 0;
    }

    try
    {
        Directory.CreateDirectory(reportDirectory);
        // UTF-8 无 BOM（与 --format=html 文件输出一致），file:// 直接打开。
        File.WriteAllText(reportPath, html, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
    catch (Exception exception)
    {
        WriteTortoiseError(reportDirectory, reportPath, basePath, minePath, "写入 HTML 报告文件失败", exception);
        return 0;
    }

    Console.WriteLine($"报告: {reportPath}");
    OpenWithDefaultBrowser(reportPath);
    return 0;
}

/// <summary>
/// Tortoise 报告目录：<c>%TEMP%\UAssetExporter\tortoise\&lt;sha256(baseAbs+"\n"+mineAbs) 前 8 位小写&gt;</c>。
/// 不含进程号等易变因素，保证同一资产对重复 diff 命中同一路径（覆盖旧报告，避免临时目录膨胀）。
/// </summary>
static string GetTortoiseReportDirectory(string basePath, string minePath)
{
    var seed = Path.GetFullPath(basePath) + "\n" + Path.GetFullPath(minePath);
    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..8].ToLowerInvariant();
    return Path.Combine(Path.GetTempPath(), "UAssetExporter", "tortoise", hash);
}

/// <summary>
/// --tortoise 失败兜底：错误摘要写入报告同目录 diff-error.txt 并尝试打开；本方法自身绝不抛异常。
/// 写文件失败仅 stderr；打开失败仅 stderr（契约 §1）。
/// </summary>
static void WriteTortoiseError(
    string reportDirectory,
    string reportPath,
    string basePath,
    string minePath,
    string stage,
    Exception exception)
{
    var summary = stage + ": " + DescribeException(exception);
    Console.Error.WriteLine($"错误: {summary}");
    var errorPath = Path.Combine(reportDirectory, "diff-error.txt");

    try
    {
        var content = new StringBuilder()
            .AppendLine("UAssetExporter --tortoise 报告生成失败")
            .AppendLine()
            .AppendLine($"时间: {DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}")
            .AppendLine($"Base: {basePath}")
            .AppendLine($"Mine: {minePath}")
            .AppendLine($"预期报告路径: {reportPath}")
            .AppendLine()
            .AppendLine("错误摘要:")
            .AppendLine(summary)
            .AppendLine()
            .AppendLine("异常详情:")
            .AppendLine(exception.ToString())
            .ToString();

        Directory.CreateDirectory(reportDirectory);
        File.WriteAllText(errorPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
    catch (Exception writeException)
    {
        Console.Error.WriteLine($"警告: 写入错误详情失败 ({errorPath}): {DescribeException(writeException)}");
        return;
    }

    Console.Error.WriteLine($"错误详情已写入: {errorPath}");
    OpenWithDefaultBrowser(errorPath);
}

/// <summary>
/// 用系统默认程序（浏览器）打开文件（契约 §1：ProcessStartInfo + UseShellExecute）。
/// UASSET_EXPORTER_DISABLE_GUI=1/true 时不打开；打开失败只写 stderr 警告，不影响退出码。
/// </summary>
static void OpenWithDefaultBrowser(string filePath)
{
    if (IsExternalGuiDisabled())
        return;

    try
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = filePath,
            UseShellExecute = true,
        };
        using var process = Process.Start(startInfo);
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine($"警告: 打开默认浏览器失败: {DescribeException(exception)}");
    }
}

static Dictionary<string, object?> ExportAsset(string assetPath, EngineVersion ueVersion, ExportOptions options)
{
    // 统一加载入口：解析隔离/容错策略集中在 Parsing/AssetLoader（ControlRig 等病态资产）。
    var asset = AssetLoader.Load(assetPath, ueVersion);
    var exporter = AssetExporterFactory.Create(asset);
    return exporter.Export(asset, options);
}

static (string BaseYaml, string MineYaml) WriteTempYamlFiles(
    string basePath,
    string minePath,
    Dictionary<string, object?> baseRoot,
    Dictionary<string, object?> mineRoot)
{
    // 并发安全：目录名 = 路径哈希(8位) + 进程号，避免不同进程互相覆盖临时 YAML。
    var seed = basePath + "\n" + minePath;
    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed)))[..8].ToLowerInvariant();
    var directoryName = hash + "-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
    var directory = Path.Combine(Path.GetTempPath(), "UAssetExporter", directoryName);
    Directory.CreateDirectory(directory);

    var baseYamlPath = Path.Combine(directory, "base_" + MakeSafeFileName(Path.GetFileNameWithoutExtension(basePath)) + ".yaml");
    var mineYamlPath = Path.Combine(directory, "mine_" + MakeSafeFileName(Path.GetFileNameWithoutExtension(minePath)) + ".yaml");

    File.WriteAllText(baseYamlPath, ExportSerializer.SerializeYaml(baseRoot));
    File.WriteAllText(mineYamlPath, ExportSerializer.SerializeYaml(mineRoot));
    return (baseYamlPath, mineYamlPath);
}

static string MakeSafeFileName(string name)
{
    var invalidCharacters = Path.GetInvalidFileNameChars();
    var builder = new StringBuilder(name.Length);
    foreach (var character in name)
        builder.Append(Array.IndexOf(invalidCharacters, character) >= 0 ? '_' : character);

    var result = builder.ToString();
    return result.Length == 0 ? "asset" : result;
}

static bool IsExternalGuiDisabled()
{
    var value = Environment.GetEnvironmentVariable("UASSET_EXPORTER_DISABLE_GUI");
    return value is not null
        && (value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase));
}

static IReadOnlyList<string> ReadIgnorePatterns(string path)
{
    var patterns = new List<string>();
    foreach (var rawLine in File.ReadLines(path))
    {
        var line = rawLine.Trim();
        if (line.Length == 0 || line.StartsWith('#'))
            continue;

        patterns.Add(line);
    }

    return patterns;
}

static bool IsValidBlueprintDetail(string blueprintDetail)
{
    return string.Equals(blueprintDetail, "minimal", StringComparison.OrdinalIgnoreCase)
        || string.Equals(blueprintDetail, "full", StringComparison.OrdinalIgnoreCase);
}

static BlueprintDetail ParseBlueprintDetail(string blueprintDetail)
{
    return string.Equals(blueprintDetail, "full", StringComparison.OrdinalIgnoreCase)
        ? BlueprintDetail.Full
        : BlueprintDetail.Minimal;
}

static bool TryParseEngineVersion(string version, out EngineVersion engineVersion)
{
    switch (version.Trim())
    {
        case "5.0": engineVersion = EngineVersion.VER_UE5_0; return true;
        case "5.1": engineVersion = EngineVersion.VER_UE5_1; return true;
        case "5.2": engineVersion = EngineVersion.VER_UE5_2; return true;
        case "5.3": engineVersion = EngineVersion.VER_UE5_3; return true;
        case "5.4": engineVersion = EngineVersion.VER_UE5_4; return true;
        case "5.5": engineVersion = EngineVersion.VER_UE5_5; return true;
        case "5.6": engineVersion = EngineVersion.VER_UE5_6; return true;
        default:
            engineVersion = EngineVersion.VER_UE5_6;
            return false;
    }
}

static EngineVersion ParseEngineVersionOrDefault(string version)
{
    return TryParseEngineVersion(version, out var engineVersion) ? engineVersion : EngineVersion.VER_UE5_6;
}

static string DescribeException(Exception exception)
{
    var builder = new StringBuilder(exception.Message);
    var inner = exception.InnerException;
    while (inner is not null)
    {
        builder.Append(" -> ").Append(inner.Message);
        inner = inner.InnerException;
    }

    return builder.ToString();
}

static void WriteError(string prefix, Exception exception)
{
    Console.Error.WriteLine($"错误: {prefix}: {DescribeException(exception)}");
}

static void WriteLineWithTrailingNewline(string? text)
{
    if (string.IsNullOrEmpty(text))
        return;

    Console.Out.Write(text);
    if (!text.EndsWith('\n'))
        Console.Out.Write('\n');
}