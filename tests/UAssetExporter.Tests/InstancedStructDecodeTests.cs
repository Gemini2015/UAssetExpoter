using System.Buffers.Binary;
using UAssetAPI;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;
using UAssetExporter.Converters;
using UAssetExporter.Exporters;

namespace UAssetExporter.Tests;

/// <summary>
/// FInstancedStruct 解码测试。
/// <para>
/// UAssetAPI 1.1.0 没有 FInstancedStruct 的自定义序列化支持，只会给出 <see cref="RawStructPropertyData"/>（整段字节）。
/// <see cref="PropertyConverter"/> 必须把它解成 <c>{ Struct, Properties }</c>：真实改动可见，
/// 且名字表 / 导入表索引漂移不再表现为差异（否则整段只能以 md5 形式出现，任何重编号都是伪差异）。
/// </para>
/// </summary>
public class InstancedStructDecodeTests
{
    [Theory]
    [InlineData(EngineVersion.VER_UE5_3)]
    [InlineData(EngineVersion.VER_UE5_6)]
    public void Convert_InstancedStruct_DecodesInnerProperties(EngineVersion version)
    {
        var asset = CreateAsset(version);
        var property = BuildInstancedStruct(asset, structRawIndex: 0, BuildSampleProperties(asset));

        var converted = ConvertProperty(asset, property);

        var node = Assert.IsType<Dictionary<string, object?>>(converted);
        Assert.Equal("null", node["Struct"]);

        var properties = Assert.IsType<Dictionary<string, object?>>(node["Properties"]);
        Assert.Equal(3, properties["Count"]);
        Assert.Equal("CD.Skill.80001", properties["Tag"]);
        Assert.Equal("hello", properties["Text"]);
    }

    [Fact]
    public void Convert_InstancedStruct_IsInvariantToNameIndexDrift()
    {
        var baseAsset = CreateAsset(EngineVersion.VER_UE5_6);
        var driftedAsset = CreateAsset(EngineVersion.VER_UE5_6);

        // 模拟 UE 重新保存时名字表插入新项：后续名字的索引整体 +1。
        FName.FromString(driftedAsset, "bEnableClientPrediction");

        var baseProperty = BuildInstancedStruct(baseAsset, structRawIndex: 0, BuildSampleProperties(baseAsset));
        var driftedProperty = BuildInstancedStruct(driftedAsset, structRawIndex: 0, BuildSampleProperties(driftedAsset));

        Assert.NotEqual(
            Convert.ToHexString(baseProperty.Value!),
            Convert.ToHexString(driftedProperty.Value!));

        Assert.Equal(
            ExportSerializer.SerializeYaml(AsDictionary(ConvertProperty(baseAsset, baseProperty))),
            ExportSerializer.SerializeYaml(AsDictionary(ConvertProperty(driftedAsset, driftedProperty))));
    }

    [Fact]
    public void Convert_InstancedStructWithBrokenLayout_FallsBackToHash()
    {
        var asset = CreateAsset(EngineVersion.VER_UE5_6);
        var property = new RawStructPropertyData(FName.FromString(asset, "ActivateCondition"))
        {
            StructType = FName.FromString(asset, "InstancedStruct"),
            // 头部声明的 payload 长度（99）与实际字节数不符：不能按 InstancedStruct 布局解码。
            Value = new byte[] { 0, 0, 0, 0, 99, 0, 0, 0, 1, 2, 3 },
        };

        var converted = ConvertProperty(asset, property);

        var text = Assert.IsType<string>(converted);
        Assert.StartsWith("raw-struct[StructType=InstancedStruct; Data=md5[", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Convert_OtherRawStruct_KeepsHashOutput()
    {
        var asset = CreateAsset(EngineVersion.VER_UE5_6);
        var property = new RawStructPropertyData(FName.FromString(asset, "PinType"))
        {
            StructType = FName.FromString(asset, "EdGraphPinType"),
            Value = new byte[] { 1, 2, 3, 4 },
        };

        var converted = ConvertProperty(asset, property);

        var text = Assert.IsType<string>(converted);
        Assert.StartsWith("raw-struct[StructType=EdGraphPinType; Data=md5[", text, StringComparison.Ordinal);
    }

    private static Dictionary<string, object?> AsDictionary(object? converted)
        => Assert.IsType<Dictionary<string, object?>>(converted);

    /// <summary>未读取过文件的 UAsset 名字表为空，先初始化才能用 FName.FromString 造属性。</summary>
    private static UAsset CreateAsset(EngineVersion version)
    {
        var asset = new UAsset(version);
        asset.ClearNameIndexList();
        return asset;
    }

    private static object? ConvertProperty(UAsset asset, PropertyData property)
        => new PropertyConverter(asset, new ReferenceResolver(asset)).ConvertProperty(property);

    private static PropertyData[] BuildSampleProperties(UAsset asset) =>
    [
        new IntPropertyData(FName.FromString(asset, "Count")) { Value = 3 },
        new NamePropertyData(FName.FromString(asset, "Tag")) { Value = FName.FromString(asset, "CD.Skill.80001") },
        new StrPropertyData(FName.FromString(asset, "Text")) { Value = FString.FromString("hello") },
    ];

    /// <summary>
    /// 按 FInstancedStruct 的序列化布局构造原始字节：FPackageIndex（内部结构体引用）+ int32（payload 长度）+ tagged property 列表。
    /// 属性列表用 UAssetAPI 自己的 writer 写出，因此老布局与「完整类型名」新布局都能覆盖。
    /// </summary>
    private static RawStructPropertyData BuildInstancedStruct(UAsset asset, int structRawIndex, PropertyData[] properties)
    {
        using var payload = new MemoryStream();
        var writer = new AssetBinaryWriter(payload, asset);
        foreach (var property in properties)
        {
            if (property.PropertyTypeName is null
                && asset.ObjectVersionUE5 >= ObjectVersionUE5.PROPERTY_TAG_COMPLETE_TYPE_NAME)
            {
                property.PropertyTypeName = new FPropertyTypeName(
                    new List<FPropertyTypeNameNode>
                    {
                        new() { Name = FName.FromString(asset, property.PropertyType.ToString()), InnerCount = 0 },
                    },
                    shouldSerialize: true);
            }

            MainSerializer.Write(property, writer, includeHeader: true);
        }

        writer.Write(FName.FromString(asset, "None"));
        writer.Flush();

        var payloadBytes = payload.ToArray();
        var bytes = new byte[8 + payloadBytes.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0, 4), structRawIndex);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4, 4), payloadBytes.Length);
        payloadBytes.CopyTo(bytes, 8);

        return new RawStructPropertyData(FName.FromString(asset, "ActivateCondition"))
        {
            StructType = FName.FromString(asset, "InstancedStruct"),
            Value = bytes,
        };
    }
}
