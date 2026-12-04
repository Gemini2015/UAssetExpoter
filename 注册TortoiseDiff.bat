@echo off
setlocal EnableExtensions

rem 双击本 bat：把同目录下的 UAssetExporter.exe 注册为 TortoiseSVN / TortoiseGit
rem 的 .uasset / .umap Diff Viewer（等价于在命令行执行 UAssetExporter.exe setup）。
rem 发布包中本文件与 UAssetExporter.exe 位于同一目录，移动/解压后可直接双击。

echo ============================================================
echo   UAssetExporter - 注册为 TortoiseSVN / TortoiseGit Diff Viewer
echo ============================================================
echo.

if not exist "%~dp0UAssetExporter.exe" (
    echo [错误] 未找到 UAssetExporter.exe
    echo        请确认本 bat 与 UAssetExporter.exe 位于同一个目录。
    echo.
    pause
    exit /b 1
)

echo 正在执行： UAssetExporter.exe setup
echo.
"%~dp0UAssetExporter.exe" setup
set "RC=%ERRORLEVEL%"

echo.
if "%RC%"=="0" (
    echo [完成] 注册成功。可在 TortoiseSVN / TortoiseGit 中对 .uasset / .umap 执行 Diff 验证。
) else (
    echo [失败] 注册未完成（退出码 %RC%），请查看上方提示。
    echo        若提示未检测到 Tortoise，请先安装 TortoiseSVN 或 TortoiseGit 后重试。
)
echo.
pause
exit /b %RC%
