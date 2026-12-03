#Requires -Version 7.0
<#
.SYNOPSIS
    UAssetExporter 全 Content 冒烟导出（T3 契约 C，不纳入 xunit）。

.DESCRIPTION
    递归 <repo>\..\Content 下全部 *.uasset / *.umap（跳过 bin/obj），逐个调用
    Debug 版 UAssetExporter 导出到 artifacts\tmp\smoke\；单个失败/超时都不中断，
    最后把成功/失败/known-limitation 统计与清单写入 artifacts\tmp\smoke\smoke-result.txt。

    进程管理约定（2026-12-03 修复）：
    - 先把 bin\Debug\net8.0 的 exe+dll+配置整套复制到
      artifacts\tmp\tests-smoke\exe-copy\ 快照再运行：不锁 bin，也不受其他 agent 构建替换影响。
    - 每个子进程用 Process.Start + WaitForExit(timeoutMs)；超时先 taskkill /T /F 杀进程树，
      再 Kill(entireProcessTree) 兜底，确保不留悬挂 dotnet 进程（避免持有 DLL 写锁）。
    - 已知 limitation：5 个 ControlRig 资产（CR_Mannequin_Body/FootIK/Procedural、
      Ctrl_HandAdjusment、Ctrl_HandAdjusment_Pistol）会因 UAssetAPI 解析内存放大触发
      4GB 看门狗（exit=2）或超时；它们记为 known-limitation，不算失败。
      正常资产导出应全部成功。

.PARAMETER ContentRoot
    UE Content 根目录，默认 <repo>\..\Content。

.PARAMETER ExporterDll
    导出器 DLL，默认 <repo>\src\UAssetExporter\bin\Debug\net8.0\UAssetExporter.dll。

.PARAMETER OutputRoot
    冒烟输出目录，默认 <repo>\artifacts\tmp\smoke（每次运行前清空）。

.PARAMETER StagingRoot
    exe+dll 快照目录，默认 <repo>\artifacts\tmp\tests-smoke\exe-copy。

.PARAMETER TimeoutSeconds
    单个资产导出超时（秒），默认 90（正常资产 <2s）。

.PARAMETER KnownLimitationAssets
    已知 limitation 资产（相对 ContentRoot 的路径）：非 0 退出或超时记为 known-limitation。

.PARAMETER NoStaging
    不复制快照，直接用 ExporterDll 路径运行（调试用）。

.EXAMPLE
    pwsh -NoProfile -File tests\smoke\smoke-export.ps1
#>
[CmdletBinding()]
param(
    [string]$ContentRoot = '',
    [string]$ExporterDll = '',
    [string]$OutputRoot = '',
    [string]$StagingRoot = '',
    [int]$TimeoutSeconds = 90,
    [string[]]$KnownLimitationAssets = @(
        'Characters\Mannequins\Rigs\CR_Mannequin_Body.uasset',
        'Characters\Mannequins\Rigs\CR_Mannequin_FootIK.uasset',
        'Characters\Mannequins\Rigs\CR_Mannequin_Procedural.uasset',
        'Characters\Mannequins\Rigs\Ctrl_HandAdjusment.uasset',
        'Characters\Mannequins\Rigs\Ctrl_HandAdjusment_Pistol.uasset'
    ),
    [switch]$NoStaging
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# --- 路径解析与自检 ---------------------------------------------------------
$repoRoot = [System.IO.Path]::GetFullPath((Join-Path (Join-Path $PSScriptRoot '..') '..'))
if (!(Test-Path -LiteralPath (Join-Path $repoRoot 'UAssetExporter.sln') -PathType Leaf)) {
    throw "无法从脚本位置定位仓库根（期望包含 UAssetExporter.sln）: $repoRoot"
}

$binDir = Join-Path $repoRoot 'src\UAssetExporter\bin\Debug\net8.0'
$artifactsTmp = [System.IO.Path]::GetFullPath((Join-Path $repoRoot 'artifacts\tmp'))

if ([string]::IsNullOrWhiteSpace($ContentRoot)) {
    $ContentRoot = Join-Path (Join-Path $repoRoot '..') 'Content'
}
if ([string]::IsNullOrWhiteSpace($ExporterDll)) {
    $ExporterDll = Join-Path $binDir 'UAssetExporter.dll'
}
if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $artifactsTmp 'smoke'
}
if ([string]::IsNullOrWhiteSpace($StagingRoot)) {
    $StagingRoot = Join-Path (Join-Path $artifactsTmp 'tests-smoke') 'exe-copy'
}

if (!(Test-Path -LiteralPath $ContentRoot -PathType Container)) {
    throw "ContentRoot 不存在: $ContentRoot"
}
if (!(Test-Path -LiteralPath $ExporterDll -PathType Leaf)) {
    throw "ExporterDll 不存在: $ExporterDll（请先构建 Debug: dotnet build src\UAssetExporter\UAssetExporter.csproj）"
}
if ($TimeoutSeconds -lt 10) {
    throw "TimeoutSeconds 过小: $TimeoutSeconds（应 >= 10）"
}

