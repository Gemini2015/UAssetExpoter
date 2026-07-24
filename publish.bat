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

echo [2/2] Packing zip...
powershell -NoProfile -Command "Compress-Archive -Path '%OUTPUT%\*','README.md' -DestinationPath '%PUBLISH_DIR%\%ZIP_NAME%' -Force"
if errorlevel 1 (
    echo Pack failed.
    exit /b 1
)

echo Done: %PUBLISH_DIR%\%ZIP_NAME%
