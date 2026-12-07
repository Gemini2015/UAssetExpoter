using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace UAssetExporter.BlueprintGraph;

/// <summary>
/// 蓝图 node-graph 语义 diff（Round-2 契约 + R1 噪声治理 + R2 节点匹配对齐）。
/// 移植/收敛自 POC viewer 的 diff.js 统计口径：
/// - 图按 name 匹配（其次 graphGuid）；
/// - 节点按前端 diff.js 一致的 4 趟匹配：nodeGuid → exportName → className+position → className+title
///   （每趟只对仍未匹配的节点配对；GUID 与导出名同时漂移时靠位置/标题兜底，不再产生伪 nodesAdded/Removed；
///   base 侧重复身份保留 warning，输出按 base 下标确定）；
/// - pin 按 pinGuid 匹配，失败后退化为 (name, direction)（与前端一致；GUID 漂移不再产生伪 pin 差异）；
/// - pin 字段分「语义字段」（name/direction/containerType/defaultValue/defaultObject，值做稳定归一化）
///   与「显示元数据」（friendlyName/isHidden/isNotConnectable，差异只计入噪声）；
/// - 连线按「匹配后的逻辑身份」（节点配对编号 + pin 配对编号）比较无向逻辑边，GUID 漂移不再产生
///   linksAdded/Removed；未匹配节点/悬空边维持原 warning 与计数口径；
/// - 节点 tagged property 中的 ExportName 是显示-only（不参与语义比较），位置差异仍计入原有计数字段；
/// - `CustomPinProperties` 这类数组性质按集合（稳定键排序后聚合、多重集）比较，元素重排不算差异。
/// 原有计数字段口径保持不变；R1 新增三个只读噪声计数（<see cref="GraphDiffSummary.NoisePositionOnly"/> 等），
/// 不参与 HasChanges/TotalChanges。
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

    // ---- 图/节点配对、pin 匹配的中间结构 ----

    private sealed class PinMatchInfo
    {
        /// <summary>base 侧 pin 下标 → pin 配对编号（-1 = 未匹配）。</summary>
        public int[] BasePairIds = Array.Empty<int>();

        /// <summary>mine 侧 pin 下标 → pin 配对编号（-1 = 未匹配）。</summary>
        public int[] MinePairIds = Array.Empty<int>();

        public int Added;
        public int Removed;

        /// <summary>语义字段发生变化的 pin 数。</summary>
        public int Changed;

        /// <summary>仅显示元数据不同（无语义差异、无增删）。</summary>
        public bool MetadataOnly;

        /// <summary>任意 pin 差异（增/删/语义/显示元数据）。</summary>
        public bool AnyDiff;
    }

    private sealed class DiffedNodePair
    {
        public int BaseIndex;
        public int MineIndex;
        public int PairId;
        public GraphNode BaseNode = null!;
        public GraphNode MineNode = null!;
        public bool PositionChanged;
        public bool PropertyChanged;
        public bool ExportNameDiffers;
        public PinMatchInfo Pins = null!;
    }

    private sealed class NodeIdentityMap
    {
        /// <summary>节点下标 → 跨版本可比较的逻辑身份（匹配对编号 或 侧内唯一身份）。</summary>
        public string[] LogicalKeyByNodeIndex = Array.Empty<string>();

        /// <summary>nodeGuid（归一化）→ 逻辑身份（重复 guid 取首个，与既有口径一致）。</summary>
        public Dictionary<string, string> LogicalKeyByGuid = new(StringComparer.Ordinal);

        /// <summary>nodeGuid（归一化）→ 节点下标（重复 guid 取首个）。</summary>
        public Dictionary<string, int> NodeIndexByGuid = new(StringComparer.Ordinal);
    }

    private sealed class GraphEdgeLayout
    {
        public HashSet<string> Edges = new(StringComparer.Ordinal);
        public Dictionary<string, HashSet<string>> Incident = new(StringComparer.Ordinal);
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

        // ---- 1) 匹配节点对：属性 / pin 语义与显示元数据 ----
        var diffedPairs = new List<DiffedNodePair>(pairs.Count);
        var pinMatchByBaseNodeIndex = new Dictionary<int, PinMatchInfo>();
        var pinMatchByMineNodeIndex = new Dictionary<int, PinMatchInfo>();
        for (int pairId = 0; pairId < pairs.Count; pairId++)
        {
            (int baseIndex, int mineIndex) = pairs[pairId];
            GraphNode baseNode = baseNodes[baseIndex];
            GraphNode mineNode = mineNodes[mineIndex];
            var diff = new DiffedNodePair
            {
                BaseIndex = baseIndex,
                MineIndex = mineIndex,
                PairId = pairId,
                BaseNode = baseNode,
                MineNode = mineNode,
                PositionChanged = !options.IgnoreNodePositions && PositionDiffers(baseNode, mineNode),
                PropertyChanged = NodePropertiesDiffer(baseNode, mineNode, options),
                ExportNameDiffers = !string.Equals(baseNode.ExportName, mineNode.ExportName, StringComparison.Ordinal),
                Pins = MatchAndComparePins(baseNode, mineNode),
            };
            diffedPairs.Add(diff);
            pinMatchByBaseNodeIndex[baseIndex] = diff.Pins;
            pinMatchByMineNodeIndex[mineIndex] = diff.Pins;
        }

        // ---- 2) 连线：匹配后的逻辑身份（节点配对编号 + pin 配对编号），GUID 漂移保持稳定 ----
        NodeIdentityMap baseIdentity = BuildNodeIdentityMap(baseNodes, pairs, isBase: true);
        NodeIdentityMap mineIdentity = BuildNodeIdentityMap(mineNodes, pairs, isBase: false);
        GraphEdgeLayout baseEdges = CollectGraphEdges(
            baseGraph, graphName, "base", isBase: true, baseIdentity, pinMatchByBaseNodeIndex, warnings);
        GraphEdgeLayout mineEdges = CollectGraphEdges(
            mineGraph, graphName, "mine", isBase: false, mineIdentity, pinMatchByMineNodeIndex, warnings);

        foreach (string edgeKey in mineEdges.Edges)
        {
            if (!baseEdges.Edges.Contains(edgeKey)) summary.LinksAdded++;
        }

        foreach (string edgeKey in baseEdges.Edges)
        {
            if (!mineEdges.Edges.Contains(edgeKey)) summary.LinksRemoved++;
        }

        // ---- 3) 汇总原有计数字段 + R1 噪声归因 ----
        foreach (DiffedNodePair diff in diffedPairs)
        {
            if (diff.PositionChanged) summary.NodesPositionChanged++;

            if (diff.PropertyChanged) summary.NodesPropertyChanged++;

            summary.PinsAdded += diff.Pins.Added;
            summary.PinsRemoved += diff.Pins.Removed;
            summary.PinsChanged += diff.Pins.Changed;
            bool pinSemanticChanged = diff.Pins.Added > 0 || diff.Pins.Removed > 0 || diff.Pins.Changed > 0;
            if (pinSemanticChanged) summary.NodesPinChanged++;

            string pairKey = PairKey(diff.PairId);
            bool linkChanged = HasIncidentChange(baseEdges.Incident, mineEdges.Incident, pairKey);
            if (linkChanged) summary.NodesLinkChanged++;

            // 噪声归因只统计「无任何真实语义差异」的匹配节点，且一个节点最多归入一类噪声。
            if (diff.PropertyChanged || pinSemanticChanged || linkChanged) continue;
            if (diff.PositionChanged)
            {
                // 仅位置漂移（显示-only 的 ExportName 差异允许同时存在）。
                summary.NoisePositionOnly++;
            }
            else if (diff.ExportNameDiffers && !diff.Pins.AnyDiff)
            {
                // 仅 ExportName 显示名不同，其余完全一致（含 pin 全部字段）。
                summary.NoiseNameOnly++;
            }
            else if (diff.Pins.MetadataOnly && !diff.ExportNameDiffers)
            {
                // 仅引脚显示元数据不同，无语义 pin 差异、无增删。
                summary.NoisePinMetadataOnly++;
            }
        }
    }

    // ---- 匹配 ----

    /// <summary>
    /// 节点匹配（与前端 tools/graph-viewer/src/diff.js 的 matchNodes 一致的多趟策略）：
    /// <list type="number">
    /// <item>nodeGuid（归一化小写；缺失不参与本趟）；</item>
    /// <item>exportName（K2Node_CallFunction_4 → _7 这类重存命名漂移）；</item>
    /// <item>className+position（GUID / 导出名同时漂移但节点类型与位置未变）；</item>
    /// <item>className+title（最后兜底，位置也漂移时按类型+标题配对）。</item>
    /// </list>
    /// 每趟只对仍未匹配的节点按 base 出现顺序配对（确定性输出）；base 侧重复身份保留 warning。
    /// </summary>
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
        var baseUsed = new bool[baseNodes.Count];
        var mineUsed = new bool[mineNodes.Count];
        var duplicateKeys = new SortedSet<string>(StringComparer.Ordinal);

        // 4 趟匹配：键为 null（空）时该节点不参与本趟。
        MatchNodesPass(baseNodes, mineNodes, baseUsed, mineUsed, pairsList, duplicateKeys,
            static node =>
            {
                string guid = NormalizeGuid(node.NodeGuid);
                return guid.Length == 0 ? null : "guid:" + guid;
            });
        MatchNodesPass(baseNodes, mineNodes, baseUsed, mineUsed, pairsList, duplicateKeys,
            static node => string.IsNullOrEmpty(node.ExportName) ? null : "export:" + node.ExportName);
        MatchNodesPass(baseNodes, mineNodes, baseUsed, mineUsed, pairsList, duplicateKeys,
            static node =>
            {
                if (string.IsNullOrEmpty(node.ClassName)) return null;
                var position = node.Position;
                return "classpos:" + node.ClassName + "@" +
                       (position?.X ?? 0).ToString(CultureInfo.InvariantCulture) + "," +
                       (position?.Y ?? 0).ToString(CultureInfo.InvariantCulture);
            });
        MatchNodesPass(baseNodes, mineNodes, baseUsed, mineUsed, pairsList, duplicateKeys,
            static node =>
            {
                if (string.IsNullOrEmpty(node.ClassName) || string.IsNullOrEmpty(node.Title)) return null;
                return "classtitle:" + node.ClassName + "#" + node.Title;
            });

        foreach (string duplicate in duplicateKeys.Take(10))
        {
            warnings.Add(new GraphWarning(ParseStages.GraphDiff,
                "graph '" + graphName + "' base 侧存在重复节点身份 " + duplicate + "；按出现顺序配对"));
        }

        var unmatchedBaseList = new List<int>();
        for (int i = 0; i < baseNodes.Count; i++)
        {
            if (!baseUsed[i]) unmatchedBaseList.Add(i);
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

    /// <summary>
    /// 单趟节点配对：把 base 侧未匹配节点按 key 分桶（出现顺序），再按 mine 顺序为每个未匹配节点
    /// 取同 key 的最早 base 节点。key 为 null/空表示该节点本趟不参与。base 侧重复 key 记入 warning 集合。
    /// </summary>
    private static void MatchNodesPass(
        List<GraphNode> baseNodes,
        List<GraphNode> mineNodes,
        bool[] baseUsed,
        bool[] mineUsed,
        List<(int BaseIndex, int MineIndex)> pairs,
        SortedSet<string> duplicateKeys,
        Func<GraphNode, string?> keySelector)
    {
        var baseByKey = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
        for (int i = 0; i < baseNodes.Count; i++)
        {
            if (baseUsed[i]) continue;
            string? key = keySelector(baseNodes[i]);
            if (string.IsNullOrEmpty(key)) continue;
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

        if (baseByKey.Count == 0) return;
        for (int i = 0; i < mineNodes.Count; i++)
        {
            if (mineUsed[i]) continue;
            string? key = keySelector(mineNodes[i]);
            if (string.IsNullOrEmpty(key)) continue;
            if (!baseByKey.TryGetValue(key, out Queue<int>? queue) || queue.Count == 0) continue;
            int baseIndex = queue.Dequeue();
            baseUsed[baseIndex] = true;
            mineUsed[i] = true;
            pairs.Add((baseIndex, i));
        }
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

    // ---- 节点字段 ----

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
        // ExportName 是导出表对象名（K2Node_CallFunction_4 → _7），重存会漂移；display-only，不参与语义比较。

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

            // CustomPinProperties 等 pin 配置数组按集合比较：元素重排不算差异，增删元素仍是真实差异。
            if (IsPinPropertiesCollectionKey(key))
            {
                if (!PinPropertiesCollectionEquals(baseValue, mineValue)) return true;
                continue;
            }

            if (!ValueEquals(baseValue, mineValue)) return true;
        }

        return false;
    }

    private static bool IsPinPropertiesCollectionKey(string key)
    {
        return string.Equals(key, "CustomPinProperties", StringComparison.Ordinal)
               || key.EndsWith(".CustomPinProperties", StringComparison.Ordinal);
    }

    // ---- pin 匹配与字段比较 ----

    private static PinMatchInfo MatchAndComparePins(GraphNode baseNode, GraphNode mineNode)
    {
        List<GraphPin> basePins = baseNode.Pins ?? new List<GraphPin>();
        List<GraphPin> minePins = mineNode.Pins ?? new List<GraphPin>();

        var info = new PinMatchInfo
        {
            BasePairIds = CreateFilled(basePins.Count, -1),
            MinePairIds = CreateFilled(minePins.Count, -1),
        };

        var baseUsed = new bool[basePins.Count];
        var mineUsed = new bool[minePins.Count];
        var matchedPairs = new List<(int BaseIndex, int MineIndex)>();
        int nextPairId = 0;

        // pass 1: pinGuid（GUID 稳定时语义最强）。
        var baseByGuid = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
        for (int i = 0; i < basePins.Count; i++)
        {
            string guid = NormalizeGuid(basePins[i].PinGuid);
            if (guid.Length == 0) continue;
            if (!baseByGuid.TryGetValue(guid, out Queue<int>? queue))
            {
                queue = new Queue<int>();
                baseByGuid[guid] = queue;
            }

            queue.Enqueue(i);
        }

        for (int j = 0; j < minePins.Count; j++)
        {
            string guid = NormalizeGuid(minePins[j].PinGuid);
            if (guid.Length == 0) continue;
            if (!baseByGuid.TryGetValue(guid, out Queue<int>? queue) || queue.Count == 0) continue;
            int i = queue.Dequeue();
            baseUsed[i] = true;
            mineUsed[j] = true;
            info.BasePairIds[i] = nextPairId;
            info.MinePairIds[j] = nextPairId;
            matchedPairs.Add((i, j));
            nextPairId++;
        }

        // pass 2: name + direction fallback（GUID 漂移时保持语义身份，与前端一致）。
        var baseByNameDirection = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
        for (int i = 0; i < basePins.Count; i++)
        {
            if (baseUsed[i]) continue;
            string key = PinNameDirectionKey(basePins[i]);
            if (!baseByNameDirection.TryGetValue(key, out Queue<int>? queue))
            {
                queue = new Queue<int>();
                baseByNameDirection[key] = queue;
            }

            queue.Enqueue(i);
        }

        for (int j = 0; j < minePins.Count; j++)
        {
            if (mineUsed[j]) continue;
            string key = PinNameDirectionKey(minePins[j]);
            if (!baseByNameDirection.TryGetValue(key, out Queue<int>? queue) || queue.Count == 0) continue;
            int i = queue.Dequeue();
            baseUsed[i] = true;
            mineUsed[j] = true;
            info.BasePairIds[i] = nextPairId;
            info.MinePairIds[j] = nextPairId;
            matchedPairs.Add((i, j));
            nextPairId++;
        }

        int metadataDiffs = 0;
        foreach ((int baseIndex, int mineIndex) in matchedPairs)
        {
            if (PinSemanticFieldsDiffer(basePins[baseIndex], minePins[mineIndex])) info.Changed++;
            if (PinDisplayFieldsDiffer(basePins[baseIndex], minePins[mineIndex])) metadataDiffs++;
        }

        info.Added = minePins.Count - matchedPairs.Count;
        info.Removed = basePins.Count - matchedPairs.Count;
        info.MetadataOnly = metadataDiffs > 0 && info.Changed == 0 && info.Added == 0 && info.Removed == 0;
        info.AnyDiff = info.Added > 0 || info.Removed > 0 || info.Changed > 0 || metadataDiffs > 0;
        return info;
    }

    private static int[] CreateFilled(int count, int value)
    {
        var array = new int[count];
        for (int i = 0; i < count; i++) array[i] = value;
        return array;
    }

    private static string PinNameDirectionKey(GraphPin pin)
    {
        return pin.Name + "\u0001" + pin.Direction;
    }

    /// <summary>pin 语义字段：name/direction/category/subCategory/containerType/defaultValue/defaultObject（值做稳定归一化后比较）。</summary>
    private static bool PinSemanticFieldsDiffer(GraphPin basePin, GraphPin minePin)
    {
        if (!string.Equals(basePin.Name, minePin.Name, StringComparison.Ordinal)) return true;
        if (!string.Equals(basePin.Direction, minePin.Direction, StringComparison.Ordinal)) return true;
        // Category/SubCategory 来自 UEdGraphPin.PinType（exec/object/bool/float/struct 等类型类别），是类型语义的一部分。
        if (!string.Equals(basePin.Category, minePin.Category, StringComparison.Ordinal)) return true;
        if (!string.Equals(basePin.SubCategory, minePin.SubCategory, StringComparison.Ordinal)) return true;
        if (!string.Equals(basePin.ContainerType, minePin.ContainerType, StringComparison.Ordinal)) return true;
        if (!NormalizedPinValueEquals(basePin.DefaultValue, minePin.DefaultValue)) return true;
        if (!NormalizedPinValueEquals(basePin.DefaultObject, minePin.DefaultObject)) return true;
        return false;
    }

    /// <summary>pin 显示元数据：差异不构成语义 pinChanged，只计入噪声归因。</summary>
    private static bool PinDisplayFieldsDiffer(GraphPin basePin, GraphPin minePin)
    {
        if (!string.Equals(basePin.FriendlyName, minePin.FriendlyName, StringComparison.Ordinal)) return true;
        if (basePin.IsHidden != minePin.IsHidden) return true;
        if (basePin.IsNotConnectable != minePin.IsNotConnectable) return true;
        return false;
    }

    private static bool NormalizedPinValueEquals(string? baseValue, string? mineValue)
    {
        return string.Equals(NormalizePinValue(baseValue), NormalizePinValue(mineValue), StringComparison.Ordinal);
    }

    /// <summary>
    /// pin 值归一化：
    /// - null / "" / "None" 等价为空（defaultValue 与 defaultObject 都适用）；
    /// - 纯数值文本按数值归一等价（"0"=="0.000000"、"1.0"=="1"、"1e3"=="1000"）。
    /// 归一化失败（非数值文本）时保留原文比较。
    /// </summary>
    private static string NormalizePinValue(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        string trimmed = value.Trim();
        if (trimmed.Length == 0 || string.Equals(trimmed, "None", StringComparison.Ordinal)) return string.Empty;
        if (decimal.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number))
        {
            return number.ToString("G29", CultureInfo.InvariantCulture);
        }

        return value;
    }

    // ---- 连线：匹配后的逻辑身份 ----

    private static NodeIdentityMap BuildNodeIdentityMap(
        List<GraphNode> nodes,
        List<(int BaseIndex, int MineIndex)> pairs,
        bool isBase)
    {
        string side = isBase ? "base" : "mine";
        var identity = new NodeIdentityMap
        {
            LogicalKeyByNodeIndex = new string[nodes.Count],
            LogicalKeyByGuid = new Dictionary<string, string>(StringComparer.Ordinal),
            NodeIndexByGuid = new Dictionary<string, int>(StringComparer.Ordinal),
        };

        for (int i = 0; i < nodes.Count; i++)
        {
            identity.LogicalKeyByNodeIndex[i] = side + ":u:" + i.ToString(CultureInfo.InvariantCulture);
        }

        for (int pairId = 0; pairId < pairs.Count; pairId++)
        {
            int nodeIndex = isBase ? pairs[pairId].BaseIndex : pairs[pairId].MineIndex;
            if (nodeIndex >= 0 && nodeIndex < nodes.Count)
            {
                identity.LogicalKeyByNodeIndex[nodeIndex] = PairKey(pairId);
            }
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            string guid = NormalizeGuid(nodes[i].NodeGuid);
            if (guid.Length == 0) continue;
            if (identity.LogicalKeyByGuid.ContainsKey(guid)) continue;
            identity.LogicalKeyByGuid[guid] = identity.LogicalKeyByNodeIndex[i];
            identity.NodeIndexByGuid[guid] = i;
        }

        return identity;
    }

    /// <summary>匹配对编号：base/mine 两侧同一对节点/引脚使用相同编号，作为跨版本稳定身份。</summary>
    private static string PairKey(int pairId)
    {
        return "pair:" + pairId.ToString(CultureInfo.InvariantCulture);
    }

    private static string PinPairKey(int pinPairId)
    {
        return "pinpair:" + pinPairId.ToString(CultureInfo.InvariantCulture);
    }

    private static GraphEdgeLayout CollectGraphEdges(
        GraphInfo graph,
        string graphName,
        string side,
        bool isBase,
        NodeIdentityMap identity,
        IReadOnlyDictionary<int, PinMatchInfo> pinMatchByNodeIndex,
        List<GraphWarning> warnings)
    {
        var layout = new GraphEdgeLayout();
        List<GraphNode> nodes = graph.Nodes ?? new List<GraphNode>();

        // 目标节点的 pinGuid → pin 下标（解析连线目标 pin 的逻辑身份用；重复 guid 取首个）。
        var pinIndexByGuidByNode = new Dictionary<int, Dictionary<string, int>>();
        for (int nodeIndex = 0; nodeIndex < nodes.Count; nodeIndex++)
        {
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            List<GraphPin> pins = nodes[nodeIndex].Pins ?? new List<GraphPin>();
            for (int pinIndex = 0; pinIndex < pins.Count; pinIndex++)
            {
                string guid = NormalizeGuid(pins[pinIndex].PinGuid);
                if (guid.Length == 0) continue;
                if (!map.ContainsKey(guid)) map[guid] = pinIndex;
            }

            pinIndexByGuidByNode[nodeIndex] = map;
        }

        for (int nodeIndex = 0; nodeIndex < nodes.Count; nodeIndex++)
        {
            GraphNode node = nodes[nodeIndex];
            string ownNodeKey = identity.LogicalKeyByNodeIndex[nodeIndex];
            pinMatchByNodeIndex.TryGetValue(nodeIndex, out PinMatchInfo? pinMatch);
            List<GraphPin> pins = node.Pins ?? new List<GraphPin>();
            for (int pinIndex = 0; pinIndex < pins.Count; pinIndex++)
            {
                GraphPin pin = pins[pinIndex];
                string ownPinKey = ResolveOwnPinKey(pin, pinIndex, pinMatch, isBase, side);
                foreach (GraphPinLink link in pin.Links ?? new List<GraphPinLink>())
                {
                    string targetGuid = NormalizeGuid(link.NodeGuid);
                    if (targetGuid.Length == 0 || !identity.LogicalKeyByGuid.TryGetValue(targetGuid, out string? targetNodeKey))
                    {
                        warnings.Add(new GraphWarning(ParseStages.GraphDiff,
                            "graph '" + graphName + "' " + side + " 侧 node '" + node.ExportName + "' pin '" + pin.Name +
                            "': 连线目标节点 " + link.NodeGuid + " 不存在，已跳过"));
                        continue;
                    }

                    string targetPinKey = ResolveTargetPinKey(
                        link, targetGuid, isBase, side, identity, pinIndexByGuidByNode, pinMatchByNodeIndex);
                    string a = ownNodeKey + "/" + ownPinKey;
                    string b = targetNodeKey + "/" + targetPinKey;
                    string edgeKey = string.CompareOrdinal(a, b) <= 0 ? a + "\u0001" + b : b + "\u0001" + a;
                    layout.Edges.Add(edgeKey);
                    AddIncident(layout.Incident, ownNodeKey, edgeKey);
                    AddIncident(layout.Incident, targetNodeKey, edgeKey);
                }
            }
        }

        return layout;
    }

    private static string ResolveOwnPinKey(GraphPin pin, int pinIndex, PinMatchInfo? pinMatch, bool isBase, string side)
    {
        if (pinMatch != null)
        {
            int pairId = isBase ? pinMatch.BasePairIds[pinIndex] : pinMatch.MinePairIds[pinIndex];
            if (pairId >= 0) return PinPairKey(pairId);
        }

        // 未匹配 pin：用侧内原始身份（确保跨侧不会误配；增删 pin 的连线仍按真实变化计数）。
        return side + ":raw:" + RawPinIdentity(pin);
    }

    private static string ResolveTargetPinKey(
        GraphPinLink link,
        string targetGuid,
        bool isBase,
        string side,
        NodeIdentityMap identity,
        Dictionary<int, Dictionary<string, int>> pinIndexByGuidByNode,
        IReadOnlyDictionary<int, PinMatchInfo> pinMatchByNodeIndex)
    {
        if (identity.NodeIndexByGuid.TryGetValue(targetGuid, out int targetNodeIndex)
            && pinIndexByGuidByNode.TryGetValue(targetNodeIndex, out Dictionary<string, int>? pinIndexByGuid)
            && pinIndexByGuid.TryGetValue(NormalizeGuid(link.PinGuid), out int targetPinIndex)
            && pinMatchByNodeIndex.TryGetValue(targetNodeIndex, out PinMatchInfo? targetPinMatch))
        {
            int pairId = isBase ? targetPinMatch.BasePairIds[targetPinIndex] : targetPinMatch.MinePairIds[targetPinIndex];
            if (pairId >= 0) return PinPairKey(pairId);
        }

        return side + ":raw:guid:" + NormalizeGuid(link.PinGuid);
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

    private static bool HasIncidentChange(
        Dictionary<string, HashSet<string>> baseIncident,
        Dictionary<string, HashSet<string>> mineIncident,
        string pairKey)
    {
        bool hasBase = baseIncident.TryGetValue(pairKey, out HashSet<string>? baseSet);
        bool hasMine = mineIncident.TryGetValue(pairKey, out HashSet<string>? mineSet);
        if (!hasBase && !hasMine) return false;
        if (hasBase != hasMine) return true;
        if (baseSet!.Count != mineSet!.Count) return true;
        foreach (string edgeKey in baseSet)
        {
            if (!mineSet.Contains(edgeKey)) return true;
        }

        return false;
    }

    private static string RawPinIdentity(GraphPin pin)
    {
        string guid = NormalizeGuid(pin.PinGuid);
        return string.IsNullOrEmpty(guid) ? "name:" + pin.Name + "|" + pin.Direction : "guid:" + guid;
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

    // ---- CustomPinProperties 等 pin 配置数组：按集合比较 ----

    /// <summary>
    /// 数组性质按「集合」比较：把每个元素归一化为稳定 JSON 文本（对象键排序、数值归一），
    /// 排序后逐项比较（多重集：重复元素数量也算差异）。元素重排不产生伪差异。
    /// </summary>
    private static bool PinPropertiesCollectionEquals(object? baseValue, object? mineValue)
    {
        if (baseValue is null || mineValue is null) return ValueEquals(baseValue, mineValue);
        if (!TryCollectElements(baseValue, out List<JsonElement> baseElements)
            || !TryCollectElements(mineValue, out List<JsonElement> mineElements))
        {
            // 非数组形态（如单个 struct/字典）：退回通用深比较，避免改变既有口径。
            return ValueEquals(baseValue, mineValue);
        }

        if (baseElements.Count != mineElements.Count) return false;

        var baseCanonical = new List<string>(baseElements.Count);
        var mineCanonical = new List<string>(mineElements.Count);
        foreach (JsonElement element in baseElements) baseCanonical.Add(CanonicalJson(element));
        foreach (JsonElement element in mineElements) mineCanonical.Add(CanonicalJson(element));
        baseCanonical.Sort(StringComparer.Ordinal);
        mineCanonical.Sort(StringComparer.Ordinal);
        for (int i = 0; i < baseCanonical.Count; i++)
        {
            if (!string.Equals(baseCanonical[i], mineCanonical[i], StringComparison.Ordinal)) return false;
        }

        return true;
    }

    private static bool TryCollectElements(object value, out List<JsonElement> elements)
    {
        elements = new List<JsonElement>();
        if (value is JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Array) return false;
            foreach (JsonElement item in element.EnumerateArray()) elements.Add(item.Clone());
            return true;
        }

        if (value is IList list)
        {
            foreach (object? item in list)
            {
                try
                {
                    elements.Add(ToElement(item));
                }
                catch (Exception)
                {
                    elements.Clear();
                    return false;
                }
            }

            return true;
        }

        return false;
    }

    private static string CanonicalJson(JsonElement element)
    {
        var builder = new StringBuilder();
        WriteCanonicalJson(element, builder);
        return builder.ToString();
    }

    private static void WriteCanonicalJson(JsonElement element, StringBuilder builder)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var properties = element.EnumerateObject()
                    .OrderBy(property => property.Name, StringComparer.Ordinal)
                    .ToList();
                builder.Append('{');
                for (int i = 0; i < properties.Count; i++)
                {
                    if (i > 0) builder.Append(',');
                    AppendJsonString(builder, properties[i].Name);
                    builder.Append(':');
                    WriteCanonicalJson(properties[i].Value, builder);
                }

                builder.Append('}');
                break;
            }

            case JsonValueKind.Array:
            {
                builder.Append('[');
                int index = 0;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (index++ > 0) builder.Append(',');
                    WriteCanonicalJson(item, builder);
                }

                builder.Append(']');
                break;
            }

            case JsonValueKind.String:
                AppendJsonString(builder, element.GetString() ?? string.Empty);
                break;

            case JsonValueKind.Number:
                builder.Append(CanonicalNumberText(element));
                break;

            case JsonValueKind.True:
                builder.Append("true");
                break;

            case JsonValueKind.False:
                builder.Append("false");
                break;

            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                builder.Append("null");
                break;

            default:
                builder.Append(element.GetRawText());
                break;
        }
    }

    private static string CanonicalNumberText(JsonElement element)
    {
        if (element.TryGetInt64(out long integer)) return integer.ToString(CultureInfo.InvariantCulture);
        if (element.TryGetDecimal(out decimal number)) return number.ToString("G29", CultureInfo.InvariantCulture);
        if (element.TryGetDouble(out double floating)) return floating.ToString("R", CultureInfo.InvariantCulture);
        return element.GetRawText();
    }

    private static void AppendJsonString(StringBuilder builder, string value)
    {
        builder.Append('"');
        builder.Append(JsonEncodedText.Encode(value).Value);
        builder.Append('"');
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

    private static JsonElement ToElement(object? value)
    {
        if (value is JsonElement element) return element;
        if (value is null) return JsonSerializer.SerializeToElement<object?>(null, GraphJson.Options);
        return JsonSerializer.SerializeToElement(value, value.GetType(), GraphJson.Options);
    }
}