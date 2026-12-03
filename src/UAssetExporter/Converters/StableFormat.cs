using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using UAssetAPI.UnrealTypes;

namespace UAssetExporter.Converters;

/// <summary>
/// 确定性输出辅助：所有数字/结构体文本格式化都走 InvariantCulture，
/// 所有 hash 都是小写 32 位 hex，避免 locale / 文化差异导致 YAML 字节变化。
/// </summary>
public static class StableFormat
{
    private const int MaxHashDepth = 8;
    private const int MaxHashCollectionItems = 512;

    public static string Md5Hex(byte[] data)
    {
        return "md5[" + Convert.ToHexString(MD5.HashData(data)).ToLowerInvariant() + "]";
    }

    public static string Md5String(string value)
    {
        return Md5Hex(Encoding.UTF8.GetBytes(value));
    }

    /// <summary>格式 "md5[&lt;32hex&gt;] (&lt;N&gt; bytes)"，用于 Payloads 等载荷摘要。</summary>
    public static string BinarySummary(byte[] data)
    {
        return $"{Md5Hex(data)} ({data.Length.ToString(CultureInfo.InvariantCulture)} bytes)";
    }

    public static string Float(float value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    public static string Double(double value)
    {
        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    public static string Decimal(decimal value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    public static string Integer(long value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    public static string Integer(ulong value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    public static string Boolean(bool value)
    {
        return value ? "true" : "false";
    }

    public static string GuidText(Guid value)
    {
        return value.ToString("D");
    }

    public static string DateTimeText(DateTime value)
    {
        return value.ToString("O", CultureInfo.InvariantCulture);
    }

    public static string TimeSpanText(TimeSpan value)
    {
        return value.ToString("c", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 对任意值计算稳定 hash（用于未知类型/转换异常的兜底，保证"不丢信息"且多次导出一致）。
    /// </summary>
    public static string StableHash(object? value)
    {
        try
        {
            var builder = new StringBuilder(256);
            AppendCanonical(builder, value, 0, new HashSet<object>(ReferenceEqualityComparer.Instance));
            return Md5String(builder.ToString());
        }
        catch
        {
            return Md5String(value?.GetType().FullName ?? "<null>");
        }
    }

    private static void AppendCanonical(StringBuilder builder, object? value, int depth, HashSet<object> visited)
    {
        if (value == null)
        {
            builder.Append("<null>;");
            return;
        }

        if (depth > MaxHashDepth)
        {
            builder.Append("<max-depth:").Append(value.GetType().Name).Append(">;");
            return;
        }

        switch (value)
        {
            case string s:
                builder.Append("str:").Append(s).Append(';');
                return;
            case FString fs:
                builder.Append("str:").Append(fs.ToString()).Append(';');
                return;
            case FName fn:
                builder.Append("name:").Append(fn.ToString()).Append(';');
                return;
            case bool boolValue:
                builder.Append("bool:").Append(Boolean(boolValue)).Append(';');
                return;
            case byte byteValue:
                builder.Append("u8:").Append(byteValue.ToString(CultureInfo.InvariantCulture)).Append(';');
                return;
            case sbyte sbyteValue:
                builder.Append("i8:").Append(sbyteValue.ToString(CultureInfo.InvariantCulture)).Append(';');
                return;
            case short shortValue:
                builder.Append("i16:").Append(shortValue.ToString(CultureInfo.InvariantCulture)).Append(';');
                return;
            case ushort ushortValue:
                builder.Append("u16:").Append(ushortValue.ToString(CultureInfo.InvariantCulture)).Append(';');
                return;
            case int intValue:
                builder.Append("i32:").Append(Integer(intValue)).Append(';');
                return;
            case uint uintValue:
                builder.Append("u32:").Append(uintValue.ToString(CultureInfo.InvariantCulture)).Append(';');
                return;
            case long longValue:
                builder.Append("i64:").Append(Integer(longValue)).Append(';');
                return;
            case ulong ulongValue:
                builder.Append("u64:").Append(Integer(ulongValue)).Append(';');
                return;
            case float f:
                builder.Append("f32:").Append(Float(f)).Append(';');
                return;
            case double d:
                builder.Append("f64:").Append(Double(d)).Append(';');
                return;
            case decimal de:
                builder.Append("dec:").Append(Decimal(de)).Append(';');
                return;
            case Guid g:
                builder.Append("guid:").Append(GuidText(g)).Append(';');
                return;
            case DateTime dt:
                builder.Append("dt:").Append(DateTimeText(dt)).Append(';');
                return;
            case TimeSpan ts:
                builder.Append("ts:").Append(TimeSpanText(ts)).Append(';');
                return;
            case FPackageIndex pi:
                builder.Append("idx:").Append(Integer(pi.Index)).Append(';');
                return;
            case byte[] bytes:
                builder.Append("bytes:").Append(Md5Hex(bytes)).Append(':').Append(bytes.Length.ToString(CultureInfo.InvariantCulture)).Append(';');
                return;
        }

        var type = value.GetType();
        if (type.IsEnum)
        {
            builder.Append("enum:").Append(value.ToString()).Append(';');
            return;
        }

        if (value is IDictionary dictionary)
        {
            var entries = new List<(string Key, object? Value)>();
            foreach (DictionaryEntry entry in dictionary)
            {
                entries.Add((CanonicalString(entry.Key), entry.Value));
            }
            entries.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            builder.Append("dict:").Append(entries.Count.ToString(CultureInfo.InvariantCulture)).Append(';');
            foreach (var entry in entries)
            {
                builder.Append('[').Append(entry.Key).Append("]=");
                AppendCanonical(builder, entry.Value, depth + 1, visited);
            }
            return;
        }

        if (value is IEnumerable enumerable)
        {
            var items = new List<object?>();
            foreach (var item in enumerable)
            {
                items.Add(item);
                if (items.Count >= MaxHashCollectionItems) break;
            }
            builder.Append("list:").Append(items.Count.ToString(CultureInfo.InvariantCulture)).Append(';');
            foreach (var item in items)
            {
                AppendCanonical(builder, item, depth + 1, visited);
            }
            return;
        }

        if (!type.IsValueType && !visited.Add(value))
        {
            builder.Append("<cycle:").Append(type.Name).Append(">;");
            return;
        }

        try
        {
            builder.Append("obj:").Append(type.FullName).Append('{');
            var members = GetCanonicalMembers(type);
            foreach (var member in members)
            {
                builder.Append(member.Name).Append('=');
                object? memberValue = null;
                try
                {
                    memberValue = member.Getter(value);
                }
                catch
                {
                    // ignore unreadable member; keep hashing the rest
                }
                AppendCanonical(builder, memberValue, depth + 1, visited);
            }
            builder.Append("};");
        }
        finally
        {
            if (!type.IsValueType) visited.Remove(value);
        }
    }

    private static List<(string Name, Func<object, object?> Getter)> GetCanonicalMembers(Type type)
    {
        var members = new List<(string Name, Func<object, object?> Getter, int Token)>();

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            var captured = field;
            members.Add((field.Name, target => captured.GetValue(target), field.MetadataToken));
        }

        // 只读场景下属性可能比字段更重要；同名字段优先，避免重复。
        var fieldNames = new HashSet<string>(members.Select(m => m.Name), StringComparer.Ordinal);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0) continue;
            if (fieldNames.Contains(property.Name)) continue;
            var captured = property;
            members.Add((property.Name, target => captured.GetValue(target), property.MetadataToken));
        }

        members.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return members.Select(m => (m.Name, m.Getter)).ToList();
    }

    private static string CanonicalString(object? value)
    {
        var builder = new StringBuilder(64);
        AppendCanonical(builder, value, MaxHashDepth - 1, new HashSet<object>(ReferenceEqualityComparer.Instance));
        return builder.ToString();
    }
}