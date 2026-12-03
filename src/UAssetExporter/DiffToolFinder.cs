using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace UAssetExporter;

/// <summary>
/// 按优先级查找系统中可用的可视化 diff 工具并启动文件比较：
/// TortoiseSVN -&gt; TortoiseGit -&gt; VS Code。
/// </summary>
[SupportedOSPlatform("windows")]
public static class DiffToolFinder
{
    private const string TortoiseSvnKey = @"SOFTWARE\TortoiseSVN";
    private const string TortoiseGitKey = @"SOFTWARE\TortoiseGit";
    private const string TortoiseProcFileName = "TortoiseProc.exe";

    /// <summary>
    /// 查找 diff 工具并启动文件比较。
    /// 成功启动返回 true；系统中找不到可用工具返回 false；
    /// 找到工具但启动失败时抛出 <see cref="InvalidOperationException"/>（由调用方降级处理）。
    /// </summary>
    public static bool LaunchDiff(string basePath, string minePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(basePath);
        ArgumentException.ThrowIfNullOrEmpty(minePath);

        if (!File.Exists(basePath))
            throw new FileNotFoundException("找不到 base 文件", basePath);
        if (!File.Exists(minePath))
            throw new FileNotFoundException("找不到 mine 文件", minePath);

        var candidates = new List<DiffToolCandidate>();

        var tortoiseSvn = FindTortoiseProc(TortoiseSvnKey, "TortoiseSVN");
        if (tortoiseSvn is not null)
        {
            candidates.Add(new DiffToolCandidate(
                tortoiseSvn,
                $"/command:diff /path:\"{basePath}\" /path2:\"{minePath}\"",
                "TortoiseSVN"));
        }

        var tortoiseGit = FindTortoiseProc(TortoiseGitKey, "TortoiseGit");
        if (tortoiseGit is not null)
        {
            candidates.Add(new DiffToolCandidate(
                tortoiseGit,
                $"/command:diff /path:\"{basePath}\" /path2:\"{minePath}\"",
                "TortoiseGit"));
        }

        var vsCode = FindVsCode();
        if (vsCode is not null)
        {
            candidates.Add(new DiffToolCandidate(
                vsCode,
                $"--diff \"{basePath}\" \"{minePath}\"",
                "VS Code"));
        }

        var failures = new List<Exception>();
        foreach (var candidate in candidates)
        {
            try
            {
                if (TryStart(candidate.FileName, candidate.Arguments))
                    return true;

                failures.Add(new InvalidOperationException($"{candidate.DisplayName}: 进程未能启动"));
            }
            catch (Exception exception)
            {
                failures.Add(new InvalidOperationException($"{candidate.DisplayName}: {exception.Message}", exception));
            }
        }

        if (failures.Count > 0)
        {
            throw new InvalidOperationException(
                "找到 diff 工具但启动失败: " + string.Join("; ", failures.Select(failure => failure.Message)),
                new AggregateException(failures));
        }

        return false;
    }

    private static bool TryStart(string fileName, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
        });

        return process is not null;
    }

    private static string? FindTortoiseProc(string productRegistryKey, string productName)
    {
        var procPath = ReadRegistryValue(Registry.LocalMachine, productRegistryKey, "ProcPath")
            ?? ReadRegistryValue(Registry.CurrentUser, productRegistryKey, "ProcPath")
            ?? ReadRegistryValue(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\" + productName, "ProcPath")
            ?? ReadRegistryValue(Registry.CurrentUser, @"SOFTWARE\WOW6432Node\" + productName, "ProcPath");

        if (IsExistingFile(procPath))
            return procPath;

        foreach (var programFilesRoot in EnumerateProgramFilesRoots())
        {
            var candidate = Path.Combine(programFilesRoot, productName, "bin", TortoiseProcFileName);
            if (IsExistingFile(candidate))
                return candidate;
        }

        return null;
    }

    private static string? ReadRegistryValue(RegistryKey hive, string subKey, string valueName)
    {
        try
        {
            using var key = hive.OpenSubKey(subKey);
            return key?.GetValue(valueName) as string;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // 注册表探测失败（权限/重定向）不应中断工具发现，继续尝试其它候选。
            return null;
        }
    }

    private static IEnumerable<string> EnumerateProgramFilesRoots()
    {
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    }

    private static string? FindVsCode()
    {
        var fromPath = FindOnPath("code");
        if (fromPath is not null)
            return fromPath;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData))
        {
            var candidate = Path.Combine(localAppData, "Programs", "Microsoft VS Code", "Code.exe");
            if (IsExistingFile(candidate))
                return candidate;
        }

        foreach (var programFilesRoot in EnumerateProgramFilesRoots())
        {
            var candidate = Path.Combine(programFilesRoot, "Microsoft VS Code", "Code.exe");
            if (IsExistingFile(candidate))
                return candidate;
        }

        return null;
    }

    /// <summary>在 PATH 中查找可执行文件（只认 .exe，避免 .cmd 需要 shell 执行的问题）。</summary>
    private static string? FindOnPath(string executable)
    {
        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathVariable))
            return null;

        foreach (var rawDirectory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = rawDirectory.Trim().Trim('"');
            if (directory.Length == 0)
                continue;

            try
            {
                var candidate = Path.Combine(directory, executable + ".exe");
                if (IsExistingFile(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
                // PATH 中存在非法路径项，跳过。
            }
        }

        return null;
    }

    private static bool IsExistingFile(string? path)
    {
        return !string.IsNullOrEmpty(path) && File.Exists(path);
    }

    private sealed record DiffToolCandidate(string FileName, string Arguments, string DisplayName);
}