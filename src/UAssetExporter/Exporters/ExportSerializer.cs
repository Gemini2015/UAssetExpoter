using UAssetAPI;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace UAssetExporter.Exporters;

/// <summary>
/// 统一的导出对象 YAML 序列化入口。export 命令、GUI diff 临时文件、测试都使用它，
/// 避免多处 YamlDotNet 配置漂移导致输出差异。
/// </summary>
public static class ExportSerializer
{
    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(PascalCaseNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    public static string SerializeYaml(Dictionary<string, object?> data)
    {
        return Serializer.Serialize(data);
    }
}