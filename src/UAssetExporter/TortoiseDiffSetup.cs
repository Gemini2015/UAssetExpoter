using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace UAssetExporter;

/// <summary>
/// 将本工具注册为 TortoiseSVN/TortoiseGit 的 .uasset / .umap diff viewer。
/// </summary>
[SupportedOSPlatform("windows")]
public static class TortoiseDiffSetup
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    private const uint MB_OK = 0x00000000;
    private const uint MB_ICONINFORMATION = 0x00000040;
    private const uint MB_ICONERROR = 0x00000010;

    /// <summary>注册的扩展名（.uasset 资产与 .umap 地图）。</summary>
    private static readonly string[] Extensions = { ".uasset", ".umap" };

    /// <summary>
    /// 构造注册到 TortoiseSVN/TortoiseGit Diff Viewer 的命令行：
    /// <c>"&lt;exe&gt;" diff --base %base --mine %mine --tortoise</c>（Tortoise 以 %base/%mine 传入两侧临时路径）。
    /// </summary>
    public static string BuildDiffViewerCommand(string exePath)
    {
        return $"\"{exePath}\" diff --base %base --mine %mine --tortoise";
    }

    public static int Run()
    {
        var exePath = Environment.ProcessPath ?? AppContext.BaseDirectory;
        var diffCommand = BuildDiffViewerCommand(exePath);

        var results = new List<string>();

        if (RegisterDiffTool(@"Software\TortoiseSVN\DiffTools", "TortoiseSVN", diffCommand))
            results.Add("TortoiseSVN");

        if (RegisterDiffTool(@"Software\TortoiseGit\DiffTools", "TortoiseGit", diffCommand))
            results.Add("TortoiseGit");

        if (results.Count > 0)
        {
            var message = $"已成功注册为以下工具的 .uasset/.umap Diff Viewer：\n\n" +
                          $"  {string.Join("、", results)}\n\n" +
                          $"扩展名：{string.Join("、", Extensions)}\n\n" +
                          $"命令：\n{diffCommand}\n\n" +
                          $"说明：对这些扩展名执行 Diff 时，工具会生成完整 HTML 报告（语义 diff + 图 diff）并用默认浏览器打开。";
            Console.WriteLine(message);
            MessageBoxW(IntPtr.Zero, message, "UAssetExporter 配置成功", MB_OK | MB_ICONINFORMATION);
            return 0;
        }

        var errorMessage = "未检测到 TortoiseSVN 或 TortoiseGit，无法自动配置。\n\n" +
                           $"请手动在 TortoiseSVN / TortoiseGit 的 Diff Viewer 设置中添加 {string.Join(" / ", Extensions)} 扩展名的处理工具：\n\n" +
                           $"{diffCommand}\n\n" +
                           $"说明：该命令会生成完整 HTML 报告（语义 diff + 图 diff）并用默认浏览器打开。";
        Console.Error.WriteLine(errorMessage);
        MessageBoxW(IntPtr.Zero, errorMessage, "UAssetExporter 配置失败", MB_OK | MB_ICONERROR);
        return 1;
    }

    /// <summary>为指定 Tortoise 产品注册扩展名 -&gt; diff 命令；产品未安装或写入失败返回 false。</summary>
    private static bool RegisterDiffTool(string subKeyPath, string productName, string command)
    {
        try
        {
            if (!IsTortoiseInstalled(productName))
                return false;

            using var key = Registry.CurrentUser.CreateSubKey(subKeyPath);
            if (key is null)
                return false;

            foreach (var extension in Extensions)
                key.SetValue(extension, command, RegistryValueKind.String);

            return true;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException
                                              or System.Security.SecurityException
                                              or IOException)
        {
            // 注册表不可写时返回 false，由 Run 汇总成“配置失败”提示。
            return false;
        }
    }

    private static bool IsTortoiseInstalled(string productName)
    {
        var subKeys = new[]
        {
            $@"SOFTWARE\{productName}",
            @"SOFTWARE\WOW6432Node\" + productName,
        };

        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            foreach (var subKey in subKeys)
            {
                try
                {
                    using var key = hive.OpenSubKey(subKey);
                    if (key is not null)
                        return true;
                }
                catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException)
                {
                    // 无权读取该配置单元，继续尝试其它位置。
                }
            }
        }

        return false;
    }
}