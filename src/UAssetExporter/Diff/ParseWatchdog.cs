using System.Diagnostics;
using System.Globalization;

namespace UAssetExporter.Diff;

/// <summary>
/// 解析阶段的进程级看门狗：后台线程每 500ms 检查一次，超过时间/内存阈值时
/// 向 stderr 输出可操作的错误并以退出码 2 终止进程，避免 UAssetAPI 不支持的包把
/// 内存拖爆或让 Tortoise 场景长时间卡死。
/// <para>
/// 环境变量（均可覆盖）：
/// <c>UASSET_EXPORTER_TIMEOUT_SECONDS</c>（默认 600 秒）、
/// <c>UASSET_EXPORTER_MAX_MEMORY_MB</c>（默认自适应：
/// max(4096MB, 70% 可用内存)，本机 64GB 约 44GB）。
/// </para>
/// </summary>
internal sealed class ParseWatchdog : IDisposable
{
    private const string TimeoutEnvironmentVariable = "UASSET_EXPORTER_TIMEOUT_SECONDS";
    private const string MemoryEnvironmentVariable = "UASSET_EXPORTER_MAX_MEMORY_MB";
    private const int DefaultTimeoutSeconds = 600;
    private const int MinimumDefaultMemoryMegabytes = 4096;
    private const double DefaultMemorySafetyFactor = 0.70;
    private const int CheckIntervalMilliseconds = 500;

    private readonly Thread _thread;
    private volatile bool _stopped;

    /// <param name="operation">错误信息中的操作描述，例如 “解析资产 xxx.uasset”。</param>
    public ParseWatchdog(string operation)
    {
        ArgumentException.ThrowIfNullOrEmpty(operation);

        var timeoutSeconds = ReadPositiveInt(TimeoutEnvironmentVariable, DefaultTimeoutSeconds);
        var memoryLimit = ResolveMemoryLimit();

        _thread = new Thread(() => Watch(operation, timeoutSeconds, memoryLimit.LimitBytes, memoryLimit.FromEnvironment))
        {
            IsBackground = true,
            Name = "UAssetExporter.ParseWatchdog",
        };
        _thread.Start();
    }

    private void Watch(string operation, int timeoutSeconds, long memoryLimitBytes, bool memoryLimitFromEnvironment)
    {
        var timeout = TimeSpan.FromSeconds(timeoutSeconds);
        var stopwatch = Stopwatch.StartNew();
        while (!_stopped)
        {
            Thread.Sleep(CheckIntervalMilliseconds);
            if (_stopped)
                return;

            string? reason = null;
            if (stopwatch.Elapsed > timeout)
            {
                reason = string.Create(
                    CultureInfo.InvariantCulture,
                    $"解析超时（超过 {timeoutSeconds} 秒，阈值来自 {TimeoutEnvironmentVariable} 或默认 {DefaultTimeoutSeconds} 秒）");
            }
            else if (TryGetWorkingSetBytes() is { } workingSetBytes && workingSetBytes > memoryLimitBytes)
            {
                var workingSetMegabytes = workingSetBytes / 1024 / 1024;
                var memoryLimitMegabytes = memoryLimitBytes / 1024 / 1024;
                var limitSource = memoryLimitFromEnvironment
                    ? $"阈值来自 {MemoryEnvironmentVariable}"
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"阈值为自适应默认值 max({MinimumDefaultMemoryMegabytes}MB, {DefaultMemorySafetyFactor * 100:0}% 可用内存)");

                reason = string.Create(
                    CultureInfo.InvariantCulture,
                    $"内存超限（WorkingSet {workingSetMegabytes} MB > 阈值 {memoryLimitMegabytes} MB，{limitSource}）");
            }

            if (reason is null)
                continue;

            Console.Error.WriteLine(
                $"错误: {operation}: {reason}，可能是 UAssetAPI 不支持的包，已中止。" +
                $"如确认该资产可导出，可设置 {MemoryEnvironmentVariable} / {TimeoutEnvironmentVariable} 提高阈值。");
            Console.Error.Flush();
            Environment.Exit(2);
            return;
        }
    }

    /// <summary>
    /// 解析内存上限：环境变量优先；否则 max(4096MB, 70% * GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)，
    /// 避免在 16GB 机器上放得过宽、在 64GB 机器上误杀峰值 10-27GB 的 ControlRig 资产。
    /// </summary>
    private static (long LimitBytes, bool FromEnvironment) ResolveMemoryLimit()
    {
        var environmentMegabytes = ReadPositiveInt(MemoryEnvironmentVariable, 0);
        if (environmentMegabytes > 0)
            return (environmentMegabytes * 1024L * 1024L, true);

        var availableBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var adaptiveMegabytes = availableBytes > 0
            ? (long)(availableBytes / (1024d * 1024d) * DefaultMemorySafetyFactor)
            : 0;
        var limitMegabytes = Math.Max(MinimumDefaultMemoryMegabytes, adaptiveMegabytes);
        return (limitMegabytes * 1024L * 1024L, false);
    }

    private static long? TryGetWorkingSetBytes()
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
            // 读取进程内存统计失败（极少见）时跳过本次内存检查，不影响超时保护。
            return null;
        }
    }

    private static int ReadPositiveInt(string environmentVariable, int defaultValue)
    {
        var raw = Environment.GetEnvironmentVariable(environmentVariable);
        if (string.IsNullOrWhiteSpace(raw))
            return defaultValue;

        return int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : defaultValue;
    }

    public void Dispose()
    {
        _stopped = true;
        if (_thread.IsAlive)
            _thread.Join(TimeSpan.FromSeconds(1));
    }
}