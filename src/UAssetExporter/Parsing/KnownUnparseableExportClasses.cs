namespace UAssetExporter.Parsing;

/// <summary>
/// UAssetAPI 1.1.0 无法语义解析的导出类白名单：这些类在 UE 侧有自定义 <c>Serialize</c>
/// （序列化体不是标准 tagged properties），UAssetAPI 按通用属性解析会失败。
/// <para>
/// 行为数据（parser 实测，详见 artifacts/tmp/parser/REPORT.md）：
/// <list type="bullet">
/// <item>失败解析在抛异常前会分配 ~1.1–1.9 GB 托管垃圾/次。CR_10001（旧版本）1078 个导出中
///       124 个属于这些类，累计分配 ~141 GB：这是 ControlRig 资产 WorkingSet 冲到 9 GB 的直接根因。</item>
/// <item>UAssetAPI 的 <c>ConvertExportToChildExportAndRead</c> 捕获异常后会把导出降级为
///       <c>RawExport</c>（读取原始 SerialSize 字节）。因此全量解析对这些导出的最终结果同样是 RawExport。</item>
/// <item>跳过解析 = 直接保留阶段 1 读到的 RawExport 字节，导出树与全量解析逐字节一致
///       （已用 tests/fixtures 全部夹具 + ABP/CR 真实语料对比验证）。</item>
/// </list>
/// </para>
/// 已知类之外的病态类可临时通过环境变量 <c>UASSET_EXPORTER_RAW_ONLY_CLASSES</c> 追加，无需改代码。
/// </summary>
internal static class KnownUnparseableExportClasses
{
    private static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        // RigVM 自定义序列化的对象（ControlRig 资产内的连线/层级/VM 本体）。
        "RigVMLink",
        "RigHierarchy",
        "RigVM",
    };

    /// <summary>已知不可语义解析的导出类名集合（只读）。</summary>
    public static IReadOnlyCollection<string> All => Names;

    public static bool Contains(string? className)
    {
        return !string.IsNullOrEmpty(className) && Names.Contains(className);
    }
}