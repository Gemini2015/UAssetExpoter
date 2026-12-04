using System.Reflection;
using System.Runtime.ExceptionServices;
using UAssetAPI;
using UAssetAPI.UnrealTypes;

namespace UAssetExporter.Parsing;

/// <summary>
/// 容忍 UAssetAPI 1.1.0「SearchableNamesMap 读取缺陷」的 <see cref="UAsset"/> 子类。
/// <para>
/// UAssetAPI 1.1.0（上游 master 至今未修）在 <c>UAsset.Read</c> 读取包尾 SearchableNamesMap 时用默认比较器构造
/// <c>SortedDictionary&lt;FPackageIndex, List&lt;FName&gt;&gt;</c>，而 <see cref="FPackageIndex"/> 没有实现
/// <see cref="IComparable"/>：该段只要含 2 个及以上 collection，第二条 <c>Add</c> 就抛
/// <see cref="ArgumentException"/>（"At least one object must implement IComparable."），整包加载失败。
/// 典型触发条件：资产里用到 GameplayTag / GameplayAttribute（DataTable 行、蓝图属性等都会写这个段）。
/// </para>
/// <para>
/// 本子类覆写 <see cref="UAsset.Read"/>：捕获该异常后用显式比较器（按 <see cref="FPackageIndex.Index"/>）
/// 自读该段，再补完 <c>Read</c> 尾部仅剩的 ImportTypeHierarchies / Thumbnails 两节，得到与全量解析等价的资产对象。
/// 只有「该段 + 尾部两节」都能读通才视为恢复成功；任何一步失败都原样重抛原始异常，不掩盖其它解析错误。
/// </para>
/// </summary>
internal sealed class SearchableNamesTolerantAsset : UAsset
{
    /// <summary>防御上限：collection 数量与单个 collection 的名称数量（正常资产远小于此）。</summary>
    private const int MaxSearchableNameCollections = 1_000_000;

    private const int MaxNamesPerCollection = 1_000_000;

    // UAssetAPI 把这几个包头偏移量声明为 internal，只能反射读取（升级 UAssetAPI 后若改名，恢复路径会自然失效并重抛原异常）。
    private static readonly FieldInfo? SearchableNamesOffsetField = FindInstanceField("SearchableNamesOffset");
    private static readonly FieldInfo? ThumbnailTableOffsetField = FindInstanceField("ThumbnailTableOffset");
    private static readonly FieldInfo? ImportTypeHierarchiesCountField = FindInstanceField("ImportTypeHierarchiesCount");
    private static readonly FieldInfo? ImportTypeHierarchiesOffsetField = FindInstanceField("ImportTypeHierarchiesOffset");

    private static readonly IComparer<FPackageIndex> PackageIndexComparer =
        Comparer<FPackageIndex>.Create(static (left, right) => left.Index.CompareTo(right.Index));

    private SearchableNamesTolerantAsset(EngineVersion engineVersion, CustomSerializationFlags flags)
        : base(engineVersion, mappings: null!, flags)
    {
    }

    /// <summary>
    /// 等价于 <c>new UAsset(assetPath, engineVersion, null, flags)</c>，但容忍 SearchableNamesMap 读取缺陷。
    /// 读完立即释放 reader（基类构造函数不释放，会把整份文件流留到 GC）。
    /// </summary>
    public static SearchableNamesTolerantAsset Load(string assetPath, EngineVersion engineVersion, CustomSerializationFlags flags)
    {
        var asset = new SearchableNamesTolerantAsset(engineVersion, flags) { FilePath = assetPath };
        using var reader = asset.PathToReader(assetPath);
        asset.Read(reader);
        return asset;
    }

    public override void Read(AssetBinaryReader reader, int[]? manualSkips = null, int[]? forceReads = null)
    {
        try
        {
            base.Read(reader, manualSkips, forceReads);
        }
        catch (ArgumentException exception) when (IsSearchableNamesReadFailure())
        {
            if (!TryCompleteAfterSearchableNamesFailure(reader))
                ExceptionDispatchInfo.Capture(exception).Throw();
        }
    }

