using UAssetAPI;
using UAssetAPI.UnrealTypes;

namespace UAssetExporter.BlueprintGraph;

/// <summary>
/// 从包内 CustomVersionContainer 读取序列化门控（不按引擎版本硬编码）。
/// 枚举序号取自 UE 5.6.1 源码（Core/Public/UObject/*ObjectVersion.h）。
/// 缺失条目的策略与 POC 一致：fail-open 假设现代布局 + warning；
/// 关键布局不可识别（旧版 DeprecatedPins / FString 形式的 FName / 旧容器 bool）时 fail-closed。
/// 移植自 artifacts/blueprint-diff-poc/extractor/VersionGates.cs。
/// </summary>
internal sealed class VersionGates
{
    // 已知 custom version GUID（按包内 raw 16 字节的 System.Guid 文本形式）。
    private const string BlueprintsKey = "b0d832e4-4f0d-1f89-b77e-cfaca24afd36";
    private const string FrameworkKey = "cffc743f-4480-43b0-df14-919373201d17";
    private const string ReleaseKey = "9c54d522-4fbe-a826-4607-2194d082b461";
    private const string Ue5MainKey = "697dd581-41ab-e64f-ec51-4aaa28b6b7be";
    private const string Ue5ReleaseKey = "d89b5e42-4d46-24bd-a8ac-1284791764df";
    private const string EditorKey = "e4b068ed-42e9-f494-0bda-31a241bb462e";

    // UE 5.6.1 源码中的枚举序号。
    private const int BlueprintsEdGraphPinOptimized = 4;
    private const int FrameworkPinsStoreFName = 31;
    private const int FrameworkEdGraphPinContainerType = 26;
    private const int ReleasePinTypeIncludesUObjectWrapperFlag = 32;
    private const int Ue5MainEdGraphPinSourceIndex = 50;
    private const int Ue5ReleaseTextFormatArgumentData64bitSupport = 12;
    private const int Ue5ReleaseBlueprintPinsUseRealNumbers = 29;
    private const int Ue5ReleaseSerializeFloatPinDefaultValuesAsSinglePrecision = 36;
    private const int EditorTextFormatArgumentDataIsVariant = 5;
    private const int EditorCultureInvariantTextSerializationKeyStability = 32;

    public int BlueprintsVersion { get; private set; }
    public int FrameworkVersion { get; private set; }
    public int ReleaseVersion { get; private set; }
    public int Ue5MainVersion { get; private set; }
    public int Ue5ReleaseVersion { get; private set; }
    public int EditorVersion { get; private set; }

    public bool FoundBlueprints { get; private set; }
    public bool FoundFramework { get; private set; }
    public bool FoundRelease { get; private set; }
    public bool FoundUe5Main { get; private set; }
    public bool FoundUe5Release { get; private set; }
    public bool FoundEditor { get; private set; }

    public List<string> Warnings { get; } = new();

    public bool PinsStoreFName => !FoundFramework || FrameworkVersion >= FrameworkPinsStoreFName;
    public bool EdGraphPinOptimized => !FoundBlueprints || BlueprintsVersion >= BlueprintsEdGraphPinOptimized;
    public bool EdGraphPinContainerType => !FoundFramework || FrameworkVersion >= FrameworkEdGraphPinContainerType;
    public bool PinTypeIncludesUObjectWrapperFlag => !FoundRelease || ReleaseVersion >= ReleasePinTypeIncludesUObjectWrapperFlag;
    public bool EdGraphPinSourceIndex => !FoundUe5Main || Ue5MainVersion >= Ue5MainEdGraphPinSourceIndex;
    public bool TextFormatArgumentData64bitSupport => !FoundUe5Release || Ue5ReleaseVersion >= Ue5ReleaseTextFormatArgumentData64bitSupport;
    public bool BlueprintPinsUseRealNumbers => !FoundUe5Release || Ue5ReleaseVersion >= Ue5ReleaseBlueprintPinsUseRealNumbers;
    public bool SerializeFloatPinDefaultValuesAsSinglePrecision => !FoundUe5Release || Ue5ReleaseVersion >= Ue5ReleaseSerializeFloatPinDefaultValuesAsSinglePrecision;
    public bool TextFormatArgumentDataIsVariant => !FoundEditor || EditorVersion >= EditorTextFormatArgumentDataIsVariant;
    public bool CultureInvariantTextSerializationKeyStability => !FoundEditor || EditorVersion >= EditorCultureInvariantTextSerializationKeyStability;

