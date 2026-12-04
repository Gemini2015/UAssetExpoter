using System.Diagnostics;
using System.Globalization;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.UnrealTypes;

namespace UAssetExporter.Parsing;

/// <summary>
/// 两阶段安全解析实现（<see cref="AssetLoader"/> 的内部引擎）。
/// <para>
/// 背景：UAssetAPI 1.1.0 的 <c>new UAsset(path, version)</c> 会在一次 <c>Read</c> 里解析全部导出。
/// ControlRig 资产里的 RigVMLink/RigHierarchy/RigVM 导出有自定义序列化，UAssetAPI 解析失败前
/// 每次会分配 ~1.1–1.9 GB 垃圾（CR_10001 共 ~141 GB 累计分配），导致 WorkingSet 冲上 9 GB+ 被看门狗杀掉。
/// 本实现把它拆成：
/// <list type="number">
/// <item><b>阶段 1</b>：<c>new UAsset(..., SkipParsingExports | SkipPreloadDependencyLoading)</c>，
///       只读包级 header/名称表/导入表/导出表/原始字节（CR_10001 约 40–50 ms），不解析任何导出体；</item>
/// <item><b>阶段 2</b>：按 UAssetAPI <c>Read</c> 内部相同的依赖顺序逐导出 <c>ParseExport</c>，
///       已知不可解析类直接保留阶段 1 的原始字节，单导出异常降级 RawExport，不失败整包；
///       每 N 个导出检查一次托管堆，超过软上限强制 full GC，超过硬上限中止剩余语义解析（fail-closed）。</item>
/// </list>
/// 依赖顺序精确复刻 UAssetAPI <c>Read</c> 的 <c>LoadDependencies()</c> + <c>SortByDependencies</c>：
/// struct/map override 依赖“先解析被依赖的导出”，顺序错会改变属性解析结果，因此不能简单按导出表顺序解析。
/// </para>
/// </summary>
internal static class SafeAssetParser
{
    /// <summary>阶段 1 标志：跳过导出体解析（保留原始字节），并跳过会加载其它资产的 preload 依赖。</summary>
    private const CustomSerializationFlags Phase1Flags =
        CustomSerializationFlags.SkipParsingExports | CustomSerializationFlags.SkipPreloadDependencyLoading;

    /// <summary>WorkingSet 采样间隔（导出数）；仅用于统计峰值，避免每次导出都取进程信息。</summary>
    private const int WorkingSetSampleIntervalExports = 16;

    /// <summary>单导出分配“大分配”阈值：超过则立刻回收，避免未知病态导出的 LOH 垃圾累积。</summary>
    private const long LargeExportAllocationBytes = 256L * 1024 * 1024;

    /// <summary>单导出分配“病态”阈值：超过且最终回退原始字节时输出 warning（避免正常大导出噪音）。</summary>
    private const long HugeExportAllocationBytes = 1024L * 1024 * 1024;

    public static AssetLoadResult Load(string assetPath, EngineVersion engineVersion, AssetLoadOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assetPath);
        ArgumentNullException.ThrowIfNull(options);

        var warnings = new List<AssetLoadWarning>();

        // ---------- 阶段 1：包级解析（与旧全量解析相同的 header/名称表/导入导出表读取，只是不解析导出体） ----------
        // 用 SearchableNamesTolerantAsset 加载：UAssetAPI 1.1.0 读 SearchableNamesMap 时对 FPackageIndex 用默认比较器会抛
        // "At least one object must implement IComparable."（详见该类注释），这里做容错而不是让整包失败。
        var phase1Stopwatch = Stopwatch.StartNew();
        var asset = SearchableNamesTolerantAsset.Load(assetPath, engineVersion, Phase1Flags);
        phase1Stopwatch.Stop();

        var exports = asset.Exports ?? new List<Export>();
        int exportCount = exports.Count;
        var baseStats = new AssetLoadStats
        {
            Phase1Milliseconds = phase1Stopwatch.ElapsedMilliseconds,
            ExportCount = exportCount,
        };

