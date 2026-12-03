using System.Globalization;
using System.Text;

namespace UAssetExporter.BlueprintGraph;

/// <summary>
/// 静态解码失败（原始字节布局不可识别）时抛出的异常。
/// 提取器会在节点粒度捕获它并降级为 warning，避免静默错解。
/// 移植自 POC <c>artifacts/blueprint-diff-poc/extractor/Codec.cs</c> 的 <c>ParseException</c>。
/// </summary>
internal sealed class GraphParseException : Exception
{
    public GraphParseException(string message) : base(message) { }

    public GraphParseException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>包内原始 FName（NameMap 索引 + 实例号），用于按 index/number 原样回写。</summary>
internal readonly record struct FNameRaw(int Index, int Number)
{
    public void Write(ByteWriter writer)
    {
        writer.WriteInt32(Index);
        writer.WriteInt32(Number);
    }
}

/// <summary>
/// 原始 FGuid（包内 4 × uint32 LE 布局）。UAssetAPI 把 FGuid 暴露成 <see cref="Guid"/>
/// （raw 16 字节的 .NET 视图），其 ToString 与 UE <c>FGuid::ToString</c> 不同。
/// 本结构保留 UE 布局并按其格式输出，契约要求 GUID 一律使用该小写形式。
/// 布局依据：Runtime/Core/Private/Misc/Guid.cpp。
/// </summary>
internal readonly record struct FGuidRaw(uint A, uint B, uint C, uint D)
{
    public string ToUeString()
    {
        var builder = new StringBuilder(36);
        builder.Append(A.ToString("x8", CultureInfo.InvariantCulture));
        builder.Append('-');
        builder.Append(((ushort)(B >> 16)).ToString("x4", CultureInfo.InvariantCulture));
        builder.Append('-');
        builder.Append(((ushort)(B & 0xFFFF)).ToString("x4", CultureInfo.InvariantCulture));
        builder.Append('-');
        builder.Append(((ushort)(C >> 16)).ToString("x4", CultureInfo.InvariantCulture));
        builder.Append('-');
        builder.Append(((ushort)(C & 0xFFFF)).ToString("x4", CultureInfo.InvariantCulture));
        builder.Append(D.ToString("x8", CultureInfo.InvariantCulture));
        return builder.ToString();
    }

    /// <summary>把 UAssetAPI / System.Guid（raw 字节视图）还原为 UE FGuid 布局。</summary>
    public static FGuidRaw FromSystemGuid(Guid guid)
    {
        byte[] bytes = guid.ToByteArray();
        return new FGuidRaw(
            BitConverter.ToUInt32(bytes, 0),
            BitConverter.ToUInt32(bytes, 4),
            BitConverter.ToUInt32(bytes, 8),
            BitConverter.ToUInt32(bytes, 12));
    }

    /// <summary>UAssetAPI 暴露的 GUID 文本 → UE FGuid::ToString 形式；无法解析时返回原文本。</summary>
    public static string NormalizeGuidText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return Guid.TryParse(text, out Guid guid) ? FromSystemGuid(guid).ToUeString() : text;
    }

    public static FGuidRaw Read(ByteReader reader)
    {
        return new FGuidRaw(reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32());
    }

    public void Write(ByteWriter writer)
    {
        writer.WriteUInt32(A);
        writer.WriteUInt32(B);
        writer.WriteUInt32(C);
        writer.WriteUInt32(D);
    }
}

/// <summary>ETextHistoryType 取值（Core/Private/Internationalization/TextHistory.h）。</summary>
internal static class TextHistoryTypes
{
    public const sbyte None = -1;
    public const sbyte Base = 0;
    public const sbyte NamedFormat = 1;
    public const sbyte OrderedFormat = 2;
    public const sbyte ArgumentFormat = 3;
    public const sbyte AsNumber = 4;
    public const sbyte AsPercent = 5;
    public const sbyte AsCurrency = 6;
    public const sbyte AsDate = 7;
    public const sbyte AsTime = 8;
    public const sbyte AsDateTime = 9;
    public const sbyte Transform = 10;
    public const sbyte StringTableEntry = 11;
    public const sbyte TextGenerator = 12;
}