    public string Describe()
    {
        return "Blueprints=" + Describe(FoundBlueprints, BlueprintsVersion) +
               " Framework=" + Describe(FoundFramework, FrameworkVersion) +
               " Release=" + Describe(FoundRelease, ReleaseVersion) +
               " UE5-Main=" + Describe(FoundUe5Main, Ue5MainVersion) +
               " UE5-Release=" + Describe(FoundUe5Release, Ue5ReleaseVersion) +
               " Editor=" + Describe(FoundEditor, EditorVersion);
    }

    private static string Describe(bool found, int version)
    {
        return found ? version.ToString(System.Globalization.CultureInfo.InvariantCulture) : "missing";
    }

    public static VersionGates FromAsset(UAsset asset)
    {
        var gates = new VersionGates();
        try
        {
            var container = asset.CustomVersionContainer;
            if (container != null)
            {
                foreach (var entry in container)
                {
                    if (entry == null) continue;
                    string friendly = entry.FriendlyName ?? entry.Name?.ToString() ?? string.Empty;
                    string key = entry.Key.ToString();
                    if (friendly.Contains("Blueprints", StringComparison.OrdinalIgnoreCase) || key.Equals(BlueprintsKey, StringComparison.OrdinalIgnoreCase))
                    {
                        gates.BlueprintsVersion = entry.Version;
                        gates.FoundBlueprints = true;
                    }
                    else if (friendly.Contains("FUE5MainStreamObjectVersion", StringComparison.Ordinal) || key.Equals(Ue5MainKey, StringComparison.OrdinalIgnoreCase))
                    {
                        gates.Ue5MainVersion = entry.Version;
                        gates.FoundUe5Main = true;
                    }
                    else if (friendly.Contains("FUE5ReleaseStreamObjectVersion", StringComparison.Ordinal) || key.Equals(Ue5ReleaseKey, StringComparison.OrdinalIgnoreCase))
                    {
                        gates.Ue5ReleaseVersion = entry.Version;
                        gates.FoundUe5Release = true;
                    }
                    else if (friendly.Contains("FFrameworkObjectVersion", StringComparison.Ordinal) || key.Equals(FrameworkKey, StringComparison.OrdinalIgnoreCase))
                    {
                        gates.FrameworkVersion = entry.Version;
                        gates.FoundFramework = true;
                    }
                    else if (friendly.Contains("FReleaseObjectVersion", StringComparison.Ordinal) || key.Equals(ReleaseKey, StringComparison.OrdinalIgnoreCase))
                    {
                        gates.ReleaseVersion = entry.Version;
                        gates.FoundRelease = true;
                    }
                    else if (friendly.Contains("FEditorObjectVersion", StringComparison.Ordinal) || key.Equals(EditorKey, StringComparison.OrdinalIgnoreCase))
                    {
                        gates.EditorVersion = entry.Version;
                        gates.FoundEditor = true;
                    }
                }
            }
        }
        catch (Exception exception)
        {
            gates.Warnings.Add("could not read CustomVersionContainer: " + exception.Message);
        }

        if (!gates.FoundBlueprints) gates.Warnings.Add("package has no FBlueprintsObjectVersion entry; assuming EdGraphPinOptimized layout");
        if (!gates.FoundFramework) gates.Warnings.Add("package has no FFrameworkObjectVersion entry; assuming PinsStoreFName layout");
        if (!gates.FoundRelease) gates.Warnings.Add("package has no FReleaseObjectVersion entry; assuming PinTypeIncludesUObjectWrapperFlag layout");
        if (!gates.FoundUe5Main) gates.Warnings.Add("package has no FUE5MainStreamObjectVersion entry; assuming EdGraphPinSourceIndex layout");
        if (!gates.FoundUe5Release) gates.Warnings.Add("package has no FUE5ReleaseStreamObjectVersion entry; assuming modern float/text-argument layout");
        if (!gates.FoundEditor) gates.Warnings.Add("package has no FEditorObjectVersion entry; assuming modern FText layout");

        return gates;
    }

    /// <summary>已知现代布局的兜底（供内部/测试直接解码用；正式提取始终走 FromAsset）。</summary>
    public static VersionGates ModernFallback()
    {
        return new VersionGates
        {
            BlueprintsVersion = 10,
            FrameworkVersion = 37,
            ReleaseVersion = 44,
            Ue5MainVersion = 121,
            Ue5ReleaseVersion = 56,
            EditorVersion = 40,
            FoundBlueprints = true,
            FoundFramework = true,
            FoundRelease = true,
            FoundUe5Main = true,
            FoundUe5Release = true,
            FoundEditor = true,
        };
    }
}