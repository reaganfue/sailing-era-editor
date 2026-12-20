# 在 Windows NTFS 上以 PowerShell 7 執行。只為暫存副本寫入測試用的下載標記。
$ErrorActionPreference = 'Stop'
$lab = [IO.Directory]::CreateTempSubdirectory('SailingEraLaunch-').FullName
$root = Join-Path $lab "下載 [1] & 航海!"
$source = Join-Path $root 'src'
$project = Join-Path $source 'SailingEra.csproj'
$launcher = Join-Path $root 'Launch.cmd'
$outside = Join-Path $lab 'GameData'
$output = Join-Path $source 'bin\Release\net8.0-windows'
$probe = 'SailingEra.Editor'

function Set-DownloadMark([string]$Path) {
    Set-Content -LiteralPath $Path -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3" -Encoding ascii
    if (!(Test-DownloadMark $Path)) { throw '測試磁碟未能建立下載標記。' }
}
function Test-DownloadMark([string]$Path) {
    return 'Zone.Identifier' -in (Get-Item -Force -LiteralPath $Path -Stream *).Stream
}
function Invoke-LaunchCopy([string]$Path, [string]$ExpectedOutput) {
    $info = [Diagnostics.ProcessStartInfo]::new($env:ComSpec)
    $info.UseShellExecute = $false
    $info.WorkingDirectory = $lab
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardError = $true
    $info.RedirectStandardOutput = $true
    $info.Arguments = '/d /s /c ""' + $Path + '" "' + $outside + '""'
    $process = [Diagnostics.Process]::Start($info)
    try {
        $process.StandardInput.Close()
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(60000)) { throw '啟動逾時。' }
        if (!$ExpectedOutput) {
            if ($process.ExitCode -eq 0) { throw 'Launch.start 預期停止卻繼續啟動。' }
            return
        }
        if ($process.ExitCode -ne 0) { throw "啟動失敗 $($process.ExitCode) $($stdout.Result) $($stderr.Result)" }
        $receipt = Join-Path $ExpectedOutput 'received.txt'
        for ($i=0; $i -lt 100 -and ![IO.File]::Exists($receipt); $i++) { Start-Sleep -Milliseconds 50 }
        if ([IO.File]::ReadAllText($receipt) -ne $outside) { throw '未開啟指定建置或拖放參數改變。' }
    } finally { $process.Dispose() }
}

Write-Output "隔離測試目錄 $lab"
$null = [IO.Directory]::CreateDirectory($source)
$null = [IO.Directory]::CreateDirectory($outside)
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\Launch.cmd') -Destination $launcher
Set-Content -LiteralPath (Join-Path $root 'SailingEra.sln') -Value ''
Set-Content -LiteralPath $project -Value @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0-windows</TargetFramework>
    <OutputType>WinExe</OutputType>
    <AssemblyName>SailingEra.Editor</AssemblyName>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
</Project>
'@
Set-Content -LiteralPath (Join-Path $source 'Program.cs') -Value @'
using System;
using System.IO;
var path = Path.Combine(AppContext.BaseDirectory, "received.txt");
File.WriteAllText(path + ".tmp", args.Length == 1 ? args[0] : "");
File.Move(path + ".tmp", path, true);
'@
$nested = [IO.Directory]::CreateDirectory((Join-Path $root 'docs\子目錄')).FullName
$note = Join-Path $nested '物品 [2].txt'
$control = Join-Path $outside 'unchanged.txt'
$hiddenDir = [IO.Directory]::CreateDirectory((Join-Path $root 'hidden'))
$hiddenDir.Attributes = $hiddenDir.Attributes -bor [IO.FileAttributes]::Hidden
$hidden = Join-Path $hiddenDir.FullName 'hidden.txt'
Set-Content -LiteralPath $hidden -Value 'hidden'
Set-DownloadMark $hidden
[IO.File]::SetAttributes($hidden,[IO.FileAttributes]::Hidden)
Set-Content -LiteralPath $note -Value 'keep'
Set-Content -LiteralPath $note -Stream Other -Value 'keep'
Set-Content -LiteralPath $control -Value 'outside'
foreach ($file in $launcher,$project,$note,$control) { Set-DownloadMark $file }
$null = New-Item -ItemType Junction -Path (Join-Path $root 'link') -Target $outside
$null = New-Item -ItemType HardLink -Path (Join-Path $root 'linked.txt') -Target $control

