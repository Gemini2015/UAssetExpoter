namespace UAssetExporter.Tests;

/// <summary>
/// 测试专用临时目录：位于 artifacts/tmp/xunit 下（工作区内），Dispose 时尽力清理。
/// 篡改测试的字节副本只能写到这里，绝不能改 tests/fixtures 里的夹具本体。
/// </summary>
internal sealed class TemporaryDirectory : IDisposable
{
    private TemporaryDirectory(string path) => Path = path;

    public string Path { get; }

    public static TemporaryDirectory Create(string testName) => new(TestPaths.CreateTempDirectory(testName));

    public string File(string fileName) => System.IO.Path.Combine(Path, fileName);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
            // 清理失败不改变测试结论（artifacts/tmp 不属于交付物）。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}