$contentRootFull = [System.IO.Path]::GetFullPath($ContentRoot)
$outputRootFull = [System.IO.Path]::GetFullPath($OutputRoot)
$stagingRootFull = [System.IO.Path]::GetFullPath($StagingRoot)
foreach ($path in @($outputRootFull, $stagingRootFull)) {
    if (!($path.StartsWith($artifactsTmp, [System.StringComparison]::OrdinalIgnoreCase))) {
        throw "路径必须位于 <repo>\artifacts\tmp 下，拒绝写: $path"
    }
}

# --- 导出器快照：exe+dll 整套复制，隔离 bin 与并发构建 ---------------------
$runDll = $ExporterDll
if (!$NoStaging) {
    if (!(Test-Path -LiteralPath $binDir -PathType Container)) {
        throw "bin 目录不存在: $binDir"
    }

    if (Test-Path -LiteralPath $stagingRootFull) {
        Remove-Item -LiteralPath $stagingRootFull -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $stagingRootFull | Out-Null

    $copied = $false
    for ($attempt = 1; $attempt -le 5; $attempt++) {
        try {
            Copy-Item -Path (Join-Path $binDir '*') -Destination $stagingRootFull -Recurse -Force -ErrorAction Stop
            $copied = $true
            break
        }
        catch {
            Write-Warning "复制 exe+dll 快照失败（第 $attempt 次）: $($_.Exception.Message)"
            Start-Sleep -Milliseconds 800
        }
    }
    if (!$copied) {
        throw "无法复制导出器快照到 $stagingRootFull"
    }
    $runDll = Join-Path $stagingRootFull 'UAssetExporter.dll'
    if (!(Test-Path -LiteralPath $runDll -PathType Leaf)) {
        throw "快照中缺少 UAssetExporter.dll: $runDll"
    }
    Write-Output "导出器快照 : $stagingRootFull（exe+dll 整套，隔离 bin 构建替换）"
}

# --- 输出目录（清空重建，路径已校验在 artifacts\tmp 下） --------------------
if (Test-Path -LiteralPath $outputRootFull) {
    Remove-Item -LiteralPath $outputRootFull -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $outputRootFull | Out-Null

$resultFile = Join-Path $outputRootFull 'smoke-result.txt'

# 子进程输出编码：中文 Windows 下 dotnet 控制台错误信息按 OEM 代码页输出。
$consoleOutputEncoding = [System.Text.Encoding]::GetEncoding([System.Globalization.CultureInfo]::CurrentCulture.TextInfo.OEMCodePage)

$knownLimitationSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($known in $KnownLimitationAssets) {
    if (![string]::IsNullOrWhiteSpace($known)) {
        $knownLimitationSet.Add($known.Trim()) | Out-Null
    }
}

Write-Output "ContentRoot : $contentRootFull"
Write-Output "ExporterDll : $runDll"
Write-Output "OutputRoot  : $outputRootFull"
Write-Output "Timeout     : ${TimeoutSeconds}s/资产；known-limitation 数: $($knownLimitationSet.Count)"

# --- 收集资产（跳过 build 输出目录） ---------------------------------------
$assets = @(Get-ChildItem -LiteralPath $contentRootFull -Recurse -File -Include '*.uasset', '*.umap' -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
    Sort-Object FullName)

$total = $assets.Count
Write-Output "待导出资产数: $total"
if ($total -eq 0) {
    throw "未找到任何 *.uasset/*.umap: $contentRootFull"
}

$failures = [System.Collections.Generic.List[string]]::new()
$knownLimitations = [System.Collections.Generic.List[string]]::new()
$successCount = 0
$index = 0
$startedAt = Get-Date

foreach ($asset in $assets) {
    $index++
    $relativePath = [System.IO.Path]::GetRelativePath($contentRootFull, $asset.FullName)
    $relativeDir = [System.IO.Path]::GetDirectoryName($relativePath)
    $outputDir = if ([string]::IsNullOrEmpty($relativeDir)) { $outputRootFull } else { Join-Path $outputRootFull $relativeDir }
    if (!(Test-Path -LiteralPath $outputDir)) {
        New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
    }
    $outputFile = Join-Path $outputDir ([System.IO.Path]::GetFileNameWithoutExtension($asset.Name) + '.yaml')

    if ($total -gt 0) {
        $percent = [int][Math]::Floor(100.0 * $index / $total)
        Write-Progress -Activity 'UAssetExporter smoke export' -Status "$index/$total ($percent%) $relativePath" -PercentComplete $percent
    }

    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = 'dotnet'
    $startInfo.ArgumentList.Add($runDll)
    $startInfo.ArgumentList.Add('export')
    $startInfo.ArgumentList.Add("--asset=$($asset.FullName)")
    $startInfo.ArgumentList.Add("--output=$outputFile")
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.StandardOutputEncoding = $consoleOutputEncoding
    $startInfo.StandardErrorEncoding = $consoleOutputEncoding

    $process = $null
    $timedOut = $false
    $exitCode = $null
    $stdout = ''
    $stderr = ''
    try {
        $process = [System.Diagnostics.Process]::Start($startInfo)
        if ($null -eq $process) {
            throw 'Process.Start 返回 null'
        }

        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()

        if (!$process.WaitForExit($TimeoutSeconds * 1000)) {
            $timedOut = $true

            # 先杀整个进程树（taskkill /T），再兜底 Kill(entireProcessTree)。
            try {
                & taskkill /T /F /PID $process.Id 2>&1 | Out-Null
            }
            catch {
            }
            try {
                if (!$process.HasExited) {
                    $process.Kill($true)
                }
            }
            catch {
            }
            try {
                [void]$process.WaitForExit(10000)
            }
            catch {
            }
        }
        else {
            # 必须在 Dispose 之前读取 ExitCode / 输出。
            $exitCode = $process.ExitCode
            try {
                $stdout = $stdoutTask.GetAwaiter().GetResult()
            }
            catch {
                $stdout = ''
            }
            try {
                $stderr = $stderrTask.GetAwaiter().GetResult()
            }
            catch {
                $stderr = ''
            }
        }
    }
    catch {
        $failures.Add("EXCEPTION | $relativePath | $($_.Exception.Message)")
        continue
    }
    finally {
        if ($null -ne $process) {
            $process.Dispose()
        }
    }

    $isKnownLimitation = $knownLimitationSet.Contains($relativePath)
    $outputExists = Test-Path -LiteralPath $outputFile -PathType Leaf
    $detail = if (![string]::IsNullOrWhiteSpace($stderr)) { $stderr.Trim() } elseif (![string]::IsNullOrWhiteSpace($stdout)) { $stdout.Trim() } else { '<无输出>' }
    $detail = $detail -replace '\r?\n', ' / '

    if ($timedOut) {
        if ($isKnownLimitation) {
            $knownLimitations.Add("KNOWN-LIMITATION | $relativePath | TIMEOUT(${TimeoutSeconds}s)，已杀进程树；UAssetAPI 已知慢资产/内存放大")
        }
        else {
            $failures.Add("TIMEOUT(${TimeoutSeconds}s) | $relativePath | 已杀进程树，且无导出产物")
        }
        continue
    }

    if ($exitCode -ne 0) {
        if ($isKnownLimitation) {
            $knownLimitations.Add("KNOWN-LIMITATION | $relativePath | EXIT=$exitCode | 预期：ControlRig 解析触发 4GB 看门狗（UAssetAPI limitation）| $detail")
        }
        else {
            $failures.Add("EXIT=$exitCode | $relativePath | $detail")
        }
        continue
    }

    if (!$outputExists) {
        $failures.Add("NO_OUTPUT | $relativePath | 导出进程返回 0 但未生成 YAML")
        continue
    }

    $successCount++
}

Write-Progress -Activity 'UAssetExporter smoke export' -Completed
$duration = (Get-Date) - $startedAt

# --- 写结果文件 -------------------------------------------------------------
$failureLines = if ($failures.Count -eq 0) {
    @('（无）')
}
else {
    $failures | ForEach-Object { "- $_" }
}
$limitationLines = if ($knownLimitations.Count -eq 0) {
    @('（无）')
}
else {
    $knownLimitations | ForEach-Object { "- $_" }
}

$summaryLines = @(
    'UAssetExporter 全 Content 冒烟导出结果',
    "时间          : $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')",
    "ContentRoot   : $contentRootFull",
    "ExporterDll   : $runDll",
    "OutputRoot    : $outputRootFull",
    "单资产超时    : ${TimeoutSeconds}s",
    "资产总数      : $total",
    "成功          : $successCount",
    "失败          : $($failures.Count)",
    "known-limitation : $($knownLimitations.Count)",
    "耗时          : $([Math]::Round($duration.TotalSeconds, 1)) 秒",
    '',
    '失败清单（格式：类别 | 相对路径 | 摘要）:'
) + $failureLines + @('', 'known-limitation 清单（已知 UAssetAPI 限制，不计入失败）:') + $limitationLines

[System.IO.File]::WriteAllLines($resultFile, $summaryLines, [System.Text.UTF8Encoding]::new($false))

Write-Output ''
Write-Output "冒烟完成：$successCount/$total 成功，$($failures.Count) 失败，$($knownLimitations.Count) known-limitation，耗时 $([Math]::Round($duration.TotalSeconds, 1)) 秒"
Write-Output "结果文件: $resultFile"
if ($failures.Count -gt 0) {
    Write-Output '失败清单 (前 20):'
    $failures | Select-Object -First 20 | ForEach-Object { Write-Output "  - $_" }
    exit 1
}

if ($knownLimitations.Count -gt 0) {
    Write-Output 'known-limitation 清单:'
    $knownLimitations | ForEach-Object { Write-Output "  - $_" }
}

exit 0