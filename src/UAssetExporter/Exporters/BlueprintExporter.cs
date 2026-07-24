using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetExporter.Converters;

namespace UAssetExporter.Exporters;

/// <summary>
/// 蓝图资产专用导出器，提取更结构化的信息
/// </summary>
public class BlueprintExporter : GenericExporter
{
    public override Dictionary<string, object?> Export(UAsset asset, ExportOptions options)
    {
        var resolver = new ReferenceResolver(asset);
        var converter = new PropertyConverter(asset, resolver);

        var result = new Dictionary<string, object?>
        {
            ["AssetPath"] = GetBlueprintPath(asset),
            ["AssetClass"] = "Blueprint",
            ["EngineVersion"] = asset.GetEngineVersion().ToString(),
        };

        // 提取蓝图基本信息
        var blueprintInfo = ExtractBlueprintInfo(asset, resolver);
        foreach (var kv in blueprintInfo)
            result[kv.Key] = kv.Value;

        // 提取 CDO (Class Default Object) 属性
        var cdoProperties = ExtractCDOProperties(asset, converter);
        if (cdoProperties != null && cdoProperties.Count > 0)
            result["DefaultProperties"] = cdoProperties;

        // 提取组件信息
        var components = ExtractComponents(asset, resolver, converter);
        if (components.Count > 0)
            result["Components"] = components;

        // 提取图信息
        var graphs = ExtractGraphs(asset, options);
        if (graphs.Count > 0)
            result["Graphs"] = graphs;

        // 其他 Export 对象
        var otherExports = ExtractOtherExports(asset, resolver, converter, options);
        if (otherExports.Count > 0)
            result["OtherExports"] = otherExports;

        return result;
    }

    private string GetBlueprintPath(UAsset asset)
    {
        var folderName = asset.FolderName?.ToString();
        if (!string.IsNullOrEmpty(folderName) && folderName != "None" && folderName.StartsWith("/"))
            return folderName;

        return Path.GetFileNameWithoutExtension(asset.FilePath) ?? "Unknown";
    }

    private Dictionary<string, object?> ExtractBlueprintInfo(UAsset asset, ReferenceResolver resolver)
    {
        var info = new Dictionary<string, object?>();

        // 查找 Blueprint Export
        foreach (var export in asset.Exports)
        {
            var className = resolver.GetExportClassName(export.ClassIndex);
            if (className == "Blueprint" || className == "WidgetBlueprint" ||
                className == "AnimBlueprint")
            {
                info["BlueprintName"] = export.ObjectName.ToString();
                info["BlueprintType"] = className;

                // 查找父类
                if (export is NormalExport normalExport)
                {
                    foreach (var prop in normalExport.Data)
                    {
                        if (prop.Name.ToString() == "ParentClass" && prop is ObjectPropertyData objProp)
                        {
                            info["ParentClass"] = resolver.ResolvePath(objProp.Value);
                        }
                    }
                }
                break;
            }
        }

        // 从 ClassExport 提取更多信息
        foreach (var export in asset.Exports)
        {
            if (export is ClassExport classExport)
            {
                if (classExport.SuperStruct != null && classExport.SuperStruct.Index != 0)
                {
                    info["ParentClass"] = resolver.ResolvePath(classExport.SuperStruct);
                }

                // 提取函数列表
                if (classExport.FuncMap != null && classExport.FuncMap.Count > 0)
                {
                    info["Functions"] = classExport.FuncMap.Keys
                        .Select(k => k.ToString())
                        .Where(n => !string.IsNullOrEmpty(n))
                        .ToList();
                }
                break;
            }
        }

        return info;
    }

    private Dictionary<string, object?>? ExtractCDOProperties(UAsset asset, PropertyConverter converter)
    {
        // CDO 是名为 "Default__XXX_C" 的 Export
        foreach (var export in asset.Exports)
        {
            if (export is NormalExport normalExport &&
                export.ObjectName.ToString().StartsWith("Default__"))
            {
                if (normalExport.Data != null && normalExport.Data.Count > 0)
                {
                    return converter.ConvertProperties(normalExport.Data);
                }
            }
        }
        return null;
    }

