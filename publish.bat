@echo off
setlocal

set PROJECT=src\UAssetExporter\UAssetExporter.csproj
set OUTPUT=src\UAssetExporter\bin\Release\net8.0\win-x64\publish
set PUBLISH_DIR=publish

rem Single source of truth for the version: <Version> in the csproj.
rem Zip name pattern: UAssetExporter-v<version>.zip
for /f "tokens=2 delims=<> " %%v in ('findstr /r /c:"<Version>" "%PROJECT%"') do set "APP_VERSION=%%v"
if not defined APP_VERSION (
    echo Failed to read Version from %PROJECT%.
    exit /b 1
)
set "ZIP_NAME=UAssetExporter-v%APP_VERSION%.zip"

echo [1/3] Building Release (self-contained, version %APP_VERSION%)...
dotnet publish %PROJECT% -c Release -r win-x64 --self-contained
if errorlevel 1 (
    echo Build failed.
    exit /b 1
)

if not exist %PUBLISH_DIR% mkdir %PUBLISH_DIR%

echo [2/3] Packing zip (exe + README + registration bat)...
powershell -NoProfile -Command "$bat = Get-ChildItem -LiteralPath . -Filter '*TortoiseDiff.bat' | Select-Object -First 1; if ($null -eq $bat) { Write-Error 'registration bat (*TortoiseDiff.bat) not found in repo root'; exit 1 }; try { Compress-Archive -Path '%OUTPUT%\*','README.md',$bat.FullName -DestinationPath '%PUBLISH_DIR%\%ZIP_NAME%' -Force } catch { Write-Error $_; exit 1 }"
if errorlevel 1 (
    echo Pack failed.
    exit /b 1
)

echo [3/3] Done: %PUBLISH_DIR%\%ZIP_NAME%