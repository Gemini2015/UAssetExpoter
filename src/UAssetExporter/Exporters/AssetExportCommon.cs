using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetExporter.Converters;

namespace UAssetExporter.Exporters;

/// <summary>
/// Generic/Blueprint 两个导出器共享的包级/导出级元数据输出。
/// 契约 A（docs/iteration-1.md §3）：
/// - 顶部 Package / Payloads；
/// - 每个导出对象 ExtrasHash/ExtrasSize、RawDataHash/RawDataSize、RawSerialHash/RawSerialSize 兜底；
/// - AssetClass 修正（bIsAsset 优先）。
/// 所有输出必须是确定性的。
/// </summary>
internal static class AssetExportCommon
{
    private static readonly ConcurrentDictionary<Type, MemberInfo?> DataMemberCache = new();

    public static string Md5Hex(byte[] data)
    {
        return Converters.StableFormat.Md5Hex(data);
    }

    public static string PayloadSummary(byte[] data)
    {
        return Converters.StableFormat.BinarySummary(data);
    }

    /// <summary>契约 A：Package 元数据（RecordedEngineVersion/ObjectVersion/ObjectVersionUE5/PackageFlags/ImportCount/ExportCount）。</summary>
    public static void AddPackageInfo(Dictionary<string, object?> result, UAsset asset)
    {
        var package = new Dictionary<string, object?>
        {
            ["RecordedEngineVersion"] = FormatRecordedEngineVersion(asset),
            ["ObjectVersion"] = SafeToString(() => asset.ObjectVersion.ToString()),
            ["ObjectVersionUE5"] = SafeToString(() => asset.ObjectVersionUE5.ToString()),
            ["PackageFlags"] = SafeToString(() => asset.PackageFlags.ToString()),
            ["ImportCount"] = asset.Imports?.Count ?? 0,
            ["ExportCount"] = asset.Exports?.Count ?? 0,
        };
        result["Package"] = package;
    }

    /// <summary>契约 A：Payloads 只输出非空项；格式 "md5[&lt;32hex&gt;] (&lt;N&gt; bytes)"。</summary>
    public static void AddPayloads(Dictionary<string, object?> result, UAsset asset)
    {
        var payloads = new Dictionary<string, object?>();

        if (asset.BulkData is { Length: > 0 } bulkData)
            payloads["BulkData"] = PayloadSummary(bulkData);
        if (asset.AdditionalFiles is { Length: > 0 } additionalFiles)
            payloads["AdditionalFiles"] = PayloadSummary(additionalFiles);
        if (asset.Trailer is { Length: > 0 } trailer)
            payloads["Trailer"] = PayloadSummary(trailer);
        if (asset.AppendedNullBytes != 0)
            payloads["AppendedNullBytes"] = asset.AppendedNullBytes;

        if (payloads.Count > 0)
            result["Payloads"] = payloads;
    }

    /// <summary>契约 A：Imports 去重 + Ordinal 排序（StableOrdering 关闭时保留原始顺序，仅用于调试），两类导出器都输出。</summary>
    public static void AddImports(Dictionary<string, object?> result, ReferenceResolver resolver, ExportOptions options)
    {
        var imports = options.StableOrdering
            ? resolver.GetAllImportPathsSortedDistinct()
            : resolver.GetAllImportPaths();
        if (imports.Count > 0)
            result["Imports"] = imports;
    }

