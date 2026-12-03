using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace UAssetExporter.Diff;

/// <summary>
/// 差异报告格式化：console / text / markdown / json。
/// console 与 text 内容相同（均不含 ANSI 颜色控制符），便于 CI 与管道使用。
/// </summary>
public static class DiffFormatters
{
    private static readonly string[] SupportedFormats = { "console", "text", "markdown", "json" };

    /// <summary>
    /// 按格式渲染报告。
    /// </summary>
    /// <param name="name">
    /// 报告标题（资产名）；当 <paramref name="format"/> 省略时，也用于直接指定格式
    /// （如 <c>Format("json", report)</c>）。
    /// </param>
    /// <param name="report">差异报告。</param>
    /// <param name="format">console|text|markdown|json（大小写不敏感）；省略时从 name 推断或默认 console。</param>
    /// <param name="basePath">旧版本文件路径（用于标题 / JSON base 字段）。</param>
    /// <param name="minePath">新版本文件路径（用于标题 / JSON mine 字段）。</param>
    /// <exception cref="ArgumentException">格式名不受支持。</exception>
    public static string Format(
        string? name,
        DiffReport report,
        string? format = null,
        string? basePath = null,
        string? minePath = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        string resolvedFormat;
        string? displayName;
        if (format is not null)
        {
            resolvedFormat = NormalizeFormat(format)
                ?? throw new ArgumentException(
                    $"不支持的 diff 报告格式 \"{format}\"，支持: {string.Join(", ", SupportedFormats)}。",
                    nameof(format));
            displayName = TrimToNull(name);
        }
        else
        {
            resolvedFormat = NormalizeFormat(name)
                ?? throw new ArgumentException(
                    $"不支持的 diff 报告格式 \"{name}\"，支持: {string.Join(", ", SupportedFormats)}。",
                    nameof(name));
            displayName = null;
        }

        return resolvedFormat switch
        {
            "console" or "text" => BuildPlainText(report, displayName, TrimToNull(basePath), TrimToNull(minePath)),
            "markdown" => BuildMarkdown(report, displayName, TrimToNull(basePath), TrimToNull(minePath)),
            _ => BuildJson(report, TrimToNull(basePath), TrimToNull(minePath)),
        };
    }

    /// <summary>console 格式（可读分组报告；无 ANSI 颜色）。</summary>
    public static string FormatConsole(
        DiffReport report,
        string? name = null,
        string? basePath = null,
        string? minePath = null)
    {
        return Format(name, report, "console", basePath, minePath);
    }

    /// <summary>text 格式（与 console 相同，无颜色控制符）。</summary>
    public static string FormatText(
        DiffReport report,
        string? name = null,
        string? basePath = null,
        string? minePath = null)
    {
        return Format(name, report, "text", basePath, minePath);
    }

    /// <summary>markdown 格式（标题 + Added/Removed/Changed 小节 + 代码围栏）。</summary>
    public static string FormatMarkdown(
        DiffReport report,
        string? name = null,
        string? basePath = null,
        string? minePath = null)
    {
        return Format(name, report, "markdown", basePath, minePath);
    }

    /// <summary>json 格式（System.Text.Json；结构见契约 B）。</summary>
    public static string FormatJson(
        DiffReport report,
        string? name = null,
        string? basePath = null,
        string? minePath = null)
    {
        return Format(name, report, "json", basePath, minePath);
    }

    private static string? NormalizeFormat(string? format)
    {
        if (format is null)
            return null;

        var trimmed = format.Trim();
        if (trimmed.Length == 0)
            return null;

        foreach (var supported in SupportedFormats)
        {
            if (string.Equals(trimmed, supported, StringComparison.OrdinalIgnoreCase))
                return supported;
        }

        return null;
    }

