using System.Buffers.Binary;
using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;

namespace UAssetExporter.Converters;

/// <summary>
/// 将 UAssetAPI 的 PropertyData 转换为可序列化为 YAML 的 object。
///
/// 设计要点：
/// - 所有数字/紧凑结构体文本都使用 InvariantCulture，保证同一资产多次导出字节一致；
/// - 单个属性转换失败时输出稳定占位（异常类型 + 属性类型 + 原始数据 hash），绝不中断整份导出；
/// - 覆盖 UAssetAPI 的"原生基元属性类型"（Vector/Rotator/LinearColor/MaterialInput 等），
///   它们不走 StructPropertyData 而直接挂在 Export.Data 上，不处理会丢信息；
/// - 未知类型兜底一定附带稳定 hash，禁止只输出 RawValue.ToString()。
/// </summary>
public class PropertyConverter
{
    private const int MaxGraphDepth = 8;
    private const int MaxRenderedCollectionItems = 512;
    private const int MaxInlineCompactCollectionItems = 16;

    /// <summary>FInstancedStruct 的 StructType 名（UAssetAPI 1.1.0 无自定义序列化支持，只会给出 RawStructPropertyData）。</summary>
    private const string InstancedStructTypeName = "InstancedStruct";

    /// <summary>FInstancedStruct 原始字节头：FPackageIndex（内部 UScriptStruct 引用）+ int32（后续字节数）。</summary>
    private const int InstancedStructHeaderBytes = 8;

    /// <summary>解码 InstancedStruct 时的属性数上限（防御异常数据导致的无界循环）。</summary>
    private const int MaxDecodedStructProperties = 4096;

    private static readonly ConcurrentDictionary<Type, PropertyInfo?> ValuePropertyCache = new();
    private static readonly ConcurrentDictionary<Type, bool> MaterialInputTypeCache = new();
    private static readonly ConcurrentDictionary<Type, FieldInfo[]> PublicFieldCache = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> PublicPropertyCache = new();
    private static readonly string[] CompactStructTypes =
    {
        "Vector", "Vector2D", "Vector4", "Vector2f", "Vector3f", "Vector4f",
        "Rotator", "Quat", "Plane", "LinearColor", "Color",
        "IntPoint", "IntVector", "IntVector2",
        "Box", "Box2D", "Box2f", "Matrix", "TwoVectors",
        "FrameNumber", "DeprecateSlateVector2D",
    };

    private readonly ReferenceResolver _resolver;
    private readonly UAsset _asset;

    public PropertyConverter(UAsset asset, ReferenceResolver resolver)
    {
        _asset = asset;
        _resolver = resolver;
    }

    public Dictionary<string, object?> ConvertProperties(IList<PropertyData>? properties)
    {
        var result = new Dictionary<string, object?>();
        if (properties == null) return result;

        foreach (var prop in properties)
        {
            if (prop == null) continue;

            var name = GetPropertyName(prop);
            if (string.IsNullOrEmpty(name) || name == "None") continue;

            // Unreal 的静态数组会用相同 Name + 不同 ArrayIndex 表示，直接覆盖会静默丢失数据。
            if (prop.ArrayIndex > 0)
                name = name + "[" + prop.ArrayIndex.ToString(CultureInfo.InvariantCulture) + "]";

            if (result.ContainsKey(name))
            {
                var suffix = prop.ArrayIndex.ToString(CultureInfo.InvariantCulture);
                var unique = name + "#" + suffix;
                var counter = 1;
                while (result.ContainsKey(unique))
                    unique = name + "#" + suffix + "_" + (counter++).ToString(CultureInfo.InvariantCulture);
                name = unique;
            }

            try
            {
                result[name] = ConvertProperty(prop);
            }
            catch (Exception ex)
            {
                result[name] = BuildErrorPlaceholder(prop, ex);
            }
        }

        return result;
    }

    public object? ConvertProperty(PropertyData prop)
    {
        if (prop == null) return null;
        try
        {
            return ConvertPropertyCore(prop);
        }
        catch (Exception ex)
        {
            return BuildErrorPlaceholder(prop, ex);
        }
    }

    private object? ConvertPropertyCore(PropertyData prop)
    {
        // ---- 基础标量 ----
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

        // ---- 委托 ----
        if (prop is MulticastDelegatePropertyData multicastProp)
        {
            var delegates = multicastProp.Value;
            if (delegates == null || delegates.Length == 0) return "TMulticastDelegate[]";
            var list = new List<string>(delegates.Length);
            foreach (var item in delegates)
                list.Add(FormatDelegate(item));
            return list;
        }

        if (prop is DelegatePropertyData delegateProp)
            return FormatDelegate(delegateProp.Value);

        // ---- FieldPath ----
        if (prop is FieldPathPropertyData fieldPathProp)
        {
            var path = fieldPathProp.Value;
            if (path == null) return "FFieldPath[null]";
            var owner = _resolver.ResolvePath(path.ResolvedOwner);
            var segments = path.Path == null
                ? Array.Empty<string>()
                : path.Path.Where(n => n != null).Select(n => n.ToString()).ToArray();
            return $"FFieldPath[Owner={owner}; Path={string.Join(".", segments)}]";
        }

