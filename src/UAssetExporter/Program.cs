using DocoptNet;
using UAssetAPI;
using UAssetAPI.UnrealTypes;
using UAssetExporter;
using UAssetExporter.Exporters;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

const string usage = @"UAssetExporter - 将 UE .uasset 文件转换为可读格式

Usage:
  UAssetExporter setup
  UAssetExporter export --asset=<path> --output=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
  UAssetExporter diff --base=<path> --mine=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
  UAssetExporter -h | --help

Commands:
  setup     注册为 TortoiseSVN/TortoiseGit 的 .uasset diff 工具
  export    将 .uasset 文件导出为 YAML 格式
  diff      比较两个 .uasset 文件的差异（转为 YAML 后调用可视化 diff 工具）

Options:
  -h --help                     显示帮助
  --asset=<path>                uasset 文件路径
  --output=<path>               输出 yaml 文件路径
  --base=<path>                 旧版本 uasset 文件路径
  --mine=<path>                 新版本 uasset 文件路径
  --blueprint-detail=<level>    蓝图详细程度: minimal|full [default: minimal]
  --engine-version=<ver>        UE 版本: 5.0-5.6 [default: 5.6]
";

var arguments = new Docopt().Apply(usage, args.Length == 0 ? new[] { "setup" } : args, exit: true)!;

if (arguments["setup"].IsTrue)
{
    return TortoiseDiffSetup.Run();
}

if (arguments["export"].IsTrue)
{
    return RunExport(arguments);
}

if (arguments["diff"].IsTrue)
{
    return RunDiff(arguments);
}

return 0;

static int RunExport(IDictionary<string, ValueObject> arguments)
{
    var assetPath = arguments["--asset"].ToString();
    var outputPath = arguments["--output"].ToString();
    var blueprintDetail = arguments["--blueprint-detail"]?.ToString() ?? "minimal";
    var engineVersion = arguments["--engine-version"]?.ToString() ?? "5.6";

    if (!File.Exists(assetPath))
    {
        Console.Error.WriteLine($"错误: 找不到文件 {assetPath}");
        return 1;
    }

    var ueVersion = ParseEngineVersion(engineVersion);
    var options = new ExportOptions
    {
        BlueprintDetail = blueprintDetail.ToLower() == "full"
            ? BlueprintDetail.Full
            : BlueprintDetail.Minimal,
    };

    try
    {
        var asset = new UAsset(assetPath, ueVersion);
        var exporter = AssetExporterFactory.Create(asset);
        var data = exporter.Export(asset, options);

        var serializer = new SerializerBuilder()
            .WithNamingConvention(PascalCaseNamingConvention.Instance)
            .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
            .Build();

        var yaml = serializer.Serialize(data);

        var outputDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outputDir) && !Directory.Exists(outputDir))
            Directory.CreateDirectory(outputDir);

        File.WriteAllText(outputPath, yaml);
        Console.WriteLine($"已导出: {outputPath}");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"错误: {ex.Message}");
        if (ex.InnerException != null)
            Console.Error.WriteLine($"  内部错误: {ex.InnerException.Message}");
        return 1;
    }
}

static int RunDiff(IDictionary<string, ValueObject> arguments)
{
    var basePath = arguments["--base"].ToString();
    var minePath = arguments["--mine"].ToString();
    var blueprintDetail = arguments["--blueprint-detail"]?.ToString() ?? "minimal";
    var engineVersion = arguments["--engine-version"]?.ToString() ?? "5.6";

    if (!File.Exists(basePath))
    {
        Console.Error.WriteLine($"错误: 找不到文件 {basePath}");
        return 1;
    }
    if (!File.Exists(minePath))
    {
        Console.Error.WriteLine($"错误: 找不到文件 {minePath}");
        return 1;
    }

    var ueVersion = ParseEngineVersion(engineVersion);
    var options = new ExportOptions
    {
        BlueprintDetail = blueprintDetail.ToLower() == "full"
            ? BlueprintDetail.Full
            : BlueprintDetail.Minimal,
    };

    try
    {
        var baseYaml = ExportToTempYaml(basePath, ueVersion, options, "base");
        var mineYaml = ExportToTempYaml(minePath, ueVersion, options, "mine");

        Console.WriteLine($"Base YAML: {baseYaml}");
        Console.WriteLine($"Mine YAML: {mineYaml}");

        if (!DiffToolFinder.LaunchDiff(baseYaml, mineYaml))
        {
            Console.Error.WriteLine("错误: 找不到可用的 diff 工具。");
            Console.Error.WriteLine("请安装以下工具之一：");
            Console.Error.WriteLine("  - TortoiseSVN (https://tortoisesvn.net/)");
            Console.Error.WriteLine("  - TortoiseGit (https://tortoisegit.org/)");
            Console.Error.WriteLine("  - VS Code (https://code.visualstudio.com/)");
            return 1;
        }

        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"错误: {ex.Message}");
        if (ex.InnerException != null)
            Console.Error.WriteLine($"  内部错误: {ex.InnerException.Message}");
        return 1;
    }
}

static string ExportToTempYaml(string assetPath, EngineVersion ueVersion, ExportOptions options, string prefix)
{
    var asset = new UAsset(assetPath, ueVersion);
    var exporter = AssetExporterFactory.Create(asset);
    var data = exporter.Export(asset, options);

    var serializer = new SerializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    var yaml = serializer.Serialize(data);

    var fileName = $"{prefix}_{Path.GetFileNameWithoutExtension(assetPath)}.yaml";
    var tempPath = Path.Combine(Path.GetTempPath(), "UAssetExporter", fileName);

    var dir = Path.GetDirectoryName(tempPath)!;
    if (!Directory.Exists(dir))
        Directory.CreateDirectory(dir);

    File.WriteAllText(tempPath, yaml);
    return tempPath;
}

static EngineVersion ParseEngineVersion(string version)
{
    return version switch
    {
        "5.0" => EngineVersion.VER_UE5_0,
        "5.1" => EngineVersion.VER_UE5_1,
        "5.2" => EngineVersion.VER_UE5_2,
        "5.3" => EngineVersion.VER_UE5_3,
        "5.4" => EngineVersion.VER_UE5_4,
        "5.5" => EngineVersion.VER_UE5_5,
        "5.6" => EngineVersion.VER_UE5_6,
        _ => EngineVersion.VER_UE5_6,
    };
}
