using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace UAssetExporter;

/// <summary>
/// 将本工具注册为 TortoiseSVN/TortoiseGit 的 .uasset diff viewer
/// </summary>
[SupportedOSPlatform("windows")]
public static class TortoiseDiffSetup
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    private const uint MB_OK = 0x00000000;
    private const uint MB_ICONINFORMATION = 0x00000040;
    private const uint MB_ICONERROR = 0x00000010;

    public static int Run()
    {
        var exePath = Environment.ProcessPath ?? AppContext.BaseDirectory;
        var diffCommand = $"\"{exePath}\" diff --base %base --mine %mine";

        var results = new List<string>();

        if (RegisterDiffTool(@"Software\TortoiseSVN\DiffTools", ".uasset", diffCommand))
            results.Add("TortoiseSVN");

        if (RegisterDiffTool(@"Software\TortoiseGit\DiffTools", ".uasset", diffCommand))
            results.Add("TortoiseGit");

        if (results.Count > 0)
        {
            var message = $"已成功注册为以下工具的 .uasset Diff Viewer：\n\n" +
                          $"  {string.Join("、", results)}\n\n" +
                          $"命令：\n{diffCommand}";
            Console.WriteLine(message);
            MessageBoxW(IntPtr.Zero, message, "UAssetExporter 配置成功", MB_OK | MB_ICONINFORMATION);
            return 0;
        }
        else
        {
            var message = "未检测到 TortoiseSVN 或 TortoiseGit，无法自动配置。\n\n" +
                          "请手动在 Diff Viewer 设置中添加 .uasset 扩展名的处理工具：\n" +
                          $"{diffCommand}";
            Console.Error.WriteLine(message);
            MessageBoxW(IntPtr.Zero, message, "UAssetExporter 配置失败", MB_OK | MB_ICONERROR);
            return 1;
        }
    }

    private static bool RegisterDiffTool(string subKeyPath, string extension, string command)
    {
        try
        {
            // 检测对应的 Tortoise 工具是否已安装
            var toolName = subKeyPath.Contains("TortoiseSVN") ? "TortoiseSVN" : "TortoiseGit";
            var installKey = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\{toolName}");
            if (installKey == null)
                return false;
            installKey.Dispose();

            using var key = Registry.CurrentUser.CreateSubKey(subKeyPath);
            key.SetValue(extension, command, RegistryValueKind.String);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
