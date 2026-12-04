using System.Text;
using UAssetExporter.Diff;

namespace UAssetExporter.Presentation;

/// <summary>差异路径段中方括号组的种类（由 <see cref="DiffPath"/> 的产出格式反推）。</summary>
internal enum SnapshotPathGroupKind
{
    /// <summary><c>["key"]</c>：带引号的字典键。</summary>
    Key,

    /// <summary><c>[3]</c>：列表下标。</summary>
    Index,

    /// <summary><c>[Name=X]</c> / <c>[Name=X,Owner=Y]</c> / <c>[Class=C]</c>：列表元素身份段。</summary>
    Identity,

    /// <summary><c>[+ /Game/...]</c> / <c>[- /Game/...]</c>：精简模式合成的 imports 值集合差异（无导出树实体）。</summary>
    Imports,
}

/// <summary>一个方括号组。</summary>
internal sealed record SnapshotPathGroup
{
    public SnapshotPathGroupKind Kind { get; init; }

    /// <summary>Key 组的字典键 / Identity 组的 Name 值。</summary>
    public string? Name { get; init; }

    /// <summary>Identity 组的 Owner 值。</summary>
    public string? Owner { get; init; }

    /// <summary>Identity 组的 Class 值。</summary>
    public string? Class { get; init; }

    /// <summary>Index 组的下标。</summary>
    public int Index { get; init; }

    /// <summary>Identity 组重复出现的序号（<c>#2</c> → 2；缺省 1）。</summary>
    public int Occurrence { get; init; } = 1;

    /// <summary>组内原始文本（不含外层方括号；测试/诊断用）。</summary>
    public string Raw { get; init; } = "";

    /// <summary>组在整条 path 中的结束偏移（不含，即闭括号后一位）。</summary>
    public int End { get; init; }
}

/// <summary>一个路径段：<c>Name</c> 或 <c>Name[...]</c>（可含多个方括号组）。</summary>
internal sealed class SnapshotPathSegment
{
    /// <summary>段原始文本（含方括号组，不含分隔点）。</summary>
    public required string Text { get; init; }

    /// <summary>方括号前的头文本（如 <c>OtherExports</c>；<c>["a.b"]</c> 段为空串）。</summary>
    public required string Head { get; init; }

    /// <summary>段在整条 path 中的起始偏移（含）。</summary>
    public required int Start { get; init; }

    /// <summary>段在整条 path 中的结束偏移（不含）。</summary>
    public required int End { get; init; }

    public List<SnapshotPathGroup> Groups { get; } = new();

    public bool HasGroup(SnapshotPathGroupKind kind)
    {
        foreach (var group in Groups)
        {
            if (group.Kind == kind)
                return true;
        }

        return false;
    }
}

/// <summary>
/// 语义 diff path（<see cref="DiffPath"/> 产出格式）的解析器。
/// <para>
/// 只做「把已有 path 拆回段/组」，不重新拼接路径字符串：S1 快照的 <c>entityKey</c>
/// 直接取 <c>path[..段结束偏移]</c>，从而与前端按 path 字面量解析出的 S0 实体键逐字符一致。
/// 解析失败返回 null（调用方 fail-safe 跳过该行）。
/// </para>
/// </summary>
internal static class SnapshotPathParser
{
    private static readonly HashSet<string> IdentityFieldNames = new(StringComparer.Ordinal) { "Name", "Owner", "Class" };