        // ---- Soft 引用（先判最具体的子类） ----
        if (prop is SoftClassPathPropertyData softClassPathProp)
            return FormatSoftPath(softClassPathProp.Path, softClassPathProp.Value, "TSoftClassPtr");
        if (prop is StringClassReferencePropertyData stringClassRefProp)
            return FormatSoftPath(stringClassRefProp.Path, stringClassRefProp.Value, "TSoftClassPtr");
        if (prop is SoftAssetPathPropertyData softAssetPathProp)
            return FormatSoftPath(softAssetPathProp.Path, softAssetPathProp.Value, "TSoftAssetPtr");
        if (prop is StringAssetReferencePropertyData stringAssetRefProp)
            return FormatSoftPath(stringAssetRefProp.Path, stringAssetRefProp.Value, "TSoftAssetPtr");
        if (prop is SoftObjectPathPropertyData softObjectPathProp)
            return FormatSoftObjectPath(softObjectPathProp.Value, "TSoftObjectPtr");
        if (prop is SoftObjectPropertyData softObjectProp)
            return FormatSoftObjectPath(softObjectProp.Value, "TSoftObjectPtr");

        // ---- Hard / 弱 / 接口引用（先判最具体的子类） ----
        if (prop is InterfacePropertyData interfaceProp)
            return "TInterfacePtr[" + _resolver.ResolvePath(interfaceProp.Value) + "]";
        if (prop is WeakObjectPropertyData weakObjectProp)
            return "TWeakObjectPtr[" + _resolver.ResolvePath(weakObjectProp.Value) + "]";
        if (prop is ObjectPropertyData objectProp)
            return _resolver.ResolveHardReference(objectProp.Value);
        if (prop is AssetObjectPropertyData assetObjectProp)
            return "TAssetObjectPtr[" + (assetObjectProp.Value?.ToString() ?? "null") + "]";

        // ---- 容器（Set 派生自 Array，必须先判） ----
        if (prop is StructPropertyData structProp) return ConvertStruct(structProp);
        if (prop is SetPropertyData setProp) return ConvertSet(setProp);
        if (prop is ArrayPropertyData arrayProp) return ConvertArray(arrayProp);
        if (prop is MapPropertyData mapProp) return ConvertMap(mapProp);

        // ---- 字节 / Guid / 时间 ----
        if (prop is BytePropertyData byteProp) return ConvertByte(byteProp);
        if (prop is GuidPropertyData guidProp) return StableFormat.GuidText(guidProp.Value);
        if (prop is DateTimePropertyData dateTimeProp) return StableFormat.DateTimeText(dateTimeProp.Value);
        if (prop is TimespanPropertyData timespanProp) return StableFormat.TimeSpanText(timespanProp.Value);

        // ---- 具名结构 ----
        if (prop is FloatRangePropertyData floatRangeProp)
            return $"(LowerBound={StableFormat.Float(floatRangeProp.LowerBound)}, UpperBound={StableFormat.Float(floatRangeProp.UpperBound)})";

        if (prop is SmartNamePropertyData smartNameProp)
            return $"(DisplayName={smartNameProp.DisplayName}; SmartNameID={smartNameProp.SmartNameID.ToString(CultureInfo.InvariantCulture)}; TempGUID={StableFormat.GuidText(smartNameProp.TempGUID)})";

        if (prop is GameplayTagContainerPropertyData tagContainerProp)
        {
            var tags = tagContainerProp.Value;
            if (tags == null) return new List<string>();
            return tags.Where(t => t != null).Select(t => t.ToString()).ToList();
        }

        if (prop is IntPointPropertyData intPointProp)
        {
            var point = intPointProp.Value;
            if (point == null) return null;
            if (point.Length >= 2)
                return $"(X={point[0].ToString(CultureInfo.InvariantCulture)}, Y={point[1].ToString(CultureInfo.InvariantCulture)})";
            return point.Select(v => (object?)v).ToList();
        }

        if (prop is RawStructPropertyData rawStructProp) return ConvertRawStruct(rawStructProp);

        if (prop is UnknownPropertyData unknownProp)
        {
            var data = unknownProp.Value;
            var summary = data == null ? StableFormat.BinarySummary(Array.Empty<byte>()) : StableFormat.BinarySummary(data);
            return $"unknown[SerializingPropertyType={unknownProp.SerializingPropertyType?.ToString() ?? "None"}; Data={summary}]";
        }

        // ---- 材质表达式输入（MaterialInputPropertyData&lt;T&gt; 子类） ----
        if (IsMaterialInputType(prop.GetType()))
            return ConvertMaterialInput(prop);

        // ---- 原生基元类型（PropertyData&lt;T&gt; 且 T 是数值/结构体/数组） ----
        var valueProperty = GetValueProperty(prop.GetType());
        if (valueProperty != null)
        {
            object? value = null;
            try
            {
                value = valueProperty.GetValue(prop);
            }
            catch
            {
                // 落到通用兜底
            }

            if (value is PropertyData nestedProperty)
                return ConvertProperty(nestedProperty);
            if (value != null)
            {
                // PropertyData&lt;T&gt; 中 T 本身就是值（FVector/FLinearColor/FRichCurveKey/...）
                return FormatValue(value, 0);
            }
        }

