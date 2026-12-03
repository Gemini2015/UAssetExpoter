using System.Globalization;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;

namespace UAssetExporter.BlueprintGraph;

/// <summary>按包内 NameMap 解析原始 FName（index + number）。</summary>
internal sealed class NameResolver
{
    private readonly UAsset _asset;

    public NameResolver(UAsset asset)
    {
        _asset = asset;
    }

    public string Resolve(FNameRaw raw)
    {
        try
        {
            var name = new FName(_asset, raw.Index, raw.Number);
            return name.ToString();
        }
        catch (Exception)
        {
            return "<unresolved-name:" + raw.Index.ToString(CultureInfo.InvariantCulture) + "#" + raw.Number.ToString(CultureInfo.InvariantCulture) + ">";
        }
    }
}

/// <summary>把 FPackageIndex 解析为稳定可读路径 / 类名（与 POC 口径一致）。</summary>
internal sealed class AssetReferenceResolver
{
    private readonly UAsset _asset;

    public AssetReferenceResolver(UAsset asset)
    {
        _asset = asset;
    }

    public string ClassNameOf(FPackageIndex? classIndex)
    {
        if (classIndex == null || classIndex.Index == 0) return "Object";
        try
        {
            if (classIndex.IsImport())
            {
                return classIndex.ToImport(_asset)?.ObjectName.ToString() ?? "Unknown";
            }

            if (classIndex.IsExport())
            {
                return classIndex.ToExport(_asset)?.ObjectName.ToString() ?? "Unknown";
            }
        }
        catch (Exception)
        {
            return "Unknown";
        }

        return "Unknown";
    }

    public string ResolvePath(int packageIndex)
    {
        if (packageIndex == 0) return string.Empty;
        var index = new FPackageIndex(packageIndex);
        try
        {
            if (index.IsImport())
            {
                var import = index.ToImport(_asset);
                if (import == null) return "<unresolved_import:" + packageIndex.ToString(CultureInfo.InvariantCulture) + ">";
                var parts = new List<string> { import.ObjectName.ToString() };
                var current = import.OuterIndex;
                int guard = 0;
                while (current != null && current.Index != 0 && guard++ < 64)
                {
                    if (!current.IsImport()) break;
                    var outer = current.ToImport(_asset);
                    if (outer == null) break;
                    parts.Add(outer.ObjectName.ToString());
                    current = outer.OuterIndex;
                }

                parts.Reverse();
                return string.Join(".", parts);
            }

            if (index.IsExport())
            {
                var export = index.ToExport(_asset);
                if (export == null) return "<unresolved_export:" + packageIndex.ToString(CultureInfo.InvariantCulture) + ">";
                var parts = new List<string> { export.ObjectName.ToString() };
                var current = export.OuterIndex;
                int guard = 0;
                while (current != null && current.Index != 0 && guard++ < 64)
                {
                    if (!current.IsExport()) break;
                    var outer = current.ToExport(_asset);
                    if (outer == null) break;
                    parts.Add(outer.ObjectName.ToString());
                    current = outer.OuterIndex;
                }

                parts.Reverse();
                return string.Join(".", parts);
            }
        }
        catch (Exception)
        {
            return "<unresolved:" + packageIndex.ToString(CultureInfo.InvariantCulture) + ">";
        }

        return string.Empty;
    }
}

/// <summary>一个被识别为 UEdGraphNode 的导出。</summary>
internal sealed class NodeExportInfo
{
    public int ExportIndex; // 0 基
    public int GraphExportIndex;
    public string ExportName = string.Empty;
    public string ClassName = string.Empty;
    public NormalExport? NormalExport;
}

/// <summary>
/// 单个 .uasset 的 graph dump 提取核心：把每个 UEdGraphNode 导出末尾 Extras 里的 pin/连线块
/// 静态解码为 <see cref="GraphDocument"/>。移植自 POC AssetExtractor.cs（去掉 batch/CLI/统计产物）。
/// </summary>
internal sealed class GraphExtractorCore
{
    private const int MaxPropertyDepth = 6;
    private const int MaxPersistedWarnings = 500;
    private const int MaxIntermediateWarnings = 2000;