    /// <summary>解析一条 path；格式非法/不平衡时返回 null。</summary>
    public static List<SnapshotPathSegment>? Parse(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return null;

        var segments = new List<SnapshotPathSegment>();
        var segmentStart = 0;
        var depth = 0;
        var quoted = false;
        var groupStart = -1;

        // 当前段暂存的组；遇到段结束时挂到 SnapshotPathSegment 上。
        var pendingGroups = new List<SnapshotPathGroup>();

        for (var i = 0; i < path.Length; i++)
        {
            var c = path[i];
            if (quoted)
            {
                if (c == '\\')
                {
                    i++; // 跳过被转义字符
                    continue;
                }

                if (c == '"')
                    quoted = false;
                continue;
            }

            switch (c)
            {
                case '"':
                    quoted = true;
                    break;

                case '[':
                    if (depth == 0)
                        groupStart = i + 1;
                    depth++;
                    break;

                case ']':
                    depth--;
                    if (depth < 0)
                        return null;
                    if (depth == 0)
                    {
                        var group = ParseGroup(path[groupStart..i]);
                        if (group is null)
                            return null;
                        pendingGroups.Add(group with { End = i + 1 });
                    }

                    break;

                case '.':
                    if (depth == 0)
                    {
                        if (!TryFinishSegment(path, segmentStart, i, pendingGroups, segments))
                            return null;
                        segmentStart = i + 1;
                    }

                    break;
            }
        }

        if (depth != 0 || quoted)
            return null;

        if (segmentStart < path.Length)
        {
            if (!TryFinishSegment(path, segmentStart, path.Length, pendingGroups, segments))
                return null;
        }

        return segments.Count == 0 ? null : segments;
    }

    private static bool TryFinishSegment(
        string path,
        int start,
        int end,
        List<SnapshotPathGroup> groups,
        List<SnapshotPathSegment> segments)
    {
        if (end <= start)
            return false;

        var text = path[start..end];
        var headEnd = text.IndexOf('[');
        var head = headEnd < 0 ? text : text[..headEnd];
        var segment = new SnapshotPathSegment
        {
            Text = text,
            Head = head,
            Start = start,
            End = end,
        };
        segment.Groups.AddRange(groups);
        groups.Clear();

        // Head 里不能出现未转义的特殊字符（DiffPath 只会用普通标识符作为 head）。
        if (head.Length == 0 && segment.Groups.Count == 0)
            return false;

        segments.Add(segment);
        return true;
    }

    private static SnapshotPathGroup? ParseGroup(string content)
    {
        if (content.StartsWith("+ ", StringComparison.Ordinal) || content.StartsWith("- ", StringComparison.Ordinal))
            return new SnapshotPathGroup { Kind = SnapshotPathGroupKind.Imports, Raw = content };

        if (content.Length >= 2 && content[0] == '"')
        {
            // 带引号的字典键：["key"]。DiffPath 的 EscapeKey 只转义 \\ \" \r \n \t。
            if (!TryUnquote(content, out var key, out _))
                return null;
            return new SnapshotPathGroup { Kind = SnapshotPathGroupKind.Key, Name = key, Raw = content };
        }

        if (IsAllDigits(content))
        {
            if (!int.TryParse(content, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var index))
                return null;
            return new SnapshotPathGroup { Kind = SnapshotPathGroupKind.Index, Index = index, Raw = content };
        }

        // 身份段：[Name=X,Owner=Y] / [Name=X] / [Class=C] / [Owner=Y]（可选 #n 序号）。
        if (TryParseIdentity(content, out var name, out var owner, out var className, out var occurrence))
        {
            return new SnapshotPathGroup
            {
                Kind = SnapshotPathGroupKind.Identity,
                Name = name,
                Owner = owner,
                Class = className,
                Occurrence = occurrence,
                Raw = content,
            };
        }

        // 兜底：把整个内容当作字面键（DiffPath 理论上不会产出这种形式，但解析器保持宽容）。
        return new SnapshotPathGroup { Kind = SnapshotPathGroupKind.Key, Name = Unescape(content), Raw = content };
    }

    /// <summary>
    /// 解析身份段内容（不含外层方括号），例：<c>Name=K2Node_VariableGet_10,Owner=AnimGraph</c>、
    /// <c>Name="New Function_ContainedGraph"#4</c>、<c>Class=RigVMPin</c>。
    /// </summary>
    private static bool TryParseIdentity(
        string content,
        out string? name,
        out string? owner,
        out string? className,
        out int occurrence)
    {
        name = null;
        owner = null;
        className = null;
        occurrence = 1;

        // 先剥离末尾的 `#n` 序号（只可能出现在整个组内容末尾、且不在引号内）。
        var body = content;
        var occurrenceSuffix = FindOccurrenceSuffix(content);
        if (occurrenceSuffix > 0)
        {
            body = content[..occurrenceSuffix];
            if (!int.TryParse(content[(occurrenceSuffix + 1)..], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out occurrence))
                return false;
            if (occurrence < 1)
                return false;
        }

        var parts = SplitTopLevel(body, ',');
        if (parts.Count == 0)
            return false;

        var sawIdentityField = false;
        foreach (var part in parts)
        {
            var equals = part.IndexOf('=');
            if (equals <= 0)
                return false;
            var field = part[..equals];
            if (!IdentityFieldNames.Contains(field))
                return false;
            var rawValue = part[(equals + 1)..];
            var value = UnquoteOrLiteral(rawValue);
            if (value is null)
                return false;

            sawIdentityField = true;
            switch (field)
            {
                case "Name":
                    name = value;
                    break;
                case "Owner":
                    owner = value;
                    break;
                case "Class":
                    className = value;
                    break;
            }
        }

        return sawIdentityField;
    }

