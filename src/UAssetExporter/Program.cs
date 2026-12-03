using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DocoptNet;
using UAssetAPI;
using UAssetAPI.UnrealTypes;
using UAssetExporter;
using UAssetExporter.Diff;
using UAssetExporter.Exporters;

const string usage = @"UAssetExporter - 将 UE .uasset 文件转换为可读格式，并对两个资产做语义化 diff

Usage:
  UAssetExporter setup
  UAssetExporter export --asset=<path> --output=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
  UAssetExporter diff --base=<path> --mine=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
                      [--format=<format>] [--output=<path>] [--quiet] [--gui]
                      [--ignore=<glob>...] [--ignore-file=<path>] [--ignore-payloads]
  UAssetExporter -h | --help

Commands:
  setup     注册为 TortoiseSVN/TortoiseGit 的 .uasset / .umap diff 工具
  export    将 .uasset 文件导出为 YAML 格式
  diff      比较两个 .uasset 文件的差异（默认 GUI 模式退出码恒为 0；报告模式返回 0/1/2）

Options:
  -h --help                     显示帮助
  --asset=<path>                uasset 文件路径
  --output=<path>               export: 输出 YAML 路径；diff: 报告输出路径（不启动 GUI）
  --base=<path>                 旧版本 uasset 文件路径
  --mine=<path>                 新版本 uasset 文件路径
  --blueprint-detail=<level>    蓝图详细程度: minimal|full [default: minimal]
  --engine-version=<ver>        UE 版本: 5.0-5.6 [default: 5.6]
  --format=<format>             diff 报告格式: console|text|markdown|json（不启动 GUI，退出码 0/1/2）
  --quiet                       diff 只返回退出码，不输出报告内容
  --gui                         diff 强制使用外部 GUI diff 工具（不能与 --format/--output/--quiet 同时使用；legacy GUI 退出码恒为 0）
  --ignore=<glob>               diff 忽略规则 glob（可重复，* 段内任意字符、? 段内单字符）
  --ignore-file=<path>          diff 忽略规则文件（每行一条，# 开头为注释）
  --ignore-payloads             diff 忽略所有二进制载荷兜底差异（Payloads.* / *Hash / *Size）

Parser watchdog（仅 export/diff 解析阶段启用；--help/setup 不启用）:
  UASSET_EXPORTER_TIMEOUT_SECONDS  解析超时秒数（默认 600；大资产可提高）
  UASSET_EXPORTER_MAX_MEMORY_MB    解析内存上限 MB（默认 max(4096, 70% 可用内存)；大资产可提高）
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
    if (format is not null)
    {
        format = format.ToLowerInvariant();
        if (format is not ("console" or "text" or "markdown" or "json"))
        {
            Console.Error.WriteLine($"错误: 不支持的 --format \"{format}\"，支持: console|text|markdown|json。");
            return 2;
        }
    }

    var outputPath = GetString(arguments, "--output");
    var quiet = GetFlag(arguments, "--quiet");
    var gui = GetFlag(arguments, "--gui");
    var ignorePayloads = GetFlag(arguments, "--ignore-payloads");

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
        report = reportMode
            ? DiffEngine.Compare(baseRoot, mineRoot, new DiffOptions
            {
                IgnorePatterns = ignorePatterns,
                IgnorePayloads = ignorePayloads,
            })
            : DiffEngine.Compare(baseRoot, mineRoot);
    }
    catch (Exception exception)
    {
        WriteError("比较导出对象失败", exception);
        return 2;
    }

    if (!reportMode)
        return RunGuiDiff(basePath, minePath, baseRoot, mineRoot, report);

    var reportFormat = format ?? (outputPath is not null ? "text" : "console");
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

static Dictionary<string, object?> ExportAsset(string assetPath, EngineVersion ueVersion, ExportOptions options)
{
    var asset = new UAsset(assetPath, ueVersion);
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