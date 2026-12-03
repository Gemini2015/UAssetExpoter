using System.Collections;
using System.Globalization;

namespace UAssetExporter.Diff;

/// <summary>
/// 导出对象树（Dictionary / List / 标量）的通用取值与比较工具。
/// 不依赖任何具体导出键（Package/Payloads/ExtrasHash 等），对任意字典树成立。
/// </summary>
internal static class DiffValues
{
    /// <summary>尝试将值视为字符串键字典（含非泛型 IDictionary 兜底）。</summary>
    public static bool TryGetDictionary(object? value, out IReadOnlyDictionary<string, object?> dictionary)
    {
        if (value is IReadOnlyDictionary<string, object?> readOnlyDictionary)
        {
            dictionary = readOnlyDictionary;
            return true;
        }

        if (value is IDictionary nonGenericDictionary)
        {
            var copy = new Dictionary<string, object?>(nonGenericDictionary.Count, StringComparer.Ordinal);
            foreach (DictionaryEntry entry in nonGenericDictionary)
            {
                if (entry.Key is not string key)
                {
                    dictionary = null!;
                    return false;
                }

                copy[key] = entry.Value;
            }

            dictionary = copy;
            return true;
        }

        dictionary = null!;
        return false;
    }

    /// <summary>尝试将值视为列表（含非泛型 IList / 任意 IEnumerable 兜底；字符串不算列表）。</summary>
    public static bool TryGetList(object? value, out IReadOnlyList<object?> list)
    {
        if (value is string || value is null)
        {
            list = null!;
            return false;
        }

        if (value is IReadOnlyList<object?> readOnlyList)
        {
            list = readOnlyList;
            return true;
        }

        if (value is IList nonGenericList)
        {
            var copy = new List<object?>(nonGenericList.Count);
            foreach (var item in nonGenericList)
                copy.Add(item);
            list = copy;
            return true;
        }

        if (value is IEnumerable enumerable)
        {
            var copy = new List<object?>();
            foreach (var item in enumerable)
                copy.Add(item);
            list = copy;
            return true;
        }

        list = null!;
        return false;
    }

    /// <summary>值是否为数值类型（bool 不算数值）。</summary>
    public static bool IsNumber(object? value)
    {
        return value is sbyte or byte or short or ushort or int or uint or long or ulong
            or float or double or decimal;
    }

    /// <summary>
    /// 标量相等判断：数值之间按 invariant 数值语义比较（25 与 25.0 相等），
    /// 其它类型按 invariant 稳定文本比较。
    /// </summary>
    public static bool ScalarEquals(object? left, object? right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left is null || right is null)
            return false;

        if (IsNumber(left) && IsNumber(right))
            return NumberEquals(left, right);

        return string.Equals(ScalarText(left), ScalarText(right), StringComparison.Ordinal);
    }

    /// <summary>
    /// 标量的稳定文本表示（locale 无关）。用于比较与展示；容器返回类型名占位。
    /// </summary>
    public static string ScalarText(object? value)
    {
        return value switch
        {
            null => string.Empty,
            string text => text,
            bool boolean => boolean ? "true" : "false",
            char character => character.ToString(),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
            _ => value.ToString() ?? string.Empty,
        };
    }

    private static bool NumberEquals(object left, object right)
    {
        if (left is double or float || right is double or float)
        {
            var leftDouble = Convert.ToDouble(left, CultureInfo.InvariantCulture);
            var rightDouble = Convert.ToDouble(right, CultureInfo.InvariantCulture);
            return leftDouble.Equals(rightDouble);
        }

        try
        {
            return Convert.ToDecimal(left, CultureInfo.InvariantCulture)
                == Convert.ToDecimal(right, CultureInfo.InvariantCulture);
        }
        catch (OverflowException)
        {
            return Convert.ToDouble(left, CultureInfo.InvariantCulture)
                .Equals(Convert.ToDouble(right, CultureInfo.InvariantCulture));
        }
    }
}