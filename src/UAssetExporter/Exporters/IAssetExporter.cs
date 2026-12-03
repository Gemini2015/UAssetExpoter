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

    /// <summary>
    /// 是否输出字节级兜底 hash（ExtrasHash/RawDataHash/RawSerialHash）。默认开启；
    /// Program.cs 不显式传参也必须生效（契约 A）。
    /// </summary>
    public bool IncludeRawHashes { get; set; } = true;

    /// <summary>
    /// 是否对 Imports/DataTable Rows/Map 键做稳定排序。默认开启；关闭仅用于调试旧输出。
    /// </summary>
    public bool StableOrdering { get; set; } = true;
}

public enum BlueprintDetail
{
    Minimal,
    Full
}