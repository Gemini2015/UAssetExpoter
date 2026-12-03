using System.Globalization;
using System.Text.Json;

namespace UAssetExporter.BlueprintGraph;

/// <summary>
/// 蓝图 node-graph 语义 diff（Round-2 契约）。移植/收敛自 POC viewer 的 diff.js 统计口径：
/// - 图按 name 匹配（其次 graphGuid）；
/// - 节点按 nodeGuid 匹配（nodeGuid 缺失时退化为 exportName）；pin 用 (nodeGuid, pinGuid)；
/// - 连线按无向逻辑边（endpoint 对）去重后计 added/removed；
/// - 整图新增/删除只计节点数（与 POC viewer 一致，便于 HTML 报告头部统计自洽）。
/// 输出只填充冻结的 <see cref="GraphDiffSummary"/> 计数字段。
/// </summary>
public static class GraphDiffEngine
{
    private const int MaxWarnings = 200;

    /// <summary>比较两份 graph dump，返回冻结口径的 summary 计数。</summary>
    public static GraphDiffResult Compare(GraphDocument baseDoc, GraphDocument mineDoc, GraphDiffOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(baseDoc);
        ArgumentNullException.ThrowIfNull(mineDoc);
        options ??= new GraphDiffOptions();

        var result = new GraphDiffResult { Summary = new GraphDiffSummary() };
        var warnings = new List<GraphWarning>();
        result.Warnings = warnings;
        GraphDiffSummary summary = result.Summary;

        List<GraphInfo> baseGraphs = baseDoc.Graphs ?? new List<GraphInfo>();
        List<GraphInfo> mineGraphs = mineDoc.Graphs ?? new List<GraphInfo>();

        MatchGraphs(baseGraphs, mineGraphs, out List<(int BaseIndex, int MineIndex)> pairs,
            out List<int> unmatchedBase, out List<int> unmatchedMine);

        foreach (int baseIndex in unmatchedBase)
        {
            summary.GraphsRemoved++;
            summary.NodesRemoved += CountNodes(baseGraphs[baseIndex]);
        }

        foreach (int mineIndex in unmatchedMine)
        {
            summary.GraphsAdded++;
            summary.NodesAdded += CountNodes(mineGraphs[mineIndex]);
        }

        foreach (var pair in pairs)
        {
            DiffGraphPair(baseGraphs[pair.BaseIndex], mineGraphs[pair.MineIndex], options, summary, warnings);
        }

        if (warnings.Count > MaxWarnings)
        {
            int extra = warnings.Count - MaxWarnings;
            warnings.RemoveRange(MaxWarnings, warnings.Count - MaxWarnings);
            warnings.Add(new GraphWarning(ParseStages.GraphDiff,
                extra.ToString(CultureInfo.InvariantCulture) + " additional graph-diff warning(s) omitted"));
        }

        return result;
    }

    private static int CountNodes(GraphInfo graph)
    {
        return graph.Nodes?.Count ?? 0;
    }

