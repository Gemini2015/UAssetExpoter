namespace UAssetExporter.Tests;

/// <summary>
/// 测试路径解析：从测试程序集输出目录向上查找仓库根（含 UAssetExporter.sln）。
/// 所有夹具与临时产物都必须落在工作区内：夹具 &lt;repo&gt;\tests\fixtures，
/// 临时副本 &lt;repo&gt;\artifacts\tmp\xunit\。
/// </summary>
internal static class TestPaths
{
    public static readonly string RepoRoot = LocateRepoRoot();

    public static readonly string FixturesDir = Path.Combine(RepoRoot, "tests", "fixtures");

    public static readonly string ArtifactsTempRoot = Path.Combine(RepoRoot, "artifacts", "tmp", "xunit");

    /// <summary>主工程 Debug 输出（CLI 集成测试使用；由测试工程的 ProjectReference 构建产生）。</summary>
    public static readonly string MainExporterDll =
        Path.Combine(RepoRoot, "src", "UAssetExporter", "bin", "Debug", "net8.0", "UAssetExporter.dll");

    /// <summary>HTML 报告内嵌资源源目录（体积预算测试读取仓库源文件而非构建产物）。</summary>
    public static readonly string GraphViewerResourcesDir =
        Path.Combine(RepoRoot, "src", "UAssetExporter", "Resources", "GraphViewer");

    public static string Fixture(string fileName) => Path.Combine(FixturesDir, fileName);

    /// <summary>取夹具路径；缺失时给出明确失败原因（夹具已提交到仓库，正常不会缺失）。</summary>
    public static string RequireFixture(string fileName)
    {
        var path = Fixture(fileName);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"测试夹具缺失: {path}。夹具应位于 tests/fixtures/（见 tests/README.md）；" +
                "请确认仓库未做稀疏检出/Clean 时未删除夹具。", path);
        }

        return path;
    }

    /// <summary>创建唯一临时目录（位于 artifacts/tmp/xunit 下，禁止写工作区之外）。</summary>
    public static string CreateTempDirectory(string testName)
    {
        var safeName = string.Concat(testName.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        var dir = Path.Combine(ArtifactsTempRoot, $"{safeName}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string LocateRepoRoot()
    {
        var candidates = new List<string?>
        {
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
        };

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrEmpty(candidate))
            {
                continue;
            }

            var dir = new DirectoryInfo(candidate);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "UAssetExporter.sln")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }
        }

        throw new InvalidOperationException(
            $"无法从 {AppContext.BaseDirectory} 向上定位仓库根（应包含 UAssetExporter.sln）。");
    }
}