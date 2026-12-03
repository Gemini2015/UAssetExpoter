using System.Collections;
using System.Globalization;

namespace UAssetExporter.Tests;

/// <summary>
/// 在导出字典（Dictionary&lt;string, object?&gt; 的嵌套结构）中检索节点。
/// 路径格式只用于测试失败信息，断言尽量宽松以免过度绑定实现细节。
/// </summary>
internal static class ExportGraph
{
    public static List<(string Path, Dictionary<string, object?> Node)> CollectDictionaries(object? root)
    {
        var result = new List<(string, Dictionary<string, object?>)>();
        Walk(root, string.Empty, result, depth: 0);
        return result;
    }

    public static List<(string Path, Dictionary<string, object?> Node)> FindNodesWithKey(object? root, string key)
        => CollectDictionaries(root).Where(n => n.Node.ContainsKey(key)).ToList();

    public static Dictionary<string, object?>? GetDictionary(Dictionary<string, object?> node, string key)
    {
        if (!node.TryGetValue(key, out var value))
        {
            return null;
        }

        return value as Dictionary<string, object?>
               ?? (value as IReadOnlyDictionary<string, object?>)?.ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    public static List<object?>? GetList(Dictionary<string, object?> node, string key)
    {
        if (!node.TryGetValue(key, out var value) || value is null or string)
        {
            return null;
        }

        return value is IEnumerable enumerable ? enumerable.Cast<object?>().ToList() : null;
    }

    public static string? GetString(Dictionary<string, object?> node, string key)
        => node.TryGetValue(key, out var value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;

    public static long? GetInt64(Dictionary<string, object?> node, string key)
    {
        if (!node.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        try
        {
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    public static string Describe(object? value)
    {
        switch (value)
        {
            case null:
                return "<null>";
            case string s:
                return s;
            case Dictionary<string, object?> dict:
                return "{" + string.Join(", ", dict.Keys.Take(12)) + "}";
            case IEnumerable enumerable:
                return "[" + string.Join(", ", enumerable.Cast<object?>().Take(6).Select(Describe)) + "]";
            default:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? value.GetType().Name;
        }
    }

    private static void Walk(object? node, string path, List<(string, Dictionary<string, object?>)> result, int depth)
    {
        if (depth > 32)
        {
            return;
        }

        switch (node)
        {
            case null or string:
                return;

            case Dictionary<string, object?> dict:
                result.Add((path, dict));
                foreach (var kv in dict)
                {
                    var childPath = path.Length == 0 ? kv.Key : $"{path}.{kv.Key}";
                    Walk(kv.Value, childPath, result, depth + 1);
                }

                break;

            case IEnumerable list:
                var index = 0;
                foreach (var item in list)
                {
                    Walk(item, ListPath(path, item, index), result, depth + 1);
                    index++;
                }

                break;
        }
    }

    private static string ListPath(string parentPath, object? item, int index)
    {
        var name = item is Dictionary<string, object?> dict
            ? GetString(dict, "Name")
            : null;
        var segment = string.IsNullOrEmpty(name) ? $"[{index}]" : $"[Name={name}]";
        return parentPath.Length == 0 ? segment : parentPath + segment;
    }
}