using System.Globalization;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;
using UAssetExporter.BlueprintGraph;

namespace UAssetExporter.AnimGraph;

/// <summary>动画状态机语义提取结果。</summary>
internal sealed class AnimStateMachineExtractionResult
{
    /// <summary>按导出表顺序排列的状态机语义（字典/列表树，可直接进导出树并走通用 DiffEngine）。</summary>
    public List<Dictionary<string, object?>> StateMachines { get; } = new();

    /// <summary>降级警告（单节点/单图解码失败时记录，绝不抛出）。</summary>
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// ABP（AnimBlueprint）动画状态机语义提取。
/// <para>
/// 输入是已加载的 <see cref="UAsset"/>，输出一棵面向 diff 的字典/列表树：
/// 状态机（机器名 / 初始状态 / 状态列表 / from→to 过渡 / 过渡规则节点摘要 / 状态绑定的动画节点 / 位置 / ErrorMsg）。
/// 数据全部来自编辑器保存的 tagged properties 与节点 Extras 里的 UEdGraphPin 块，不输出 raw 字节。
/// </para>
/// <para>
/// 为什么单独做这个语义节：动画状态机的连线（from→to 拓扑）只存在于节点 Extras，节点类也不在
/// 蓝图 K2Node 体系里，因此既有增量导出只能看到 "ExtrasHash changed" 噪声。把状态机拓扑语义化后，
/// 通用 DiffEngine（console/text/json/html）在默认精简模式下即可直接看到人可读的过渡/连线变化。
/// </para>
/// <para>契约：任何单个节点/图的解码失败只记录 warning，绝不抛出（fail-closed）。</para>
/// </summary>
internal static class AnimStateMachineExtractor
{
    private const string AnimStateNodeClass = "AnimStateNode";
    private const string AnimStateTransitionNodeClass = "AnimStateTransitionNode";
    private const string AnimStateAliasNodeClass = "AnimStateAliasNode";
    private const string AnimStateEntryNodeClass = "AnimStateEntryNode";
    private const string AnimationGraphNodePrefix = "AnimGraphNode_";

    /// <summary>提取一份资产里的全部状态机语义。</summary>
    public static AnimStateMachineExtractionResult Extract(UAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var result = new AnimStateMachineExtractionResult();
        try
        {
            new ExtractionContext(asset, result.Warnings).Run(result);
        }
        catch (Exception exception)
        {
            // 入口处兜底：导出器调用方不能因为状态机语义提取失败而失败。
            result.Warnings.Add("state-machine extraction failed: " + Describe(exception));
        }

        return result;
    }

    private static string Describe(Exception exception)
    {
        var builder = new System.Text.StringBuilder(exception.GetType().Name);
        builder.Append(": ").Append(exception.Message);
        Exception? inner = exception.InnerException;
        int guard = 0;
        while (inner != null && guard++ < 8)
        {
            builder.Append(" -> ").Append(inner.GetType().Name).Append(": ").Append(inner.Message);
            inner = inner.InnerException;
        }

        return builder.ToString();
    }

    /// <summary>一次提取的上下文（导出表索引 / 类名 / 名称解析 / 版本门控）。</summary>
    private sealed class ExtractionContext
    {
        private readonly UAsset _asset;
        private readonly List<string> _warnings;
        private readonly Export?[] _exports;
        private readonly string[] _classNames;
        private readonly string[] _names;
        private readonly AssetReferenceResolver _references;
        private readonly VersionGates _gates;

        /// <summary>生成类 BakedStateMachines 的机名 → 初始状态名（仅当状态机图 Entry 连线缺失时作为兜底）。</summary>
        private readonly Dictionary<string, string> _bakedInitialStateByMachine = new(StringComparer.Ordinal);

        public ExtractionContext(UAsset asset, List<string> warnings)
        {
            _asset = asset;
            _warnings = warnings;
            _exports = (asset.Exports ?? new List<Export>()).ToArray();
            _classNames = new string[_exports.Length];
            _names = new string[_exports.Length];
            _references = new AssetReferenceResolver(asset);
            for (int i = 0; i < _exports.Length; i++)
            {
                Export? export = _exports[i];
                if (export == null)
                {
                    _classNames[i] = "Unknown";
                    _names[i] = string.Empty;
                    continue;
                }

                _classNames[i] = SafeClassName(export);
                _names[i] = SafeExportName(export);
            }

            _gates = VersionGates.FromAsset(asset);
        }