/// <summary>EFormatArgumentType 取值（Core/Public/Internationalization/Text.h）。</summary>
internal static class FormatArgumentTypes
{
    public const byte Int = 0;
    public const byte UInt = 1;
    public const byte Float = 2;
    public const byte Double = 3;
    public const byte Text = 4;
    public const byte Gender = 5;
}

/// <summary>FFormatArgumentData（Core/Public/Internationalization/Text.h / Text.cpp 的 operator&lt;&lt;）。</summary>
internal sealed class FormatArgumentDataRaw
{
    public string ArgumentName = string.Empty;
    public byte ValueType;
    public long IntValue;
    public float FloatValue;
    public double DoubleValue;
    public FTextRaw? TextValue;
    public byte GenderValue;

    public string RenderedValue => ValueType switch
    {
        FormatArgumentTypes.Int => IntValue.ToString(CultureInfo.InvariantCulture),
        FormatArgumentTypes.Float => FloatValue.ToString("R", CultureInfo.InvariantCulture),
        FormatArgumentTypes.Double => DoubleValue.ToString("R", CultureInfo.InvariantCulture),
        FormatArgumentTypes.Text => TextValue?.Rendered ?? string.Empty,
        FormatArgumentTypes.Gender => GenderValue.ToString(CultureInfo.InvariantCulture),
        _ => string.Empty,
    };

    public static FormatArgumentDataRaw Read(ByteReader reader, VersionGates gates, string context)
    {
        var argument = new FormatArgumentDataRaw
        {
            ArgumentName = reader.ReadFString(),
        };

        argument.ValueType = gates.TextFormatArgumentDataIsVariant ? reader.ReadByte() : FormatArgumentTypes.Text;
        switch (argument.ValueType)
        {
            case FormatArgumentTypes.Int:
                argument.IntValue = gates.TextFormatArgumentData64bitSupport ? reader.ReadInt64() : reader.ReadInt32();
                break;
            case FormatArgumentTypes.Float:
                argument.FloatValue = reader.ReadSingle();
                break;
            case FormatArgumentTypes.Double:
                argument.DoubleValue = reader.ReadDouble();
                break;
            case FormatArgumentTypes.Text:
                argument.TextValue = FTextRaw.Read(reader, gates, context + " argument '" + argument.ArgumentName + "' value");
                break;
            case FormatArgumentTypes.Gender:
                argument.GenderValue = reader.ReadByte();
                break;
            case FormatArgumentTypes.UInt:
                // FFormatArgumentData::operator<< 没有 UInt 分支，不写入任何内容。
                break;
            default:
                throw new GraphParseException(
                    context + ": unsupported FFormatArgumentData type " + argument.ValueType.ToString(CultureInfo.InvariantCulture));
        }

        return argument;
    }

    public void Write(ByteWriter writer, VersionGates gates)
    {
        writer.WriteFString(ArgumentName);
        if (gates.TextFormatArgumentDataIsVariant)
        {
            writer.WriteByte(ValueType);
        }

        switch (ValueType)
        {
            case FormatArgumentTypes.Int:
                if (gates.TextFormatArgumentData64bitSupport) writer.WriteInt64(IntValue);
                else writer.WriteInt32((int)IntValue);
                break;
            case FormatArgumentTypes.Float:
                writer.WriteSingle(FloatValue);
                break;
            case FormatArgumentTypes.Double:
                writer.WriteDouble(DoubleValue);
                break;
            case FormatArgumentTypes.Text:
                if (TextValue == null) throw new GraphParseException("format argument text value missing");
                TextValue.Write(writer, gates);
                break;
            case FormatArgumentTypes.Gender:
                writer.WriteByte(GenderValue);
                break;
            case FormatArgumentTypes.UInt:
                break;
            default:
                throw new GraphParseException(
                    "cannot re-serialize unsupported FFormatArgumentData type " + ValueType.ToString(CultureInfo.InvariantCulture));
        }
    }
}

