#requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet('Menu','Preview','Check','Full')][string]$Mode = 'Menu',
    [ValidateSet('phone','iphone','tablet','ipad')][string]$Device = 'phone',
    [switch]$IncludeWeb,
    [switch]$OpenReport
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$lab = Join-Path $PSScriptRoot 'bin/Release/net10.0/SecRandom.DeviceLab.dll'
$devices = [ordered]@{ phone = 'Android 手机'; iphone = 'iPhone'; tablet = 'Android 平板'; ipad = 'iPad' }
$buildArgs = @('-c','Release','-m:1','-p:BuildInParallel=false','--nologo','-v:minimal')

function Set-MarketTestPaths {
    $paths = @{
        SECRANDOM_TEST_MARKET_ROOT = 'output/markets'
        SECRANDOM_TEST_ANIMATION_COVERS = 'docs/.vuepress/public/animation-previews'
        SECRANDOM_TEST_ANIMATION_MARKET_PACKAGE = 'output/animation-market/official.sam'
        SECRANDOM_TEST_ROSTER_MARKET_PACKAGE = 'docs/.vuepress/dist/market/official.srm'
    }
    foreach ($pair in $paths.GetEnumerator()) {
        $path = Join-Path "$root/../SecRandom-Site" $pair.Value
        if (!(Test-Path "Env:$($pair.Key)") -and (Test-Path -LiteralPath $path)) {
            Set-Item -LiteralPath "Env:$($pair.Key)" -Value (Resolve-Path -LiteralPath $path).Path
        }
    }
}

function Invoke-LabStep([string]$Key, [string]$Title, [string]$Exe, [string[]]$Arguments, [switch]$Test) {
    Write-Host "  运行  $Title" -ForegroundColor Cyan
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $log = Join-Path $output "$Key.log"
    $item = [ordered]@{ Key=$Key; Title=$Title; State='失败'; Seconds=0; Detail=''; Log="$Key.log" }
    try {
        & $Exe @Arguments *> $log
        $code = $LASTEXITCODE
        if ($Test) {
            [xml]$xml = Get-Content -LiteralPath "$output/$Key.trx" -Raw -Encoding UTF8
            $counts = $xml.TestRun.ResultSummary.Counters
            if (!$counts -or [int]$counts.total -eq 0) { throw '未找到任何测试用例' }
            $item.Detail = "通过 $($counts.passed) · 失败 $($counts.failed) · 跳过 $($counts.notExecuted)"
            $item.Trx = "$Key.trx"
            if ([int]$counts.failed -gt 0 -or [int]$counts.passed -eq 0) { $code = 1 }
        }
        if ($code -eq 0) {
            $item.State = if ($Test -and [int]$counts.notExecuted -gt 0) { '有跳过' } else { '通过' }
        } elseif (!$item.Detail) { $item.Detail = "退出码 $code" }
    } catch {
        $item.Detail = $_.Exception.Message
        Add-Content -LiteralPath $log -Value $item.Detail
    }
    $item.Seconds = [Math]::Round($timer.Elapsed.TotalSeconds, 1)
    $results.Add([pscustomobject]$item)
    $color = switch ($item.State) { '通过' { 'Green' } '有跳过' { 'Yellow' } default { 'Red' } }
    Write-Host "  $($item.State)  $Title  $($item.Detail)  $($item.Seconds) 秒" -ForegroundColor $color
    if ($item.State -eq '失败') { Get-Content -LiteralPath $log -Tail 12 | Out-Host }
}