        return ConvertFallback(prop);
    }

    private static string GetPropertyName(PropertyData prop)
    {
        try
        {
            return prop.Name?.ToString() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private string FormatDelegate(FDelegate? value)
    {
        if (value == null) return "TDelegate[null]";
        var obj = _resolver.ResolvePath(value.Object);
        var function = value.Delegate?.ToString();
        if (string.IsNullOrEmpty(function) || function == "None")
            return $"TDelegate[Object={obj}]";
        return $"TDelegate[Object={obj}; Function={function}]";
    }

    private string FormatSoftPath(FString? pathString, FSoftObjectPath value, string prefix)
    {
        var text = pathString?.ToString();
        if (!string.IsNullOrEmpty(text) && text != "None")
            return $"{prefix}[{text}]";
        return FormatSoftObjectPath(value, prefix);
    }

    private string FormatSoftObjectPath(FSoftObjectPath path, string prefix)
    {
        var packageName = path.AssetPath.PackageName?.ToString();
        var assetName = path.AssetPath.AssetName?.ToString();
        var subPath = path.SubPathString?.ToString();

        var fullPath = packageName;
        if (string.IsNullOrEmpty(fullPath) || fullPath == "None")
            fullPath = assetName;

        if (string.IsNullOrEmpty(fullPath) || fullPath == "None")
            return $"{prefix}[null]";

        if (!string.IsNullOrEmpty(subPath) && subPath != "None")
            fullPath += ":" + subPath;

        return $"{prefix}[{fullPath}]";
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
        var meaningful = value.Where(p => p != null && GetPropertyName(p) != "None").ToList();
        if (meaningful.Count == 1 && meaningful[0] is StructPropertyData innerStruct)
        {
            var innerType = innerStruct.StructType?.ToString();
            if (IsCompactStruct(innerType))
                return ConvertCompactStruct(innerStruct.Value);
        }

        return ConvertProperties(value);
    }

    private static bool IsCompactStruct(string? structType)
    {
        if (string.IsNullOrEmpty(structType)) return false;
        return CompactStructTypes.Contains(structType, StringComparer.Ordinal);
    }

    /// <summary>
    /// UAssetAPI 无法语义解码的结构体（<see cref="RawStructPropertyData"/>）：优先尝试解码 FInstancedStruct，
    /// 其余一律回退为「结构体类型 + 字节级 hash」。
    /// </summary>
    private object? ConvertRawStruct(RawStructPropertyData rawStructProp)
    {
        if (TryDecodeInstancedStruct(rawStructProp, out var decoded))
            return decoded;

        var data = rawStructProp.Value;
        var summary = data == null ? StableFormat.BinarySummary(Array.Empty<byte>()) : StableFormat.BinarySummary(data);
        return $"raw-struct[StructType={rawStructProp.StructType?.ToString() ?? "None"}; Data={summary}]";
    }

    /// <summary>
    /// 解码 FInstancedStruct 的原始字节：FPackageIndex（内部 UScriptStruct 引用）+ int32（后续字节数）+ tagged property 列表。
    /// <para>
    /// 解码成功后输出 <c>{ Struct, Properties }</c>：内部 FName / 引用都经解析器还原成字符串，
    /// 因此名字表 / 导入表索引漂移不再表现为差异（否则整段只能以 md5 形式出现，任何重编号都是伪差异，
    /// 而真实改动也看不出来）。
    /// </para>
    /// <para>
    /// 布局不符、属性列表没有以 None 正常收尾、未版本化属性或数据损坏时返回 false，由调用方回退字节级 hash。
    /// </para>
    /// </summary>
    private bool TryDecodeInstancedStruct(RawStructPropertyData rawStructProp, out object? decoded)
    {
        decoded = null;

        var structType = rawStructProp.StructType?.ToString();
        if (!string.Equals(structType, InstancedStructTypeName, StringComparison.Ordinal))
            return false;

        var data = rawStructProp.Value;
        if (data == null || data.Length < InstancedStructHeaderBytes)
            return false;

        int payloadSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4, 4));
        if (payloadSize < 0 || payloadSize != data.Length - InstancedStructHeaderBytes)
            return false;

        var properties = new List<PropertyData>();
        if (payloadSize > 0)
        {
            try
            {
                using var stream = new MemoryStream(data, InstancedStructHeaderBytes, payloadSize, writable: false);
                var reader = new AssetBinaryReader(stream, _asset);
                while (properties.Count < MaxDecodedStructProperties)
                {
                    var property = MainSerializer.Read(reader, null, null, null, null, true);
                    if (property == null) break;
                    properties.Add(property);
                }

                // 属性列表必须以 None 收尾且正好读完 payload，否则说明布局假设不成立（宁可回退 hash 也不输出错位内容）。
                if (properties.Count == 0
                    || properties.Count >= MaxDecodedStructProperties
                    || stream.Position != stream.Length)
                {
                    return false;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        decoded = new Dictionary<string, object?>
        {
            ["Struct"] = ResolveStructReference(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0, 4))),
            ["Properties"] = ConvertProperties(properties),
        };
        return true;
    }

    /// <summary>解析 InstancedStruct 的内部结构体引用；索引越界等异常数据输出稳定占位而不是让整段解码失败。</summary>
    private string ResolveStructReference(int rawIndex)
    {
        try
        {
            return _resolver.ResolvePath(FPackageIndex.FromRawIndex(rawIndex));
        }
        catch (Exception)
        {
            return $"<unresolved_index:{rawIndex.ToString(CultureInfo.InvariantCulture)}>";
        }
    }

    private string ConvertCompactStruct(IList<PropertyData> value)
    {
        var parts = new List<string>(value.Count);
        foreach (var prop in value)
        {
            if (prop == null) continue;
            var name = GetPropertyName(prop);
            if (name == "None") continue;
            parts.Add(name + "=" + FormatCompactValue(prop));
        }
        return "(" + string.Join(", ", parts) + ")";
    }

    private string FormatCompactValue(PropertyData prop)
    {
        if (prop is FloatPropertyData floatProp) return StableFormat.Float(floatProp.Value);
        if (prop is DoublePropertyData doubleProp) return StableFormat.Double(doubleProp.Value);
        if (prop is IntPropertyData intProp) return StableFormat.Integer(intProp.Value);
        if (prop is Int64PropertyData int64Prop) return StableFormat.Integer(int64Prop.Value);
        if (prop is BoolPropertyData boolProp) return StableFormat.Boolean(boolProp.Value);
        if (prop is BytePropertyData byteProp)
            return byteProp.ByteType == BytePropertyType.Byte
                ? StableFormat.Integer(byteProp.Value)
                : (byteProp.EnumValue?.ToString() ?? StableFormat.Integer(byteProp.Value));

        var converted = ConvertProperty(prop);
        var text = FormatCompactText(converted, 0);
        return text ?? "null";
    }

    private object? ConvertArray(ArrayPropertyData arrayProp)
    {
        var value = arrayProp.Value;
        if (value == null || value.Length == 0)
            return new List<object?>();

        if (value.Length > 100 && value.All(v => v is BytePropertyData))
            return ComputeByteArrayDigest(value);

        var list = new List<object?>(value.Length);
        foreach (var item in value)
            list.Add(ConvertProperty(item));
        return list;
    }

    private object? ConvertMap(MapPropertyData mapProp)
    {
        var map = mapProp.Value;
        if (map == null || map.Count == 0)
            return new Dictionary<string, object?>();

        var entries = new List<(string Key, object? Value, int Index)>();
        var index = 0;
        foreach (var pair in map)
        {
            var keyValue = ConvertProperty(pair.Key);
            var value = ConvertProperty(pair.Value);
            entries.Add((FormatMapKey(keyValue, index), value, index));
            index++;
        }

        // 契约 A：MapPropertyData 转出的字典键排序。
        entries.Sort((a, b) =>
        {
            var compare = string.CompareOrdinal(a.Key, b.Key);
            return compare != 0 ? compare : a.Index.CompareTo(b.Index);
        });

        var result = new Dictionary<string, object?>();
        foreach (var entry in entries)
        {
            var key = entry.Key;
            if (result.ContainsKey(key))
                key = key + "#" + entry.Index.ToString(CultureInfo.InvariantCulture);
            var counter = 1;
            while (result.ContainsKey(key))
                key = key + "_" + (counter++).ToString(CultureInfo.InvariantCulture);
            result[key] = entry.Value;
        }

        return result;
    }

    private static string FormatMapKey(object? converted, int index)
    {
        if (converted == null) return "null";
        if (converted is string text) return text;
        if (converted is bool boolValue) return StableFormat.Boolean(boolValue);
        if (converted is float floatValue) return StableFormat.Float(floatValue);
        if (converted is double doubleValue) return StableFormat.Double(doubleValue);
        if (converted is int intValue) return StableFormat.Integer(intValue);
        if (converted is long longValue) return StableFormat.Integer(longValue);
        if (converted is uint uintValue) return uintValue.ToString(CultureInfo.InvariantCulture);
        if (converted is ulong ulongValue) return StableFormat.Integer(ulongValue);
        return converted.GetType().Name
               + "#" + index.ToString(CultureInfo.InvariantCulture)
               + ":" + StableFormat.StableHash(converted);
    }

    private object? ConvertSet(SetPropertyData setProp)
    {
        var value = setProp.Value;
        if (value == null || value.Length == 0)
            return new List<object?>();

        var list = new List<object?>(value.Length);
        foreach (var item in value)
            list.Add(ConvertProperty(item));
        return list;
    }

    private static object ConvertByte(BytePropertyData byteProp)
    {
        if (byteProp.ByteType == BytePropertyType.Byte)
            return byteProp.Value;
        return byteProp.EnumValue?.ToString() ?? byteProp.Value.ToString(CultureInfo.InvariantCulture);
    }

    private static string ComputeByteArrayDigest(IEnumerable<PropertyData> byteArray)
    {
        var bytes = byteArray.OfType<BytePropertyData>().Select(b => b.Value).ToArray();
        return StableFormat.BinarySummary(bytes);
    }

    private bool IsMaterialInputType(Type type)
    {
        return MaterialInputTypeCache.GetOrAdd(type, static t =>
        {
            var current = t.BaseType;
            while (current != null)
            {
                if (current.IsGenericType &&
                    current.GetGenericTypeDefinition().Name == "MaterialInputPropertyData`1")
                    return true;
                current = current.BaseType;
            }
            return false;
        });
    }

    private object? ConvertMaterialInput(PropertyData prop)
    {
        var result = new Dictionary<string, object?>();
        var type = prop.GetType();

        object? GetField(string name)
        {
            foreach (var field in GetPublicFields(type))
            {
                if (field.Name != name) continue;
                try
                {
                    return field.GetValue(prop);
                }
                catch
                {
                    return null;
                }
            }
            return null;
        }

        if (GetField("Expression") is FPackageIndex expression)
            result["Expression"] = _resolver.ResolvePath(expression);

        if (GetField("OutputIndex") is int outputIndex)
            result["OutputIndex"] = outputIndex;

        var inputName = GetField("InputName")?.ToString();
        if (!string.IsNullOrEmpty(inputName) && inputName != "None")
            result["InputName"] = inputName;

        var inputNameOld = GetField("InputNameOld")?.ToString();
        if (!string.IsNullOrEmpty(inputNameOld) && inputNameOld != "None")
            result["InputNameOld"] = inputNameOld;

        var expressionName = GetField("ExpressionName")?.ToString();
        if (!string.IsNullOrEmpty(expressionName) && expressionName != "None")
            result["ExpressionName"] = expressionName;

        if (GetField("Mask") is int mask && mask != 0) result["Mask"] = mask;
        if (GetField("MaskR") is int maskR && maskR != 0) result["MaskR"] = maskR;
        if (GetField("MaskG") is int maskG && maskG != 0) result["MaskG"] = maskG;
        if (GetField("MaskB") is int maskB && maskB != 0) result["MaskB"] = maskB;
        if (GetField("MaskA") is int maskA && maskA != 0) result["MaskA"] = maskA;

        var valueProperty = GetValueProperty(type);
        if (valueProperty != null)
        {
            object? value = null;
            try
            {
                value = valueProperty.GetValue(prop);
            }
            catch
            {
                value = null;
            }

            if (value is PropertyData nestedProperty)
            {
                result["Value"] = ConvertProperty(nestedProperty);
            }
            else if (value is int intValue)
            {
                // ExpressionInputPropertyData/MaterialAttributesInput 的 Value 几乎恒为 0，避免噪音
                if (intValue != 0) result["Value"] = intValue;
            }
            else if (value is float floatValue)
            {
                if (floatValue != 0f || result.Count == 0) result["Value"] = StableFormat.Float(floatValue);
            }
            else if (value != null)
            {
                result["Value"] = FormatValue(value, 0);
            }
        }

        return result;
    }

    private object? ConvertFallback(PropertyData prop)
    {
        var typeName = prop.GetType().Name;
        object? raw = null;
        try
        {
            raw = prop.RawValue;
        }
        catch
        {
            raw = null;
        }

        if (raw is byte[] rawBytes)
            return $"unmapped[{typeName}; {StableFormat.BinarySummary(rawBytes)}]";

        // RawValue 可能是值类型/原生结构体，直接渲染并附带 hash
        if (raw != null && (raw.GetType().IsValueType || raw is string || raw is FName || raw is FString || raw is FPackageIndex))
        {
            var rendered = FormatValue(raw, 0);
            return $"unmapped[{typeName}; value={FormatCompactText(rendered, 0) ?? "null"}; raw={StableFormat.StableHash(raw)}]";
        }

        // 无 Value 属性的自定义 PropertyData：渲染其字段，再附带 hash
        var fieldBag = FormatFieldBag(prop);
        if (fieldBag != null)
            return $"unmapped[{typeName}; fields=({fieldBag}); raw={StableFormat.StableHash(fieldBag)}]";

        return $"unmapped[{typeName}; raw={StableFormat.StableHash(raw)}]";
    }

    private string? FormatFieldBag(PropertyData prop)
    {
        var type = prop.GetType();
        var parts = new List<string>();
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (field.IsStatic) continue;
            if (field.Name.StartsWith("<", StringComparison.Ordinal)) continue; // 编译器生成的 backing field
            var name = field.Name.TrimStart('_');
            if (IsPaddingFieldName(name)) continue;
            if (name is "rawValue" or "Name" or "Ancestry" or "Offset" or "Tag") continue;
            object? value = null;
            try
            {
                value = field.GetValue(prop);
            }
            catch
            {
                continue;
            }
            var text = FormatCompactText(value, MaxGraphDepth - 1);
            if (text != null) parts.Add(name + "=" + text);
        }
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private string BuildErrorPlaceholder(PropertyData prop, Exception exception)
    {
        string propertyType;
        try
        {
            propertyType = prop.GetType().Name;
        }
        catch
        {
            propertyType = "<unknown>";
        }

        object? raw = null;
        try
        {
            raw = prop.RawValue;
        }
        catch
        {
            raw = null;
        }

        return "<conversion-error: "
               + exception.GetType().Name
               + " property=" + propertyType
               + " raw=" + StableFormat.StableHash(raw)
               + ">";
    }

    private static PropertyInfo? GetValueProperty(Type type)
    {
        return ValuePropertyCache.GetOrAdd(type, static t =>
            t.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance));
    }