/// <summary>FFormatArgumentValue（OrderedFormat history 使用的 type byte + union）。</summary>
internal sealed class FormatArgumentValueRaw
{
    public byte ValueType;
    public long IntValue;
    public ulong UIntValue;
    public float FloatValue;
    public double DoubleValue;
    public FTextRaw? TextValue;
    public byte GenderValue;

    public static FormatArgumentValueRaw Read(ByteReader reader, VersionGates gates, string context)
    {
        var value = new FormatArgumentValueRaw { ValueType = reader.ReadByte() };
        switch (value.ValueType)
        {
            case FormatArgumentTypes.Int:
                value.IntValue = reader.ReadInt64();
                break;
            case FormatArgumentTypes.UInt:
                value.UIntValue = reader.ReadUInt64();
                break;
            case FormatArgumentTypes.Float:
                value.FloatValue = reader.ReadSingle();
                break;
            case FormatArgumentTypes.Double:
                value.DoubleValue = reader.ReadDouble();
                break;
            case FormatArgumentTypes.Text:
                value.TextValue = FTextRaw.Read(reader, gates, context + " value");
                break;
            case FormatArgumentTypes.Gender:
                value.GenderValue = reader.ReadByte();
                break;
            default:
                throw new GraphParseException(
                    context + ": unsupported FFormatArgumentValue type " + value.ValueType.ToString(CultureInfo.InvariantCulture));
        }

        return value;
    }

    public void Write(ByteWriter writer, VersionGates gates)
    {
        writer.WriteByte(ValueType);
        switch (ValueType)
        {
            case FormatArgumentTypes.Int:
                writer.WriteInt64(IntValue);
                break;
            case FormatArgumentTypes.UInt:
                writer.WriteUInt64(UIntValue);
                break;
            case FormatArgumentTypes.Float:
                writer.WriteSingle(FloatValue);
                break;
            case FormatArgumentTypes.Double:
                writer.WriteDouble(DoubleValue);
                break;
            case FormatArgumentTypes.Text:
                if (TextValue == null) throw new GraphParseException("ordered format argument text value missing");
                TextValue.Write(writer, gates);
                break;
            case FormatArgumentTypes.Gender:
                writer.WriteByte(GenderValue);
                break;
            default:
                throw new GraphParseException(
                    "cannot re-serialize unsupported FFormatArgumentValue type " + ValueType.ToString(CultureInfo.InvariantCulture));
        }
    }
}

/// <summary>
/// 已解析的 FText。支持 pin 数据中可能出现的 history 布局：
/// None（空/文化无关字符串）、Base（namespace + key + source string）、
/// NamedFormat / ArgumentFormat（format text + FFormatArgumentData 数组）、
/// OrderedFormat（format text + FFormatArgumentValue 数组）。
/// 布局依据：Runtime/Core/Private/Internationalization/Text.cpp 的 FText::SerializeText。
/// </summary>
internal sealed class FTextRaw
{
    public int Flags;
    public sbyte HistoryType;
    public bool HasCultureInvariantString;
    public string? CultureInvariantString;
    public string? Namespace;
    public string? Key;
    public string? SourceString;
    public FTextRaw? FormatText;
    public List<FormatArgumentDataRaw>? Arguments;
    public List<FormatArgumentValueRaw>? OrderedArguments;

    public string Rendered
    {
        get
        {
            switch (HistoryType)
            {
                case TextHistoryTypes.None:
                    return HasCultureInvariantString ? CultureInvariantString ?? string.Empty : string.Empty;
                case TextHistoryTypes.Base:
                    return SourceString ?? string.Empty;
                case TextHistoryTypes.NamedFormat:
                case TextHistoryTypes.ArgumentFormat:
                {
                    string pattern = FormatText?.Rendered ?? string.Empty;
                    if (Arguments == null || Arguments.Count == 0) return pattern;
                    foreach (FormatArgumentDataRaw argument in Arguments)
                    {
                        if (string.IsNullOrEmpty(argument.ArgumentName)) continue;
                        pattern = pattern.Replace("{" + argument.ArgumentName + "}", argument.RenderedValue, StringComparison.Ordinal);
                    }

                    return pattern;
                }
                case TextHistoryTypes.OrderedFormat:
                    return FormatText?.Rendered ?? string.Empty;
                default:
                    return string.Empty;
            }
        }
    }