    /// <summary>
    /// 失败现场判定：基类在读完包头后才会进入 SearchableNamesMap 分支并给 <see cref="UAsset.SearchableNames"/> 赋值，
    /// 因此「字典已建且偏移量有效」说明异常发生在该段或紧随其后的尾部两节（不依赖异常消息，消息可能随系统语言本地化）。
    /// </summary>
    private bool IsSearchableNamesReadFailure()
        => SearchableNames is not null && ReadInternalInt(SearchableNamesOffsetField) > 0;

    private bool TryCompleteAfterSearchableNamesFailure(AssetBinaryReader reader)
    {
        int offset = ReadInternalInt(SearchableNamesOffsetField);
        if (offset <= 0) return false;

        try
        {
            SearchableNames = ReadSearchableNames(reader, offset);
            ReadTailSections(reader);
            return true;
        }
        catch (Exception)
        {
            // 读不通就不是 SearchableNamesMap 比较器缺陷（或数据本身损坏）：交回调用方按原异常失败。
            return false;
        }
    }

    private static SortedDictionary<FPackageIndex, List<FName>> ReadSearchableNames(AssetBinaryReader reader, int offset)
    {
        var names = new SortedDictionary<FPackageIndex, List<FName>>(PackageIndexComparer);
        reader.BaseStream.Seek(offset, SeekOrigin.Begin);

        int collectionCount = reader.ReadInt32();
        if (collectionCount < 0 || collectionCount > MaxSearchableNameCollections)
            throw new FormatException($"SearchableNamesMap collection 数量非法: {collectionCount}");

        for (int i = 0; i < collectionCount; i++)
        {
            int collectionIndex = reader.ReadInt32();
            int nameCount = reader.ReadInt32();
            if (nameCount < 0 || nameCount > MaxNamesPerCollection)
                throw new FormatException($"SearchableNamesMap collection[{i}] 名称数量非法: {nameCount}");

            var collection = new List<FName>(nameCount);
            for (int j = 0; j < nameCount; j++)
                collection.Add(reader.ReadFName());

            names.Add(FPackageIndex.FromRawIndex(collectionIndex), collection);
        }

        return names;
    }

    /// <summary>
    /// 补完 UAssetAPI 1.1.0 <c>UAsset.Read</c> 在 SearchableNames 之后仅剩的两节
    /// （ImportTypeHierarchies / Thumbnails）；布局与基类实现保持一致。
    /// </summary>
    private void ReadTailSections(AssetBinaryReader reader)
    {
        int hierarchiesOffset = ReadInternalInt(ImportTypeHierarchiesOffsetField);
        if (hierarchiesOffset > 0)
        {
            int hierarchiesCount = ReadInternalInt(ImportTypeHierarchiesCountField);
            reader.BaseStream.Seek(hierarchiesOffset, SeekOrigin.Begin);
            ImportTypeHierarchies = reader.ReadMap(
                hierarchiesCount,
                () => new FPackageIndex(reader),
                () => new FImportTypeHierarchy(reader));
        }

        int thumbnailOffset = ReadInternalInt(ThumbnailTableOffsetField);
        if (thumbnailOffset > 0)
        {
            reader.BaseStream.Seek(thumbnailOffset, SeekOrigin.Begin);
            int thumbnailCount = reader.ReadInt32();
            var thumbnailOffsets = new Dictionary<string, int>();
            for (int i = 0; i < thumbnailCount; i++)
            {
                var objectShortClassName = reader.ReadFString();
                var objectPathWithoutPackageName = reader.ReadFString();
                var fileOffset = reader.ReadInt32();
                thumbnailOffsets[$"{objectShortClassName} {objectPathWithoutPackageName}"] = fileOffset;
            }

            var thumbnails = new Dictionary<string, FObjectThumbnail>();
            foreach (var pair in thumbnailOffsets)
            {
                reader.BaseStream.Seek(pair.Value, SeekOrigin.Begin);
                thumbnails[pair.Key] = reader.ReadObjectThumbnail();
            }

            Thumbnails = thumbnails;
        }
    }

    private static FieldInfo? FindInstanceField(string name)
        => typeof(UAsset).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private int ReadInternalInt(FieldInfo? field)
    {
        if (field is null) return -1;

        try
        {
            return field.GetValue(this) is int value ? value : -1;
        }
        catch (Exception exception) when (exception is TargetInvocationException or ArgumentException or NotSupportedException)
        {
            return -1;
        }
    }
}