        // 全量解析只有在 SectionSixOffset > 0 时才解析导出体；该情况下阶段 1 会把导出转成 RawExport。
        // 若没有任何导出被转成 RawExport，说明旧全量解析也不会解析导出体 —— 直接返回，保持行为一致。
        bool phase2Applicable = exportCount > 0 && exports.Any(static export => export is RawExport);
        if (!phase2Applicable)
        {
            return new AssetLoadResult(asset, warnings, baseStats with { UsedSafeParsing = false });
        }

        var rawOnlyClasses = BuildRawOnlyClasses(options);

        // ---------- 阶段 2：逐导出语义解析（依赖顺序） ----------
        using var reader = asset.PathToReader(assetPath);

        bool orderFallback = false;
        List<int> loadOrder;
        try
        {
            loadOrder = ResolveLoadOrder(asset);
        }
        catch (Exception exception)
        {
            orderFallback = true;
            loadOrder = Enumerable.Range(1, exportCount).ToList();
            warnings.Add(new AssetLoadWarning(
                AssetLoadWarningKind.DependencyOrderFallback,
                -1,
                string.Empty,
                string.Empty,
                "导出依赖排序失败，已退回导出表顺序解析（结果可能与全量解析顺序不同）: " + DescribeException(exception)));
        }

        int gcInterval = Math.Max(1, options.GcIntervalExports);
        long softLimit = Math.Max(0, options.SoftMemoryLimitBytes);
        long hardLimit = Math.Max(0, options.HardMemoryLimitBytes);

