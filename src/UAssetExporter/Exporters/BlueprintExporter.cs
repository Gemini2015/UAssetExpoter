using System.Security.Cryptography;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetExporter.Converters;

namespace UAssetExporter.Exporters;

/// <summary>
/// 蓝图资产专用导出器，提取更结构化的信息。
/// 契约 A：与 GenericExporter 一样输出 Package/Payloads/Imports；
/// OtherExports 纳入非 NormalExport 与"无属性数据"导出的字节级兜底条目；Components 带 Extras 兜底。
/// </summary>
public class BlueprintExporter : GenericExporter
{
    public override Dictionary<string, object?> Export(UAsset asset, ExportOptions options)
    {
        var resolver = new ReferenceResolver(asset);
        var converter = new PropertyConverter(asset, resolver);
        using var rawReader = new RawByteReader(asset.FilePath);

        var result = new Dictionary<string, object?>
        {
            ["AssetPath"] = AssetExportCommon.GetAssetPath(asset),
            ["AssetClass"] = AssetExportCommon.GetAssetClass(asset, resolver),
            ["EngineVersion"] = asset.GetEngineVersion().ToString(),
        };

        AssetExportCommon.AddPackageInfo(result, asset);
        AssetExportCommon.AddPayloads(result, asset);
        AssetExportCommon.AddImports(result, resolver, options);

        // 提取蓝图基本信息
        try
        {
            var blueprintInfo = ExtractBlueprintInfo(asset, resolver);
            foreach (var pair in blueprintInfo)
                result[pair.Key] = pair.Value;
        }
        catch (Exception ex)
        {
            result["BlueprintInfoError"] = "convert-failed: " + ex.GetType().Name;
        }

        // 提取 CDO (Class Default Object) 属性
        try
        {
            var cdoProperties = ExtractCDOProperties(asset, converter);
            if (cdoProperties != null && cdoProperties.Count > 0)
                result["DefaultProperties"] = cdoProperties;
        }
        catch (Exception ex)
        {
            result["DefaultPropertiesError"] = "convert-failed: " + ex.GetType().Name;
        }

        // 提取组件信息
        var components = ExtractComponents(asset, resolver, converter, rawReader, options);
        if (components.Count > 0)
            result["Components"] = components;

        // 提取图信息
        var graphs = ExtractGraphs(asset, options);
        if (graphs.Count > 0)
            result["Graphs"] = graphs;

        // 其他 Export 对象
        var otherExports = ExtractOtherExports(asset, resolver, converter, rawReader, options);
        if (otherExports.Count > 0)
            result["OtherExports"] = otherExports;

        return result;
    }

    private Dictionary<string, object?> ExtractBlueprintInfo(UAsset asset, ReferenceResolver resolver)
    {
        var info = new Dictionary<string, object?>();
        if (asset.Exports == null) return info;

        // 查找 Blueprint Export
        foreach (var export in asset.Exports)
        {
            if (export == null) continue;
            var className = AssetExportCommon.SafeClassName(export, resolver);
            if (className is "Blueprint" or "WidgetBlueprint" or "AnimBlueprint")
            {
                info["BlueprintName"] = AssetExportCommon.SafeExportName(export);
                info["BlueprintType"] = className;

                // 查找父类
                if (export is NormalExport normalExport && normalExport.Data != null)
                {
                    foreach (var prop in normalExport.Data)
                    {
                        if (prop is ObjectPropertyData objProp && SafePropertyName(prop) == "ParentClass")
                        {
                            try
                            {
                                info["ParentClass"] = resolver.ResolvePath(objProp.Value);
                            }
                            catch
                            {
                                info["ParentClass"] = "<unresolved>";
                            }
                        }
                    }
                }
                break;
            }
        }

        // 从 ClassExport 提取更多信息
        foreach (var export in asset.Exports)
        {
            if (export is not ClassExport classExport) continue;

            try
            {
                if (classExport.SuperStruct != null && classExport.SuperStruct.Index != 0)
                    info["ParentClass"] = resolver.ResolvePath(classExport.SuperStruct);
            }
            catch
            {
                // ignore
            }

            try
            {
                if (classExport.FuncMap != null && classExport.FuncMap.Count > 0)
                {
                    info["Functions"] = classExport.FuncMap.Keys
                        .Select(k => k.ToString())
                        .Where(n => !string.IsNullOrEmpty(n))
                        .OrderBy(n => n, StringComparer.Ordinal)
                        .ToList();
                }
            }
            catch
            {
                // ignore
            }

            break;
        }

        return info;
    }

