using UAssetAPI;
using UAssetExporter.AnimGraph;

namespace UAssetExporter.Exporters;

/// <summary>
/// 动画蓝图（AnimBlueprint）专用导出器：在 <see cref="BlueprintExporter"/> 既有导出树上追加
/// <c>StateMachines</c> 语义节（机器名 / 初始状态 / states / from→to transitions / 过渡规则节点摘要 /
/// 状态绑定的动画节点 / 位置 / ErrorMsg），使通用 DiffEngine 在默认精简模式下即可看到
/// 动画状态机与过渡连线的真实变化，而不是只剩 ExtrasHash 噪声。
/// </summary>
public class AnimBlueprintExporter : BlueprintExporter
{
    public override Dictionary<string, object?> Export(UAsset asset, ExportOptions options)
    {
        Dictionary<string, object?> result = base.Export(asset, options);

        // 状态机语义是增量信息：失败只降级为错误字段，不影响既有蓝图导出结果。
        try
        {
            AnimStateMachineExtractionResult extraction = AnimStateMachineExtractor.Extract(asset);
            if (extraction.StateMachines.Count > 0)
            {
                result["StateMachines"] = extraction.StateMachines;
            }

            if (extraction.Warnings.Count > 0)
            {
                result["StateMachineWarnings"] = new List<string>(extraction.Warnings);
            }
        }
        catch (Exception exception)
        {
            // 语义节是增量信息：失败不改变既有蓝图导出，但保留可定位的失败原因（类型 + 消息）。
            result["StateMachineError"] = "convert-failed: " + exception.GetType().Name + ": " + exception.Message;
        }

        return result;
    }
}