    private List<Dictionary<string, object?>> ExtractComponents(
        UAsset asset, ReferenceResolver resolver, PropertyConverter converter)
    {
        var components = new List<Dictionary<string, object?>>();

        foreach (var export in asset.Exports)
        {
            if (export is NormalExport normalExport)
            {
                var className = resolver.GetExportClassName(export.ClassIndex);
                // 组件类型通常以 Component 结尾
                if (className.EndsWith("Component") ||
                    className.EndsWith("Component0") ||
                    className == "SimpleConstructionScript")
                {
                    var comp = new Dictionary<string, object?>
                    {
                        ["Name"] = export.ObjectName.ToString(),
                        ["Type"] = className,
                    };

                    if (normalExport.Data != null && normalExport.Data.Count > 0)
                    {
                        var props = converter.ConvertProperties(normalExport.Data);
                        if (props.Count > 0)
                            comp["Properties"] = props;
                    }

                    components.Add(comp);
                }
            }
        }

        return components;
    }

    private List<Dictionary<string, object?>> ExtractGraphs(UAsset asset, ExportOptions options)
    {
        var graphs = new List<Dictionary<string, object?>>();

        foreach (var export in asset.Exports)
        {
            if (export is FunctionExport funcExport)
            {
                var graph = new Dictionary<string, object?>
                {
                    ["Name"] = export.ObjectName.ToString(),
                    ["Type"] = "Function",
                };

                if (options.BlueprintDetail == BlueprintDetail.Full)
                {
                    // Full 模式：展示字节码节点
                    if (funcExport.ScriptBytecode != null)
                    {
                        graph["NodeCount"] = funcExport.ScriptBytecode.Length;
                        var nodes = funcExport.ScriptBytecode
                            .Take(50) // 限制输出量
                            .Select(expr => expr.GetType().Name)
                            .ToList();
                        graph["Nodes"] = nodes;
                    }
                    else if (funcExport.ScriptBytecodeRaw != null)
                    {
                        graph["BytecodeSize"] = funcExport.ScriptBytecodeRaw.Length;
                    }
                }
                else
                {
                    // Minimal 模式：只显示名称和字节码大小
                    if (funcExport.ScriptBytecode != null)
                        graph["NodeCount"] = funcExport.ScriptBytecode.Length;
                    else if (funcExport.ScriptBytecodeRaw != null)
                        graph["BytecodeSize"] = funcExport.ScriptBytecodeRaw.Length;
                }

                graphs.Add(graph);
            }
        }

        return graphs;
    }

    private List<Dictionary<string, object?>> ExtractOtherExports(
        UAsset asset, ReferenceResolver resolver, PropertyConverter converter,
        ExportOptions options)
    {
        var others = new List<Dictionary<string, object?>>();

        foreach (var export in asset.Exports)
        {
            if (export is NormalExport normalExport)
            {
                var name = export.ObjectName.ToString();
                var className = resolver.GetExportClassName(export.ClassIndex);

                // 跳过已经处理过的类型
                if (name.StartsWith("Default__")) continue;
                if (className == "Blueprint" || className == "WidgetBlueprint" ||
                    className == "AnimBlueprint") continue;
                if (className.EndsWith("Component") || className == "SimpleConstructionScript") continue;
                if (className == "BlueprintGeneratedClass") continue;
                if (ShouldSkipExport(name)) continue;

                // minimal 模式下跳过蓝图编辑器节点
                if (options.BlueprintDetail == BlueprintDetail.Minimal)
                {
                    if (className.StartsWith("K2Node_") ||
                        className.StartsWith("EdGraphNode_") ||
                        className == "EdGraph" ||
                        className == "SCS_Node")
                        continue;
                }

                // 跳过无属性的
                if (normalExport.Data == null || normalExport.Data.Count == 0) continue;

                var data = new Dictionary<string, object?>
                {
                    ["Name"] = name,
                    ["Class"] = className,
                    ["Properties"] = converter.ConvertProperties(normalExport.Data),
                };
                others.Add(data);
            }
        }

        return others;
    }

    protected override bool ShouldSkipExport(string name)
    {
        if (base.ShouldSkipExport(name)) return true;

        // 蓝图编辑器内部数据
        if (name == "EventGraph") return true;
        if (name.StartsWith("SKEL_")) return true;
        if (name.Contains("__pf")) return true;

        return false;
    }
}
