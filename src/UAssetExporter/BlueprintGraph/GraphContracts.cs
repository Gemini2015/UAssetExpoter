using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UAssetExporter.BlueprintGraph;

/// <summary>
/// Round-2 蓝图 node-graph diff 的冻结数据契约。
/// 该文件由 Lead 维护；实现方只读引用（需要扩展时先向 Lead 报备）。
/// 设计来源：artifacts/blueprint-diff-poc/CONTRACT.md（graph-dump JSON v1）与 Round-2 IMPL-CONTRACT.md。
/// </summary>
public static class GraphConstants
{
    public const int SchemaVersion = 1;

    /// <summary>离线静态解析数据来源标识（写入 GraphDocument.Source）。</summary>
    public const string SourceStaticExtrasDecoder = "static-extras-decoder";

    public const string DirectionInput = "input";
    public const string DirectionOutput = "output";
}

/// <summary>节点在图中的坐标（UE NodePosX/NodePosY）。</summary>
public sealed class GraphPosition
{
    public int X { get; set; }
    public int Y { get; set; }
}

/// <summary>节点尺寸（UE NodeWidth/NodeHeight；不可缩放节点通常为 0）。</summary>
public sealed class GraphSize
{
    public int W { get; set; }
    public int H { get; set; }
}

/// <summary>一个有向连线引用：目标节点的 nodeGuid + 目标 pin 的 pinGuid。</summary>
public sealed class GraphPinLink
{
    public string NodeGuid { get; set; } = string.Empty;
    public string PinGuid { get; set; } = string.Empty;
}