Invoke-LaunchCopy $launcher $output
foreach ($file in $launcher,$project,$note) {
    if (Test-DownloadMark $file) { throw "Launch.unblock 下載標記仍在 $file" }
}
if (!(Test-DownloadMark $control)) { throw 'Launch.unblock 外部檔案的標記被清除。' }
if ([IO.File]::ReadAllText($hidden).Trim() -ne 'hidden' -or (Test-DownloadMark $hidden)) {
    throw 'Launch.unblock 隱藏目錄內的標記未清除。'
}
if ((Get-Content -LiteralPath $note) -ne 'keep' -or (Get-Content -LiteralPath $note -Stream Other) -ne 'keep') {
    throw 'Launch.unblock 檔案內容或其他資料流變更。'
}
Write-Output 'Launch.unblock 通過首次建置、根目錄、巢狀與隱藏檔案、其他資料流、外部連結與拖放參數。'

$alternate = Join-Path $source 'bin\LauncherTest\bin\SailingEra\release'
$null = [IO.Directory]::CreateDirectory($alternate)
foreach ($file in Get-ChildItem -LiteralPath $output -Filter "$probe.*") {
    Copy-Item -LiteralPath $file.FullName -Destination $alternate
}
$library = Join-Path $alternate "$probe.dll"
[IO.File]::SetLastWriteTimeUtc($library,[DateTime]::UtcNow.AddMinutes(1))
Set-DownloadMark $library
Invoke-LaunchCopy $launcher $alternate
if (Test-DownloadMark $library) { throw 'Launch.start 已建置的輸出漏解鎖。' }
Write-Output 'Launch.start 通過已有建置、重複啟動、較新完整輸出及深層檔案。'

$loose = Join-Path $outside 'Launch.cmd'
Copy-Item -LiteralPath $launcher -Destination $loose
Set-DownloadMark $loose
Invoke-LaunchCopy $loose ''
if (!(Test-DownloadMark $control) -or !(Test-DownloadMark $loose)) {
    throw 'Launch.start 單獨複製啟動器不應解鎖其他目錄。'
}
Write-Output 'Launch.start 通過誤放啟動器時停用並保留原始標記。'

Set-DownloadMark $note
Set-DownloadMark $library
$receipt = Join-Path $alternate 'received.txt'
[IO.File]::Move($receipt, (Join-Path $alternate 'previous.txt'))
$lock = [IO.File]::Open("${library}:Zone.Identifier", 'Open', 'Read', 'None')
try {
    Invoke-LaunchCopy $launcher ''
    if ([IO.File]::Exists($receipt)) { throw '解鎖失敗仍開啟程式。' }
} finally { $lock.Dispose() }
if (!(Test-DownloadMark $library)) { throw '測試的鎖定未生效。' }
Invoke-LaunchCopy $launcher $alternate
if ((Test-DownloadMark $library) -or (Test-DownloadMark $note)) { throw '重試後仍有標記。' }
Write-Output 'Launch.start 通過標記被占用時停止、釋放後重新啟動。'

# GitHub 原始碼 ZIP 可能使用 LF。即使解壓目錄或專案檔隱藏，仍應能啟動。
[IO.File]::WriteAllText($launcher, [IO.File]::ReadAllText($launcher).Replace("`r`n", "`n"))
[IO.File]::Move($receipt, (Join-Path $alternate 'retried.txt'))
$solution = Join-Path $root 'SailingEra.sln'
Set-DownloadMark $solution
foreach ($path in $root,$source,$solution,$project) {
    [IO.File]::SetAttributes($path, [IO.File]::GetAttributes($path) -bor [IO.FileAttributes]::Hidden)
}
Invoke-LaunchCopy $launcher $alternate
if (Test-DownloadMark $solution) { throw 'Launch.start 隱藏的方案檔未解除標記。' }
Write-Output 'Launch.start 通過隱藏的專案根、方案檔、src、專案檔與 LF 版本的啟動器。'