    private static void DiffGraphPair(
        GraphInfo baseGraph,
        GraphInfo mineGraph,
        GraphDiffOptions options,
        GraphDiffSummary summary,
        List<GraphWarning> warnings)
    {
        string graphName = !string.IsNullOrEmpty(baseGraph.Name) ? baseGraph.Name : mineGraph.Name;
        List<GraphNode> baseNodes = baseGraph.Nodes ?? new List<GraphNode>();
        List<GraphNode> mineNodes = mineGraph.Nodes ?? new List<GraphNode>();

        MatchNodes(baseNodes, mineNodes, graphName, warnings, out List<(int BaseIndex, int MineIndex)> pairs,
            out List<int> unmatchedBase, out List<int> unmatchedMine);

        summary.NodesRemoved += unmatchedBase.Count;
        summary.NodesAdded += unmatchedMine.Count;

        // 连线键集合（无向逻辑边去重）。
        HashSet<string> baseEdgeKeys = CollectUndirectedEdgeKeys(baseGraph, graphName, "base", warnings);
        HashSet<string> mineEdgeKeys = CollectUndirectedEdgeKeys(mineGraph, graphName, "mine", warnings);

        foreach (string edgeKey in mineEdgeKeys)
        {
            if (!baseEdgeKeys.Contains(edgeKey)) summary.LinksAdded++;
        }

        foreach (string edgeKey in baseEdgeKeys)
        {
            if (!mineEdgeKeys.Contains(edgeKey)) summary.LinksRemoved++;
        }

        Dictionary<string, HashSet<string>> baseIncident = BuildIncidentMap(baseGraph);
        Dictionary<string, HashSet<string>> mineIncident = BuildIncidentMap(mineGraph);

        foreach (var pair in pairs)
        {
            GraphNode baseNode = baseNodes[pair.BaseIndex];
            GraphNode mineNode = mineNodes[pair.MineIndex];

            if (!options.IgnoreNodePositions && PositionDiffers(baseNode, mineNode))
            {
                summary.NodesPositionChanged++;
            }

            if (NodePropertiesDiffer(baseNode, mineNode, options))
            {
                summary.NodesPropertyChanged++;
            }

            DiffPinsOfPair(baseNode, mineNode, summary);

            string nodeKey = NodeKey(baseNode);
            bool linkChanged = false;
            HashSet<string>? baseSet = baseIncident.TryGetValue(nodeKey, out HashSet<string>? baseNodeSet) ? baseNodeSet : null;
            HashSet<string>? mineSet = mineIncident.TryGetValue(nodeKey, out HashSet<string>? mineNodeSet) ? mineNodeSet : null;
            if (baseSet != null && mineSet != null)
            {
                if (baseSet.Count != mineSet.Count)
                {
                    linkChanged = true;
                }
                else
                {
                    foreach (string key in baseSet)
                    {
                        if (!mineSet.Contains(key))
                        {
                            linkChanged = true;
                            break;
                        }
                    }
                }
            }
            else if (baseSet != null || mineSet != null)
            {
                linkChanged = true;
            }

            if (linkChanged) summary.NodesLinkChanged++;
        }
    }

    // ---- 匹配 ----

    private static string NodeKey(GraphNode node)
    {
        string guid = NormalizeGuid(node.NodeGuid);
        if (!string.IsNullOrEmpty(guid)) return "guid:" + guid;
        if (!string.IsNullOrEmpty(node.ExportName)) return "export:" + node.ExportName;
        return "object:" + node.ClassName;
    }

    private static void MatchNodes(
        List<GraphNode> baseNodes,
        List<GraphNode> mineNodes,
        string graphName,
        List<GraphWarning> warnings,
        out List<(int BaseIndex, int MineIndex)> pairs,
        out List<int> unmatchedBase,
        out List<int> unmatchedMine)
    {
        var pairsList = new List<(int BaseIndex, int MineIndex)>();
        var mineUsed = new bool[mineNodes.Count];
        var baseByKey = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
        var duplicateKeys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < baseNodes.Count; i++)
        {
            string key = NodeKey(baseNodes[i]);
            if (!baseByKey.TryGetValue(key, out Queue<int>? queue))
            {
                queue = new Queue<int>();
                baseByKey[key] = queue;
            }
            else
            {
                duplicateKeys.Add(key);
            }

            queue.Enqueue(i);
        }

        foreach (string duplicate in duplicateKeys.OrderBy(k => k, StringComparer.Ordinal).Take(10))
        {
            warnings.Add(new GraphWarning(ParseStages.GraphDiff,
                "graph '" + graphName + "' base 侧存在重复节点身份 " + duplicate + "；按出现顺序配对"));
        }

        for (int i = 0; i < mineNodes.Count; i++)
        {
            string key = NodeKey(mineNodes[i]);
            if (!baseByKey.TryGetValue(key, out Queue<int>? queue) || queue.Count == 0) continue;
            pairsList.Add((queue.Dequeue(), i));
            mineUsed[i] = true;
        }

        var unmatchedBaseList = new List<int>();
        var usedBase = new HashSet<int>();
        foreach (var pair in pairsList) usedBase.Add(pair.BaseIndex);
        for (int i = 0; i < baseNodes.Count; i++)
        {
            if (!usedBase.Contains(i)) unmatchedBaseList.Add(i);
        }