function Write-LabReport {
    $failed = @($results | Where-Object State -eq '失败').Count
    $skipped = @($results | Where-Object State -eq '有跳过').Count
    $status = if ($failed) { "$failed 项失败" } elseif ($skipped) { '有测试跳过' } else { '全部通过' }
    # Windows PowerShell 5.1 has no -AsArray. Keep even a single failed step in an array.
    $json = ConvertTo-Json -InputObject $results.ToArray() -Depth 4
    [IO.File]::WriteAllText("$output/results.json", $json)
    $rows = foreach ($item in $results) {
        $detail = [Net.WebUtility]::HtmlEncode($item.Detail)
        $link = if ($item.Trx) { "<a href='$($item.Trx)'>TRX</a>" }
        "<tr><td>$($item.Title)</td><td class='$($item.State)'>$($item.State)</td><td>$detail</td><td>$($item.Seconds) 秒</td><td><a href='$($item.Log)'>日志</a> $link</td></tr>"
    }
    $gallery = foreach ($key in $devices.Keys) {
        if (!(Test-Path -LiteralPath "$output/$key")) { continue }
        "<h2>$($devices[$key])</h2><div class='shots'>"
        foreach ($image in (Get-ChildItem -LiteralPath "$output/$key" -Filter '*.png' | Sort-Object Name)) {
            $src = "$key/$($image.Name)"
            "<a href='$src'><img loading='lazy' src='$src' alt='$($image.BaseName)'>$($image.BaseName)</a>"
        }
        '</div>'
    }
    $report = Join-Path $output 'index.html'
    @"
<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>SecRandom 多端测试 · $status</title>
<style>
body{font:15px/1.65 system-ui,sans-serif;color:#202c40;background:#f4f6fa;margin:32px auto;padding:0 20px;max-width:1120px}
h1,h2{line-height:1.3}h2{margin-top:36px}table{border-collapse:collapse;width:100%;background:white}td,th{padding:10px;text-align:left;border-bottom:1px solid #dee4ed}th{color:#59687e}.通过{color:#10724d}.失败{color:#bc201d}.有跳过{color:#975b05}a{color:#1654a2}
.shots{display:grid;grid-template-columns:repeat(auto-fit,minmax(218px,1fr));gap:14px}.shots a{background:white;border-radius:10px;padding:12px;text-align:center}.shots img{display:block;object-fit:contain;width:100%;height:320px;margin-bottom:8px}section{overflow:auto}
</style><main><h1>SecRandom 多端测试 · $status</h1>
<p>$started · Release · $Mode</p><section><table><thead><tr><th>项目</th><th>状态</th><th>用例</th><th>耗时</th><th>详情</th></tr></thead><tbody>$($rows -join '')</tbody></table></section>
<p>移动页面使用桌面渲染和独立示例数据。真机相机、权限、软键盘、安装升级和在线联调需另外验证。点击截图查看原图。</p>
$($gallery -join '')</main></html>
"@ | Set-Content -LiteralPath $report -Encoding utf8
    Write-Host "$status  $report"
    if ($OpenReport) { Invoke-Item -LiteralPath $report }
    return [int]($failed -gt 0)
}

function Start-DeviceLab {
    $started = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    $output = Join-Path $root ("artifacts/DeviceLab/{0}-{1}-{2}" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'),$PID,$Mode)
    New-Item -ItemType Directory -Path $output | Out-Null
    $results = [Collections.Generic.List[object]]::new()
    if ($Mode -eq 'Full') {
        Set-MarketTestPaths
        Invoke-LabStep 'desktop' '桌面端构建' dotnet (@('build','SecRandom.Desktop') + $buildArgs)
        foreach ($suite in 'Core','Mobile') {
            Invoke-LabStep $suite "$suite 测试" dotnet (@('test',"SecRandom.$suite.Tests") + $buildArgs + @(
                '--logger',"trx;LogFileName=$suite.trx",'--results-directory',$output)) -Test
        }
    }
    Invoke-LabStep 'build' '移动预览工具构建' dotnet (@('build',$PSScriptRoot) + $buildArgs)
    if ($results[-1].State -eq '通过') {
        if ($Mode -eq 'Preview') {
            Write-Host "预览 $($devices[$Device])  $output"
            & dotnet $lab $Device.ToLowerInvariant() preview $output | Out-Host
            return $LASTEXITCODE
        }
        foreach ($key in $devices.Keys) {
            Invoke-LabStep $key $devices[$key] dotnet @($lab,$key,'check',"$output/$key")
        }
    }
    if ($IncludeWeb) {
        Invoke-LabStep 'web' 'Web 测试' pnpm @('--dir',"$root/../SecRandom-Web",'test')
    }
    return Write-LabReport
}

Push-Location -LiteralPath $root
try {
    if ($Mode -ne 'Menu') { exit (Start-DeviceLab) }
    while ($true) {
        Write-Host ''
        Write-Host 'SecRandom 多端测试' -ForegroundColor Cyan
        Write-Host '  1  Android 手机     2  iPhone      3  Android 平板     4  iPad'
        Write-Host '  5  四种布局巡检     6  全量测试    7  全量测试含 Web   0  退出'
        $choice = Read-Host '输入编号'
        if ($null -eq $choice -or $choice -eq '0') { exit 0 }
        if ($choice -notmatch '^[1-7]$') { continue }
        $Mode = if ([int]$choice -le 4) { 'Preview' } elseif ($choice -eq '5') { 'Check' } else { 'Full' }
        if ($Mode -eq 'Preview') { $Device = @($devices.Keys)[[int]$choice - 1] }
        $IncludeWeb = $choice -eq '7'
        $OpenReport = $true
        $null = Start-DeviceLab
    }
} finally { Pop-Location }