    private Dictionary<string, object?>? ExtractCDOProperties(UAsset asset, PropertyConverter converter)
    {
        if (asset.Exports == null) return null;

        // CDO 是名为 "Default__XXX_C" 的 Export
        foreach (var export in asset.Exports)
        {
            if (export is NormalExport normalExport &&
                AssetExportCommon.SafeExportName(export).StartsWith("Default__", StringComparison.Ordinal))
            {
                if (normalExport.Data != null && normalExport.Data.Count > 0)
                    return converter.ConvertProperties(normalExport.Data);
            }
        }
        return null;
    }

    private List<Dictionary<string, object?>> ExtractComponents(
        UAsset asset,
        ReferenceResolver resolver,
        PropertyConverter converter,
        RawByteReader rawReader,
        ExportOptions options)
    {
        var components = new List<Dictionary<string, object?>>();
        if (asset.Exports == null) return components;

        foreach (var export in asset.Exports)
        {
            if (export is not NormalExport normalExport) continue;

            try
            {
                var className = AssetExportCommon.SafeClassName(export, resolver);
                // 组件类型通常以 Component 结尾
                if (!className.EndsWith("Component", StringComparison.Ordinal) &&
                    !className.EndsWith("Component0", StringComparison.Ordinal) &&
                    className != "SimpleConstructionScript")
                    continue;

                var hasProperties = false;
                var component = new Dictionary<string, object?>
                {
                    ["Name"] = AssetExportCommon.SafeExportName(export),
                    ["Type"] = className,
                };

                if (normalExport.Data != null && normalExport.Data.Count > 0)
                {
                    var props = converter.ConvertProperties(normalExport.Data);
                    if (props.Count > 0)
                    {
                        component["Properties"] = props;
                        hasProperties = true;
                    }
                }

                AssetExportCommon.AddExportHashes(component, export, rawReader, hasProperties, options);
                components.Add(component);
            }
            catch (Exception ex)
            {
                components.Add(AssetExportCommon.BuildErrorEntry(export, resolver, rawReader, options, ex));
            }
        }

        return components;
    }

    private List<Dictionary<string, object?>> ExtractGraphs(UAsset asset, ExportOptions options)
    {
        var graphs = new List<Dictionary<string, object?>>();
        if (asset.Exports == null) return graphs;

        foreach (var export in asset.Exports)
        {
            if (export is not FunctionExport funcExport) continue;

            try
            {
                var graph = new Dictionary<string, object?>
                {
                    ["Name"] = AssetExportCommon.SafeExportName(export),
                    ["Type"] = "Function",
                };

                // 修订 v2：Graphs 覆盖了 FunctionExport，补稳定的函数标志位；OtherExports 不再重复输出。
                try
                {
                    graph["FunctionFlags"] = funcExport.FunctionFlags.ToString();
                }
                catch
                {
                    // ignore
                }

                if (options.BlueprintDetail == BlueprintDetail.Full)
                {
                    // Full 模式：展示字节码节点
                    if (funcExport.ScriptBytecode != null)
                    {
                        graph["NodeCount"] = funcExport.ScriptBytecode.Length;
                        graph["Nodes"] = funcExport.ScriptBytecode
                            .Select(expr => expr.GetType().Name)
                            .ToList();
                    }
                }
                else
                {
                    // Minimal 模式：名称 + 字节码大小
                    if (funcExport.ScriptBytecode != null)
                        graph["NodeCount"] = funcExport.ScriptBytecode.Length;
                }

                if (funcExport.ScriptBytecodeRaw != null)
                {
                    graph["BytecodeSize"] = funcExport.ScriptBytecodeRaw.Length;
                    var hash = MD5.HashData(funcExport.ScriptBytecodeRaw);
                    graph["BytecodeHash"] = "md5[" + Convert.ToHexString(hash).ToLowerInvariant() + "]";
                }

                graphs.Add(graph);
            }
            catch (Exception ex)
            {
                graphs.Add(new Dictionary<string, object?>
                {
                    ["Name"] = AssetExportCommon.SafeExportName(export),
                    ["Type"] = "Function",
                    ["Error"] = "convert-failed: " + ex.GetType().Name,
                });
            }
        }

        return graphs;
    }