    /// <summary>
    /// 契约 A：AssetClass 修正。
    /// 1) bIsAsset == true 且 ObjectName 与包名（FolderName 末段 / 文件短名）一致；
    /// 2) 任一 bIsAsset == true 的导出；
    /// 3) ObjectName 与包名一致的导出；
    /// 4) 退化为 Exports[0]。
    /// 第 1 步是对契约"优先 bIsAsset"的细化：.umap 里 bIsAsset 同时出现在 BlueprintGeneratedClass
    /// 和 World 上，取包名同名导出才能得到语义正确的 World。
    /// </summary>
    public static string GetAssetClass(UAsset asset, ReferenceResolver resolver)
    {
        var exports = asset.Exports;
        if (exports == null || exports.Count == 0)
            return "Unknown";

        var candidates = GetPackageShortNameCandidates(asset);

        foreach (var candidate in candidates)
        {
            foreach (var export in exports)
            {
                if (export == null || !export.bIsAsset) continue;
                if (!string.Equals(SafeExportName(export), candidate, StringComparison.Ordinal)) continue;
                var className = SafeClassName(export, resolver);
                if (!string.IsNullOrEmpty(className)) return className;
            }
        }

        foreach (var export in exports)
        {
            if (export == null || !export.bIsAsset) continue;
            var className = SafeClassName(export, resolver);
            if (!string.IsNullOrEmpty(className)) return className;
        }

        foreach (var candidate in candidates)
        {
            foreach (var export in exports)
            {
                if (export == null) continue;
                if (!string.Equals(SafeExportName(export), candidate, StringComparison.Ordinal)) continue;
                var className = SafeClassName(export, resolver);
                if (!string.IsNullOrEmpty(className)) return className;
            }
        }

        return SafeClassName(exports[0], resolver);
    }

    public static string GetAssetPath(UAsset asset)
    {
        var folderName = SafeToString(() => asset.FolderName?.ToString());
        if (!string.IsNullOrEmpty(folderName) && folderName != "None" && folderName.StartsWith("/", StringComparison.Ordinal))
            return folderName;

        try
        {
            var name = Path.GetFileNameWithoutExtension(asset.FilePath);
            if (!string.IsNullOrEmpty(name)) return name;
        }
        catch
        {
            // ignore
        }

        return "Unknown";
    }

    /// <summary>
    /// 给一个导出条目添加兜底 hash 字段（契约 A + 修订 v2）。
    /// semanticDataCovered == true 表示属性/行数据已经语义化导出，不再输出字节级兜底（避免噪音）。
    /// ExtrasHash 分级（修订 v2）：
    /// - Minimal（默认）：仅对"没有任何 Properties 的不透明导出"输出 ExtrasHash/ExtrasSize；
    ///   有 Properties 的导出其 Extras 往往是 K2Node pin/连线等含 FName/索引的字节，跨存档重编号会产生大面积伪差异；
    /// - Full：所有 Extras 非空的导出都输出（用户显式要求字节级完整覆盖）。
    /// RawDataHash/RawSerialHash 不受该分级限制，始终输出。
    /// </summary>
    public static void AddExportHashes(
        Dictionary<string, object?> data,
        Export export,
        RawByteReader reader,
        bool semanticDataCovered,
        ExportOptions options)
    {
        if (export == null || !options.IncludeRawHashes) return;

        byte[]? extras = null;
        try
        {
            extras = export.Extras;
        }
        catch
        {
            extras = null;
        }

        var normalExportDataCount = export is NormalExport normalExportWithData && normalExportWithData.Data != null
            ? normalExportWithData.Data.Count
            : 0;
        var hasProperties = normalExportDataCount > 0;
        var emitExtras = options.BlueprintDetail == BlueprintDetail.Full || !hasProperties;

        if (extras is { Length: > 0 } && emitExtras)
        {
            data["ExtrasHash"] = Md5Hex(extras);
            data["ExtrasSize"] = extras.Length;
        }

        var isNormalExport = export is NormalExport;
        var rawData = semanticDataCovered ? null : TryGetRawData(export);

        if (!isNormalExport && rawData is { Length: > 0 })
        {
            data["RawDataHash"] = Md5Hex(rawData);
            data["RawDataSize"] = rawData.Length;
            return;
        }

        if (isNormalExport)
        {
            var normalExport = (NormalExport)export;
            var hasSemanticData = normalExport.Data is { Count: > 0 };
            var extrasCoverData = extras is { Length: > 0 };
            // NormalExport：Data/Extras 都已覆盖语义时不再重复输出字节级兜底
            if (hasSemanticData || extrasCoverData) return;
        }
        else if (rawData is { Length: > 0 })
        {
            return;
        }

        if (export.SerialSize <= 0) return;

        var serialBytes = reader.TryRead(export.SerialOffset, export.SerialSize);
        if (serialBytes == null || serialBytes.Length == 0) return;

        data["RawSerialHash"] = Md5Hex(serialBytes);
        data["RawSerialSize"] = serialBytes.Length;
    }

