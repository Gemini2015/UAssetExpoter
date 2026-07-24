using UAssetAPI;
using UAssetAPI.UnrealTypes;
using UAssetExporter.Exporters;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

// 手动解析命令行参数
string? assetPath = null;
string? outputPath = null;
string blueprintDetail = "minimal";
string engineVersion = "5.6";

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--asset" when i + 1 < args.Length:
            assetPath = args[++i];
            break;
        case "--output" when i + 1 < args.Length:
            outputPath = args[++i];
            break;
        case "--blueprint-detail" when i + 1 < args.Length:
            blueprintDetail = args[++i];
            break;
        case "--engine-version" when i + 1 < args.Length:
            engineVersion = args[++i];
            break;
        case "--help" or "-h":
            PrintHelp();
            return 0;
    }
}

if (string.IsNullOrEmpty(assetPath) || string.IsNullOrEmpty(outputPath))
{
    Console.Error.WriteLine("错误: 必须指定 --asset 和 --output 参数");
    Console.Error.WriteLine("使用 --help 查看帮助");
    return 1;
}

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

static void PrintHelp()
{
    Console.WriteLine("UAssetExporter - 将 UE .uasset 文件转换为 YAML 格式");
    Console.WriteLine();
    Console.WriteLine("用法:");
    Console.WriteLine("  UAssetExporter --asset <path> --output <path> [options]");
    Console.WriteLine();
    Console.WriteLine("参数:");
    Console.WriteLine("  --asset <path>              uasset 文件路径 (必须)");
    Console.WriteLine("  --output <path>             输出 yaml 文件路径 (必须)");
    Console.WriteLine("  --blueprint-detail <level>  蓝图详细程度: minimal|full (默认: minimal)");
    Console.WriteLine("  --engine-version <ver>      UE 版本: 5.0-5.6 (默认: 5.6)");
    Console.WriteLine("  --help, -h                  显示帮助");
}
