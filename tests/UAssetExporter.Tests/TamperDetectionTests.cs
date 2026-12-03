using UAssetAPI.ExportTypes;
using UAssetExporter.Diff;

namespace UAssetExporter.Tests;

/// <summary>
/// 盲区兜底验收（契约 §5.4 / §5.5）：对夹具的临时副本翻转 1 个字节，
/// 断言 diff 能通过 RawDataHash / RawSerialHash / Payloads.* 检测到变化。
/// 绝不修改 tests/fixtures 中的夹具本体。
/// </summary>
public class TamperDetectionTests
{
    [Fact]
    public void SmCube_RawExportDataFlip_IsDetectedAsRawDataHashChange()
    {
        var originalPath = TestPaths.RequireFixture(FixtureCatalog.SmCube);
        using var temp = TemporaryDirectory.Create("tamper-smcube-raw");
        var tamperedPath = Path.Combine(temp.Path, "SM_Cube_raw_flip.uasset");

        var originalAsset = ExportHarness.Load(originalPath);
        var rawExport = originalAsset.Exports
            .OfType<RawExport>()
            .OrderByDescending(export => export.SerialSize)
            .First();

        Assert.Equal("SM_Cube", rawExport.ObjectName.ToString());
        Assert.NotNull(rawExport.Data);
        Assert.NotEmpty(rawExport.Data!);
        Assert.Equal(rawExport.SerialSize, (long)rawExport.Data!.Length);

        // RawExport.Data 是原样读入的 [SerialOffset, SerialOffset+SerialSize) 字节；
        // 翻转最后一个字节不会破坏包结构。
        var flipOffset = rawExport.SerialOffset + rawExport.SerialSize - 1;
        FlipByteInCopy(originalPath, tamperedPath, flipOffset);

        var tamperedAsset = ExportHarness.Load(tamperedPath);
        Assert.Equal(originalAsset.Exports.Count, tamperedAsset.Exports.Count);
        var tamperedRaw = tamperedAsset.Exports
            .OfType<RawExport>()
            .First(export => export.ObjectName.ToString() == "SM_Cube");
        Assert.False(rawExport.Data!.SequenceEqual(tamperedRaw.Data!),
            $"翻转 offset={flipOffset} 后 SM_Cube RawExport.Data 应发生变化");

        var report = DiffEngine.Compare(
            ExportHarness.ExportAsset(originalPath),
            ExportHarness.ExportAsset(tamperedPath),
            new DiffOptions());

        Assert.True(report.HasChanges,
            $"翻转 SM_Cube RawExport 数据区 1 字节（offset={flipOffset}）后 diff 应检出差异");
        var hits = report.Changes
            .Where(entry => entry.IsBinary
                            && entry.Path.Contains("RawDataHash", StringComparison.Ordinal))
            .ToList();
        Assert.True(hits.Count > 0,
            "应出现 IsBinary 的 RawDataHash 差异；实际差异: " + DescribeChanges(report));
        Assert.Contains(hits, entry => entry.Path.Contains("SM_Cube", StringComparison.Ordinal));
    }

    [Fact]
    public void SmCube_TrailerFlip_IsDetectedAsPayloadChange()
    {
        var originalPath = TestPaths.RequireFixture(FixtureCatalog.SmCube);
        using var temp = TemporaryDirectory.Create("tamper-smcube-trailer");
        var tamperedPath = Path.Combine(temp.Path, "SM_Cube_trailer_flip.uasset");

        var originalAsset = ExportHarness.Load(originalPath);
        var trailer = originalAsset.Trailer;
        Assert.NotNull(trailer);
        Assert.NotEmpty(trailer!);

        var additionalFilesLength = originalAsset.AdditionalFiles?.Length ?? 0;
        var fileLength = new FileInfo(originalPath).Length;
        var trailerStart = fileLength - additionalFilesLength - trailer!.Length;
        Assert.InRange(trailerStart, 0, fileLength - 1);

        var flipOffset = trailerStart + trailer.Length / 2;
        FlipByteInCopy(originalPath, tamperedPath, flipOffset);

        var tamperedAsset = ExportHarness.Load(tamperedPath);
        Assert.NotNull(tamperedAsset.Trailer);
        Assert.False(trailer.SequenceEqual(tamperedAsset.Trailer!),
            $"翻转 offset={flipOffset} 后 SM_Cube Trailer 应发生变化");
        // RawExport 数据不应被这次翻转影响（确认命中的是 Trailer 而非 RawDataHash）。
        var originalRaw = originalAsset.Exports.OfType<RawExport>()
            .First(export => export.ObjectName.ToString() == "SM_Cube").Data;
        var tamperedRaw = tamperedAsset.Exports.OfType<RawExport>()
            .First(export => export.ObjectName.ToString() == "SM_Cube").Data;
        Assert.True(originalRaw!.SequenceEqual(tamperedRaw!), "本次翻转应只影响 Trailer 区域");

        var report = DiffEngine.Compare(
            ExportHarness.ExportAsset(originalPath),
            ExportHarness.ExportAsset(tamperedPath),
            new DiffOptions());

        Assert.True(report.HasChanges,
            $"翻转 SM_Cube Trailer 1 字节（offset={flipOffset}）后 diff 应检出差异");
        var hits = report.Changes
            .Where(entry => entry.IsBinary
                            && entry.Path.StartsWith("Payloads.", StringComparison.Ordinal)
                            && entry.Path.Contains("Trailer", StringComparison.Ordinal))
            .ToList();
        Assert.True(hits.Count > 0,
            "应出现 Payloads.Trailer 差异；实际差异: " + DescribeChanges(report));
    }