    /// <summary>构造非 NormalExport / 无语义数据的兜底条目（Name + Class + hash 字段）。</summary>
    public static Dictionary<string, object?> BuildFallbackEntry(
        Export export,
        ReferenceResolver resolver,
        RawByteReader reader,
        ExportOptions options,
        bool semanticDataCovered)
    {
        var data = new Dictionary<string, object?>
        {
            ["Name"] = SafeExportName(export),
            ["Class"] = SafeClassName(export, resolver),
        };
        AddExportHashes(data, export, reader, semanticDataCovered, options);
        return data;
    }

    /// <summary>单个导出转换抛异常时的兜底条目：Name/Class + 错误类型 + 字节级兜底 hash。</summary>
    public static Dictionary<string, object?> BuildErrorEntry(
        Export export,
        ReferenceResolver resolver,
        RawByteReader reader,
        ExportOptions options,
        Exception exception)
    {
        var data = new Dictionary<string, object?>
        {
            ["Name"] = SafeExportName(export),
            ["Class"] = SafeClassName(export, resolver),
            ["Error"] = "convert-failed: " + exception.GetType().Name,
        };

        try
        {
            AddExportHashes(data, export, reader, semanticDataCovered: true, options);
        }
        catch
        {
            // 兜底条目本身绝不能再抛异常
        }

        if (!data.ContainsKey("RawSerialHash") && export.SerialSize > 0)
        {
            var serialBytes = reader.TryRead(export.SerialOffset, export.SerialSize);
            if (serialBytes is { Length: > 0 })
            {
                data["RawSerialHash"] = Md5Hex(serialBytes);
                data["RawSerialSize"] = serialBytes.Length;
            }
        }

        return data;
    }

