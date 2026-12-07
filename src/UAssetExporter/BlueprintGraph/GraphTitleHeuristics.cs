using System.Text.RegularExpressions;

namespace UAssetExporter.BlueprintGraph;

/// <summary>
/// 节点标题启发式（display-only，不参与相等判定 / diff）。
/// 数据来源与 POC 一致：优先 K2Node 的引用类 tagged property，取不到时退化为 exportName。
/// 真实标题由引擎 GetNodeTitle() 运行时生成，静态解码只能近似。
/// </summary>
internal static class GraphTitleHeuristics
{
    /// <summary>
    /// 裸整数文本（典型是未解析的对象引用 package index，如 "-29"）：它只是序列化索引，
    /// 跨版本重存会漂移，不能当标题用；命中后跳过并尝试下一个候选/exportName。
    /// </summary>
    private static readonly Regex BareIntegerPattern = new("^-?\\d+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>按优先级尝试的属性键（与 POC AssetExtractor.BuildTitle 一致）。</summary>
    private static readonly string[] CandidateKeys =
    {
        "FunctionReference.MemberName",
        "VariableReference.MemberName",
        "EventReference.MemberName",
        "DelegateReference.MemberName",
        "MacroGraphReference.MacroGraph",
        "CustomFunctionName",
        // 动画图 / 状态机节点：AnimGetter 缓存的函数标题、状态别名。
        "CachedTitle",
        "StateAliasName",
    };

    public static string BuildTitle(IReadOnlyDictionary<string, object?> properties, string fallback)
    {
        foreach (string key in CandidateKeys)
        {
            if (!properties.TryGetValue(key, out object? value)) continue;
            if (value is not string text) continue;
            if (string.IsNullOrWhiteSpace(text) || text == "None") continue;
            if (IsBareInteger(text)) continue;
            return text;
        }

        return fallback;
    }

    /// <summary>裸整数文本（含负号）视为未解析的序列化索引，不作为标题候选。</summary>
    private static bool IsBareInteger(string text)
    {
        return BareIntegerPattern.IsMatch(text.Trim());
    }
}