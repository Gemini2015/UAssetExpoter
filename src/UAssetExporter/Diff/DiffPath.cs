using System.Text;

namespace UAssetExporter.Diff;

/// <summary>
/// 差异路径的构造规则：
/// <list type="bullet">
/// <item>根下的键直接写键名；嵌套字典写 <c>Parent.Key</c>。</item>
/// <item>键名不是普通标识符（含 <c>.</c>、空格、全数字等特殊字符）时写 <c>Parent["key"]</c>。</item>
/// <item>列表元素按身份键匹配，写 <c>Parent[Name=EventGraph]</c> / <c>Parent[Name=Node,Owner=Func]</c>；
///       无法确定身份键时写下标 <c>Parent[3]</c>。同一身份键出现多次时追加 <c>#2</c> 等序号。</item>
/// </list>
/// </summary>
internal static class DiffPath
{
    /// <summary>二进制载荷兜底字段的末段名称（契约 B）。</summary>
    private static readonly HashSet<string> BinaryLeafNames = new(StringComparer.Ordinal)
    {
        "ExtrasHash",
        "ExtrasSize",
        "RawDataHash",
        "RawDataSize",
        "RawSerialHash",
        "RawSerialSize",
    };

    /// <summary>追加一个字典键。</summary>
    public static string AppendKey(string parent, string key)
    {
        if (IsPlainKey(key))
            return parent.Length == 0 ? key : parent + "." + key;

        var quoted = "[\"" + EscapeKey(key) + "\"]";
        return parent + quoted;
    }

    /// <summary>追加一个列表下标。</summary>
    public static string AppendIndex(string parent, int index)
    {
        return parent + "[" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]";
    }

    /// <summary>
    /// 构造列表元素的身份段（不含方括号），按 Owner/Name/Class 的可用性组合：
    /// <c>Name=X,Owner=Func</c>、<c>Name=X</c>、<c>Class=Y</c>、<c>Owner=Func</c>。
    /// </summary>
    public static string BuildIdentitySegment(string? name, string? owner, string? className)
    {
        if (name is not null && owner is not null)
            return "Name=" + FormatToken(name) + ",Owner=" + FormatToken(owner);
        if (name is not null)
            return "Name=" + FormatToken(name);
        if (className is not null)
            return "Class=" + FormatToken(className);

        return "Owner=" + FormatToken(owner ?? string.Empty);
    }

    /// <summary>追加一个按身份键匹配的列表元素；同一身份键的重复项追加 <c>#n</c> 保证路径唯一。</summary>
    public static string AppendIdentity(string parent, string identitySegment, int occurrence = 1)
    {
        var suffix = occurrence > 1
            ? "#" + occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : string.Empty;
        return parent + "[" + identitySegment + suffix + "]";
    }

    /// <summary>路径段中的值显示：普通标识符原样，否则加双引号并转义。</summary>
    public static string FormatToken(string value)
    {
        return IsPlainKey(value) ? value : "\"" + EscapeKey(value) + "\"";
    }

    /// <summary>取路径的顶层段（第一个 '.' 或 '[' 之前的内容），用于统计 Sections。</summary>
    public static string TopLevelSection(string path)
    {
        var end = path.Length;
        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] == '.' || path[i] == '[')
            {
                end = i;
                break;
            }
        }

        return path[..end];
    }

    /// <summary>
    /// 判断路径是否属于“二进制载荷兜底”字段：
    /// 以 <c>Payloads.</c> 开头，或末段为 ExtrasHash/ExtrasSize/RawDataHash/RawDataSize/RawSerialHash/RawSerialSize。
    /// </summary>
    public static bool IsBinaryPath(string path)
    {
        if (path.StartsWith("Payloads.", StringComparison.Ordinal))
            return true;

        var lastDot = path.LastIndexOf('.');
        var leaf = lastDot < 0 ? path : path[(lastDot + 1)..];
        return BinaryLeafNames.Contains(leaf);
    }

    /// <summary>普通标识符：字母/下划线开头，仅字母数字下划线。全数字键（如行名 "90001"）不算普通标识符。</summary>
    private static bool IsPlainKey(string key)
    {
        if (key.Length == 0)
            return false;

        if (!(char.IsAsciiLetter(key[0]) || key[0] == '_'))
            return false;

        for (var i = 1; i < key.Length; i++)
        {
            if (!(char.IsAsciiLetterOrDigit(key[i]) || key[i] == '_'))
                return false;
        }

        return true;
    }

    private static string EscapeKey(string key)
    {
        var builder = new StringBuilder(key.Length + 8);
        foreach (var character in key)
        {
            switch (character)
            {
                case '\\': builder.Append("\\\\"); break;
                case '"': builder.Append("\\\""); break;
                case '\r': builder.Append("\\r"); break;
                case '\n': builder.Append("\\n"); break;
                case '\t': builder.Append("\\t"); break;
                default: builder.Append(character); break;
            }
        }

        return builder.ToString();
    }
}