        var unmatchedMineList = new List<int>();
        for (int i = 0; i < mineNodes.Count; i++)
        {
            if (!mineUsed[i]) unmatchedMineList.Add(i);
        }

        pairsList.Sort((a, b) => a.BaseIndex.CompareTo(b.BaseIndex));
        pairs = pairsList;
        unmatchedBase = unmatchedBaseList;
        unmatchedMine = unmatchedMineList;
    }

    private static void MatchGraphs(
        List<GraphInfo> baseGraphs,
        List<GraphInfo> mineGraphs,
        out List<(int BaseIndex, int MineIndex)> pairs,
        out List<int> unmatchedBase,
        out List<int> unmatchedMine)
    {
        var pairsList = new List<(int BaseIndex, int MineIndex)>();
        var baseUsed = new bool[baseGraphs.Count];
        var mineUsed = new bool[mineGraphs.Count];

        // pass 1: name；pass 2: graphGuid。
        MatchGraphsPass(baseGraphs, mineGraphs, baseUsed, mineUsed, pairsList, graph => graph.Name);
        MatchGraphsPass(baseGraphs, mineGraphs, baseUsed, mineUsed, pairsList, graph => NormalizeGuid(graph.GraphGuid));

        var unmatchedBaseList = new List<int>();
        for (int i = 0; i < baseGraphs.Count; i++)
        {
            if (!baseUsed[i]) unmatchedBaseList.Add(i);
        }

        var unmatchedMineList = new List<int>();
        for (int i = 0; i < mineGraphs.Count; i++)
        {
            if (!mineUsed[i]) unmatchedMineList.Add(i);
        }

        pairsList.Sort((a, b) => a.BaseIndex.CompareTo(b.BaseIndex));
        pairs = pairsList;
        unmatchedBase = unmatchedBaseList;
        unmatchedMine = unmatchedMineList;
    }

    private static void MatchGraphsPass(
        List<GraphInfo> baseGraphs,
        List<GraphInfo> mineGraphs,
        bool[] baseUsed,
        bool[] mineUsed,
        List<(int BaseIndex, int MineIndex)> pairs,
        Func<GraphInfo, string> keySelector)
    {
        var baseByKey = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
        for (int i = 0; i < baseGraphs.Count; i++)
        {
            if (baseUsed[i]) continue;
            string key = keySelector(baseGraphs[i]);
            if (string.IsNullOrEmpty(key)) continue;
            if (!baseByKey.TryGetValue(key, out Queue<int>? queue))
            {
                queue = new Queue<int>();
                baseByKey[key] = queue;
            }

            queue.Enqueue(i);
        }

        if (baseByKey.Count == 0) return;
        for (int i = 0; i < mineGraphs.Count; i++)
        {
            if (mineUsed[i]) continue;
            string key = keySelector(mineGraphs[i]);
            if (string.IsNullOrEmpty(key)) continue;
            if (!baseByKey.TryGetValue(key, out Queue<int>? queue) || queue.Count == 0) continue;
            int baseIndex = queue.Dequeue();
            baseUsed[baseIndex] = true;
            mineUsed[i] = true;
            pairs.Add((baseIndex, i));
        }
    }

    // ---- 节点字段 / pin / 连线比较 ----

    private static bool PositionDiffers(GraphNode baseNode, GraphNode mineNode)
    {
        GraphPosition? basePosition = baseNode.Position;
        GraphPosition? minePosition = mineNode.Position;
        int baseX = basePosition?.X ?? 0;
        int baseY = basePosition?.Y ?? 0;
        int mineX = minePosition?.X ?? 0;
        int mineY = minePosition?.Y ?? 0;
        return baseX != mineX || baseY != mineY;
    }

    private static bool NodePropertiesDiffer(GraphNode baseNode, GraphNode mineNode, GraphDiffOptions options)
    {
        if (!string.Equals(baseNode.ClassName, mineNode.ClassName, StringComparison.Ordinal)) return true;
        if (!string.Equals(baseNode.ExportName, mineNode.ExportName, StringComparison.Ordinal)) return true;

        Dictionary<string, object?> baseProperties = baseNode.Properties ?? new Dictionary<string, object?>();
        Dictionary<string, object?> mineProperties = mineNode.Properties ?? new Dictionary<string, object?>();

        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string key in baseProperties.Keys) keys.Add(key);
        foreach (string key in mineProperties.Keys) keys.Add(key);

        foreach (string key in keys)
        {
            if (key == "NodePosX" || key == "NodePosY") continue;
            if (options.IgnoreComments && (key == "NodeComment" || key.StartsWith("NodeComment.", StringComparison.Ordinal))) continue;

            bool hasBase = baseProperties.TryGetValue(key, out object? baseValue);
            bool hasMine = mineProperties.TryGetValue(key, out object? mineValue);
            if (hasBase != hasMine) return true;
            if (!ValueEquals(baseValue, mineValue)) return true;
        }

        return false;
    }

    private static void DiffPinsOfPair(GraphNode baseNode, GraphNode mineNode, GraphDiffSummary summary)
    {
        List<GraphPin> basePins = baseNode.Pins ?? new List<GraphPin>();
        List<GraphPin> minePins = mineNode.Pins ?? new List<GraphPin>();

        var baseByKey = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
        for (int i = 0; i < basePins.Count; i++)
        {
            string key = PinKey(basePins[i]);
            if (!baseByKey.TryGetValue(key, out Queue<int>? queue))
            {
                queue = new Queue<int>();
                baseByKey[key] = queue;
            }

            queue.Enqueue(i);
        }

        var matchedBase = new bool[basePins.Count];
        var matchedMine = new bool[minePins.Count];
        int pinsChanged = 0;
        for (int i = 0; i < minePins.Count; i++)
        {
            string key = PinKey(minePins[i]);
            if (!baseByKey.TryGetValue(key, out Queue<int>? queue) || queue.Count == 0) continue;
            int baseIndex = queue.Dequeue();
            matchedBase[baseIndex] = true;
            matchedMine[i] = true;
            if (PinFieldsDiffer(basePins[baseIndex], minePins[i])) pinsChanged++;
        }

        int pinsAdded = 0;
        for (int i = 0; i < minePins.Count; i++)
        {
            if (!matchedMine[i]) pinsAdded++;
        }

        int pinsRemoved = 0;
        for (int i = 0; i < basePins.Count; i++)
        {
            if (!matchedBase[i]) pinsRemoved++;
        }

        summary.PinsAdded += pinsAdded;
        summary.PinsRemoved += pinsRemoved;
        summary.PinsChanged += pinsChanged;
        if (pinsAdded > 0 || pinsRemoved > 0 || pinsChanged > 0) summary.NodesPinChanged++;
    }

    private static string PinKey(GraphPin pin)
    {
        string guid = NormalizeGuid(pin.PinGuid);
        if (!string.IsNullOrEmpty(guid)) return "guid:" + guid;
        return "name:" + pin.Name + "|" + pin.Direction;
    }

    private static bool PinFieldsDiffer(GraphPin basePin, GraphPin minePin)
    {
        if (!string.Equals(basePin.Name, minePin.Name, StringComparison.Ordinal)) return true;
        if (!string.Equals(basePin.FriendlyName, minePin.FriendlyName, StringComparison.Ordinal)) return true;
        if (!string.Equals(basePin.Direction, minePin.Direction, StringComparison.Ordinal)) return true;
        if (!string.Equals(basePin.Category, minePin.Category, StringComparison.Ordinal)) return true;
        if (!string.Equals(basePin.SubCategory, minePin.SubCategory, StringComparison.Ordinal)) return true;
        if (!string.Equals(basePin.ContainerType, minePin.ContainerType, StringComparison.Ordinal)) return true;
        if (!string.Equals(basePin.DefaultValue, minePin.DefaultValue, StringComparison.Ordinal)) return true;
        if (!string.Equals(basePin.DefaultObject, minePin.DefaultObject, StringComparison.Ordinal)) return true;
        if (basePin.IsHidden != minePin.IsHidden) return true;
        if (basePin.IsNotConnectable != minePin.IsNotConnectable) return true;
        return false;
    }

    /// <summary>
    /// 收集一个 graph 的无向逻辑边 key 集合：key = 排序后的两个 endpoint
    /// （endpoint = 节点身份 + pin 身份）。目标节点不存在的悬空连线记 warning 并跳过。
    /// </summary>
    private static HashSet<string> CollectUndirectedEdgeKeys(GraphInfo graph, string graphName, string side, List<GraphWarning> warnings)
    {
        var edgeKeys = new HashSet<string>(StringComparer.Ordinal);
        List<GraphNode> nodes = graph.Nodes ?? new List<GraphNode>();

        var nodeKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (GraphNode node in nodes)
        {
            string guid = NormalizeGuid(node.NodeGuid);
            if (string.IsNullOrEmpty(guid)) continue;
            if (!nodeKeys.ContainsKey(guid)) nodeKeys[guid] = NodeKey(node);
        }

        foreach (GraphNode node in nodes)
        {
            List<GraphPin> pins = node.Pins ?? new List<GraphPin>();
            foreach (GraphPin pin in pins)
            {
                List<GraphPinLink> links = pin.Links ?? new List<GraphPinLink>();
                foreach (GraphPinLink link in links)
                {
                    string targetGuid = NormalizeGuid(link.NodeGuid);
                    if (string.IsNullOrEmpty(targetGuid) || !nodeKeys.TryGetValue(targetGuid, out string? targetNodeKey))
                    {
                        warnings.Add(new GraphWarning(ParseStages.GraphDiff,
                            "graph '" + graphName + "' " + side + " 侧 node '" + node.ExportName + "' pin '" + pin.Name +
                            "': 连线目标节点 " + link.NodeGuid + " 不存在，已跳过"));
                        continue;
                    }

                    string a = NodeKey(node) + "/" + PinIdentity(pin);
                    string b = targetNodeKey + "/" + PinIdentity(link.PinGuid);
                    string edgeKey = string.CompareOrdinal(a, b) <= 0 ? a + "\u0001" + b : b + "\u0001" + a;
                    edgeKeys.Add(edgeKey);
                }
            }
        }

        return edgeKeys;
    }

    private static Dictionary<string, HashSet<string>> BuildIncidentMap(GraphInfo graph)
    {
        var incident = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        List<GraphNode> nodes = graph.Nodes ?? new List<GraphNode>();

        var nodeKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (GraphNode node in nodes)
        {
            string guid = NormalizeGuid(node.NodeGuid);
            if (string.IsNullOrEmpty(guid)) continue;
            if (!nodeKeys.ContainsKey(guid)) nodeKeys[guid] = NodeKey(node);
        }

        foreach (GraphNode node in nodes)
        {
            string ownKey = NodeKey(node);
            List<GraphPin> pins = node.Pins ?? new List<GraphPin>();
            foreach (GraphPin pin in pins)
            {
                foreach (GraphPinLink link in pin.Links ?? new List<GraphPinLink>())
                {
                    string targetGuid = NormalizeGuid(link.NodeGuid);
                    if (string.IsNullOrEmpty(targetGuid) || !nodeKeys.TryGetValue(targetGuid, out string? targetNodeKey)) continue;
                    string a = ownKey + "/" + PinIdentity(pin);
                    string b = targetNodeKey + "/" + PinIdentity(link.PinGuid);
                    string edgeKey = string.CompareOrdinal(a, b) <= 0 ? a + "\u0001" + b : b + "\u0001" + a;
                    AddIncident(incident, ownKey, edgeKey);
                    AddIncident(incident, targetNodeKey, edgeKey);
                }
            }
        }

        return incident;
    }

    private static void AddIncident(Dictionary<string, HashSet<string>> incident, string nodeKey, string edgeKey)
    {
        if (!incident.TryGetValue(nodeKey, out HashSet<string>? set))
        {
            set = new HashSet<string>(StringComparer.Ordinal);
            incident[nodeKey] = set;
        }

        set.Add(edgeKey);
    }

    private static string PinIdentity(GraphPin pin)
    {
        string guid = NormalizeGuid(pin.PinGuid);
        return string.IsNullOrEmpty(guid) ? "name:" + pin.Name + "|" + pin.Direction : "guid:" + guid;
    }

    private static string PinIdentity(string pinGuid)
    {
        string guid = NormalizeGuid(pinGuid);
        return string.IsNullOrEmpty(guid) ? "guid:" : "guid:" + guid;
    }

    private static string NormalizeGuid(string? value)
    {
        return string.IsNullOrEmpty(value) ? string.Empty : value.Trim().ToLowerInvariant();
    }

    // ---- 属性值深比较（支持 JsonElement 与普通对象混用）----

    private static bool ValueEquals(object? baseValue, object? mineValue)
    {
        if (ReferenceEquals(baseValue, mineValue)) return true;
        if (baseValue is null || mineValue is null) return false;

        if (baseValue is string baseText || mineValue is string)
        {
            return string.Equals(
                baseValue as string ?? Convert.ToString(baseValue, CultureInfo.InvariantCulture),
                mineValue as string ?? Convert.ToString(mineValue, CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }

        if (baseValue is JsonElement baseElement && mineValue is JsonElement mineElement)
        {
            return JsonEquals(baseElement, mineElement);
        }

        try
        {
            JsonElement normalizedBase = ToElement(baseValue);
            JsonElement normalizedMine = ToElement(mineValue);
            return JsonEquals(normalizedBase, normalizedMine);
        }
        catch (Exception)
        {
            return baseValue.Equals(mineValue);
        }
    }

    /// <summary>JSON 结构深比较（.NET 8 无 JsonElement.DeepEquals；数值按数值比较）。</summary>
    private static bool JsonEquals(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind)
        {
            if (left.ValueKind == JsonValueKind.Number && right.ValueKind == JsonValueKind.Number)
            {
                return JsonNumberEquals(left, right);
            }

            return false;
        }

        switch (left.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var leftProperties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (JsonProperty property in left.EnumerateObject())
                {
                    leftProperties[property.Name] = property.Value;
                }

                int rightCount = 0;
                foreach (JsonProperty property in right.EnumerateObject())
                {
                    rightCount++;
                    if (!leftProperties.TryGetValue(property.Name, out JsonElement leftValue)) return false;
                    if (!JsonEquals(leftValue, property.Value)) return false;
                }

                return leftProperties.Count == rightCount;
            }

            case JsonValueKind.Array:
            {
                if (left.GetArrayLength() != right.GetArrayLength()) return false;
                using JsonElement.ArrayEnumerator leftEnumerator = left.EnumerateArray();
                using JsonElement.ArrayEnumerator rightEnumerator = right.EnumerateArray();
                while (leftEnumerator.MoveNext() && rightEnumerator.MoveNext())
                {
                    if (!JsonEquals(leftEnumerator.Current, rightEnumerator.Current)) return false;
                }

                return true;
            }

            case JsonValueKind.String:
                return string.Equals(left.GetString(), right.GetString(), StringComparison.Ordinal);

            case JsonValueKind.Number:
                return JsonNumberEquals(left, right);

            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return true;

            default:
                return left.GetRawText() == right.GetRawText();
        }
    }

    private static bool JsonNumberEquals(JsonElement left, JsonElement right)
    {
        if (left.TryGetInt64(out long leftInteger) && right.TryGetInt64(out long rightInteger))
        {
            return leftInteger == rightInteger;
        }

        try
        {
            return left.GetDecimal() == right.GetDecimal();
        }
        catch (Exception)
        {
            try
            {
                return left.GetDouble().Equals(right.GetDouble());
            }
            catch (Exception)
            {
                return left.GetRawText() == right.GetRawText();
            }
        }
    }

    private static JsonElement ToElement(object value)
    {
        if (value is JsonElement element) return element;
        return JsonSerializer.SerializeToElement(value, value.GetType(), GraphJson.Options);
    }
}