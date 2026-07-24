using UAssetAPI;

namespace UAssetExporter.Exporters;

public interface IAssetExporter
{
    /// <summary>
    /// 将 UAsset 导出为结构化字典，后续序列化为 YAML
    /// </summary>
    Dictionary<string, object?> Export(UAsset asset, ExportOptions options);
}

public class ExportOptions
{
    public BlueprintDetail BlueprintDetail { get; set; } = BlueprintDetail.Minimal;
}

public enum BlueprintDetail
{
    Minimal,
    Full
}