    private static FieldInfo[] GetPublicFields(Type type)
    {
        return PublicFieldCache.GetOrAdd(type, static t => t.GetFields(BindingFlags.Public | BindingFlags.Instance));
    }

    private static PropertyInfo[] GetRenderableProperties(Type type)
    {
        return PublicPropertyCache.GetOrAdd(type, static t =>
        {
            var properties = new List<PropertyInfo>();
            var all = t.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            var names = new HashSet<string>(all.Select(p => p.Name), StringComparer.Ordinal);
            foreach (var property in all)
            {
                if (!property.CanRead || property.GetIndexParameters().Length > 0) continue;
                // FVector 之类同时有 X 与 XFloat，跳过 *Float 重复项
                if (property.Name.EndsWith("Float", StringComparison.Ordinal))
                {
                    var baseName = property.Name[..^"Float".Length];
                    if (names.Contains(baseName)) continue;
                }
                properties.Add(property);
            }
            properties.Sort((a, b) => a.MetadataToken.CompareTo(b.MetadataToken));
            return properties.ToArray();
        });
    }

    // ---------------------------------------------------------------------
    // 原生值格式化（确定性、InvariantCulture）
    // ---------------------------------------------------------------------

    /// <summary>把任意原生值渲染成 YAML 标量/列表/字典。结构体和复杂对象会变成紧凑字符串。</summary>
    public object? FormatValue(object? value, int depth)
    {
        if (value == null) return null;
        if (depth > MaxGraphDepth) return "<max-depth:" + value.GetType().Name + ">";