/// <summary>一个 pin（UEdGraphPin）的可视化/语义字段。</summary>
public sealed class GraphPin
{
    public string PinGuid { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = string.Empty;
    /// <summary>"input" 或 "output"。</summary>
    public string Direction { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string SubCategory { get; set; } = string.Empty;
    public string ContainerType { get; set; } = string.Empty;
    public string DefaultValue { get; set; } = string.Empty;
    public string DefaultObject { get; set; } = string.Empty;
    public bool IsHidden { get; set; }
    public bool IsNotConnectable { get; set; }
    public List<GraphPinLink> Links { get; set; } = new();
}

/// <summary>一个图节点（K2Node/EdGraphNode...）。</summary>
public sealed class GraphNode
{
    public string NodeGuid { get; set; } = string.Empty;
    public string ExportName { get; set; } = string.Empty;
    public string ClassName { get; set; } = string.Empty;
    /// <summary>展示用标题（启发式，display-only，不参与相等判定）。</summary>
    public string Title { get; set; } = string.Empty;
    public GraphPosition Position { get; set; } = new();
    public GraphSize Size { get; set; } = new();
    /// <summary>从导出 tagged properties 中挑选的扁平属性字典（JSON 可序列化值）。</summary>
    public Dictionary<string, object?> Properties { get; set; } = new();
    public List<GraphPin> Pins { get; set; } = new();
}

/// <summary>一个函数图/事件图/宏图。</summary>
public sealed class GraphInfo
{
    public string Name { get; set; } = string.Empty;
    public string ClassName { get; set; } = "EdGraph";
    public string GraphGuid { get; set; } = string.Empty;
    public List<GraphNode> Nodes { get; set; } = new();
}

/// <summary>解析阶段的警告（不静默丢弃，最终进入报告/CLI 输出）。</summary>
public sealed class GraphWarning
{
    public string Stage { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;

    public GraphWarning() { }

    public GraphWarning(string stage, string message)
    {
        Stage = stage;
        Message = message;
    }
}

/// <summary>一个资产的完整 graph dump（对应 CONTRACT v1 graph JSON）。</summary>
public sealed class GraphDocument
{
    public int SchemaVersion { get; set; } = GraphConstants.SchemaVersion;
    public string Source { get; set; } = GraphConstants.SourceStaticExtrasDecoder;
    public string AssetPath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string EngineVersion { get; set; } = string.Empty;
    public string? PackageGuid { get; set; }
    public List<GraphInfo> Graphs { get; set; } = new();
    public List<GraphWarning> Warnings { get; set; } = new();
}

/// <summary>图文档统计（报告头部/CLI 摘要用，口径统一）。</summary>
public sealed class GraphDocumentStats
{
    public int Graphs { get; set; }
    public int Nodes { get; set; }
    public int Pins { get; set; }
    /// <summary>有向 link 记录数（pin.Links 条目总和，UE 中一条逻辑连线通常双向各 1 条）。</summary>
    public int DirectedLinks { get; set; }
    public int UndirectedLinks { get; set; }
}

/// <summary>graph dump 统计口径。</summary>
public static class GraphStats
{
    public static GraphDocumentStats FromDocument(GraphDocument document)
    {
        var stats = new GraphDocumentStats { Graphs = document.Graphs.Count };
        var undirected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var graph in document.Graphs)
        {
            stats.Nodes += graph.Nodes.Count;
            foreach (var node in graph.Nodes)
            {
                stats.Pins += node.Pins.Count;
                foreach (var pin in node.Pins)
                {
                    stats.DirectedLinks += pin.Links.Count;
                    foreach (var link in pin.Links)
                    {
                        var a = node.NodeGuid + "/" + pin.PinGuid;
                        var b = link.NodeGuid + "/" + link.PinGuid;
                        undirected.Add(string.CompareOrdinal(a, b) <= 0 ? a + "|" + b : b + "|" + a);
                    }
                }
            }
        }

        stats.UndirectedLinks = undirected.Count;
        return stats;
    }
}

/// <summary>提取选项。</summary>
public sealed class GraphExtractionOptions
{
    /// <summary>是否解码 pin/连线（false 时只输出节点列表，用于档 2 快速路径）。</summary>
    public bool IncludePins { get; init; } = true;

    /// <summary>是否收集节点 tagged properties（档 2 属性 diff 用）。</summary>
    public bool IncludeNodeProperties { get; init; } = true;
}

/// <summary>
/// 提取结果。契约：非蓝图/图解码失败不抛异常，返回 IsSupported=false 或带 warnings 的部分 Document；
/// 只有文件本身无法解析（IO/包损坏/引擎版本不支持）才抛异常。
/// </summary>
public sealed class GraphExtractionResult
{
    public GraphDocument Document { get; set; } = new();
    public bool IsSupported { get; set; } = true;
    public string? UnsupportedReason { get; set; }
    public List<GraphWarning> Warnings { get; set; } = new();

    public GraphDocumentStats Stats => GraphStats.FromDocument(Document);
}

/// <summary>图 diff 的汇总计数（冻结字段；HasChanges 为派生属性）。</summary>
public sealed class GraphDiffSummary
{
    public int GraphsAdded { get; set; }
    public int GraphsRemoved { get; set; }
    public int NodesAdded { get; set; }
    public int NodesRemoved { get; set; }
    public int NodesPositionChanged { get; set; }
    public int NodesPropertyChanged { get; set; }
    public int NodesPinChanged { get; set; }
    public int NodesLinkChanged { get; set; }
    public int PinsAdded { get; set; }
    public int PinsRemoved { get; set; }
    public int PinsChanged { get; set; }
    public int LinksAdded { get; set; }
    public int LinksRemoved { get; set; }

    // ---- R1 噪声口径（additive：不参与 HasChanges/TotalChanges，仅供展示层折算 meaningfulTotal）----

    /// <summary>匹配节点仅位置不同（无 property/pin/连接差异）的节点数。</summary>
    public int NoisePositionOnly { get; set; }

    /// <summary>匹配节点仅 ExportName（显示-only）不同、其余完全一致的节点数。</summary>
    public int NoiseNameOnly { get; set; }

    /// <summary>匹配节点仅引脚显示元数据（friendlyName/isHidden/isNotConnectable）不同的节点数。</summary>
    public int NoisePinMetadataOnly { get; set; }

    [JsonIgnore]
    public bool HasChanges =>
        GraphsAdded + GraphsRemoved + NodesAdded + NodesRemoved + NodesPositionChanged +
        NodesPropertyChanged + NodesPinChanged + NodesLinkChanged + PinsAdded + PinsRemoved +
        PinsChanged + LinksAdded + LinksRemoved > 0;

    public int TotalChanges =>
        GraphsAdded + GraphsRemoved + NodesAdded + NodesRemoved + NodesPositionChanged +
        NodesPropertyChanged + NodesPinChanged + NodesLinkChanged + PinsAdded + PinsRemoved +
        PinsChanged + LinksAdded + LinksRemoved;
}

/// <summary>图 diff 选项（MVP 仅两个降噪开关，默认都关闭）。</summary>
public sealed class GraphDiffOptions
{
    /// <summary>忽略节点位置变化（只报告结构性/属性变化）。</summary>
    public bool IgnoreNodePositions { get; init; }

    /// <summary>忽略节点注释（NodeComment）变化。默认 false（与原生 diff 的 MINOR 分类对齐，展示层可折叠）。</summary>
    public bool IgnoreComments { get; init; }
}

/// <summary>图 diff 结果。</summary>
public sealed class GraphDiffResult
{
    public GraphDiffSummary Summary { get; set; } = new();
    public List<GraphWarning> Warnings { get; set; } = new();

    public bool HasChanges => Summary.HasChanges;
}

/// <summary>
/// 共享 JSON 序列化入口：camelCase、稳定的中文输出（不转义 CJK）、忽略 null。
/// 注意：HTML 内嵌到 &lt;script type="application/json"&gt; 时调用方必须把 "&lt;/" 转义为 "&lt;\\/"，
/// 避免提前闭合 script 标签。
/// </summary>
public static class GraphJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static readonly JsonSerializerOptions IndentedOptions = new(Options) { WriteIndented = true };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static string SerializeIndented<T>(T value) => JsonSerializer.Serialize(value, IndentedOptions);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}