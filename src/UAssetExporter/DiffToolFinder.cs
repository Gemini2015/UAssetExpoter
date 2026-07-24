using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace UAssetExporter;

/// <summary>
/// 按优先级查找系统中可用的可视化 diff 工具并启动比较。
/// </summary>
[SupportedOSPlatform("windows")]
public static class DiffToolFinder
{
    /// <summary>
    /// 查找 diff 工具并启动文件比较。成功返回 true，找不到工具返回 false。
    /// </summary>
    public static bool LaunchDiff(string basePath, string minePath)
    {
        // 尝试 TortoiseSVN
        var tortoiseSvnPath = GetRegistryValue(
            @"SOFTWARE\TortoiseSVN", "ProcPath");
        if (tortoiseSvnPath != null && File.Exists(tortoiseSvnPath))
        {
            LaunchTortoiseProc(tortoiseSvnPath, basePath, minePath);
            return true;
        }

        // 尝试 TortoiseGit
        var tortoiseGitPath = GetRegistryValue(
            @"SOFTWARE\TortoiseGit", "ProcPath");
        if (tortoiseGitPath != null && File.Exists(tortoiseGitPath))
        {
            LaunchTortoiseProc(tortoiseGitPath, basePath, minePath);
            return true;
        }

        // 尝试 VS Code
        if (TryFindInPath("code"))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "code",
                Arguments = $"--diff \"{basePath}\" \"{minePath}\"",
                UseShellExecute = false,
            });
            return true;
        }

        return false;
    }

    private static void LaunchTortoiseProc(string procPath, string basePath, string minePath)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = procPath,
            Arguments = $"/command:diff /path:\"{minePath}\" /path2:\"{basePath}\"",
            UseShellExecute = false,
        });
    }

    private static string? GetRegistryValue(string subKey, string valueName)
    {
        // 先查 64 位，再查 32 位
        using var key = Registry.LocalMachine.OpenSubKey(subKey)
            ?? Registry.LocalMachine.OpenSubKey(subKey.Replace(@"SOFTWARE\", @"SOFTWARE\WOW6432Node\"));
        return key?.GetValue(valueName) as string;
    }

    private static bool TryFindInPath(string executable)
    {
        try
        {
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = "where",
                Arguments = executable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            });
            process?.WaitForExit();
            return process?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