    private static string? TrimToNull(string? value)
    {
        if (value is null)
            return null;

        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static int EffectiveMaxValueLength(DiffReport report)
    {
        return report.MaxValueLength > 0 ? report.MaxValueLength : 160;
    }

    private static string BuildPlainText(DiffReport report, string? name, string? basePath, string? minePath)
    {
        if (!report.HasChanges)
            return "No differences.\n";

        var maxLength = EffectiveMaxValueLength(report);
        var builder = new StringBuilder();
        builder.Append("UAsset Diff");
        if (name is not null)
            builder.Append(": ").Append(name);
        builder.Append('\n');

        if (basePath is not null)
            builder.Append("  Base: ").Append(basePath).Append('\n');
        if (minePath is not null)
            builder.Append("  Mine: ").Append(minePath).Append('\n');

        builder.Append('\n');
        AppendPlainSection(builder, "+", "Added", ChangeKind.Added, report, maxLength);
        AppendPlainSection(builder, "-", "Removed", ChangeKind.Removed, report, maxLength);
        AppendPlainSection(builder, "~", "Changed", ChangeKind.Changed, report, maxLength);
        AppendPlainBinarySection(builder, report);

        if (report.Ignored.Count > 0)
        {
            const int maxListedIgnored = 20;
            builder.Append("! Ignored (").Append(report.Ignored.Count).Append(")\n");
            var listed = 0;
            foreach (var entry in report.Ignored)
            {
                if (listed >= maxListedIgnored)
                {
                    builder.Append("  ... (")
                        .Append((report.Ignored.Count - maxListedIgnored).ToString(CultureInfo.InvariantCulture))
                        .Append(" more)\n");
                    break;
                }

                builder.Append("  ").Append(entry.Path).Append('\n');
                listed++;
            }

            builder.Append('\n');
        }

        AppendSummaryLine(builder, report);
        return builder.ToString();
    }

    private static void AppendPlainSection(
        StringBuilder builder,
        string symbol,
        string title,
        ChangeKind kind,
        DiffReport report,
        int maxLength)
    {
        var count = 0;
        foreach (var entry in report.Changes)
        {
            if (entry.Kind == kind && !entry.IsBinary)
                count++;
        }

        if (count == 0)
            return;

        builder.Append(symbol).Append(' ').Append(title).Append(" (").Append(count).Append(")\n");
        foreach (var entry in report.Changes)
        {
            if (entry.Kind != kind || entry.IsBinary)
                continue;

            builder.Append("  ").Append(entry.Path).Append(": ");
            AppendPlainValue(builder, entry, kind, maxLength);
            builder.Append('\n');
        }

        builder.Append('\n');
    }

    /// <summary>二进制载荷兜底变更单独分组：只列前 <see cref="MaxListedBinaryChanges"/> 条，避免淹没语义差异。</summary>
    private static void AppendPlainBinarySection(StringBuilder builder, DiffReport report)
    {
        const int maxListedBinaryChanges = 10;

        var count = 0;
        foreach (var entry in report.Changes)
        {
            if (entry.IsBinary)
                count++;
        }

        if (count == 0)
            return;

        builder.Append("* Binary payload changes (").Append(count).Append(")\n");
        var listed = 0;
        foreach (var entry in report.Changes)
        {
            if (!entry.IsBinary)
                continue;

            if (listed >= maxListedBinaryChanges)
                break;

            builder.Append("  ").Append(entry.Path).Append(" (").Append(entry.Kind).Append(")\n");
            listed++;
        }

        if (count > listed)
        {
            builder.Append("  +")
                .Append((count - listed).ToString(CultureInfo.InvariantCulture))
                .Append(" more (use --format=json or --ignore-payloads)\n");
        }

        builder.Append('\n');
    }

    private static void AppendPlainValue(StringBuilder builder, DiffEntry entry, ChangeKind kind, int maxLength)
    {
        switch (kind)
        {
            case ChangeKind.Added:
                builder.Append(DiffText.Display(entry.MineValue, maxLength));
                break;
            case ChangeKind.Removed:
                builder.Append(DiffText.Display(entry.BaseValue, maxLength));
                break;
            default:
                builder.Append(DiffText.Display(entry.BaseValue, maxLength))
                    .Append(" -> ")
                    .Append(DiffText.Display(entry.MineValue, maxLength));
                break;
        }
    }

    private static void AppendSummaryLine(StringBuilder builder, DiffReport report)
    {
        var summary = report.Summary;
        builder.Append("Summary: ")
            .Append(summary.Changed.ToString(CultureInfo.InvariantCulture)).Append(" changed, ")
            .Append(summary.Added.ToString(CultureInfo.InvariantCulture)).Append(" added, ")
            .Append(summary.Removed.ToString(CultureInfo.InvariantCulture)).Append(" removed, ")
            .Append(summary.BinaryChanged.ToString(CultureInfo.InvariantCulture)).Append(" binary, ")
            .Append(summary.Ignored.ToString(CultureInfo.InvariantCulture)).Append(" ignored\n");
    }

    private static string BuildMarkdown(DiffReport report, string? name, string? basePath, string? minePath)
    {
        if (!report.HasChanges)
            return "No differences.\n";

        var maxLength = EffectiveMaxValueLength(report);
        var builder = new StringBuilder();
        builder.Append("# UAsset Diff\n\n");

        if (name is not null)
            builder.Append("**Asset:** `").Append(name).Append("`\n\n");
        if (basePath is not null)
            builder.Append("**Base:** `").Append(basePath).Append("`\n\n");
        if (minePath is not null)
            builder.Append("**Mine:** `").Append(minePath).Append("`\n\n");

        AppendMarkdownSection(builder, "Added", ChangeKind.Added, report, maxLength);
        AppendMarkdownSection(builder, "Removed", ChangeKind.Removed, report, maxLength);
        AppendMarkdownSection(builder, "Changed", ChangeKind.Changed, report, maxLength);
        AppendMarkdownBinarySection(builder, report);

        var summary = report.Summary;
        builder.Append("**Summary:** ")
            .Append(summary.Changed.ToString(CultureInfo.InvariantCulture)).Append(" changed, ")
            .Append(summary.Added.ToString(CultureInfo.InvariantCulture)).Append(" added, ")
            .Append(summary.Removed.ToString(CultureInfo.InvariantCulture)).Append(" removed, ")
            .Append(summary.BinaryChanged.ToString(CultureInfo.InvariantCulture)).Append(" binary, ")
            .Append(summary.Ignored.ToString(CultureInfo.InvariantCulture)).Append(" ignored\n");
        return builder.ToString();
    }

    private static void AppendMarkdownSection(
        StringBuilder builder,
        string title,
        ChangeKind kind,
        DiffReport report,
        int maxLength)
    {
        var count = 0;
        foreach (var entry in report.Changes)
        {
            if (entry.Kind == kind && !entry.IsBinary)
                count++;
        }

        if (count == 0)
            return;

        builder.Append("## ").Append(title).Append(" (").Append(count).Append(")\n\n");
        builder.Append("```text\n");
        foreach (var entry in report.Changes)
        {
            if (entry.Kind != kind || entry.IsBinary)
                continue;

            builder.Append(entry.Path).Append(": ");
            AppendPlainValue(builder, entry, kind, maxLength);
            builder.Append('\n');
        }

        builder.Append("```\n\n");
    }

    /// <summary>markdown 的二进制载荷变更分组（前 10 条 + 提示）。</summary>
    private static void AppendMarkdownBinarySection(StringBuilder builder, DiffReport report)
    {
        const int maxListedBinaryChanges = 10;

        var count = 0;
        foreach (var entry in report.Changes)
        {
            if (entry.IsBinary)
                count++;
        }

        if (count == 0)
            return;

        builder.Append("## Binary payload changes (").Append(count).Append(")\n\n");
        builder.Append("```text\n");
        var listed = 0;
        foreach (var entry in report.Changes)
        {
            if (!entry.IsBinary)
                continue;

            if (listed >= maxListedBinaryChanges)
                break;

            builder.Append(entry.Path).Append(" (").Append(entry.Kind).Append(")\n");
            listed++;
        }

        builder.Append("```\n\n");

        if (count > listed)
        {
            builder.Append("+")
                .Append((count - listed).ToString(CultureInfo.InvariantCulture))
                .Append(" more (use --format=json or --ignore-payloads)\n\n");
        }
    }

    private static string BuildJson(DiffReport report, string? basePath, string? minePath)
    {
        var maxLength = EffectiveMaxValueLength(report);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            // 报告文件给人看，也用于 CI；不做 HTML 转义，但字符串内引号仍会按 JSON 规则转义。
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteString("base", basePath ?? string.Empty);
            writer.WriteString("mine", minePath ?? string.Empty);
            writer.WriteBoolean("hasChanges", report.HasChanges);

            writer.WriteStartObject("summary");
            writer.WriteNumber("changed", report.Summary.Changed);
            writer.WriteNumber("added", report.Summary.Added);
            writer.WriteNumber("removed", report.Summary.Removed);
            writer.WriteNumber("ignored", report.Summary.Ignored);
            writer.WriteNumber("binaryChanged", report.Summary.BinaryChanged);
            writer.WriteEndObject();

            writer.WriteStartArray("changes");
            foreach (var entry in report.Changes)
                WriteJsonEntry(writer, entry, maxLength);
            writer.WriteEndArray();

            writer.WriteStartArray("ignored");
            foreach (var entry in report.Ignored)
                WriteJsonEntry(writer, entry, maxLength);
            writer.WriteEndArray();

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteJsonEntry(Utf8JsonWriter writer, DiffEntry entry, int maxLength)
    {
        writer.WriteStartObject();
        writer.WriteString("path", entry.Path);
        writer.WriteString("kind", entry.Kind.ToString());
        writer.WritePropertyName("base");
        DiffText.WriteJsonValue(writer, entry.BaseValue, maxLength);
        writer.WritePropertyName("mine");
        DiffText.WriteJsonValue(writer, entry.MineValue, maxLength);
        writer.WriteBoolean("binary", entry.IsBinary);
        writer.WriteEndObject();
    }
}

/// <summary>报告中的值显示 / 转义 / JSON 值写入工具。</summary>
internal static class DiffText
{
    /// <summary>把任意值显示为单行文本（容器显示为占位摘要），并按 maxLength 截断。</summary>
    public static string Display(object? value, int maxLength)
    {
        string text;
        if (value is null)
        {
            text = string.Empty;
        }
        else if (DiffValues.TryGetDictionary(value, out var dictionary))
        {
            text = dictionary.Count == 0
                ? "{}"
                : "{" + dictionary.Count.ToString(CultureInfo.InvariantCulture) + " keys}";
        }
        else if (DiffValues.TryGetList(value, out var list))
        {
            text = list.Count == 0
                ? "[]"
                : "[" + list.Count.ToString(CultureInfo.InvariantCulture) + " items]";
        }
        else
        {
            text = Escape(DiffValues.ScalarText(value));
            if (value is string && text.Length == 0)
                text = "\"\"";
        }

        return Truncate(text, maxLength);
    }

    /// <summary>写入 JSON 值：标量保持原生 JSON 类型；容器写显示摘要字符串。</summary>
    public static void WriteJsonValue(Utf8JsonWriter writer, object? value, int maxLength)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                return;
            case string text:
                writer.WriteStringValue(text);
                return;
            case bool boolean:
                writer.WriteBooleanValue(boolean);
                return;
            case sbyte number:
                writer.WriteNumberValue(number);
                return;
            case byte number:
                writer.WriteNumberValue(number);
                return;
            case short number:
                writer.WriteNumberValue(number);
                return;
            case ushort number:
                writer.WriteNumberValue(number);
                return;
            case int number:
                writer.WriteNumberValue(number);
                return;
            case uint number:
                writer.WriteNumberValue(number);
                return;
            case long number:
                writer.WriteNumberValue(number);
                return;
            case ulong number:
                writer.WriteNumberValue(number);
                return;
            case decimal number:
                writer.WriteNumberValue(number);
                return;
            case float number when float.IsFinite(number):
                writer.WriteNumberValue(number);
                return;
            case double number when double.IsFinite(number):
                writer.WriteNumberValue(number);
                return;
            case char character:
                writer.WriteStringValue(character.ToString());
                return;
            default:
                writer.WriteStringValue(Display(value, maxLength));
                return;
        }
    }

    /// <summary>转义单行显示中会破坏排版的字符。</summary>
    public static string Escape(string text)
    {
        if (text.IndexOf('\r') < 0 && text.IndexOf('\n') < 0 && text.IndexOf('\t') < 0)
            return text;

        return text.Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);
    }

    /// <summary>按最大长度截断（超长时以 "..." 结尾）；maxLength &lt;= 0 表示不截断。</summary>
    public static string Truncate(string text, int maxLength)
    {
        if (maxLength <= 0 || text.Length <= maxLength)
            return text;

        if (maxLength <= 3)
            return text[..maxLength];

        return text[..(maxLength - 3)] + "...";
    }
}