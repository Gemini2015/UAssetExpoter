using System.Globalization;
using System.Text.Json;
using UAssetExporter.BlueprintGraph;

namespace UAssetExporter.Presentation;

/// <summary>
/// 语义 diff 展示值格式化：报告内嵌 <c>semantic.changes[]</c> / <c>semantic.concise.changes[]</c> 的
/// <c>base</c>/<c>mine</c> 文本与 S1 快照变更 4 元组 <c>["@", left, right, rawRef]</c> 的 left/right
/// 必须逐字符一致（前端用 rawRef 交叉引用，测试也按同口径断言），因此两条链路共用本格式化器。
/// <para>
/// 规则（与 v4 报告契约一致）：string 原样；bool → true/false；IFormattable 用 InvariantCulture；
/// 容器等其它值走 <see cref="GraphJson"/> 序列化；随后把 <c>\r\n\t</c> 转义为可见文本；
/// 超过 <paramref name="maxLength"/> 时截断为 <c>前 maxLength-3 字符 + "..."</c> 并置 <c>truncated</c>。
/// </para>
/// </summary>
internal static class ReportValueFormatter
{
    /// <summary>报告内嵌语义值与快照 4 元组的展示文本长度上限（契约：400 字符）。</summary>
    public const int DisplayValueLength = 400;

    /// <summary>
    /// 把导出树取值格式化为展示文本。null 返回空串（调用方负责 null 的 “该侧不存在” 语义）。
    /// </summary>
    public static string Format(object? value, int maxLength, out bool truncated)
    {
        truncated = false;
        string text;
        switch (value)
        {
            case null:
                return "";
            case string s:
                text = s;
                break;
            case bool b:
                text = b ? "true" : "false";
                break;
            case IFormattable formattable:
                try
                {
                    text = formattable.ToString(null, CultureInfo.InvariantCulture) ?? "";
                }
                catch (FormatException)
                {
                    text = formattable.ToString() ?? "";
                }

                break;
            default:
                try
                {
                    text = JsonSerializer.Serialize(value, GraphJson.Options);
                }
                catch (NotSupportedException)
                {
                    text = value.ToString() ?? value.GetType().Name;
                }

                break;
        }

        text = EscapeLineBreaks(text);
        if (maxLength > 0 && text.Length > maxLength)
        {
            truncated = true;
            text = text[..(maxLength - 3)] + "...";
        }

        return text;
    }

    /// <summary>
    /// 快照 4 元组的单侧展示文本：null（该侧不存在）→ null；其余与报告 semantic 载荷同口径。
    /// </summary>
    public static string? FormatChangeSide(object? value)
    {
        return value is null ? null : Format(value, DisplayValueLength, out _);
    }

    private static string EscapeLineBreaks(string text)
    {
        if (text.IndexOf('\r') < 0 && text.IndexOf('\n') < 0 && text.IndexOf('\t') < 0)
            return text;
        return text.Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);
    }
}