    public static FTextRaw Read(ByteReader reader, VersionGates gates, string context)
    {
        var text = new FTextRaw
        {
            Flags = reader.ReadInt32(),
            HistoryType = unchecked((sbyte)reader.ReadByte()),
        };

        switch (text.HistoryType)
        {
            case TextHistoryTypes.None:
                if (gates.CultureInvariantTextSerializationKeyStability)
                {
                    text.HasCultureInvariantString = reader.ReadBoolInt();
                    if (text.HasCultureInvariantString)
                    {
                        text.CultureInvariantString = reader.ReadFString();
                    }
                }

                break;

            case TextHistoryTypes.Base:
                text.Namespace = reader.ReadFString();
                text.Key = reader.ReadFString();
                text.SourceString = reader.ReadFString();
                break;

            case TextHistoryTypes.NamedFormat:
            case TextHistoryTypes.ArgumentFormat:
            {
                text.FormatText = Read(reader, gates, context + " format text");
                int count = reader.ReadInt32();
                if (count < 0 || count > 1000)
                {
                    throw new GraphParseException(context + ": implausible format argument count " + count.ToString(CultureInfo.InvariantCulture));
                }

                text.Arguments = new List<FormatArgumentDataRaw>(count);
                for (int i = 0; i < count; i++)
                {
                    text.Arguments.Add(FormatArgumentDataRaw.Read(reader, gates, context));
                }

                break;
            }

            case TextHistoryTypes.OrderedFormat:
            {
                text.FormatText = Read(reader, gates, context + " format text");
                int count = reader.ReadInt32();
                if (count < 0 || count > 1000)
                {
                    throw new GraphParseException(context + ": implausible ordered format argument count " + count.ToString(CultureInfo.InvariantCulture));
                }

                text.OrderedArguments = new List<FormatArgumentValueRaw>(count);
                for (int i = 0; i < count; i++)
                {
                    text.OrderedArguments.Add(FormatArgumentValueRaw.Read(reader, gates, context));
                }

                break;
            }

            default:
                // fail-closed：未知 history 无法推算长度，绝不猜。
                throw new GraphParseException(
                    context + ": unsupported FText history type " + text.HistoryType.ToString(CultureInfo.InvariantCulture) +
                    " (at byte " + (reader.Position - 1).ToString(CultureInfo.InvariantCulture) +
                    ", flags=0x" + text.Flags.ToString("x8", CultureInfo.InvariantCulture) + ")");
        }

        return text;
    }

    /// <summary>FTextKey::SerializeAsString 使用 SaveKeyString：恒为 Len+1 且带 null 终止。</summary>
    private static void WriteTextKey(ByteWriter writer, string value)
    {
        writer.WriteInt32(value.Length + 1);
        foreach (char character in value)
        {
            writer.WriteByte((byte)character);
        }

        writer.WriteByte(0);
    }

    public void Write(ByteWriter writer, VersionGates gates)
    {
        writer.WriteInt32(Flags);
        writer.WriteByte(unchecked((byte)HistoryType));

        switch (HistoryType)
        {
            case TextHistoryTypes.None:
                if (gates.CultureInvariantTextSerializationKeyStability)
                {
                    writer.WriteBoolInt(HasCultureInvariantString);
                    if (HasCultureInvariantString)
                    {
                        writer.WriteFString(CultureInvariantString ?? string.Empty);
                    }
                }

                break;

            case TextHistoryTypes.Base:
                WriteTextKey(writer, Namespace ?? string.Empty);
                WriteTextKey(writer, Key ?? string.Empty);
                writer.WriteFString(SourceString ?? string.Empty);
                break;

            case TextHistoryTypes.NamedFormat:
            case TextHistoryTypes.ArgumentFormat:
                if (FormatText == null) throw new GraphParseException("format text missing");
                FormatText.Write(writer, gates);
                if (Arguments == null) throw new GraphParseException("format arguments missing");
                writer.WriteInt32(Arguments.Count);
                foreach (FormatArgumentDataRaw argument in Arguments) argument.Write(writer, gates);
                break;

            case TextHistoryTypes.OrderedFormat:
                if (FormatText == null) throw new GraphParseException("format text missing");
                FormatText.Write(writer, gates);
                if (OrderedArguments == null) throw new GraphParseException("ordered format arguments missing");
                writer.WriteInt32(OrderedArguments.Count);
                foreach (FormatArgumentValueRaw value in OrderedArguments) value.Write(writer, gates);
                break;

            default:
                throw new GraphParseException(
                    "cannot re-serialize unsupported FText history type " + HistoryType.ToString(CultureInfo.InvariantCulture));
        }
    }
}

