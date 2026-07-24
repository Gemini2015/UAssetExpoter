using System.Security.Cryptography;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;

namespace UAssetExporter.Converters;

/// <summary>
/// 将 UAssetAPI 的 PropertyData 转换为可序列化为 YAML 的 object
/// </summary>
public class PropertyConverter
{
    private readonly ReferenceResolver _resolver;
    private readonly UAsset _asset;

    public PropertyConverter(UAsset asset, ReferenceResolver resolver)
    {
        _asset = asset;
        _resolver = resolver;
    }

    public Dictionary<string, object?> ConvertProperties(IList<PropertyData> properties)
    {
        var result = new Dictionary<string, object?>();

        foreach (var prop in properties)
        {
            var name = prop.Name.ToString();
            if (name == "None") continue;

            var value = ConvertProperty(prop);
            result[name] = value;
        }

        return result;
    }

    public object? ConvertProperty(PropertyData prop)
    {
        // 使用 if-else 避免泛型类型层次导致的 pattern matching 歧义
        if (prop is BoolPropertyData boolProp) return boolProp.Value;
        if (prop is IntPropertyData intProp) return intProp.Value;
        if (prop is UInt16PropertyData uint16Prop) return uint16Prop.Value;
        if (prop is UInt32PropertyData uint32Prop) return uint32Prop.Value;
        if (prop is UInt64PropertyData uint64Prop) return (long)uint64Prop.Value;
        if (prop is Int8PropertyData int8Prop) return int8Prop.Value;
        if (prop is Int16PropertyData int16Prop) return int16Prop.Value;
        if (prop is Int64PropertyData int64Prop) return int64Prop.Value;
        if (prop is FloatPropertyData floatProp) return floatProp.Value;
        if (prop is DoublePropertyData doubleProp) return doubleProp.Value;

        if (prop is StrPropertyData strProp) return strProp.Value?.ToString();
        if (prop is NamePropertyData nameProp) return nameProp.Value?.ToString();
        if (prop is TextPropertyData textProp) return textProp.Value?.ToString();

        if (prop is EnumPropertyData enumProp) return enumProp.Value.ToString();

        // Soft 引用类型
        if (prop is SoftObjectPropertyData softObjProp)
            return ConvertFSoftObjectPath(softObjProp.Value);

        if (prop is SoftObjectPathPropertyData softPathProp)
            return ConvertSoftObjectPathString(softPathProp);

        // Hard 引用 (ObjectPropertyData)
        if (prop is ObjectPropertyData objProp)
            return _resolver.ResolveHardReference(objProp.Value);

        // 容器类型
        if (prop is StructPropertyData structProp) return ConvertStruct(structProp);
        if (prop is ArrayPropertyData arrayProp) return ConvertArray(arrayProp);
        if (prop is MapPropertyData mapProp) return ConvertMap(mapProp);
        if (prop is SetPropertyData setProp) return ConvertSet(setProp);

        // 字节
        if (prop is BytePropertyData byteProp) return ConvertByte(byteProp);

        // Guid
        if (prop is GuidPropertyData guidProp) return guidProp.Value.ToString();

        return ConvertFallback(prop);
    }

    private string ConvertFSoftObjectPath(FSoftObjectPath path)
    {
        var packageName = path.AssetPath.PackageName?.ToString();
        var assetName = path.AssetPath.AssetName?.ToString();
        var subPath = path.SubPathString?.ToString();

        // PackageName 通常是 /Game/Path/To/Asset
        // AssetName 通常是资产名（和路径最后一段相同）
        // 只用 PackageName 即可避免重复
        var fullPath = packageName ?? "";

        if (string.IsNullOrEmpty(fullPath) || fullPath == "None")
        {
            // 回退到 AssetName
            if (!string.IsNullOrEmpty(assetName) && assetName != "None")
                fullPath = assetName;
            else
                return "TSoftObjectPtr[null]";
        }

        if (!string.IsNullOrEmpty(subPath) && subPath != "None")
            fullPath += $":{subPath}";

        return $"TSoftObjectPtr[{fullPath}]";
    }