        public void Run(AnimStateMachineExtractionResult result)
        {
            ReadBakedStateMachines();

            for (int i = 0; i < _exports.Length; i++)
            {
                if (!_classNames[i].EndsWith("StateMachineGraph", StringComparison.Ordinal)) continue;
                try
                {
                    Dictionary<string, object?>? machine = ExtractMachine(i);
                    if (machine != null) result.StateMachines.Add(machine);
                }
                catch (Exception exception)
                {
                    Warn("state machine graph '" + _names[i] + "': " + Describe(exception));
                }
            }
        }

        // ---- 单台状态机 ----

        private Dictionary<string, object?>? ExtractMachine(int graphIndex)
        {
            if (_exports[graphIndex] is not NormalExport graphExport || graphExport.Data == null)
            {
                Warn("state machine graph '" + _names[graphIndex] + "': 不是带 tagged properties 的 NormalExport，已跳过");
                return null;
            }

            IList<PropertyData> graphData = graphExport.Data;
            string machineName = _names[graphIndex];
            List<int> nodeIndices = ReadObjectIndexArray(graphData, "Nodes") ?? new List<int>();

            // 第一遍：状态节点 → 状态名（BoundGraph 名），别名节点 → 别名信息。
            var stateNameByNode = new Dictionary<int, string>();
            var aliasByNode = new Dictionary<int, AliasInfo>();
            foreach (int nodeIndex in nodeIndices)
            {
                if (!IsValidExportIndex(nodeIndex)) continue;
                try
                {
                    if (_classNames[nodeIndex] == AnimStateNodeClass)
                    {
                        string stateName = ReadBoundGraphName(nodeIndex);
                        if (!string.IsNullOrEmpty(stateName)) stateNameByNode[nodeIndex] = stateName;
                    }
                    else if (_classNames[nodeIndex] == AnimStateAliasNodeClass)
                    {
                        aliasByNode[nodeIndex] = ReadAlias(nodeIndex);
                    }
                }
                catch (Exception exception)
                {
                    Warn("state machine '" + machineName + "' node '" + _names[nodeIndex] + "': " + Describe(exception));
                }
            }

            var machine = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Name"] = machineName,
                ["Class"] = _classNames[graphIndex],
            };

            AddStructGuid(machine, "GraphGuid", graphData, "GraphGuid");
            AddOwnerAnimGraphNode(machine, graphData, machineName);
            AddEntryNode(machine, graphData, stateNameByNode, aliasByNode, machineName);

            var states = new List<Dictionary<string, object?>>();
            foreach (int nodeIndex in nodeIndices)
            {
                if (!IsValidExportIndex(nodeIndex) || _classNames[nodeIndex] != AnimStateNodeClass) continue;
                try
                {
                    states.Add(BuildStateEntry(nodeIndex, stateNameByNode));
                }
                catch (Exception exception)
                {
                    Warn("state machine '" + machineName + "' state node '" + _names[nodeIndex] + "': " + Describe(exception));
                }
            }

            if (states.Count > 0) machine["States"] = states;

            var transitions = new List<Dictionary<string, object?>>();
            foreach (int nodeIndex in nodeIndices)
            {
                if (!IsValidExportIndex(nodeIndex) || _classNames[nodeIndex] != AnimStateTransitionNodeClass) continue;
                try
                {
                    transitions.Add(BuildTransitionEntry(nodeIndex, stateNameByNode, aliasByNode, machineName));
                }
                catch (Exception exception)
                {
                    Warn("state machine '" + machineName + "' transition node '" + _names[nodeIndex] + "': " + Describe(exception));
                }
            }

            if (transitions.Count > 0) machine["Transitions"] = transitions;

            var aliases = new List<Dictionary<string, object?>>();
            foreach (int nodeIndex in nodeIndices)
            {
                if (!IsValidExportIndex(nodeIndex) || _classNames[nodeIndex] != AnimStateAliasNodeClass) continue;
                try
                {
                    aliases.Add(BuildAliasEntry(nodeIndex, aliasByNode, stateNameByNode));
                }
                catch (Exception exception)
                {
                    Warn("state machine '" + machineName + "' alias node '" + _names[nodeIndex] + "': " + Describe(exception));
                }
            }

            if (aliases.Count > 0) machine["Aliases"] = aliases;

            return machine;
        }