/// <summary>FSimpleMemberReference（EdGraphPin.h）：MemberParent + MemberName + MemberGuid。</summary>
internal sealed class SimpleMemberReferenceRaw
{
    public int MemberParentIndex;
    public FNameRaw MemberName;
    public FGuidRaw MemberGuid;

    public static SimpleMemberReferenceRaw Read(ByteReader reader)
    {
        return new SimpleMemberReferenceRaw
        {
            MemberParentIndex = reader.ReadInt32(),
            MemberName = reader.ReadFNameRaw(),
            MemberGuid = FGuidRaw.Read(reader),
        };
    }

    public void Write(ByteWriter writer)
    {
        writer.WriteInt32(MemberParentIndex);
        MemberName.Write(writer);
        MemberGuid.Write(writer);
    }
}

/// <summary>FEdGraphTerminalType（EdGraphNode.h / EdGraphNode.cpp 的 operator&lt;&lt;）。</summary>
internal sealed class TerminalTypeRaw
{
    public bool StoresFName;
    public FNameRaw TerminalCategory;
    public FNameRaw TerminalSubCategory;
    public string TerminalCategoryText = string.Empty;
    public string TerminalSubCategoryText = string.Empty;
    public int TerminalSubCategoryObjectIndex;
    public bool IsConst;
    public bool IsWeakPointer;
    public bool HasUObjectWrapperFlag;
    public bool IsUObjectWrapper;

    public static TerminalTypeRaw Read(ByteReader reader, VersionGates gates)
    {
        var terminal = new TerminalTypeRaw { StoresFName = gates.PinsStoreFName };
        if (gates.PinsStoreFName)
        {
            terminal.TerminalCategory = reader.ReadFNameRaw();
            terminal.TerminalSubCategory = reader.ReadFNameRaw();
        }
        else
        {
            terminal.TerminalCategoryText = reader.ReadFString();
            terminal.TerminalSubCategoryText = reader.ReadFString();
        }

        terminal.TerminalSubCategoryObjectIndex = reader.ReadInt32();
        terminal.IsConst = reader.ReadBoolInt();
        terminal.IsWeakPointer = reader.ReadBoolInt();
        if (gates.PinTypeIncludesUObjectWrapperFlag)
        {
            terminal.HasUObjectWrapperFlag = true;
            terminal.IsUObjectWrapper = reader.ReadBoolInt();
        }

        return terminal;
    }

    public void Write(ByteWriter writer, VersionGates gates)
    {
        if (StoresFName)
        {
            TerminalCategory.Write(writer);
            TerminalSubCategory.Write(writer);
        }
        else
        {
            writer.WriteFString(TerminalCategoryText);
            writer.WriteFString(TerminalSubCategoryText);
        }

        writer.WriteInt32(TerminalSubCategoryObjectIndex);
        writer.WriteBoolInt(IsConst);
        writer.WriteBoolInt(IsWeakPointer);
        if (HasUObjectWrapperFlag)
        {
            writer.WriteBoolInt(IsUObjectWrapper);
        }
    }
}

/// <summary>FEdGraphPinType（EdGraphPin.h 的 Serialize，受 custom version 门控）。</summary>
internal sealed class PinTypeRaw
{
    public bool StoresFName;
    public bool StoresContainerEnum;
    public bool HasUObjectWrapperFlag;
    public bool HasSinglePrecisionFlag;