        switch (value)
        {
            case string text: return text;
            case FString fstring: return fstring.ToString();
            case FName fname: return fname.ToString();
            case bool boolValue: return StableFormat.Boolean(boolValue);
            case byte byteValue: return byteValue.ToString(CultureInfo.InvariantCulture);
            case sbyte sbyteValue: return sbyteValue.ToString(CultureInfo.InvariantCulture);
            case short shortValue: return shortValue.ToString(CultureInfo.InvariantCulture);
            case ushort ushortValue: return ushortValue.ToString(CultureInfo.InvariantCulture);
            case int intValue: return intValue.ToString(CultureInfo.InvariantCulture);
            case uint uintValue: return uintValue.ToString(CultureInfo.InvariantCulture);
            case long longValue: return longValue.ToString(CultureInfo.InvariantCulture);
            case ulong ulongValue: return ulongValue.ToString(CultureInfo.InvariantCulture);
            case float floatValue: return StableFormat.Float(floatValue);
            case double doubleValue: return StableFormat.Double(doubleValue);
            case decimal decimalValue: return StableFormat.Decimal(decimalValue);
            case Guid guid: return StableFormat.GuidText(guid);
            case DateTime dateTime: return StableFormat.DateTimeText(dateTime);
            case TimeSpan timeSpan: return StableFormat.TimeSpanText(timeSpan);
            case System.Drawing.Color color: return FormatColor(color);
            case FPackageIndex packageIndex: return _resolver.ResolvePath(packageIndex);
            case byte[] bytes: return StableFormat.BinarySummary(bytes);
            case FVector vector: return FormatFVector(vector);
            case FVector2D vector2D: return FormatFVector2D(vector2D);
            case FVector4 vector4: return FormatFVector4(vector4);
            case FQuat quat: return FormatFQuat(quat);
            case FRotator rotator: return FormatFRotator(rotator);
            case FPlane plane: return FormatFPlane(plane);
        }