        private void AddOwnerAnimGraphNode(Dictionary<string, object?> machine, IList<PropertyData> graphData, string machineName)
        {
            int ownerIndex = ReadObjectExportIndex(graphData, "OwnerAnimGraphNode");
            if (!IsValidExportIndex(ownerIndex)) return;

            machine["Node"] = _names[ownerIndex];
            IList<PropertyData>? ownerData = DataOf(ownerIndex);
            if (ownerData == null) return;

            string nodeGuid = ReadStructGuid(ownerData, "NodeGuid", "NodeGuid");
            if (nodeGuid.Length > 0) machine["NodeGuid"] = nodeGuid;
            AddIntIfPresent(machine, "NodePosX", ownerData, "NodePosX");
            AddIntIfPresent(machine, "NodePosY", ownerData, "NodePosY");
            AddErrorInfo(machine, ownerData);
        }

        private void AddEntryNode(
            Dictionary<string, object?> machine,
            IList<PropertyData> graphData,
            Dictionary<int, string> stateNameByNode,
            Dictionary<int, AliasInfo> aliasByNode,
            string machineName)
        {
            int entryIndex = ReadObjectExportIndex(graphData, "EntryNode");
            if (!IsValidExportIndex(entryIndex)) return;

            machine["EntryNode"] = _names[entryIndex];
            IList<PropertyData>? entryData = DataOf(entryIndex);
            if (entryData != null) AddErrorInfo(machine, entryData);

            // Entry 节点的输出引脚（Pins[0]）连到初始状态；未连线时退回生成类的 BakedStateMachines.InitialState。
            string entryState = string.Empty;
            PinData[] pins = DecodePins(entryIndex);
            if (pins.Length > 0)
            {
                int targetExportIndex = FirstLinkTargetExportIndex(pins[0]);
                if (IsValidExportIndex(targetExportIndex))
                {
                    entryState = DescribeStateTarget(targetExportIndex, stateNameByNode, aliasByNode);
                }
            }

            if (entryState.Length == 0
                && _bakedInitialStateByMachine.TryGetValue(machineName, out string? bakedInitialState))
            {
                entryState = bakedInitialState;
            }

            if (entryState.Length > 0) machine["EntryState"] = entryState;
        }

        private Dictionary<string, object?> BuildStateEntry(int nodeIndex, Dictionary<int, string> stateNameByNode)
        {
            IList<PropertyData>? data = DataOf(nodeIndex);
            var entry = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Name"] = stateNameByNode.TryGetValue(nodeIndex, out string? stateName) && stateName.Length > 0
                    ? stateName
                    : _names[nodeIndex],
                ["Node"] = _names[nodeIndex],
            };

            if (data != null)
            {
                string nodeGuid = ReadStructGuid(data, "NodeGuid", "NodeGuid");
                if (nodeGuid.Length > 0) entry["NodeGuid"] = nodeGuid;
                AddIntIfPresent(entry, "NodePosX", data, "NodePosX");
                AddIntIfPresent(entry, "NodePosY", data, "NodePosY");
                AddErrorInfo(entry, data);

                var events = new List<object?>();
                foreach (string eventName in StateEventNames)
                {
                    if (FindProperty(data, eventName) != null) events.Add(eventName);
                }

                if (events.Count > 0) entry["Events"] = events;

                int boundGraphIndex = ReadObjectExportIndex(data, "BoundGraph");
                List<Dictionary<string, object?>> animationNodes = BuildAnimationNodes(boundGraphIndex);
                if (animationNodes.Count > 0) entry["AnimationNodes"] = animationNodes;
            }

            return entry;
        }

        private Dictionary<string, object?> BuildTransitionEntry(
            int nodeIndex,
            Dictionary<int, string> stateNameByNode,
            Dictionary<int, AliasInfo> aliasByNode,
            string machineName)
        {
            IList<PropertyData>? data = DataOf(nodeIndex);
            var entry = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Name"] = _names[nodeIndex],
            };

            if (data != null)
            {
                string nodeGuid = ReadStructGuid(data, "NodeGuid", "NodeGuid");
                if (nodeGuid.Length > 0) entry["NodeGuid"] = nodeGuid;
                AddIntIfPresent(entry, "NodePosX", data, "NodePosX");
                AddIntIfPresent(entry, "NodePosY", data, "NodePosY");
                AddErrorInfo(entry, data);
            }