    public FNameRaw Category;
    public FNameRaw SubCategory;
    public string CategoryText = string.Empty;
    public string SubCategoryText = string.Empty;
    public int SubCategoryObjectIndex;
    public byte ContainerType; // EPinContainerType : uint8 -- None/Array/Set/Map
    public TerminalTypeRaw? ValueType;
    public bool IsReference;
    public bool IsWeakPointer;
    public SimpleMemberReferenceRaw MemberReference = new();
    public bool IsConst;
    public bool IsUObjectWrapper;
    public bool SerializeAsSinglePrecisionFloat;

    public string ContainerTypeName => ContainerType switch
    {
        0 => string.Empty,
        1 => "array",
        2 => "set",
        3 => "map",
        _ => "Unknown" + ContainerType.ToString(CultureInfo.InvariantCulture),
    };

    public static PinTypeRaw Read(ByteReader reader, VersionGates gates)
    {
        if (!gates.EdGraphPinContainerType)
        {
            // fail-closed：旧版容器 bool 布局无法可靠推算，绝不猜。
            throw new GraphParseException(
                "FEdGraphPinType predates FFrameworkObjectVersion::EdGraphPinContainerType; legacy pin container booleans are not supported (fail-closed)");
        }

        var pinType = new PinTypeRaw
        {
            StoresFName = gates.PinsStoreFName,
            StoresContainerEnum = true,
            HasUObjectWrapperFlag = gates.PinTypeIncludesUObjectWrapperFlag,
            HasSinglePrecisionFlag = gates.SerializeFloatPinDefaultValuesAsSinglePrecision,
        };

        if (gates.PinsStoreFName)
        {
            pinType.Category = reader.ReadFNameRaw();
            pinType.SubCategory = reader.ReadFNameRaw();
        }
        else
        {
            pinType.CategoryText = reader.ReadFString();
            pinType.SubCategoryText = reader.ReadFString();
        }

        pinType.SubCategoryObjectIndex = reader.ReadInt32();
        pinType.ContainerType = reader.ReadByte();
        if (pinType.ContainerType == 3)
        {
            pinType.ValueType = TerminalTypeRaw.Read(reader, gates);
        }

        pinType.IsReference = reader.ReadBoolInt();
        pinType.IsWeakPointer = reader.ReadBoolInt();
        pinType.MemberReference = SimpleMemberReferenceRaw.Read(reader);
        pinType.IsConst = reader.ReadBoolInt();
        if (gates.PinTypeIncludesUObjectWrapperFlag)
        {
            pinType.IsUObjectWrapper = reader.ReadBoolInt();
        }

        if (gates.SerializeFloatPinDefaultValuesAsSinglePrecision)
        {
            pinType.SerializeAsSinglePrecisionFloat = reader.ReadBoolInt();
        }

        return pinType;
    }

    public void Write(ByteWriter writer, VersionGates gates)
    {
        if (StoresFName)
        {
            Category.Write(writer);
            SubCategory.Write(writer);
        }
        else
        {
            writer.WriteFString(CategoryText);
            writer.WriteFString(SubCategoryText);
        }

        writer.WriteInt32(SubCategoryObjectIndex);
        writer.WriteByte(ContainerType);
        if (ContainerType == 3)
        {
            if (ValueType == null) throw new GraphParseException("map pin type without value terminal type");
            ValueType.Write(writer, gates);
        }

        writer.WriteBoolInt(IsReference);
        writer.WriteBoolInt(IsWeakPointer);
        MemberReference.Write(writer);
        writer.WriteBoolInt(IsConst);
        if (HasUObjectWrapperFlag)
        {
            writer.WriteBoolInt(IsUObjectWrapper);
        }

        if (HasSinglePrecisionFlag)
        {
            writer.WriteBoolInt(SerializeAsSinglePrecisionFloat);
        }
    }
}

/// <summary>指向某个 pin 的引用（LinkedTo / SubPins / ParentPin / ReferencePassThroughConnection 条目）。</summary>
internal sealed class PinReferenceRaw
{
    public bool IsNull;
    public int OwningNodeIndex;
    public FGuidRaw PinGuid;
    public int EntryOffset = -1;      // null bool 的 extras 相对偏移
    public int OwningNodeOffset = -1; // owner FPackageIndex int32 的 extras 相对偏移
    public int PinGuidOffset = -1;    // 16 字节 GUID 的 extras 相对偏移