        var type = value.GetType();
        if (type.IsEnum) return value.ToString();

        if (IsFSoftObjectPath(type))
            return FormatSoftObjectPathForNative(value);

        if (value is IDictionary dictionary)
        {
            var keys = new List<string>();
            var map = new Dictionary<string, object?>();
            foreach (DictionaryEntry entry in dictionary)
            {
                var keyText = FormatCompactText(entry.Key, depth + 1) ?? "null";
                keys.Add(keyText);
                map[keyText] = FormatValue(entry.Value, depth + 1);
            }
            keys.Sort(StringComparer.Ordinal);
            var sorted = new Dictionary<string, object?>();
            foreach (var key in keys)
            {
                var unique = key;
                var counter = 1;
                while (sorted.ContainsKey(unique))
                    unique = key + "_" + (counter++).ToString(CultureInfo.InvariantCulture);
                sorted[unique] = map[key];
            }
            return sorted;
        }

        if (value is IEnumerable enumerable && value is not string)
        {
            var items = new List<object?>();
            var truncated = false;
            foreach (var item in enumerable)
            {
                if (items.Count >= MaxRenderedCollectionItems)
                {
                    truncated = true;
                    break;
                }
                items.Add(FormatValue(item, depth + 1));
            }
            if (truncated)
                return "[..." + StableFormat.StableHash(value) + "]";
            return items;
        }

