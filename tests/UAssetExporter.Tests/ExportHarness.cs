using System.Collections.Concurrent;
using UAssetAPI;
using UAssetAPI.UnrealTypes;
using UAssetExporter.Exporters;

namespace UAssetExporter.Tests;

/// <summary>
/// 导出测试公共入口：统一 UAsset 加载、导出器选择、YAML 序列化。
/// 约定与 docs/iteration-1.md §3/§4 一致。
/// </summary>
internal static class ExportHarness
{
    public const EngineVersion DefaultEngineVersion = EngineVersion.VER_UE5_6;

    private static readonly ConcurrentDictionary<string, Lazy<Dictionary<string, object?>>> ExportCache =
        new(StringComparer.OrdinalIgnoreCase);

    public static UAsset Load(string assetPath) => new(assetPath, DefaultEngineVersion);

    /// <summary>每次调用都重新加载文件并导出（确定性/自反性测试必须用这个）。</summary>
    public static Dictionary<string, object?> ExportAsset(string assetPath)
    {
        var asset = Load(assetPath);
        var exporter = AssetExporterFactory.Create(asset);
        return exporter.Export(asset, new ExportOptions());
    }

    /// <summary>
    /// 缓存导出的只读结果，供多个测试复用（只读，禁止修改返回的字典）。
    /// 需要“独立两次导出”的测试请用 <see cref="ExportAsset"/>。
    /// </summary>
    public static Dictionary<string, object?> ExportAssetCached(string assetPath)
    {
        var key = Path.GetFullPath(assetPath);
        return ExportCache.GetOrAdd(
            key,
            static p => new Lazy<Dictionary<string, object?>>(
                () => ExportAsset(p), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    /// <summary>导出为 YAML（导出命令/GUI diff 的同一序列化入口）。</summary>
    public static string ExportYaml(string assetPath) => ExportSerializer.SerializeYaml(ExportAsset(assetPath));
}