    public static PinReferenceRaw Read(ByteReader reader)
    {
        int entryOffset = reader.Position;
        bool isNull = reader.ReadBoolInt();
        var reference = new PinReferenceRaw { IsNull = isNull, EntryOffset = entryOffset };
        if (!isNull)
        {
            reference.OwningNodeOffset = reader.Position;
            reference.OwningNodeIndex = reader.ReadInt32();
            reference.PinGuidOffset = reader.Position;
            reference.PinGuid = FGuidRaw.Read(reader);
        }

        return reference;
    }

    public void Write(ByteWriter writer)
    {
        writer.WriteBoolInt(IsNull);
        if (!IsNull)
        {
            writer.WriteInt32(OwningNodeIndex);
            PinGuid.Write(writer);
        }
    }
}

/// <summary>NormalExport.Extras 原始字节载荷的读取器（严格边界检查，越界即抛错）。</summary>
internal sealed class ByteReader
{
    private readonly byte[] _data;
    private readonly int _start;
    private readonly int _end;
    private int _position;

    public ByteReader(byte[] data, int start = 0, int? count = null)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _start = start;
        _position = start;
        _end = start + (count ?? (data.Length - start));
        if (_end > data.Length) throw new GraphParseException("byte reader range exceeds buffer");
    }

    public int Position => _position;
    public int StartOffset => _start;
    public int EndOffset => _end;
    public int Remaining => _end - _position;
    public int BytesConsumed => _position - _start;

    public void EnsureRemaining(int count)
    {
        if (count < 0) throw new GraphParseException("negative read size");
        if (_position + count > _end)
        {
            throw new GraphParseException(
                "unexpected end of data: need " + count.ToString(CultureInfo.InvariantCulture) + " byte(s) at offset " +
                _position.ToString(CultureInfo.InvariantCulture) + ", only " + (_end - _position).ToString(CultureInfo.InvariantCulture) +
                " available (buffer " + _start.ToString(CultureInfo.InvariantCulture) + ".." + _end.ToString(CultureInfo.InvariantCulture) + ")");
        }
    }

    public byte ReadByte()
    {
        EnsureRemaining(1);
        return _data[_position++];
    }

    public byte[] ReadBytes(int count)
    {
        EnsureRemaining(count);
        var result = new byte[count];
        Array.Copy(_data, _position, result, 0, count);
        _position += count;
        return result;
    }

    public int ReadInt32()
    {
        EnsureRemaining(4);
        int value = _data[_position] | (_data[_position + 1] << 8) | (_data[_position + 2] << 16) | (_data[_position + 3] << 24);
        _position += 4;
        return value;
    }

    public uint ReadUInt32() => unchecked((uint)ReadInt32());

    public long ReadInt64()
    {
        EnsureRemaining(8);
        long value = ReadUInt32() | ((long)ReadUInt32() << 32);
        return value;
    }

    public ulong ReadUInt64() => unchecked((ulong)ReadInt64());

    public float ReadSingle()
    {
        EnsureRemaining(4);
        float value = BitConverter.ToSingle(_data, _position);
        _position += 4;
        return value;
    }

    public double ReadDouble()
    {
        EnsureRemaining(8);
        double value = BitConverter.ToDouble(_data, _position);
        _position += 8;
        return value;
    }

    /// <summary>UE 在 FArchive 中把 bool 序列化为 32 位 int（Serialization/Archive.h）。</summary>
    public bool ReadBoolInt() => ReadInt32() != 0;

    public FNameRaw ReadFNameRaw() => new(ReadInt32(), ReadInt32());

    public FGuidRaw ReadFGuid() => FGuidRaw.Read(this);

    /// <summary>
    /// FString：int32 长度（含 null 终止）；&gt; 0 为 ANSI 字节，&lt; 0 为 UTF-16 码元数（含 null）。
    /// </summary>
    public string ReadFString()
    {
        int length = ReadInt32();
        if (length == 0) return string.Empty;

        if (length > 0)
        {
            EnsureRemaining(length);
            int charCount = length - 1;
            byte terminator = _data[_position + charCount];
            if (terminator != 0)
            {
                throw new GraphParseException("FString ANSI is not null terminated at offset " + _position.ToString(CultureInfo.InvariantCulture));
            }

            // UE 仅在纯 ASCII 时写 ANSI；为稳妥起见对高位字节回退 UTF-8（不改变纯 ASCII 行为）。
            var text = DecodeAnsiOrUtf8(_data, _position, charCount);
            _position += length;
            return text;
        }
        else
        {
            int charCount = -length;
            EnsureRemaining(charCount * 2);
            if (_data[_position + charCount * 2 - 2] != 0 || _data[_position + charCount * 2 - 1] != 0)
            {
                throw new GraphParseException("FString UTF-16 is not null terminated at offset " + _position.ToString(CultureInfo.InvariantCulture));
            }

            var text = Encoding.Unicode.GetString(_data, _position, (charCount - 1) * 2);
            _position += charCount * 2;
            return text;
        }
    }

    private static string DecodeAnsiOrUtf8(byte[] data, int offset, int count)
    {
        bool pureAscii = true;
        for (int i = 0; i < count; i++)
        {
            if (data[offset + i] > 0x7F)
            {
                pureAscii = false;
                break;
            }
        }

        return pureAscii ? Encoding.ASCII.GetString(data, offset, count) : Encoding.UTF8.GetString(data, offset, count);
    }

    public byte[] SliceToEnd() => ReadBytes(Remaining);
}

