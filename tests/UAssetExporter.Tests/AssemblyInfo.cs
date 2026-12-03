using Xunit;

// 测试会并发打开相同的夹具文件（UAssetAPI 以独占方式打开 uasset），
// 且 CLI 集成用例会启动子进程读取同一批夹具；串行执行避免文件占用冲突。
[assembly: CollectionBehavior(DisableTestParallelization = true)]