    private readonly UAsset _asset;
    private readonly string _fileName;
    private readonly string _assetPath;
    private readonly string _engineVersionText;
    private readonly GraphExtractionOptions _options;
    private readonly NameResolver _names;
    private readonly AssetReferenceResolver _references;
    private readonly VersionGates _gates;
    private readonly List<GraphWarning> _warnings = new();

    public GraphExtractorCore(UAsset asset, string assetPath, string fileName, string engineVersionText, GraphExtractionOptions options)
    {
        _asset = asset;
        _assetPath = assetPath;
        _fileName = fileName;
        _engineVersionText = engineVersionText;
        _options = options;
        _names = new NameResolver(asset);
        _references = new AssetReferenceResolver(asset);
        _gates = VersionGates.FromAsset(asset);
    }

    public GraphExtractionResult Extract()
    {
        var document = new GraphDocument
        {
            SchemaVersion = GraphConstants.SchemaVersion,
            Source = GraphConstants.SourceStaticExtrasDecoder,
            AssetPath = _assetPath,
            FileName = _fileName,
            EngineVersion = _engineVersionText,
        };

        // Document.Warnings 与 Result.Warnings 共享同一列表：契约两处都有该字段，保证内容一致。
        var result = new GraphExtractionResult
        {
            Document = document,
            Warnings = _warnings,
        };
        document.Warnings = _warnings;

        foreach (string gateWarning in _gates.Warnings)
        {
            AddWarning(ParseStages.CustomVersion, "custom-version: " + gateWarning);
        }

        var exports = _asset.Exports;
        if (exports == null || exports.Count == 0)
        {
            return Unsupported(result, "资产不包含任何导出（可能为空包或损坏）");
        }

        // 包级 GUID（POC 口径：取导出头字段，可选）。
        try
        {
            Guid packageGuid = exports[0].PackageGuid;
            if (packageGuid != Guid.Empty)
            {
                document.PackageGuid = FGuidRaw.FromSystemGuid(packageGuid).ToUeString();
            }
        }
        catch (Exception)
        {
            // 可选字段，忽略
        }

        // ---- 1) 每个导出的类名 + 识别 EdGraph 导出 ----
        int exportCount = exports.Count;
        var classNames = new string[exportCount];
        for (int i = 0; i < exportCount; i++)
        {
            Export? export = exports[i];
            classNames[i] = export == null ? "Unknown" : _references.ClassNameOf(export.ClassIndex);
        }

        var graphExportIndices = new List<int>();
        for (int i = 0; i < exportCount; i++)
        {
            if (!IsGraphClass(classNames[i])) continue;
            graphExportIndices.Add(i);
        }

        if (graphExportIndices.Count == 0)
        {
            return Unsupported(result, DescribeUnsupportedReason(classNames));
        }

        // ---- 2) 发现 UEdGraphNode 导出 ----
        var nodeInfos = new Dictionary<int, NodeExportInfo>();
        for (int i = 0; i < exportCount; i++)
        {
            Export? export = exports[i];
            if (export == null) continue;
            string className = classNames[i];
            bool classLooksLikeNode = className.StartsWith("K2Node", StringComparison.Ordinal)
                                      || className.Contains("EdGraphNode", StringComparison.Ordinal);

            int graphIndex = FindGraphAncestor(export);
            if (graphIndex < 0 && !classLooksLikeNode) continue;

            if (graphIndex < 0)
            {
                AddWarning(ParseStages.SkipNode,
                    "export '" + SafeName(export) + "' (class " + className + ") 看起来是图节点但没有 EdGraph 祖先，已跳过");
                continue;
            }

            nodeInfos[i] = new NodeExportInfo
            {
                ExportIndex = i,
                GraphExportIndex = graphIndex,
                ExportName = SafeName(export),
                ClassName = className,
                NormalExport = export as NormalExport,
            };
        }

        // ---- 3) 构建 graph DTO（顺序 = 导出表顺序；成员关系 = 外层 EdGraph 祖先）----
        var graphByExportIndex = new Dictionary<int, GraphInfo>();
        var nodeToGraph = new Dictionary<int, GraphInfo>();
        var usedGraphNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (int graphIndex in graphExportIndices)
        {
            Export graphExport = exports[graphIndex];
            var graphInfo = new GraphInfo
            {
                Name = SafeName(graphExport),
                ClassName = "EdGraph",
                GraphGuid = GetGraphGuid(graphExport),
            };

            if (!usedGraphNames.Add(graphInfo.Name))
            {
                AddWarning(ParseStages.ParseGraph, "duplicate graph name '" + graphInfo.Name + "' (export index " + graphIndex.ToString(CultureInfo.InvariantCulture) + ")");
            }

            List<int>? listedNodes = GetNodeListFromGraphExport(graphExport);
            var ordered = new List<int>();
            if (listedNodes != null)
            {
                foreach (int nodeExportIndex in listedNodes)
                {
                    if (nodeInfos.ContainsKey(nodeExportIndex) && !ordered.Contains(nodeExportIndex))
                    {
                        ordered.Add(nodeExportIndex);
                    }
                }
            }

            foreach (int nodeExportIndex in nodeInfos.Keys.OrderBy(key => key))
            {
                if (nodeInfos[nodeExportIndex].GraphExportIndex == graphIndex && !ordered.Contains(nodeExportIndex))
                {
                    ordered.Add(nodeExportIndex);
                }
            }

            graphByExportIndex[graphIndex] = graphInfo;
            document.Graphs.Add(graphInfo);
            foreach (int nodeExportIndex in ordered)
            {
                nodeToGraph[nodeExportIndex] = graphInfo;
            }
        }

        // ---- 4) 解码每个节点（tagged properties + Extras pin 块）----
        var nodeGuidsByExportIndex = new Dictionary<int, string>();
        var decodedPinsByExportIndex = new Dictionary<int, PinData[]>();
        var exportIndexToNode = new Dictionary<int, GraphNode>();
        var exportIndexToInfo = new Dictionary<int, NodeExportInfo>();

        foreach (var pair in nodeInfos.OrderBy(entry => entry.Key))
        {
            int exportIndex = pair.Key;
            NodeExportInfo info = pair.Value;
            GraphNode? node = TryDecodeNode(info, out PinData[] pinData);
            if (node == null) continue;

            exportIndexToNode[exportIndex] = node;
            exportIndexToInfo[exportIndex] = info;
            decodedPinsByExportIndex[exportIndex] = pinData;
            if (!string.IsNullOrEmpty(node.NodeGuid))
            {
                nodeGuidsByExportIndex[exportIndex] = node.NodeGuid;
            }
        }

        // ---- 5) 解析连线（仅同一 graph 内），并挂到 graph ----
        if (_options.IncludePins)
        {
            foreach (var pair in exportIndexToNode.OrderBy(entry => entry.Key))
            {
                int exportIndex = pair.Key;
                GraphNode node = pair.Value;
                NodeExportInfo info = exportIndexToInfo[exportIndex];
                if (!nodeToGraph.TryGetValue(exportIndex, out GraphInfo? currentGraph))
                {
                    AddWarning(ParseStages.SkipNode, "node '" + info.ExportName + "' 无法归属到任何 graph，已跳过连线解析");
                    continue;
                }

                PinData[] pins = decodedPinsByExportIndex[exportIndex];
                for (int pinIndex = 0; pinIndex < pins.Length && pinIndex < node.Pins.Count; pinIndex++)
                {
                    PinData decodedPin = pins[pinIndex];
                    GraphPin pin = node.Pins[pinIndex];
                    foreach (PinReferenceRaw link in decodedPin.LinkedTo)
                    {
                        if (link.IsNull) continue;
                        int targetExportIndex = link.OwningNodeIndex > 0 ? link.OwningNodeIndex - 1 : -1;
                        if (targetExportIndex < 0 || !nodeInfos.ContainsKey(targetExportIndex))
                        {
                            AddWarning(ParseStages.ParsePin,
                                "node '" + info.ExportName + "' pin '" + pin.Name + "': link target package index " +
                                link.OwningNodeIndex.ToString(CultureInfo.InvariantCulture) + " 不是图节点导出");
                            continue;
                        }

                        if (nodeToGraph.TryGetValue(targetExportIndex, out GraphInfo? targetGraph) && !ReferenceEquals(targetGraph, currentGraph))
                        {
                            AddWarning(ParseStages.ParsePin,
                                "node '" + info.ExportName + "' pin '" + pin.Name + "': 跨图连线指向 '" +
                                nodeInfos[targetExportIndex].ExportName + "' (graph '" + targetGraph.Name + "')，已丢弃");
                            continue;
                        }

                        if (!nodeGuidsByExportIndex.TryGetValue(targetExportIndex, out string? targetNodeGuid) || string.IsNullOrEmpty(targetNodeGuid))
                        {
                            continue;
                        }

                        pin.Links.Add(new GraphPinLink
                        {
                            NodeGuid = targetNodeGuid,
                            PinGuid = link.PinGuid.ToUeString(),
                        });
                    }
                }
            }
        }

        // 按导出表顺序把节点挂到 graph。
        foreach (var pair in exportIndexToNode.OrderBy(entry => entry.Key))
        {
            int exportIndex = pair.Key;
            if (!nodeToGraph.TryGetValue(exportIndex, out GraphInfo? targetGraph))
            {
                AddWarning(ParseStages.SkipNode, "node '" + exportIndexToInfo[exportIndex].ExportName + "' 无法归属到任何 graph");
                continue;
            }

            targetGraph.Nodes.Add(pair.Value);
        }

        // ---- 6) 防御性校验：GUID 唯一性 / 连线对称性 / link 目标存在 ----
        RunValidation(document);

        result.IsSupported = true;
        TrimWarnings();
        return result;
    }