    /// <summary>反射/模式匹配读取任意 Export 子类的 Data 字节（如 RawExport.Data）。</summary>
    public static byte[]? TryGetRawData(Export export)
    {
        if (export == null) return null;
        if (export is RawExport rawExport) return rawExport.Data;

        var type = export.GetType();
        var member = DataMemberCache.GetOrAdd(type, static t =>
        {
            var field = t.GetField("Data", BindingFlags.Public | BindingFlags.Instance);
            if (field != null) return field;
            var property = t.GetProperty("Data", BindingFlags.Public | BindingFlags.Instance);
            return (MemberInfo?)property;
        });

        if (member == null) return null;

        try
        {
            var value = member is FieldInfo fieldInfo
                ? fieldInfo.GetValue(export)
                : ((PropertyInfo)member).GetValue(export);
            return value switch
            {
                byte[] bytes => bytes,
                IList<byte> byteList => byteList.ToArray(),
                IEnumerable<byte> bytesEnumerable => bytesEnumerable.ToArray(),
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    public static string SafeExportName(Export? export)
    {
        if (export == null) return "Unknown";
        try
        {
            return export.ObjectName?.ToString() ?? "Unknown";
        }
        catch
        {
            return "Unknown";
        }
    }

    public static string SafeClassName(Export? export, ReferenceResolver resolver)
    {
        if (export == null) return "Unknown";
        try
        {
            return resolver.GetExportClassName(export.ClassIndex);
        }
        catch
        {
            return "Unknown";
        }
    }

    private static List<string> GetPackageShortNameCandidates(UAsset asset)
    {
        var candidates = new List<string>();
        var folderName = SafeToString(() => asset.FolderName?.ToString());
        if (!string.IsNullOrEmpty(folderName) && folderName != "None")
        {
            var trimmed = folderName.TrimEnd('/');
            var index = trimmed.LastIndexOf('/');
            var segment = index >= 0 ? trimmed[(index + 1)..] : trimmed;
            if (!string.IsNullOrEmpty(segment) && segment != "None") candidates.Add(segment);
        }

        try
        {
            var fileName = Path.GetFileNameWithoutExtension(asset.FilePath);
            if (!string.IsNullOrEmpty(fileName) && !candidates.Contains(fileName, StringComparer.Ordinal))
                candidates.Add(fileName);
        }
        catch
        {
            // ignore
        }

        return candidates;
    }

    private static string FormatRecordedEngineVersion(UAsset asset)
    {
        try
        {
            var version = asset.RecordedEngineVersion;
            // FEngineVersion 未重写 ToString()（返回类型名），手工构造稳定形式。
            return version.Major.ToString(CultureInfo.InvariantCulture) + "."
                   + version.Minor.ToString(CultureInfo.InvariantCulture) + "."
                   + version.Patch.ToString(CultureInfo.InvariantCulture) + "-"
                   + version.Changelist.ToString(CultureInfo.InvariantCulture);
        }
        catch
        {
            return "unknown";
        }
    }

    private static string SafeToString(Func<string?> getter)
    {
        try
        {
            return getter() ?? "unknown";
        }
        catch
        {
            return "unknown";
        }
    }
}

/// <summary>
/// 按绝对偏移从原始 .uasset（若存在同名 .uexp 则为 uasset+uexp 拼接流）读取字节，
/// 用于 RawSerialHash 兜底。只读、可重复、失败返回 null。
/// </summary>
public sealed class RawByteReader : IDisposable
{
    private const long MaxSerialReadBytes = 128L * 1024 * 1024;

    private FileStream? _primary;
    private FileStream? _secondary;
    private long _primaryLength;
    private long _secondaryLength;
    private bool _initialized;

    public RawByteReader(string? filePath)
    {
        try
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return;

            _primary = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            _primaryLength = _primary.Length;

            try
            {
                var uexpPath = Path.ChangeExtension(filePath, ".uexp");
                if (!string.IsNullOrEmpty(uexpPath) && File.Exists(uexpPath))
                {
                    _secondary = new FileStream(uexpPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    _secondaryLength = _secondary.Length;
                }
            }
            catch
            {
                _secondary = null;
                _secondaryLength = 0;
            }

            _initialized = true;
        }
        catch
        {
            Dispose();
        }
    }

    public long Length => _primaryLength + _secondaryLength;

    public byte[]? TryRead(long offset, long size)
    {
        if (!_initialized || _primary == null) return null;
        if (offset <= 0 || size <= 0) return null;
        if (size > MaxSerialReadBytes) return null;

        var total = _primaryLength + _secondaryLength;
        if (offset >= total) return null;
        var available = total - offset;
        if (size > available) return null;

        try
        {
            var buffer = new byte[size];
            var read = 0;
            var remaining = size;
            var position = offset;

            while (remaining > 0)
            {
                if (position < _primaryLength)
                {
                    var chunk = (int)Math.Min(remaining, _primaryLength - position);
                    _primary.Seek(position, SeekOrigin.Begin);
                    var actual = _primary.Read(buffer, read, chunk);
                    if (actual <= 0) return null;
                    read += actual;
                    remaining -= actual;
                    position += actual;
                }
                else
                {
                    if (_secondary == null) return null;
                    var secondaryPosition = position - _primaryLength;
                    if (secondaryPosition >= _secondaryLength) return null;
                    var chunk = (int)Math.Min(remaining, _secondaryLength - secondaryPosition);
                    _secondary.Seek(secondaryPosition, SeekOrigin.Begin);
                    var actual = _secondary.Read(buffer, read, chunk);
                    if (actual <= 0) return null;
                    read += actual;
                    remaining -= actual;
                    position += actual;
                }
            }

            return buffer;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _primary?.Dispose();
        _secondary?.Dispose();
        _primary = null;
        _secondary = null;
        _initialized = false;
    }
}