    /// <summary>
    /// T_GridChecker_A 的纹理内联载荷在 UAssetAPI 中归入 asset.AdditionalFiles（Trailer 为 null），
    /// 见 tests/README.md 的“实测契约修正”。翻转其尾部载荷区 1 字节，断言 Payloads.AdditionalFiles 变化。
    /// </summary>
    [Fact]
    public void GridChecker_AdditionalFilesFlip_IsDetectedAsPayloadChange()
    {
        var originalPath = TestPaths.RequireFixture(FixtureCatalog.GridChecker);
        using var temp = TemporaryDirectory.Create("tamper-gridchecker-additional");
        var tamperedPath = Path.Combine(temp.Path, "T_GridChecker_A_additional_flip.uasset");

        var originalAsset = ExportHarness.Load(originalPath);
        var additionalFiles = originalAsset.AdditionalFiles;
        Assert.NotNull(additionalFiles);
        Assert.NotEmpty(additionalFiles!);

        var fileLength = new FileInfo(originalPath).Length;
        var payloadStart = fileLength - additionalFiles!.Length;
        Assert.InRange(payloadStart, 0, fileLength - 1);

        // 确认 AdditionalFiles 就是文件末尾载荷区（UAssetAPI 对该 UE5.0 包的归类）。
        var fileBytes = File.ReadAllBytes(originalPath);
        Assert.True(additionalFiles.SequenceEqual(fileBytes.AsSpan((int)payloadStart).ToArray()),
            "asset.AdditionalFiles 应等于文件末尾载荷区（若不成立，UAssetAPI 布局假设需复核）");

        var flipOffset = payloadStart + additionalFiles.Length / 2;
        FlipByteInCopy(originalPath, tamperedPath, flipOffset);

        var tamperedAsset = ExportHarness.Load(tamperedPath);
        Assert.NotNull(tamperedAsset.AdditionalFiles);
        Assert.False(additionalFiles.SequenceEqual(tamperedAsset.AdditionalFiles!),
            $"翻转 offset={flipOffset} 后 T_GridChecker_A AdditionalFiles 应发生变化");

        var report = DiffEngine.Compare(
            ExportHarness.ExportAsset(originalPath),
            ExportHarness.ExportAsset(tamperedPath),
            new DiffOptions());

        Assert.True(report.HasChanges,
            $"翻转 T_GridChecker_A AdditionalFiles 载荷 1 字节（offset={flipOffset}）后 diff 应检出差异");
        var hits = report.Changes
            .Where(entry => entry.IsBinary
                            && entry.Path.StartsWith("Payloads.", StringComparison.Ordinal)
                            && entry.Path.Contains("AdditionalFiles", StringComparison.Ordinal))
            .ToList();
        Assert.True(hits.Count > 0,
            "应出现 Payloads.AdditionalFiles 差异；实际差异: " + DescribeChanges(report));
    }

    private static void FlipByteInCopy(string sourcePath, string targetPath, long offset)
    {
        var bytes = File.ReadAllBytes(sourcePath);
        Assert.InRange(offset, 0L, bytes.LongLength - 1);
        bytes[offset] ^= 0xFF;
        File.WriteAllBytes(targetPath, bytes);
        Assert.True(File.Exists(targetPath));
    }

    private static string DescribeChanges(DiffReport report)
        => report.Changes.Count == 0
            ? "<none>"
            : string.Join("; ", report.Changes.Take(15).Select(e => $"{e.Kind} {e.Path} (binary={e.IsBinary})"));
}