    private List<Dictionary<string, object?>> ExtractOtherExports(
        UAsset asset,
        ReferenceResolver resolver,
        PropertyConverter converter,
        RawByteReader rawReader,
        ExportOptions options)
    {
        var others = new List<Dictionary<string, object?>>();
        if (asset.Exports == null) return others;

        foreach (var export in asset.Exports)
        {
            if (export == null) continue;
            var name = AssetExportCommon.SafeExportName(export);
            if (ShouldSkipExport(name)) continue;

            try
            {
                var className = AssetExportCommon.SafeClassName(export, resolver);

                // 修订 v2：FunctionExport 已由 Graphs 段覆盖，OtherExports 不再重复输出。
                if (export is FunctionExport) continue;

                // 跳过已经处理过的类型
                if (name.StartsWith("Default__", StringComparison.Ordinal)) continue;
                if (className is "Blueprint" or "WidgetBlueprint" or "AnimBlueprint") continue;
                if (className.EndsWith("Component", StringComparison.Ordinal) ||
                    className.EndsWith("Component0", StringComparison.Ordinal) ||
                    className == "SimpleConstructionScript") continue;
                if (className == "BlueprintGeneratedClass") continue;

                if (export is NormalExport normalExport)
                {
                    if (normalExport.Data != null && normalExport.Data.Count > 0)
                    {
                        var data = new Dictionary<string, object?>
                        {
                            ["Name"] = name,
                            ["Class"] = className,
                        };

                        // 修订 v2：K2Node/EdGraphNode 的 Name 在不同图里会重复，补 Owner 供 diff 稳定匹配。
                        var owner = FindNodeOwnerName(export, className, asset);
                        if (owner != null)
                            data["Owner"] = owner;

                        data["Properties"] = converter.ConvertProperties(normalExport.Data);
                        AssetExportCommon.AddExportHashes(data, export, rawReader, semanticDataCovered: true, options);
                        others.Add(data);
                    }
                    else
                    {
                        // "无属性数据"的 NormalExport（如 AnimCurveMetaData / SceneThumbnailInfo）
                        // 契约 A：Data 与 Extras 都为空时输出 RawSerialHash/RawSerialSize 兜底。
                        var entry = AssetExportCommon.BuildFallbackEntry(export, resolver, rawReader, options, semanticDataCovered: false);
                        var owner = FindNodeOwnerName(export, className, asset);
                        if (owner != null && !entry.ContainsKey("Owner"))
                            entry["Owner"] = owner;
                        others.Add(entry);
                    }
                }
                else
                {
                    // 非 NormalExport（如 RawExport）以兜底条目形式进入 OtherExports
                    var entry = AssetExportCommon.BuildFallbackEntry(export, resolver, rawReader, options, semanticDataCovered: false);
                    var owner = FindNodeOwnerName(export, className, asset);
                    if (owner != null && !entry.ContainsKey("Owner"))
                        entry["Owner"] = owner;
                    others.Add(entry);
                }
            }
            catch (Exception ex)
            {
                others.Add(AssetExportCommon.BuildErrorEntry(export, resolver, rawReader, options, ex));
            }
        }

        return others;
    }

    protected override bool ShouldSkipExport(string name)
    {
        if (base.ShouldSkipExport(name)) return true;

        // SKEL_ 是编辑器骨骼预览，__pf 是编辑器缓存数据，无逻辑意义
        if (name.StartsWith("SKEL_", StringComparison.Ordinal)) return true;
        if (name.Contains("__pf", StringComparison.Ordinal)) return true;

        return false;
    }

    /// <summary>
    /// 修订 v2：K2Node/EdGraphNode 导出名在不同图里会重复，向上找最近一个可命名导出作为 Owner
    /// （例如 "AddPitch" / "EventGraph"），供 diff 稳定匹配。非节点类返回 null。
    /// </summary>
    private static string? FindNodeOwnerName(Export export, string className, UAsset asset)
    {
        if (!className.StartsWith("K2Node", StringComparison.Ordinal) &&
            !className.Contains("EdGraphNode", StringComparison.Ordinal))
            return null;

        try
        {
            var index = export.OuterIndex;
            var guard = 0;
            while (index != null && index.Index != 0 && guard++ < 64)
            {
                if (!index.IsExport()) return null;
                var outer = index.ToExport(asset);
                if (outer == null) return null;
                var name = AssetExportCommon.SafeExportName(outer);
                if (!string.IsNullOrEmpty(name) && name != "None") return name;
                index = outer.OuterIndex;
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    private static string SafePropertyName(PropertyData prop)
    {
        try
        {
            return prop.Name?.ToString() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}