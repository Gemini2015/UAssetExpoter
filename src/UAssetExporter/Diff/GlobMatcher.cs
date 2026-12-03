using System.Text;
using System.Text.RegularExpressions;

namespace UAssetExporter.Diff;

/// <summary>
/// Diff 忽略规则的 glob 匹配：
/// <list type="bullet">
/// <item><c>*</c> 匹配段内任意字符（不跨 <c>.</c>）；<c>?</c> 匹配段内单个字符；<c>**</c> 匹配任意字符（可跨段）。</item>
/// <item>规则命中方式：整路径匹配，或路径以 <c>"规则."</c> 为前缀（即规则命中某个路径段，其子孙路径也被忽略）。</item>
/// </list>
/// 匹配大小写敏感（Ordinal）。
/// </summary>
internal static class GlobMatcher
{
    /// <summary>判断路径是否被任意一条规则命中。</summary>
    public static bool IsIgnored(string path, IReadOnlyList<string> patterns)
    {
        if (patterns.Count == 0 || path.Length == 0)
            return false;

        foreach (var pattern in patterns)
        {
            if (IsMatch(path, pattern))
                return true;
        }

        return false;
    }

    /// <summary>判断路径是否被单条规则命中（整路径匹配或前缀匹配）。</summary>
    public static bool IsMatch(string path, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return false;

        var trimmed = pattern.Trim();
        var body = Translate(trimmed);

        try
        {
            if (Regex.IsMatch(path, "^" + body + "$", RegexOptions.CultureInvariant))
                return true;

            return Regex.IsMatch(path, "^" + body + @"\.", RegexOptions.CultureInvariant);
        }
        catch (ArgumentException)
        {
            // 非法 pattern（正则翻译理论上不应抛，保守当作不匹配）
            return false;
        }
    }

    /// <summary>把 glob 翻译为正则片段。</summary>
    private static string Translate(string pattern)
    {
        var builder = new StringBuilder(pattern.Length * 2);
        for (var i = 0; i < pattern.Length; i++)
        {
            var character = pattern[i];
            switch (character)
            {
                case '*':
                    if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                    {
                        builder.Append(".*");
                        i++;
                    }
                    else
                    {
                        builder.Append("[^.]*");
                    }

                    break;
                case '?':
                    builder.Append("[^.]");
                    break;
                default:
                    builder.Append(Regex.Escape(character.ToString()));
                    break;
            }
        }

        return builder.ToString();
    }
}