        int parsed = 0;
        int knownUnparseable = 0;
        int parseExceptions = 0;
        int pathologicalAllocations = 0;
        int gcCollections = 0;
        int exportsSinceMemoryCheck = 0;
        bool memoryBudgetExceeded = false;
        long peakWorkingSet = TryGetWorkingSetBytes();
        long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);

        var parseStopwatch = Stopwatch.StartNew();
        for (int orderIndex = 0; orderIndex < loadOrder.Count; orderIndex++)
        {
            int exportIndex = loadOrder[orderIndex] - 1;
            if (exportIndex < 0 || exportIndex >= exportCount)
                continue; // 防御：依赖排序理论上只返回 [1, count] 的排列

            var export = exports[exportIndex];
            string exportName = SafeExportName(export);
            string className = SafeExportClassName(export);

            long exportAllocatedBefore = GC.GetTotalAllocatedBytes(precise: false);

            if (rawOnlyClasses.Contains(className))
            {
                // 已知不可解析类：阶段 1 已保留原始字节，这里不触发 UAssetAPI 的病态解析。
                knownUnparseable++;
                EnsureRawFallback(asset, exportIndex, reader);
                warnings.Add(new AssetLoadWarning(
                    AssetLoadWarningKind.KnownUnparseableClass,
                    exportIndex,
                    exportName,
                    className,
                    "该导出类在 UAssetAPI 中无自定义序列化支持，已按原始字节处理（保留 RawData/RawSerial hash）；"
                    + "全量解析对同类导出的最终结果同样是 RawExport。"));
            }
            else
            {
                try
                {
                    asset.ParseExport(reader, exportIndex, read: true);
                    parsed++;
                }
                catch (Exception exception)
                {
                    parseExceptions++;
                    EnsureRawFallback(asset, exportIndex, reader);
                    warnings.Add(new AssetLoadWarning(
                        AssetLoadWarningKind.ParseException,
                        exportIndex,
                        exportName,
                        className,
                        "导出解析失败，已回退为原始字节处理（不中断整包解析）: " + DescribeException(exception)));
                }
            }

            if ((orderIndex % WorkingSetSampleIntervalExports) == 0)
                peakWorkingSet = Math.Max(peakWorkingSet, TryGetWorkingSetBytes());

            // 单导出分配保护：UAssetAPI 对未知的自定义序列化类可能在失败前分配 GB 级垃圾，
            // 固定间隔的堆检查会被单次巨量分配绕过；这里按“每导出分配量”兜底立即回收。
            long exportAllocated = GC.GetTotalAllocatedBytes(precise: false) - exportAllocatedBefore;
            if (exportAllocated > LargeExportAllocationBytes)
            {
                pathologicalAllocations++;
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
                GC.WaitForPendingFinalizers();
                gcCollections++;
                peakWorkingSet = Math.Max(peakWorkingSet, TryGetWorkingSetBytes());

                if (exportAllocated > HugeExportAllocationBytes && exports[exportIndex] is RawExport)
                {
                    string allocatedText = (exportAllocated / (1024d * 1024d)).ToString("F1", CultureInfo.InvariantCulture);
                    warnings.Add(new AssetLoadWarning(
                        AssetLoadWarningKind.PathologicalAllocation,
                        exportIndex,
                        exportName,
                        className,
                        $"该导出解析期间分配 {allocatedText} MB 且最终回退为原始字节（UAssetAPI 病态解析的内存放大），"
                        + "已主动回收；该导出只能按原始字节比较。"));
                }
            }

            exportsSinceMemoryCheck++;
            if (exportsSinceMemoryCheck < gcInterval)
                continue;

            exportsSinceMemoryCheck = 0;
            long managedHeap = GC.GetTotalMemory(forceFullCollection: false);
            if (managedHeap > softLimit)
            {
                // 主动回收阶段 2 的垃圾（UAssetAPI 解析分配大、GC 不及时是内存放大的一半根因）。
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
                GC.WaitForPendingFinalizers();
                gcCollections++;
                managedHeap = GC.GetTotalMemory(forceFullCollection: true);
                peakWorkingSet = Math.Max(peakWorkingSet, TryGetWorkingSetBytes());
            }

            if (managedHeap <= hardLimit)
                continue;

            memoryBudgetExceeded = true;
            int remaining = loadOrder.Count - orderIndex - 1;
            string managedHeapText = (managedHeap / (1024d * 1024d)).ToString("F1", CultureInfo.InvariantCulture);
            string hardLimitText = (hardLimit / (1024d * 1024d)).ToString("F1", CultureInfo.InvariantCulture);
            warnings.Add(new AssetLoadWarning(
                AssetLoadWarningKind.MemoryBudgetExceeded,
                -1,
                string.Empty,
                string.Empty,
                $"托管堆 {managedHeapText} MB 超过硬上限 {hardLimitText} MB，"
                + $"已中止剩余 {remaining} 个导出的语义解析（回退原始字节，加载仍然成功）。"
                + "可通过 UASSET_EXPORTER_PARSE_HARD_LIMIT_MB 调整上限。"));
            break;
        }

        parseStopwatch.Stop();
        long allocatedAfter = GC.GetTotalAllocatedBytes(precise: true);
        peakWorkingSet = Math.Max(peakWorkingSet, TryGetWorkingSetBytes());
        long managedHeapAfter = GC.GetTotalMemory(forceFullCollection: false);

        int parsedExports = 0;
        foreach (var export in exports)
        {
            if (export is not RawExport)
                parsedExports++;
        }

        var stats = baseStats with
        {
            UsedSafeParsing = true,
            ExportParseMilliseconds = parseStopwatch.ElapsedMilliseconds,
            ParsedExportCount = parsedExports,
            KnownUnparseableExportCount = knownUnparseable,
            ParseExceptionCount = parseExceptions,
            RawFallbackExportCount = exportCount - parsedExports,
            MemoryBudgetExceeded = memoryBudgetExceeded,
            PathologicalAllocationExportCount = pathologicalAllocations,
            GcCollectionCount = gcCollections,
            PeakWorkingSetBytes = peakWorkingSet,
            ManagedHeapBytesAfter = managedHeapAfter,
            TotalAllocatedBytes = Math.Max(0, allocatedAfter - allocatedBefore),
            DependencyOrderFallbackUsed = orderFallback,
        };

        return new AssetLoadResult(asset, warnings, stats);
    }

    /// <summary>合并“内置已知不可解析类”与调用方/环境变量追加的类名。</summary>
    private static HashSet<string> BuildRawOnlyClasses(AssetLoadOptions options)
    {
        var classes = new HashSet<string>(KnownUnparseableExportClasses.All, StringComparer.Ordinal);
        if (options.AdditionalRawOnlyClasses is { Count: > 0 } additional)
        {
            foreach (var className in additional)
            {
                if (!string.IsNullOrWhiteSpace(className))
                    classes.Add(className.Trim());
            }
        }

        return classes;
    }

    /// <summary>
    /// 精确复刻 UAssetAPI 1.1.0 <c>UAsset.Read</c> 内部的
    /// <c>LoadDependencies()</c> + <c>Enumerable.Range(1, ExportCount).SortByDependencies(depsMap)</c>。
    /// 返回 1 基导出索引的解析顺序。
    /// </summary>
    private static List<int> ResolveLoadOrder(UAsset asset)
    {
        var exports = asset.Exports;
        var dependencyMap = new Dictionary<int, IList<int>>(exports.Count);
        for (int i = 0; i < exports.Count; i++)
        {
            var export = exports[i];
            var dependencies = new List<int>();
            AddExportDependencies(export.SerializationBeforeSerializationDependencies, dependencies);
            AddExportDependencies(export.CreateBeforeSerializationDependencies, dependencies);
            dependencyMap[i + 1] = dependencies;
        }

        return Enumerable.Range(1, exports.Count).SortByDependencies(dependencyMap);
    }

    private static void AddExportDependencies(List<FPackageIndex>? dependencies, List<int> target)
    {
        if (dependencies is null)
            return;

        foreach (var dependency in dependencies)
        {
            if (dependency is null)
                continue;
            if (dependency.IsExport())
                target.Add(dependency.Index);
        }
    }

    /// <summary>
    /// 保证第 <paramref name="exportIndex"/> 个导出以 <c>RawExport</c> 形态保留原始字节。
    /// 阶段 1 已读入的 <c>RawExport.Data</c> 直接复用（不重复读盘/分配）；仅当形态不对时兜底转换。
    /// </summary>
    private static void EnsureRawFallback(UAsset asset, int exportIndex, AssetBinaryReader reader)
    {
        var export = asset.Exports[exportIndex];
        if (export is RawExport rawExport && rawExport.Data is { Length: > 0 })
            return;

        try
        {
            reader.BaseStream.Seek(export.SerialOffset, SeekOrigin.Begin);
            var fallback = export.ConvertToChildExport<RawExport>();
            fallback.Data = reader.ReadBytes((int)export.SerialSize);
            asset.Exports[exportIndex] = fallback;
        }
        catch
        {
            // fail-closed：形态转换失败也保留导出元数据（导出器侧还有 RawSerialHash 的文件级兜底）。
        }
    }

    private static string SafeExportName(Export? export)
    {
        try
        {
            return export?.ObjectName?.ToString() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string SafeExportClassName(Export? export)
    {
        try
        {
            return export?.GetExportClassType()?.Value?.Value ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static long TryGetWorkingSetBytes()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            process.Refresh();
            return process.WorkingSet64;
        }
        catch (Exception exception) when (exception is InvalidOperationException
                                              or System.ComponentModel.Win32Exception
                                              or NotSupportedException)
        {
            return 0;
        }
    }

    private static string DescribeException(Exception exception)
    {
        var builder = new System.Text.StringBuilder(exception.Message);
        var inner = exception.InnerException;
        while (inner is not null)
        {
            builder.Append(" -> ").Append(inner.Message);
            inner = inner.InnerException;
        }

        return builder.ToString();
    }
}