    /// <summary>
    /// 找组内容末尾的 <c>#n</c> 序号起始位置（'#' 的下标）；没有则返回 -1。
    /// 只认「末尾连续数字且 '#' 不在引号内」的形式。<c>[Name=A#38]</c> 中 <c>#38</c> 是序号（Name=A, occurrence=38），
    /// 这是 <see cref="DiffPath.AppendIdentity"/> 的产出口径；真实名字里带 '#' 时会被加引号，不会歧义。
    /// </summary>
    private static int FindOccurrenceSuffix(string content)
    {
        var i = content.Length - 1;
        var digits = 0;
        while (i >= 0 && content[i] is >= '0' and <= '9')
        {
            digits++;
            i--;
        }

        if (digits == 0 || i < 0 || content[i] != '#' || i + 1 >= content.Length)
            return -1;

        // '#' 必须不在引号内：向前扫描引号状态（考虑转义）。
        var quoted = false;
        for (var k = 0; k < i; k++)
        {
            var c = content[k];
            if (quoted)
            {
                if (c == '\\')
                {
                    k++;
                    continue;
                }

                if (c == '"')
                    quoted = false;
                continue;
            }

            if (c == '"')
                quoted = true;
        }

        return quoted ? -1 : i;
    }

    private static List<string> SplitTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                current.Append(c);
                if (c == '\\' && i + 1 < text.Length)
                    current.Append(text[++i]);
                else if (c == '"')
                    quoted = false;
                continue;
            }

            if (c == '"')
            {
                quoted = true;
                current.Append(c);
                continue;
            }

            if (c == separator)
            {
                parts.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        parts.Add(current.ToString());
        return parts;
    }

    private static string? UnquoteOrLiteral(string value)
    {
        if (value.Length >= 2 && value[0] == '"')
            return TryUnquote(value, out var unquoted, out _) ? unquoted : null;
        return value;
    }

    /// <summary>解析带引号的字符串（整串必须是一个闭合的引号串；返回 restIndex = 闭合引号后一位）。</summary>
    private static bool TryUnquote(string text, out string value, out int restIndex)
    {
        value = "";
        restIndex = 0;
        if (text.Length < 2 || text[0] != '"')
            return false;

        var builder = new StringBuilder(text.Length);
        var i = 1;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '"')
            {
                value = builder.ToString();
                restIndex = i + 1;
                return true;
            }

            if (c == '\\' && i + 1 < text.Length)
            {
                var escaped = text[++i];
                builder.Append(escaped switch
                {
                    '\\' => '\\',
                    '"' => '"',
                    'r' => '\r',
                    'n' => '\n',
                    't' => '\t',
                    _ => escaped,
                });
                i++;
                continue;
            }

            builder.Append(c);
            i++;
        }

        return false;
    }

    private static string Unescape(string text)
    {
        if (text.IndexOf('\\') < 0)
            return text;

        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                var escaped = text[++i];
                builder.Append(escaped switch
                {
                    '\\' => '\\',
                    '"' => '"',
                    'r' => '\r',
                    'n' => '\n',
                    't' => '\t',
                    _ => escaped,
                });
                continue;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    private static bool IsAllDigits(string text)
    {
        if (text.Length == 0)
            return false;
        foreach (var c in text)
        {
            if (c is < '0' or > '9')
                return false;
        }

        return true;
    }
}