        var valueType = value.GetType();
        if (!valueType.IsValueType)
        {
            // 复杂 class 值（如 MovieSceneFloatChannel）：展开成超大字符串会制造 MB 级 YAML，
            // 改为"标量字段 + 集合 hash"的有界摘要，既可控又能检测到任何变化。
            return SummarizeNativeObject(value, depth);
        }

        return FormatStructText(value, depth);
    }

    /// <summary>
    /// 复杂 class 原生值的有界摘要：标量字段原样输出，集合/数组输出 "N items; md5[...]"，
    /// 嵌套 class 递归摘要。保证输出大小可控且对任何变更敏感。
    /// </summary>
    private string SummarizeNativeObject(object value, int depth)
    {
        var type = value.GetType();
        if (depth > MaxGraphDepth)
            return "(" + type.Name + "; hash=" + StableFormat.StableHash(value) + ")";

        var parts = new List<string>();
        foreach (var field in GetPublicFields(type))
        {
            if (IsPaddingFieldName(field.Name)) continue;
            object? fieldValue = null;
            try
            {
                fieldValue = field.GetValue(value);
            }
            catch
            {
                continue;
            }
            parts.Add(field.Name + "=" + FormatSummaryField(fieldValue, depth + 1));
        }

        if (parts.Count == 0)
        {
            foreach (var property in GetRenderableProperties(type))
            {
                object? propertyValue = null;
                try
                {
                    propertyValue = property.GetValue(value);
                }
                catch
                {
                    continue;
                }
                parts.Add(property.Name + "=" + FormatSummaryField(propertyValue, depth + 1));
            }
        }

        if (parts.Count == 0)
            return "(" + type.Name + "; hash=" + StableFormat.StableHash(value) + ")";

        return type.Name + "(" + string.Join(", ", parts) + ")";
    }

    private string FormatSummaryField(object? value, int depth)
    {
        if (value == null) return "null";
        if (value is byte[] bytes) return StableFormat.BinarySummary(bytes);

        var type = value.GetType();
        if (type.IsEnum) return value.ToString() ?? "null";

        if (value is IEnumerable && value is not string)
        {
            var count = CountItems(value);
            return "[" + count.ToString(CultureInfo.InvariantCulture) + " items; " + StableFormat.StableHash(value) + "]";
        }

        if (type.IsValueType || value is string || value is FName || value is FString || value is FPackageIndex)
            return FormatCompactText(value, depth) ?? "null";

        return SummarizeNativeObject(value, depth + 1);
    }

    private static int CountItems(object value)
    {
        if (value is ICollection collection) return collection.Count;
        var count = 0;
        foreach (var _ in (IEnumerable)value)
        {
            count++;
            if (count >= 100000) break;
        }
        return count;
    }

