namespace UAssetExporter.Diff;

/// <summary>
/// 语义 diff 的展示模式。
/// <para>
/// 注意：模式只影响 <see cref="DiffReport"/> 的展示投影（<see cref="DiffReport.ConciseChanges"/>
/// 与格式化器输出），<b>不影响</b> <see cref="DiffReport.HasChanges"/>（原始全量差异口径）与 CLI 退出码：
/// 精简模式即使隐藏了全部差异，只要原始 diff 有差异，退出码仍为 1（与完整模式一致）。
/// </para>
/// </summary>
public enum DiffMode
{
    /// <summary>精简（默认）：隐藏 UE 序列化机制引入的噪声，只展示用户语义差异。</summary>
    Concise = 0,

    /// <summary>完整：与历史行为一致的全量差异展示（含 imports 索引漂移 / 序列化簿记 / 二进制兜底）。</summary>
    Full = 1,
}

/// <summary><see cref="DiffMode"/> 的解析与命名工具（CLI / JSON 共用）。</summary>
public static class DiffModeNames
{
    /// <summary>字符串名（小写）：concise / full。</summary>
    public static string ToName(DiffMode mode) => mode == DiffMode.Full ? "full" : "concise";

    /// <summary>解析 CLI / JSON 中的模式名（大小写不敏感）；未知值返回 false。</summary>
    public static bool TryParse(string? value, out DiffMode mode)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "concise":
                mode = DiffMode.Concise;
                return true;
            case "full":
                mode = DiffMode.Full;
                return true;
            default:
                mode = DiffMode.Concise;
                return false;
        }
    }
}