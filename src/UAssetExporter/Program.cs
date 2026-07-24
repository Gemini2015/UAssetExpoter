using DocoptNet;
using UAssetAPI;
using UAssetAPI.UnrealTypes;
using UAssetExporter.Exporters;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

const string usage = @"UAssetExporter - 将 UE .uasset 文件转换为可读格式

Usage:
  UAssetExporter export --asset=<path> --output=<path> [--blueprint-detail=<level>] [--engine-version=<ver>]
  UAssetExporter -h | --help

Commands:
  export    将 .uasset 文件导出为 YAML 格式

Options:
  -h --help                     显示帮助
  --asset=<path>                uasset 文件路径
  --output=<path>               输出 yaml 文件路径
  --blueprint-detail=<level>    蓝图详细程度: minimal|full [default: minimal]
  --engine-version=<ver>        UE 版本: 5.0-5.6 [default: 5.6]
";

var arguments = new Docopt().Apply(usage, args, exit: true)!;

if (arguments["export"].IsTrue)
{
    return RunExport(arguments);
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