    private static bool IsPaddingFieldName(string name)
    {
        return name.Equals("padding", StringComparison.OrdinalIgnoreCase)
               || name.Equals("_padding", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>把值渲染成紧凑文本（用于结构体内部字段、Map key 等）。</summary>
    public string? FormatCompactText(object? value, int depth)
    {
        if (value == null) return "null";
        var rendered = FormatValue(value, depth);
        if (rendered == null) return "null";
        if (rendered is string text) return text;
        if (rendered is bool boolValue) return StableFormat.Boolean(boolValue);
        if (rendered is float floatValue) return StableFormat.Float(floatValue);
        if (rendered is double doubleValue) return StableFormat.Double(doubleValue);
        if (rendered is int intValue) return StableFormat.Integer(intValue);
        if (rendered is long longValue) return StableFormat.Integer(longValue);
        if (rendered is IEnumerable enumerable and not string)
        {
            var total = CountItems(enumerable);
            if (total > MaxInlineCompactCollectionItems)
                return "[" + total.ToString(CultureInfo.InvariantCulture) + " items; " + StableFormat.StableHash(enumerable) + "]";

            var parts = new List<string>();
            foreach (var item in enumerable)
            {
                parts.Add(FormatCompactText(item, depth + 1) ?? "null");
            }
            return "[" + string.Join(", ", parts) + "]";
        }
        if (rendered is IDictionary dictionary)
        {
            var entries = new List<string>();
            foreach (DictionaryEntry entry in dictionary)
                entries.Add(entry.Key + "=" + (FormatCompactText(entry.Value, depth + 1) ?? "null"));
            entries.Sort(StringComparer.Ordinal);
            return "{" + string.Join(", ", entries) + "}";
        }
        return rendered.ToString();
    }

    private string FormatStructText(object value, int depth)
    {
        var type = value.GetType();

        // 优先使用公开字段（大多数 UAssetAPI.UnrealTypes/F* 结构体都是字段式）
        var fields = GetPublicFields(type);
        var parts = new List<string>();
        foreach (var field in fields)
        {
            if (IsPaddingFieldName(field.Name)) continue;
            object? fieldValue = null;
            try
            {
                fieldValue = field.GetValue(value);
            }
            catch
            {
                continue;
            }
            parts.Add(field.Name + "=" + (FormatCompactText(fieldValue, depth + 1) ?? "null"));
        }

        if (parts.Count == 0)
        {
            foreach (var property in GetRenderableProperties(type))
            {
                object? propertyValue = null;
                try
                {
                    propertyValue = property.GetValue(value);
                }
                catch
                {
                    continue;
                }
                parts.Add(property.Name + "=" + (FormatCompactText(propertyValue, depth + 1) ?? "null"));
            }
        }

        if (parts.Count == 0)
        {
            // 没有可读成员：保留类型名 + 稳定 hash，避免静默丢失
            return "(" + type.Name + "; hash=" + StableFormat.StableHash(value) + ")";
        }

        return "(" + string.Join(", ", parts) + ")";
    }

    private bool IsFSoftObjectPath(Type type)
    {
        return type.FullName is "UAssetAPI.PropertyTypes.Objects.FSoftObjectPath"
            or "UAssetAPI.PropertyTypes.Structs.FSoftObjectPath";
    }

    private string FormatSoftObjectPathForNative(object value)
    {
        var type = value.GetType();
        string? packageName = null;
        string? assetName = null;
        string? subPath = null;

        var assetPathProperty = type.GetProperty("AssetPath", BindingFlags.Public | BindingFlags.Instance);
        if (assetPathProperty?.GetValue(value) is { } assetPath)
        {
            var assetPathType = assetPath.GetType();
            packageName = assetPathType.GetProperty("PackageName")?.GetValue(assetPath)?.ToString();
            assetName = assetPathType.GetProperty("AssetName")?.GetValue(assetPath)?.ToString();
        }
        subPath = type.GetProperty("SubPathString")?.GetValue(value)?.ToString();

        var fullPath = packageName;
        if (string.IsNullOrEmpty(fullPath) || fullPath == "None") fullPath = assetName;
        if (string.IsNullOrEmpty(fullPath) || fullPath == "None") return "null";
        if (!string.IsNullOrEmpty(subPath) && subPath != "None") fullPath += ":" + subPath;
        return fullPath;
    }

    private static string FormatColor(System.Drawing.Color color)
    {
        return $"(A={color.A.ToString(CultureInfo.InvariantCulture)}, R={color.R.ToString(CultureInfo.InvariantCulture)}, G={color.G.ToString(CultureInfo.InvariantCulture)}, B={color.B.ToString(CultureInfo.InvariantCulture)})";
    }

    private static string FormatCoord(double value, float floatValue)
    {
        // UE 里 float 会被存成 double；能用 float 精确往返时输出简短形式（100.1 而不是 100.0999984741211）
        if (!double.IsNaN(value) && !double.IsInfinity(value) && (double)floatValue == value)
            return StableFormat.Float(floatValue);
        return StableFormat.Double(value);
    }

    private static string FormatFVector(FVector value)
    {
        return "(" + FormatCoord(value.X, value.XFloat) + ", "
               + FormatCoord(value.Y, value.YFloat) + ", "
               + FormatCoord(value.Z, value.ZFloat) + ")";
    }

    private static string FormatFVector2D(FVector2D value)
    {
        return "(" + FormatCoord(value.X, value.XFloat) + ", "
               + FormatCoord(value.Y, value.YFloat) + ")";
    }

    private static string FormatFVector4(FVector4 value)
    {
        return "(" + FormatCoord(value.X, value.XFloat) + ", "
               + FormatCoord(value.Y, value.YFloat) + ", "
               + FormatCoord(value.Z, value.ZFloat) + ", "
               + FormatCoord(value.W, value.WFloat) + ")";
    }

    private static string FormatFQuat(FQuat value)
    {
        return "(" + FormatCoord(value.X, value.XFloat) + ", "
               + FormatCoord(value.Y, value.YFloat) + ", "
               + FormatCoord(value.Z, value.ZFloat) + ", "
               + FormatCoord(value.W, value.WFloat) + ")";
    }

    private static string FormatFRotator(FRotator value)
    {
        return "(Pitch=" + FormatCoord(value.Pitch, value.PitchFloat) + ", "
               + "Yaw=" + FormatCoord(value.Yaw, value.YawFloat) + ", "
               + "Roll=" + FormatCoord(value.Roll, value.RollFloat) + ")";
    }

    private static string FormatFPlane(FPlane value)
    {
        return "(" + FormatCoord(value.X, value.XFloat) + ", "
               + FormatCoord(value.Y, value.YFloat) + ", "
               + FormatCoord(value.Z, value.ZFloat) + ", "
               + FormatCoord(value.W, value.WFloat) + ")";
    }
}