    private static GraphExtractionResult Unsupported(GraphExtractionResult result, string reason)
    {
        result.IsSupported = false;
        result.UnsupportedReason = reason;
        return result;
    }

    private string DescribeUnsupportedReason(string[] classNames)
    {
        bool blueprintLike = false;
        foreach (string className in classNames)
        {
            if (className.Contains("Blueprint", StringComparison.OrdinalIgnoreCase))
            {
                blueprintLike = true;
                break;
            }
        }

        if (blueprintLike)
        {
            return "蓝图资产不包含 EdGraph 图数据（可能为 cooked 包；仅支持编辑器保存的 loose .uasset）";
        }

        return "资产不是蓝图（未找到 EdGraph/K2Node 图数据，如 DataTable/SkeletalMesh/StaticMesh/Texture）";
    }

    private static bool IsGraphClass(string className)
    {
        if (className == "EdGraph") return true;
        return className.EndsWith("EdGraph", StringComparison.Ordinal);
    }

    private int FindGraphAncestor(Export export)
    {
        try
        {
            var current = export.OuterIndex;
            int guard = 0;
            while (current != null && current.Index != 0 && guard++ < 64)
            {
                if (!current.IsExport()) return -1;
                int outerIndex = current.Index - 1;
                if (outerIndex < 0 || outerIndex >= _asset.Exports.Count) return -1;
                Export? outerExport = _asset.Exports[outerIndex];
                if (outerExport == null) return -1;
                string className = _references.ClassNameOf(outerExport.ClassIndex);
                if (IsGraphClass(className))
                {
                    return outerIndex;
                }

                current = outerExport.OuterIndex;
            }
        }
        catch (Exception)
        {
            return -1;
        }

        return -1;
    }

