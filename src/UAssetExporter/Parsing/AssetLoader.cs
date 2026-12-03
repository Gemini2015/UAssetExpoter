using UAssetAPI;
using UAssetAPI.UnrealTypes;

namespace UAssetExporter.Parsing;

/// <summary>
/// 统一的 uasset 加载入口。
/// <para>
/// 所有资产解析（export / diff / graph 提取）都必须经过这里，便于集中实现解析隔离与降级策略：
/// UAssetAPI 对部分 ControlRig（RigVM 自定义序列化）类资产存在内存放大缺陷（瞬时 WorkingSet 失控），
/// 直接 <c>new UAsset(path, version)</c> 会把进程拖爆。安全解析策略（两阶段解析 / 逐导出容错 /
/// 内存预算保护）集中在 <see cref="SafeAssetParser"/> 实现，调用方只依赖 <see cref="Load"/> 返回的 UAsset。
/// </para>
/// <para>
/// 契约：
/// <list type="bullet">
/// <item>文件不存在抛 <see cref="FileNotFoundException"/>；包级 header 损坏/版本不支持抛解析异常（与旧行为一致）。</item>
/// <item>单个导出解析失败不使加载失败：该导出以 <c>RawExport</c> 保留原始字节（导出器仍输出 RawData/RawSerial hash），
///       警告输出到 stderr；包级解析失败才向上抛。</item>
/// <item>内存有界：逐导出解析期间按托管堆检查触发 GC，超过硬上限时中止剩余导出的语义解析（加载仍成功）。</item>
/// </list>
/// </para>
/// </summary>
public static class AssetLoader
{
    /// <summary>
    /// 加载一个 loose .uasset / .umap。
    /// 契约：文件不存在时抛 <see cref="FileNotFoundException"/>；包损坏/版本不支持时抛解析异常。
    /// </summary>
    public static UAsset Load(string assetPath, EngineVersion engineVersion)
    {
        var result = LoadWithDiagnostics(assetPath, engineVersion);
        EmitWarnings(result);
        return result.Asset;
    }

    /// <summary>
    /// 加载资产并返回完整诊断（warning + 内存/耗时统计）。供测试与需要感知降级的调用方使用。
    /// </summary>
    public static AssetLoadResult LoadWithDiagnostics(string assetPath, EngineVersion engineVersion)
    {
        return LoadWithDiagnostics(assetPath, engineVersion, options: null);
    }

    /// <summary>
    /// 加载资产并返回完整诊断；<paramref name="options"/> 为 null 时使用 <see cref="AssetLoadOptions.CreateDefault"/>。
    /// </summary>
    public static AssetLoadResult LoadWithDiagnostics(
        string assetPath,
        EngineVersion engineVersion,
        AssetLoadOptions? options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetPath);

        if (!File.Exists(assetPath))
            throw new FileNotFoundException("资产文件不存在: " + assetPath, assetPath);

        return SafeAssetParser.Load(assetPath, engineVersion, options ?? AssetLoadOptions.CreateDefault());
    }

    /// <summary>
    /// 把加载警告汇总输出到 stderr（按类别聚合，避免 100+ 条刷屏）。库调用方若不想要输出请用
    /// <see cref="LoadWithDiagnostics"/>。
    /// </summary>
    private static void EmitWarnings(AssetLoadResult result)
    {
        if (result.Warnings.Count == 0)
            return;

        string assetName = SafeFileName(result.Asset.FilePath);
        var knownWarnings = result.Warnings
            .Where(static warning => warning.Kind == AssetLoadWarningKind.KnownUnparseableClass)
            .ToList();
        if (knownWarnings.Count > 0)
        {
            var knownGroups = knownWarnings
                .GroupBy(static warning => warning.ClassName, StringComparer.Ordinal)
                .OrderByDescending(static group => group.Count())
                .ThenBy(static group => group.Key, StringComparer.Ordinal)
                .Select(static group => group.Key + "×" + group.Count().ToString(System.Globalization.CultureInfo.InvariantCulture))
                .ToList();

            Console.Error.WriteLine(
                $"警告: 资产 {assetName}: {knownWarnings.Count} 个导出为 UAssetAPI 无法语义解析的类"
                + $"（{string.Join("、", knownGroups)}），已回退原始字节（保留 RawData/RawSerial hash）；这些导出的差异只能到字节级。");
        }

        int parseExceptions = result.Warnings.Count(static warning => warning.Kind == AssetLoadWarningKind.ParseException);
        if (parseExceptions > 0)
        {
            Console.Error.WriteLine(
                $"警告: 资产 {assetName}: {parseExceptions} 个导出解析异常，已回退原始字节处理（整包加载未失败）。");
        }

        foreach (var warning in result.Warnings)
        {
            if (warning.Kind is AssetLoadWarningKind.MemoryBudgetExceeded
                or AssetLoadWarningKind.DependencyOrderFallback
                or AssetLoadWarningKind.PathologicalAllocation)
            {
                Console.Error.WriteLine($"警告: 资产 {assetName}: {warning.Message}");
            }
        }
    }

    private static string SafeFileName(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath))
            return "?";
        try
        {
            return Path.GetFileName(filePath) is { Length: > 0 } name ? name : filePath;
        }
        catch
        {
            return "?";
        }
    }
}