    private string ConvertSoftObjectPathString(SoftObjectPathPropertyData softPathProp)
    {
        // SoftObjectPathPropertyData.Path 是 FString
        var pathStr = softPathProp.Path?.ToString();
        if (string.IsNullOrEmpty(pathStr))
        {
            // 也尝试通过 Value（继承的 FSoftObjectPath）获取
            return ConvertFSoftObjectPath(softPathProp.Value);
        }
        return $"TSoftObjectPtr[{pathStr}]";
    }

    private object? ConvertStruct(StructPropertyData structProp)
    {
        var value = structProp.Value;
        if (value == null || value.Count == 0)
            return null;

        var structType = structProp.StructType?.ToString();

        if (IsCompactStruct(structType))
            return ConvertCompactStruct(value);

        // 如果 struct 只有一个非None子属性且名字和 structType 相同，直接取其值
        var meaningful = value.Where(p => p.Name.ToString() != "None").ToList();
        if (meaningful.Count == 1 && meaningful[0] is StructPropertyData innerStruct)
        {
            var innerType = innerStruct.StructType?.ToString();
            if (IsCompactStruct(innerType))
                return ConvertCompactStruct(innerStruct.Value);
        }

        return ConvertProperties(value);
    }

    private bool IsCompactStruct(string? structType)
    {
        if (string.IsNullOrEmpty(structType)) return false;
        return structType is "Vector" or "Vector2D" or "Vector4" or
            "Rotator" or "Quat" or
            "LinearColor" or "Color" or
            "IntPoint" or "IntVector";
    }

    private string ConvertCompactStruct(List<PropertyData> value)
    {
        var parts = value
            .Where(p => p.Name.ToString() != "None")
            .Select(p => $"{p.Name}={FormatCompactValue(p)}")
            .ToList();
        return $"({string.Join(", ", parts)})";
    }

    private string FormatCompactValue(PropertyData prop)
    {
        if (prop is FloatPropertyData f) return f.Value.ToString("G");
        if (prop is DoublePropertyData d) return d.Value.ToString("G");
        if (prop is IntPropertyData i) return i.Value.ToString();
        if (prop is BytePropertyData b) return b.Value.ToString();
        return prop.RawValue?.ToString() ?? "0";
    }

    private object? ConvertArray(ArrayPropertyData arrayProp)
    {
        var value = arrayProp.Value;
        if (value == null || value.Length == 0)
            return new List<object?>();

        if (value.Length > 100 && value.All(v => v is BytePropertyData))
            return ComputeByteArrayDigest(value);

        return value.Select(ConvertProperty).ToList();
    }

    private object? ConvertMap(MapPropertyData mapProp)
    {
        var map = mapProp.Value;
        if (map == null || map.Count == 0)
            return new Dictionary<string, object?>();

        var result = new Dictionary<string, object?>();
        var keys = map.Keys.ToList();
        var values = map.Values.ToList();

        for (int i = 0; i < keys.Count; i++)
        {
            var key = ConvertProperty(keys[i])?.ToString() ?? $"key_{i}";
            var val = i < values.Count ? ConvertProperty(values[i]) : null;
            // 避免重复 key
            if (result.ContainsKey(key))
                key = $"{key}_{i}";
            result[key] = val;
        }
        return result;
    }

    private object? ConvertSet(SetPropertyData setProp)
    {
        var value = setProp.Value;
        if (value == null || value.Length == 0)
            return new List<object?>();

        return value.Select(ConvertProperty).ToList();
    }

    private object? ConvertByte(BytePropertyData byteProp)
    {
        if (byteProp.ByteType == BytePropertyType.Byte)
            return byteProp.Value;
        return byteProp.EnumValue?.ToString() ?? byteProp.Value.ToString();
    }

    private string ComputeByteArrayDigest(PropertyData[] byteArray)
    {
        var bytes = byteArray.OfType<BytePropertyData>().Select(b => b.Value).ToArray();
        var hash = MD5.HashData(bytes);
        return $"md5[{Convert.ToHexString(hash).ToLower()}]";
    }

    private object? ConvertFallback(PropertyData prop)
    {
        var rawValue = prop.RawValue;
        if (rawValue == null) return null;

        if (rawValue is byte[] bytes)
        {
            if (bytes.Length > 64)
            {
                var hash = MD5.HashData(bytes);
                return $"binary[{bytes.Length} bytes, md5:{Convert.ToHexString(hash).ToLower()}]";
            }
            return Convert.ToBase64String(bytes);
        }

        return rawValue.ToString();
    }
}