            // from→to 拓扑只存在于节点 Extras 的 UEdGraphPin 块：Pins[0]=Transition In（来自上一状态），
            // Pins[1]=Transition Out（指向下一状态）。解不出来时 fail-closed：显式标注并记 warning。
            PinData[] pins = DecodePins(nodeIndex);
            string fromState = string.Empty;
            string toState = string.Empty;
            string fromNodeGuid = string.Empty;
            string toNodeGuid = string.Empty;
            if (pins.Length >= 2)
            {
                fromState = ResolveLinkState(pins[0], stateNameByNode, aliasByNode, out fromNodeGuid);
                toState = ResolveLinkState(pins[1], stateNameByNode, aliasByNode, out toNodeGuid);
            }
            else if (pins.Length > 0)
            {
                Warn("state machine '" + machineName + "' transition '" + _names[nodeIndex] +
                    "': pin 数量异常（" + pins.Length.ToString(CultureInfo.InvariantCulture) + "，期望 2），from→to 可能不完整");
            }

            entry["From"] = fromState;
            entry["To"] = toState;
            if (fromNodeGuid.Length > 0) entry["FromNodeGuid"] = fromNodeGuid;
            if (toNodeGuid.Length > 0) entry["ToNodeGuid"] = toNodeGuid;

            if (data != null)
            {
                AddIntIfPresent(entry, "PriorityOrder", data, "PriorityOrder");
                AddFloatIfPresent(entry, "CrossfadeDuration", data, "CrossfadeDuration");
                AddEnumIfPresent(entry, "BlendMode", data, "BlendMode");
                AddEnumIfPresent(entry, "LogicType", data, "LogicType");
                AddBoolIfPresent(entry, "bDisabled", data, "bDisabled");
                AddBoolIfPresent(entry, "Bidirectional", data, "Bidirectional");
                AddFloatIfPresent(entry, "AutomaticRuleTriggerTime", data, "AutomaticRuleTriggerTime");
                AddBoolIfPresent(entry, "bAutomaticRuleBasedOnSequencePlayerInState", data,
                    "bAutomaticRuleBasedOnSequencePlayerInState");
                AddNameIfPresent(entry, "SyncGroupNameToRequireValidMarkersRule", data,
                    "SyncGroupNameToRequireValidMarkersRule");
                AddStrIfPresent(entry, "SharedRulesName", data, "SharedRulesName");

                int ruleGraphIndex = ReadObjectExportIndex(data, "BoundGraph");
                Dictionary<string, object?>? ruleGraph = BuildRuleGraph(ruleGraphIndex);
                if (ruleGraph != null) entry["RuleGraph"] = ruleGraph;
            }

