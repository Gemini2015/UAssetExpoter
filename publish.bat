@echo off
setlocal

set PROJECT=src\UAssetExporter\UAssetExporter.csproj
set OUTPUT=src\UAssetExporter\bin\Release\net8.0\win-x64\publish
set PUBLISH_DIR=publish
set ZIP_NAME=UAssetExporter.zip

echo [1/2] Building Release (self-contained)...
dotnet publish %PROJECT% -c Release -r win-x64 --self-contained
if errorlevel 1 (
    echo Build failed.
    exit /b 1
)

if not exist %PUBLISH_DIR% mkdir %PUBLISH_DIR%

echo [2/2] Packing zip (exe + README + registration bat)...
powershell -NoProfile -Command "$bat = Get-ChildItem -LiteralPath . -Filter '*TortoiseDiff.bat' | Select-Object -First 1; if ($null -eq $bat) { Write-Error 'registration bat (*TortoiseDiff.bat) not found in repo root'; exit 1 }; try { Compress-Archive -Path '%OUTPUT%\*','README.md',$bat.FullName -DestinationPath '%PUBLISH_DIR%\%ZIP_NAME%' -Force } catch { Write-Error $_; exit 1 }"
if errorlevel 1 (
    echo Pack failed.
    exit /b 1
)

echo Done: %PUBLISH_DIR%\%ZIP_NAME%