/// <summary>与 <see cref="ByteReader"/> 一一对应的写入器，用于“解出后再序列化”的逐字节回写校验。</summary>
internal sealed class ByteWriter
{
    private readonly List<byte> _buffer = new(256);

    public int Length => _buffer.Count;

    public byte[] ToArray() => _buffer.ToArray();

    public void WriteByte(byte value) => _buffer.Add(value);

    public void WriteBytes(byte[] values) => _buffer.AddRange(values);

    public void WriteInt32(int value)
    {
        _buffer.Add(unchecked((byte)value));
        _buffer.Add(unchecked((byte)(value >> 8)));
        _buffer.Add(unchecked((byte)(value >> 16)));
        _buffer.Add(unchecked((byte)(value >> 24)));
    }

    public void WriteUInt32(uint value) => WriteInt32(unchecked((int)value));

    public void WriteInt64(long value)
    {
        WriteInt32(unchecked((int)value));
        WriteInt32(unchecked((int)(value >> 32)));
    }

    public void WriteUInt64(ulong value) => WriteInt64(unchecked((long)value));

    public void WriteSingle(float value)
    {
        byte[] bytes = BitConverter.GetBytes(value);
        _buffer.AddRange(bytes);
    }

    public void WriteDouble(double value)
    {
        byte[] bytes = BitConverter.GetBytes(value);
        _buffer.AddRange(bytes);
    }

    public void WriteBoolInt(bool value) => WriteInt32(value ? 1 : 0);

    public void WriteFNameRaw(FNameRaw name)
    {
        WriteInt32(name.Index);
        WriteInt32(name.Number);
    }

    public void WriteFGuid(FGuidRaw guid) => guid.Write(this);

    public void WriteFString(string value)
    {
        value ??= string.Empty;
        bool pureAscii = true;
        foreach (char character in value)
        {
            if (character > 0x7F)
            {
                pureAscii = false;
                break;
            }
        }

        if (value.Length == 0)
        {
            WriteInt32(0);
            return;
        }

        if (pureAscii)
        {
            WriteInt32(value.Length + 1);
            foreach (char character in value) WriteByte((byte)character);
            WriteByte(0);
        }
        else
        {
            WriteInt32(-(value.Length + 1));
            foreach (char character in value)
            {
                WriteByte((byte)(character & 0xFF));
                WriteByte((byte)(character >> 8));
            }

            WriteByte(0);
            WriteByte(0);
        }
    }
}