            return entry;
        }

        private Dictionary<string, object?> BuildAliasEntry(
            int nodeIndex,
            Dictionary<int, AliasInfo> aliasByNode,
            Dictionary<int, string> stateNameByNode)
        {
            IList<PropertyData>? data = DataOf(nodeIndex);
            AliasInfo alias = aliasByNode.TryGetValue(nodeIndex, out AliasInfo? info) ? info : new AliasInfo();
            var entry = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Name"] = alias.Name.Length > 0 ? alias.Name : _names[nodeIndex],
                ["Node"] = _names[nodeIndex],
            };

            if (alias.NodeGuid.Length > 0) entry["NodeGuid"] = alias.NodeGuid;
            if (alias.HasPosition) entry["NodePosX"] = alias.NodePosX;
            if (alias.HasPosition) entry["NodePosY"] = alias.NodePosY;
            if (data != null) AddErrorInfo(entry, data);

            var aliasedStates = new List<object?>();
            foreach (int aliasedIndex in alias.AliasedStateNodeIndices)
            {
                if (!IsValidExportIndex(aliasedIndex)) continue;
                aliasedStates.Add(ResolveStateTargetName(aliasedIndex, stateNameByNode));
            }

            if (aliasedStates.Count > 0) entry["AliasedStates"] = aliasedStates;
            return entry;
        }

        private AliasInfo ReadAlias(int nodeIndex)
        {
            var alias = new AliasInfo();
            IList<PropertyData>? data = DataOf(nodeIndex);
            if (data == null) return alias;

            alias.Name = ReadNameProperty(data, "StateAliasName") ?? string.Empty;
            alias.NodeGuid = ReadStructGuid(data, "NodeGuid", "NodeGuid");
            alias.HasPosition = FindProperty(data, "NodePosX") != null || FindProperty(data, "NodePosY") != null;
            alias.NodePosX = ReadIntProperty(data, "NodePosX") ?? 0;
            alias.NodePosY = ReadIntProperty(data, "NodePosY") ?? 0;
            alias.AliasedStateNodeIndices = ReadObjectIndexArray(data, "AliasedStateNodes") ?? new List<int>();
            return alias;
        }

        // ---- 图内节点列表 / 规则图 / 动画节点 ----

        private List<Dictionary<string, object?>> BuildAnimationNodes(int graphIndex)
        {
            var nodes = new List<Dictionary<string, object?>>();
            if (!IsValidExportIndex(graphIndex)) return nodes;
            IList<PropertyData>? graphData = DataOf(graphIndex);
            if (graphData == null) return nodes;

            List<int> nodeIndices = ReadObjectIndexArray(graphData, "Nodes") ?? new List<int>();
            foreach (int nodeIndex in nodeIndices)
            {
                if (!IsValidExportIndex(nodeIndex)) continue;
                var entry = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["Name"] = _names[nodeIndex],
                    ["Class"] = _classNames[nodeIndex],
                };

                string title = BuildAnimationNodeTitle(nodeIndex);
                if (title.Length > 0 && !string.Equals(title, _names[nodeIndex], StringComparison.Ordinal))
                {
                    entry["Title"] = title;
                }

                nodes.Add(entry);
            }

            return nodes;
        }

        private Dictionary<string, object?>? BuildRuleGraph(int graphIndex)
        {
            if (!IsValidExportIndex(graphIndex)) return null;
            IList<PropertyData>? graphData = DataOf(graphIndex);
            if (graphData == null) return null;

            var ruleGraph = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Name"] = _names[graphIndex],
                ["Class"] = _classNames[graphIndex],
            };

            int resultNodeIndex = ReadObjectExportIndex(graphData, "MyResultNode");
            if (IsValidExportIndex(resultNodeIndex)) ruleGraph["ResultNode"] = _names[resultNodeIndex];

            List<int> nodeIndices = ReadObjectIndexArray(graphData, "Nodes") ?? new List<int>();
            if (nodeIndices.Count > 0)
            {
                var nodes = new List<Dictionary<string, object?>>();
                foreach (int nodeIndex in nodeIndices)
                {
                    if (!IsValidExportIndex(nodeIndex)) continue;
                    var entry = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["Name"] = _names[nodeIndex],
                        ["Class"] = _classNames[nodeIndex],
                    };

                    string title = BuildRuleNodeTitle(nodeIndex);
                    if (title.Length > 0 && !string.Equals(title, _names[nodeIndex], StringComparison.Ordinal))
                    {
                        entry["Title"] = title;
                    }

                    nodes.Add(entry);
                }

                ruleGraph["Nodes"] = nodes;
            }

            return ruleGraph;
        }

        // ---- 标题（display-only）----

        private string BuildAnimationNodeTitle(int nodeIndex)
        {
            string className = _classNames[nodeIndex];
            if (!className.StartsWith(AnimationGraphNodePrefix, StringComparison.Ordinal)) return string.Empty;
            IList<PropertyData>? data = DataOf(nodeIndex);
            if (data != null)
            {
                foreach (string referenceName in AnimationNodeReferenceNames)
                {
                    string path = ReadNestedObjectPath(data, "Node", referenceName);
                    string shortName = LastPathSegment(path);
                    if (shortName.Length > 0) return shortName;
                }
            }

            return ShortAnimationNodeClassTitle(className);
        }

        private string BuildRuleNodeTitle(int nodeIndex)
        {
            IList<PropertyData>? data = DataOf(nodeIndex);
            if (data == null) return string.Empty;

            foreach (var reference in RuleNodeReferenceMembers)
            {
                string value = ReadNestedNameProperty(data, reference.Item1, reference.Item2);
                if (value.Length > 0 && value != "None") return value;
            }

            string cachedTitle = ReadStringProperty(data, "CachedTitle") ?? string.Empty;
            if (cachedTitle.Length > 0) return cachedTitle;
            string customFunctionName = ReadNameProperty(data, "CustomFunctionName") ?? string.Empty;
            if (customFunctionName.Length > 0 && customFunctionName != "None") return customFunctionName;

            return string.Empty;
        }

        private static string ShortAnimationNodeClassTitle(string className)
        {
            string suffix = className[AnimationGraphNodePrefix.Length..];
            return suffix switch
            {
                "StateResult" => "State Result",
                "TransitionResult" => "Transition Result",
                "StateMachine" => "State Machine",
                "Root" => "Root",
                _ => suffix,
            };
        }

        // ---- 状态机 → 固定字段 ----

        private static readonly string[] StateEventNames = { "StateEntered", "StateLeft", "StateFullyBlended" };

        private static readonly string[] AnimationNodeReferenceNames = { "Sequence", "BlendSpace", "SequenceAsset" };

        private static readonly (string, string)[] RuleNodeReferenceMembers =
        {
            ("FunctionReference", "MemberName"),
            ("VariableReference", "MemberName"),
            ("EventReference", "MemberName"),
            ("DelegateReference", "MemberName"),
            ("MacroGraphReference", "MacroGraph"),
        };

        private sealed class AliasInfo
        {
            public string Name = string.Empty;
            public string NodeGuid = string.Empty;
            public bool HasPosition;
            public int NodePosX;
            public int NodePosY;
            public List<int> AliasedStateNodeIndices = new();
        }

        // ---- pin 解码 / 连线目标 ----

        private PinData[] DecodePins(int exportIndex)
        {
            if (_exports[exportIndex] is not NormalExport normalExport) return Array.Empty<PinData>();
            byte[] extras = normalExport.Extras ?? Array.Empty<byte>();
            if (extras.Length == 0) return Array.Empty<PinData>();

            try
            {
                NodeExtrasDecode decoded = PinExtrasDecoder.Decode(
                    extras, _gates, _names[exportIndex] + "(" + _classNames[exportIndex] + ")");
                foreach (string warning in decoded.Warnings)
                {
                    Warn(warning);
                }

                return decoded.Pins.ToArray();
            }
            catch (Exception exception)
            {
                Warn("node '" + _names[exportIndex] + "' (" + _classNames[exportIndex] + ") pin 解码失败: " + Describe(exception));
                return Array.Empty<PinData>();
            }
        }

        private static int FirstLinkTargetExportIndex(PinData pin)
        {
            foreach (PinReferenceRaw link in pin.LinkedTo)
            {
                if (link.IsNull) continue;
                int exportIndex = link.OwningNodeIndex - 1;
                return exportIndex;
            }

            return -1;
        }

        private string ResolveLinkState(
            PinData pin,
            Dictionary<int, string> stateNameByNode,
            Dictionary<int, AliasInfo> aliasByNode,
            out string targetNodeGuid)
        {
            targetNodeGuid = string.Empty;
            int targetExportIndex = FirstLinkTargetExportIndex(pin);
            if (!IsValidExportIndex(targetExportIndex)) return string.Empty;

            targetNodeGuid = ReadStructGuid(DataOf(targetExportIndex), "NodeGuid", "NodeGuid");
            return DescribeStateTarget(targetExportIndex, stateNameByNode, aliasByNode);
        }

        private string DescribeStateTarget(
            int targetExportIndex,
            Dictionary<int, string> stateNameByNode,
            Dictionary<int, AliasInfo> aliasByNode)
        {
            string className = _classNames[targetExportIndex];
            if (className == AnimStateNodeClass)
            {
                return ResolveStateTargetName(targetExportIndex, stateNameByNode);
            }

            if (className == AnimStateAliasNodeClass)
            {
                if (aliasByNode.TryGetValue(targetExportIndex, out AliasInfo? alias) && alias.Name.Length > 0)
                {
                    return "Alias:" + alias.Name;
                }

                return "Alias:" + _names[targetExportIndex];
            }

            // 其它状态类型（Conduit 等）：绑定图名优先，其次导出名。
            string boundGraphName = ReadBoundGraphName(targetExportIndex);
            return boundGraphName.Length > 0 ? boundGraphName : _names[targetExportIndex];
        }

        private string ResolveStateTargetName(int targetExportIndex, Dictionary<int, string> stateNameByNode)
        {
            if (stateNameByNode.TryGetValue(targetExportIndex, out string? stateName) && stateName.Length > 0)
            {
                return stateName;
            }

            string boundGraphName = ReadBoundGraphName(targetExportIndex);
            return boundGraphName.Length > 0 ? boundGraphName : _names[targetExportIndex];
        }

        // ---- BakedStateMachines 兜底 ----

        private void ReadBakedStateMachines()
        {
            for (int i = 0; i < _exports.Length; i++)
            {
                IList<PropertyData>? data = DataOf(i);
                if (data == null) continue;
                if (FindProperty(data, "BakedStateMachines") is not ArrayPropertyData bakedArray || bakedArray.Value == null)
                {
                    continue;
                }

                foreach (PropertyData item in bakedArray.Value)
                {
                    if (item is not StructPropertyData machineStruct || machineStruct.Value == null) continue;
                    string machineName = ReadNameProperty(machineStruct.Value, "MachineName") ?? string.Empty;
                    if (machineName.Length == 0 || machineName == "None") continue;
                    int? initialState = ReadIntProperty(machineStruct.Value, "InitialState");
                    if (initialState == null) continue;
                    if (FindProperty(machineStruct.Value, "States") is not ArrayPropertyData statesArray
                        || statesArray.Value == null) continue;
                    if (initialState.Value < 0 || initialState.Value >= statesArray.Value.Length) continue;
                    if (statesArray.Value[initialState.Value] is not StructPropertyData stateStruct
                        || stateStruct.Value == null) continue;
                    string stateName = ReadNameProperty(stateStruct.Value, "StateName") ?? string.Empty;
                    if (stateName.Length == 0 || stateName == "None") continue;
                    _bakedInitialStateByMachine[machineName] = stateName;
                }

                // BakedStateMachines 只在一处生成类导出上，取到即止。
                if (_bakedInitialStateByMachine.Count > 0) return;
            }
        }

        // ---- 导出表/属性读取工具 ----

        private bool IsValidExportIndex(int index)
        {
            return index >= 0 && index < _exports.Length && _exports[index] != null;
        }

        private IList<PropertyData>? DataOf(int exportIndex)
        {
            if (!IsValidExportIndex(exportIndex)) return null;
            return _exports[exportIndex] is NormalExport normalExport ? normalExport.Data : null;
        }

        private string ReadBoundGraphName(int nodeIndex)
        {
            IList<PropertyData>? data = DataOf(nodeIndex);
            if (data == null) return string.Empty;
            int boundGraphIndex = ReadObjectExportIndex(data, "BoundGraph");
            if (IsValidExportIndex(boundGraphIndex)) return _names[boundGraphIndex];

            // BoundGraph 缺失时退化为导出名（状态名与绑定图名正常情况下相同）。
            return string.Empty;
        }

        private string SafeClassName(Export export)
        {
            try
            {
                return _references.ClassNameOf(export.ClassIndex);
            }
            catch (Exception)
            {
                return "Unknown";
            }
        }

        private static string SafeExportName(Export? export)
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

        private static PropertyData? FindProperty(IList<PropertyData>? data, string propertyName)
        {
            if (data == null) return null;
            foreach (PropertyData property in data)
            {
                if (property == null) continue;
                string name;
                try
                {
                    name = property.Name?.ToString() ?? string.Empty;
                }
                catch (Exception)
                {
                    continue;
                }

                if (string.Equals(name, propertyName, StringComparison.Ordinal)) return property;
            }

            return null;
        }

        private static string ReadStringProperty(IList<PropertyData>? data, string propertyName)
        {
            return FindProperty(data, propertyName) switch
            {
                StrPropertyData str => str.Value?.ToString() ?? string.Empty,
                NamePropertyData name => name.Value?.ToString() ?? string.Empty,
                TextPropertyData text => text.Value?.ToString() ?? string.Empty,
                _ => string.Empty,
            };
        }

        private static string? ReadNameProperty(IList<PropertyData>? data, string propertyName)
        {
            return FindProperty(data, propertyName) switch
            {
                NamePropertyData name => name.Value?.ToString(),
                StrPropertyData str => str.Value?.ToString(),
                EnumPropertyData enumProperty => enumProperty.Value?.ToString(),
                _ => null,
            };
        }

        private static int? ReadIntProperty(IList<PropertyData>? data, string propertyName)
        {
            return FindProperty(data, propertyName) switch
            {
                IntPropertyData intProperty => intProperty.Value,
                UInt16PropertyData uint16Property => uint16Property.Value,
                BytePropertyData byteProperty => byteProperty.Value,
                _ => null,
            };
        }

        private static float? ReadFloatProperty(IList<PropertyData>? data, string propertyName)
        {
            return FindProperty(data, propertyName) switch
            {
                FloatPropertyData floatProperty => floatProperty.Value,
                DoublePropertyData doubleProperty => (float)doubleProperty.Value,
                _ => null,
            };
        }

        private int ReadObjectExportIndex(IList<PropertyData>? data, string propertyName)
        {
            if (FindProperty(data, propertyName) is not ObjectPropertyData objectProperty
                || objectProperty.Value == null)
            {
                return -1;
            }

            if (!objectProperty.Value.IsExport()) return -1;
            int exportIndex = objectProperty.Value.Index - 1;
            return IsValidExportIndex(exportIndex) ? exportIndex : -1;
        }

        private List<int>? ReadObjectIndexArray(IList<PropertyData>? data, string propertyName)
        {
            if (FindProperty(data, propertyName) is not ArrayPropertyData arrayProperty
                || arrayProperty.Value == null)
            {
                return null;
            }

            var result = new List<int>(arrayProperty.Value.Length);
            foreach (PropertyData item in arrayProperty.Value)
            {
                if (item is not ObjectPropertyData objectProperty || objectProperty.Value == null) continue;
                if (!objectProperty.Value.IsExport()) continue;
                int exportIndex = objectProperty.Value.Index - 1;
                if (IsValidExportIndex(exportIndex)) result.Add(exportIndex);
            }

            return result;
        }

        private static string ReadStructGuid(IList<PropertyData>? data, string structPropertyName, string guidPropertyName)
        {
            if (FindProperty(data, structPropertyName) is not StructPropertyData structProperty
                || structProperty.Value == null)
            {
                return string.Empty;
            }

            if (FindProperty(structProperty.Value, guidPropertyName) is not GuidPropertyData guidProperty)
            {
                return string.Empty;
            }

            return FGuidRaw.NormalizeGuidText(guidProperty.Value.ToString("D"));
        }

        private static string ReadNestedNameProperty(IList<PropertyData>? data, string structPropertyName, string namePropertyName)
        {
            if (FindProperty(data, structPropertyName) is not StructPropertyData structProperty
                || structProperty.Value == null)
            {
                return string.Empty;
            }

            return ReadNameProperty(structProperty.Value, namePropertyName) ?? string.Empty;
        }

        private string ReadNestedObjectPath(IList<PropertyData>? data, string structPropertyName, string objectPropertyName)
        {
            if (FindProperty(data, structPropertyName) is not StructPropertyData structProperty
                || structProperty.Value == null)
            {
                return string.Empty;
            }

            if (FindProperty(structProperty.Value, objectPropertyName) is not ObjectPropertyData objectProperty
                || objectProperty.Value == null)
            {
                return string.Empty;
            }

            try
            {
                return _references.ResolvePath(objectProperty.Value.Index);
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static string LastPathSegment(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            int cut = path.LastIndexOfAny(new[] { '.', '/', '\\' });
            return cut >= 0 && cut + 1 < path.Length ? path[(cut + 1)..] : path;
        }

        // ---- 机器级字段辅助 ----

        private static void AddStructGuid(
            Dictionary<string, object?> target,
            string targetKey,
            IList<PropertyData>? data,
            string structPropertyName)
        {
            string guid = ReadStructGuid(data, structPropertyName, "GraphGuid");
            if (guid.Length > 0) target[targetKey] = guid;
        }

        private static void AddErrorInfo(Dictionary<string, object?> target, IList<PropertyData>? data)
        {
            int? errorType = ReadIntProperty(data, "ErrorType");
            if (errorType != null && errorType.Value != 0) target["ErrorType"] = errorType.Value;

            string errorMessage = ReadStringProperty(data, "ErrorMsg");
            if (errorMessage.Length > 0) target["ErrorMsg"] = errorMessage;
        }

        private static void AddIntIfPresent(Dictionary<string, object?> target, string key, IList<PropertyData>? data, string propertyName)
        {
            int? value = ReadIntProperty(data, propertyName);
            if (value != null) target[key] = value.Value;
        }

        private static void AddFloatIfPresent(Dictionary<string, object?> target, string key, IList<PropertyData>? data, string propertyName)
        {
            float? value = ReadFloatProperty(data, propertyName);
            if (value != null) target[key] = value.Value;
        }

        private static void AddBoolIfPresent(Dictionary<string, object?> target, string key, IList<PropertyData>? data, string propertyName)
        {
            if (FindProperty(data, propertyName) is BoolPropertyData boolProperty)
            {
                target[key] = boolProperty.Value;
            }
        }

        private static void AddEnumIfPresent(Dictionary<string, object?> target, string key, IList<PropertyData>? data, string propertyName)
        {
            if (FindProperty(data, propertyName) is EnumPropertyData enumProperty)
            {
                string value = enumProperty.Value?.ToString() ?? string.Empty;
                if (value.Length > 0) target[key] = value;
            }
        }

        private static void AddNameIfPresent(Dictionary<string, object?> target, string key, IList<PropertyData>? data, string propertyName)
        {
            string? value = ReadNameProperty(data, propertyName);
            if (!string.IsNullOrEmpty(value)) target[key] = value;
        }

        private static void AddStrIfPresent(Dictionary<string, object?> target, string key, IList<PropertyData>? data, string propertyName)
        {
            string value = ReadStringProperty(data, propertyName);
            if (value.Length > 0) target[key] = value;
        }

        private void Warn(string message)
        {
            if (_warnings.Count >= MaxWarnings) return;
            _warnings.Add(message);
        }

        private const int MaxWarnings = 200;
    }
}