    private static string SafeName(Export? export)
    {
        try
        {
            return export?.ObjectName?.ToString() ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private string GetGraphGuid(Export graphExport)
    {
        if (graphExport is not NormalExport normalExport || normalExport.Data == null) return string.Empty;
        Dictionary<string, object?> flattened = FlattenProperties(normalExport.Data);
        return ReadGuidProperty(flattened, "GraphGuid");
    }

    private static string ReadGuidProperty(IReadOnlyDictionary<string, object?> flattened, string propertyName)
    {
        if (flattened.TryGetValue(propertyName + "." + propertyName, out object? nested) && nested is string nestedText)
        {
            return FGuidRaw.NormalizeGuidText(nestedText);
        }

        if (flattened.TryGetValue(propertyName, out object? direct) && direct is string directText)
        {
            return FGuidRaw.NormalizeGuidText(directText);
        }

        return string.Empty;
    }

    private List<int>? GetNodeListFromGraphExport(Export graphExport)
    {
        if (graphExport is not NormalExport normalExport || normalExport.Data == null) return null;
        foreach (PropertyData property in normalExport.Data)
        {
            string propertyName = SafePropertyName(property);
            if (propertyName != "Nodes") continue;
            if (property is not ArrayPropertyData arrayProperty || arrayProperty.Value == null) return null;
            var result = new List<int>();
            foreach (PropertyData item in arrayProperty.Value)
            {
                if (item is ObjectPropertyData objectProperty && objectProperty.Value != null)
                {
                    result.Add(objectProperty.Value.Index - 1);
                }
            }

            return result;
        }

        return null;
    }

    private GraphNode? TryDecodeNode(NodeExportInfo info, out PinData[] pinData)
    {
        pinData = Array.Empty<PinData>();

        if (info.NormalExport == null)
        {
            AddWarning(ParseStages.SkipNode,
                "node '" + info.ExportName + "' (class " + info.ClassName + ") 不是 NormalExport，无法读取 pin 数据");
            return null;
        }

        Dictionary<string, object?> properties = FlattenProperties(info.NormalExport.Data);
        string nodeGuid = ReadGuidProperty(properties, "NodeGuid");
        var node = new GraphNode
        {
            ExportName = info.ExportName,
            ClassName = info.ClassName,
            NodeGuid = nodeGuid,
            Title = GraphTitleHeuristics.BuildTitle(properties, info.ExportName),
            Position = new GraphPosition
            {
                X = GetIntProperty(properties, "NodePosX"),
                Y = GetIntProperty(properties, "NodePosY"),
            },
            Size = new GraphSize
            {
                W = GetIntProperty(properties, "NodeWidth"),
                H = GetIntProperty(properties, "NodeHeight"),
            },
            Properties = _options.IncludeNodeProperties ? properties : new Dictionary<string, object?>(StringComparer.Ordinal),
        };

        if (string.IsNullOrEmpty(node.NodeGuid))
        {
            AddWarning(ParseStages.ParsePin,
                "node '" + info.ExportName + "' (class " + info.ClassName + ") 缺少 NodeGuid tagged property");
        }

        if (!_options.IncludePins)
        {
            return node;
        }

        byte[] extras = info.NormalExport.Extras ?? Array.Empty<byte>();
        if (extras.Length == 0)
        {
            // 没有 pin 块（无 pin 的图节点/非 pin 类导出）：保持节点，不产生噪音 warning。
            return node;
        }

        NodeExtrasDecode decoded;
        try
        {
            decoded = PinExtrasDecoder.Decode(extras, _gates, info.ExportName + "(" + info.ClassName + ")");
        }
        catch (Exception exception)
        {
            // fail-closed：单个节点的 pin 块不可识别时降级为无 pin 节点并记 warning（契约要求不抛）。
            AddWarning(ParseStages.ParsePin,
                "node '" + info.ExportName + "' (class " + info.ClassName + ") pin 解码失败（已降级为无 pin 节点）: " + exception.Message);
            return node;
        }

        foreach (string message in decoded.Warnings)
        {
            AddWarning(ParseStages.ParsePin, message);
        }

        foreach (PinData pin in decoded.Pins)
        {
            node.Pins.Add(ConvertPin(pin));
        }

        pinData = decoded.Pins.ToArray();
        return node;
    }

    private GraphPin ConvertPin(PinData pin)
    {
        return new GraphPin
        {
            PinGuid = pin.PinGuid.ToUeString(),
            Name = ResolvePinName(pin),
            FriendlyName = pin.FriendlyName.Rendered,
            Direction = pin.DirectionName,
            Category = ResolvePinTypeName(pin.PinType, pin.PinType.Category, pin.PinType.CategoryText),
            SubCategory = ResolvePinTypeName(pin.PinType, pin.PinType.SubCategory, pin.PinType.SubCategoryText),
            ContainerType = pin.PinType.ContainerTypeName,
            DefaultValue = pin.DefaultValue,
            DefaultObject = _references.ResolvePath(pin.DefaultObjectIndex),
            IsHidden = pin.IsHidden,
            IsNotConnectable = pin.IsNotConnectable,
        };
    }

    private string ResolvePinName(PinData pin)
    {
        return pin.PinNameIsFName ? _names.Resolve(pin.PinNameRaw) : pin.PinNameText;
    }

    private string ResolvePinTypeName(PinTypeRaw pinType, FNameRaw raw, string text)
    {
        return pinType.StoresFName ? _names.Resolve(raw) : text;
    }

    private static int GetIntProperty(IReadOnlyDictionary<string, object?> properties, string name)
    {
        if (!properties.TryGetValue(name, out object? value) || value == null) return 0;
        try
        {
            return Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>
    /// 防御性校验：nodeGuid 全局唯一、link 目标 pin 可解析、连线对称（A→B 必有 B→A）。
    /// 违例只记 warning（生产库不输出统计产物）；对称性/回写等 POC 测试性证据仍在此保留为内部检查。
    /// </summary>
    private void RunValidation(GraphDocument document)
    {
        var pinLookup = new Dictionary<(string Node, string Pin), GraphPin>();
        var nodeGuids = new HashSet<string>(StringComparer.Ordinal);
        var duplicateNodeGuids = new HashSet<string>(StringComparer.Ordinal);

        foreach (GraphInfo graph in document.Graphs)
        {
            foreach (GraphNode node in graph.Nodes)
            {
                if (!string.IsNullOrEmpty(node.NodeGuid) && !nodeGuids.Add(node.NodeGuid))
                {
                    duplicateNodeGuids.Add(node.NodeGuid);
                }

                foreach (GraphPin pin in node.Pins)
                {
                    pinLookup[(node.NodeGuid, pin.PinGuid)] = pin;
                }
            }
        }

        foreach (string duplicate in duplicateNodeGuids.OrderBy(value => value, StringComparer.Ordinal).Take(20))
        {
            AddWarning(ParseStages.ParsePin, "duplicate nodeGuid " + duplicate);
        }

        int asymmetric = 0;
        int unresolvedTargets = 0;
        foreach (GraphInfo graph in document.Graphs)
        {
            foreach (GraphNode node in graph.Nodes)
            {
                foreach (GraphPin pin in node.Pins)
                {
                    foreach (GraphPinLink link in pin.Links)
                    {
                        if (!pinLookup.TryGetValue((link.NodeGuid, link.PinGuid), out GraphPin? targetPin))
                        {
                            unresolvedTargets++;
                            if (unresolvedTargets <= 20)
                            {
                                AddWarning(ParseStages.ParsePin,
                                    "node '" + node.ExportName + "' pin '" + pin.Name + "': link 目标 pin " + link.PinGuid + " of node " + link.NodeGuid + " 不存在");
                            }

                            continue;
                        }

                        bool backLink = false;
                        foreach (GraphPinLink back in targetPin.Links)
                        {
                            if (string.Equals(back.NodeGuid, node.NodeGuid, StringComparison.Ordinal)
                                && string.Equals(back.PinGuid, pin.PinGuid, StringComparison.Ordinal))
                            {
                                backLink = true;
                                break;
                            }
                        }

                        if (!backLink)
                        {
                            asymmetric++;
                            if (asymmetric <= 20)
                            {
                                AddWarning(ParseStages.ParsePin,
                                    "asymmetric link: node '" + node.ExportName + "' pin '" + pin.Name + "' -> node " + link.NodeGuid + " pin " + link.PinGuid + " 没有反向连线");
                            }
                        }
                    }
                }
            }
        }

        if (unresolvedTargets > 20)
        {
            AddWarning(ParseStages.ParsePin, (unresolvedTargets - 20).ToString(CultureInfo.InvariantCulture) + " additional unresolved link target(s) omitted");
        }

        if (asymmetric > 20)
        {
            AddWarning(ParseStages.ParsePin, (asymmetric - 20).ToString(CultureInfo.InvariantCulture) + " additional asymmetric link(s) omitted");
        }
    }

    private void AddWarning(string stage, string message)
    {
        // 中间阶段不硬截断，末尾统一裁剪；这里只防内存失控。
        if (_warnings.Count >= MaxIntermediateWarnings) return;
        _warnings.Add(new GraphWarning(stage, message));
    }

    private void TrimWarnings()
    {
        if (_warnings.Count <= MaxPersistedWarnings) return;
        int extra = _warnings.Count - MaxPersistedWarnings;
        _warnings.RemoveRange(MaxPersistedWarnings, _warnings.Count - MaxPersistedWarnings);
        _warnings.Add(new GraphWarning(ParseStages.ParsePin,
            extra.ToString(CultureInfo.InvariantCulture) + " additional warnings omitted"));
    }

    private static string SafePropertyName(PropertyData property)
    {
        try
        {
            return property.Name?.ToString() ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    // ---- tagged property 扁平化（确定性、只用 JSON 可序列化标量）----

    /// <summary>返回按 key（Ordinal）排序的扁平属性字典；用于 JSON 输出与属性 diff。</summary>
    private static Dictionary<string, object?> FlattenProperties(IList<PropertyData>? properties)
    {
        var sorted = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        if (properties != null)
        {
            FlattenInto(sorted, properties, string.Empty, 0);
        }

        var result = new Dictionary<string, object?>(sorted.Count, StringComparer.Ordinal);
        foreach (var pair in sorted)
        {
            result[pair.Key] = pair.Value;
        }

        return result;
    }

    private static void FlattenInto(SortedDictionary<string, object?> output, IList<PropertyData>? properties, string prefix, int depth)
    {
        if (properties == null || depth > MaxPropertyDepth) return;
        foreach (PropertyData property in properties)
        {
            if (property == null) continue;
            string name = SafePropertyName(property);
            if (string.IsNullOrEmpty(name) || name == "None") continue;
            if (property.ArrayIndex > 0)
            {
                name = name + "[" + property.ArrayIndex.ToString(CultureInfo.InvariantCulture) + "]";
            }

            object? value;
            try
            {
                value = ConvertPropertyValue(property, depth);
            }
            catch (Exception)
            {
                value = property.GetType().Name;
            }

            if (value is IList<PropertyData> childProperties)
            {
                FlattenInto(output, childProperties, prefix + name + ".", depth + 1);
            }
            else if (value is IDictionary<string, object?> nestedDictionary)
            {
                foreach (var nestedPair in nestedDictionary)
                {
                    output[prefix + name + "." + nestedPair.Key] = nestedPair.Value;
                }
            }
            else
            {
                output[prefix + name] = value;
            }
        }
    }

    private static object? ConvertPropertyValue(PropertyData property, int depth)
    {
        switch (property)
        {
            case BoolPropertyData boolProperty:
                return boolProperty.Value;

            case IntPropertyData intProperty:
                return intProperty.Value;

            case Int8PropertyData int8Property:
                return (int)int8Property.Value;

            case Int16PropertyData int16Property:
                return (int)int16Property.Value;

            case Int64PropertyData int64Property:
                return int64Property.Value;

            case UInt16PropertyData uint16Property:
                return (int)uint16Property.Value;

            case UInt32PropertyData uint32Property:
                return (long)uint32Property.Value;

            case UInt64PropertyData uint64Property:
                return uint64Property.Value.ToString(CultureInfo.InvariantCulture);

            case FloatPropertyData floatProperty:
                return floatProperty.Value.ToString("R", CultureInfo.InvariantCulture);

            case DoublePropertyData doubleProperty:
                return doubleProperty.Value.ToString("R", CultureInfo.InvariantCulture);

            case StrPropertyData strProperty:
                return strProperty.Value?.ToString() ?? string.Empty;

            case NamePropertyData nameProperty:
                return nameProperty.Value?.ToString() ?? string.Empty;

            case TextPropertyData textProperty:
                return textProperty.Value?.ToString() ?? string.Empty;

            case EnumPropertyData enumProperty:
                return enumProperty.Value?.ToString() ?? string.Empty;

            case BytePropertyData byteProperty:
                return byteProperty.EnumValue?.ToString() ?? byteProperty.Value.ToString(CultureInfo.InvariantCulture);

            case GuidPropertyData guidProperty:
                return guidProperty.Value.ToString("D");

            case ObjectPropertyData objectProperty:
                return objectProperty.Value == null ? string.Empty : objectProperty.Value.Index.ToString(CultureInfo.InvariantCulture);

            case SoftObjectPropertyData softObjectProperty:
                return softObjectProperty.Value.ToString();

            case StructPropertyData structProperty:
                if (structProperty.Value == null) return null;
                var nested = new SortedDictionary<string, object?>(StringComparer.Ordinal);
                FlattenInto(nested, structProperty.Value, string.Empty, depth + 1);
                return nested;

            case ArrayPropertyData arrayProperty:
                if (arrayProperty.Value == null) return new List<object?>();
                var list = new List<object?>(arrayProperty.Value.Length);
                foreach (PropertyData item in arrayProperty.Value)
                {
                    if (item == null) continue;
                    object? itemValue = ConvertPropertyValue(item, depth + 1);
                    list.Add(itemValue);
                }

                return list;

            case MapPropertyData mapProperty:
                var map = new SortedDictionary<string, object?>(StringComparer.Ordinal);
                if (mapProperty.Value == null) return map;
                foreach (var pair in mapProperty.Value)
                {
                    string key = pair.Key?.ToString() ?? string.Empty;
                    map[key] = ConvertPropertyValue(pair.Value, depth + 1);
                }

                return map;

            default:
                return property.GetType().Name;
        }
    }
}

/// <summary>warning 的 stage 常量（与 POC 口径一致）。</summary>
internal static class ParseStages
{
    public const string CustomVersion = "parse-pin";
    public const string ParsePin = "parse-pin";
    public const string ParseGraph = "parse-graph";
    public const string SkipNode = "skip-node";
    public const string GraphDiff = "graph-diff";
}

/// <summary>
/// 生产入口：离线静态解析一个 loose .uasset，输出 graph dump 文档。
/// 契约：非蓝图 / 图解码失败不抛异常（返回 IsSupported=false + 原因 + 已解出的部分数据）；
/// 文件本身无法解析（IO / 包损坏 / 引擎版本不支持）时抛异常，由调用方降级处理。
/// </summary>
public static class BlueprintGraphExtractor
{
    /// <summary>提取一个资产的 graph dump。</summary>
    /// <param name="assetPath">loose .uasset 的磁盘路径。</param>
    /// <param name="engineVersion">解析用引擎版本（与 CLI --engine-version 一致）。</param>
    /// <param name="options">可选提取开关（默认全开）。</param>
    public static GraphExtractionResult Extract(string assetPath, EngineVersion engineVersion, GraphExtractionOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(assetPath))
        {
            throw new ArgumentException("assetPath 不能为空", nameof(assetPath));
        }

        if (!File.Exists(assetPath))
        {
            throw new FileNotFoundException("资产文件不存在: " + assetPath, assetPath);
        }

        options ??= new GraphExtractionOptions();

        // 文件级解析：损坏/IO/不支持的引擎版本异常按契约向上抛。
        var asset = new UAsset(assetPath, engineVersion);
        var extractor = new GraphExtractorCore(
            asset,
            ResolveAssetPath(asset, assetPath),
            Path.GetFileName(assetPath),
            FormatEngineVersion(engineVersion),
            options);
        return extractor.Extract();
    }

    /// <summary>把 EngineVersion 枚举转成契约里的 "5.x" 文本。</summary>
    public static string FormatEngineVersion(EngineVersion engineVersion)
    {
        return engineVersion switch
        {
            EngineVersion.VER_UE5_0 => "5.0",
            EngineVersion.VER_UE5_1 => "5.1",
            EngineVersion.VER_UE5_2 => "5.2",
            EngineVersion.VER_UE5_3 => "5.3",
            EngineVersion.VER_UE5_4 => "5.4",
            EngineVersion.VER_UE5_5 => "5.5",
            EngineVersion.VER_UE5_6 => "5.6",
            EngineVersion.VER_UE5_7 => "5.7",
            EngineVersion.VER_UE5_8 => "5.8",
            _ => engineVersion.ToString(),
        };
    }

    /// <summary>
    /// 资产逻辑路径：优先包内 FolderName（"包名" 之前的 /Game 路径），否则退化为文件短名。
    /// 仅用于报告展示；不参与图 diff 语义。
    /// </summary>
    private static string ResolveAssetPath(UAsset asset, string assetFilePath)
    {
        try
        {
            string? folderName = asset.FolderName?.ToString();
            if (!string.IsNullOrEmpty(folderName) && folderName != "None" && folderName.StartsWith("/", StringComparison.Ordinal))
            {
                return folderName;
            }
        }
        catch (Exception)
        {
            // fall through
        }

        try
        {
            string stem = Path.GetFileNameWithoutExtension(assetFilePath);
            if (!string.IsNullOrEmpty(stem)) return "/Game/" + stem;
        }
        catch (Exception)
        {
            // ignore
        }

        return "Unknown";
    }
}