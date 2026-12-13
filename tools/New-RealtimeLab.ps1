#requires -Version 7.0
<#
.SYNOPSIS
以隔離樣本及現有 Release 輸出準備 Windows Sandbox。只建立檔案，不啟動沙箱、遊戲或修改器。
.EXAMPLE
.\tools\New-RealtimeLab.ps1 -SampleData 'D:\Samples\GameData'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SampleData,
    [string]$GameRoot = 'C:\Program Files (x86)\Steam\steamapps\common\Sailing Era'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$analysis = Join-Path $root '本機分析'
$lab = Join-Path $analysis 'RealtimeLab'
$stage = Join-Path $lab 'Staged'
$loader = Join-Path $analysis 'BridgeLab'
$editor = Join-Path $root 'src\bin\Release\net8.0-windows'
$bridge = Join-Path $root 'bridge\bin\Release\net6.0\SailingEra.Bridge.dll'
$runtime = Join-Path $env:ProgramFiles 'dotnet'
$sample = (Get-Item -LiteralPath $SampleData).FullName.TrimEnd('\')

function Assert-OrdinaryPath([string]$Path) {
    while ($Path) {
        if ((Test-Path -LiteralPath $Path) -and
            ((Get-Item -LiteralPath $Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "不接受重新解析點 $Path"
        }
        $Path = Split-Path -Parent $Path
    }
}

if (-not [Environment]::Is64BitProcess) { throw '請使用 64 位元 PowerShell 7。' }
if ($sample -match '\\(AppData\\LocalLow\\bolingo\\SailingEra|userdata)\\' -or
    $sample.StartsWith($lab + '\',[StringComparison]::OrdinalIgnoreCase)) {
    throw '請使用獨立的 GameData 測試副本，不可使用玩家進度、雲端目錄或本工具輸出。'
}
foreach ($path in $stage,$sample,$GameRoot,$loader) { Assert-OrdinaryPath $path }
$baseline = & (Join-Path $PSScriptRoot 'Test-RealtimeEnvironment.ps1') -GameRoot $GameRoot
if (!$baseline.BaselineMatches -or $baseline.InstallDir -ne 'Sailing Era' -or $baseline.LoaderMarkers.Count) {
    throw "需要未安裝載入器的 Sailing Era Build 12609440。$($baseline.Issues -join ' ')"
}
$game = $baseline.GameRoot
if (Get-ChildItem -LiteralPath $game -Force -Recurse -Attributes ReparsePoint) {
    throw '遊戲資料夾含有重新解析點，停止準備映射。'
}
$plugin = Get-Item -LiteralPath (Join-Path $loader 'BepInEx\core\BepInEx.Unity.IL2CPP.dll')
if ($plugin.VersionInfo.ProductVersion -notlike '6.0.0-be.793+*') { throw '需要 BepInEx 6.0.0-be.793。' }

# 僅映射獨立目錄。逐一列出修改器相依檔與樣本，不帶入建置殘檔、Steam 同步資訊或其他外掛。
$files = @{}
foreach ($item in 'winhttp.dll','doorstop_config.ini') { $files["Game\$item"] = Join-Path $loader $item }
foreach ($dir in 'BepInEx\core','BepInEx\interop','BepInEx\unity-libs','dotnet') {
    $source = Join-Path $loader $dir
    Assert-OrdinaryPath $source
    foreach ($file in Get-ChildItem -LiteralPath $source -File -Force) {
        if ($file.Extension -in '.dll','.config','.xml','.json','.db','.version' -or $file.Name -eq '2020.3.36.zip') {
            $files["Game\$dir\$($file.Name)"] = $file.FullName
        }
    }
}
$files['Game\BepInEx\plugins\SailingEra.Bridge.dll'] = $bridge
foreach ($item in 'SailingEra.Editor.dll','SailingEra.Editor.deps.json','SailingEra.Editor.runtimeconfig.json',
    'Texture2DDecoderWrapper.dll','runtimes\win-x64\native\Texture2DDecoderNative.dll') {
    $files["Editor\$item"] = Join-Path $editor $item
}
$files['Runtime\dotnet.exe'] = Join-Path $runtime 'dotnet.exe'
foreach ($dir in 'host\fxr','shared\Microsoft.NETCore.App','shared\Microsoft.WindowsDesktop.App') {
    foreach ($file in Get-ChildItem -LiteralPath (Join-Path $runtime "$dir\8.0.15") -File -Force -Recurse) {
        $files['Runtime\' + [IO.Path]::GetRelativePath($runtime,$file.FullName)] = $file.FullName
    }
}
foreach ($item in (0..7) + (0..6 | ForEach-Object { "$_.old" })) {
    $files["GameData\PlayerData\$item"] = Join-Path $sample "PlayerData\$item"
}
foreach ($item in '0','0.old') {
    $files["GameData\PlayerDataHistory\$item"] = Join-Path $sample "PlayerDataHistory\$item"
}
foreach ($required in 'Game\BepInEx\interop\Assembly-CSharp.dll','Game\BepInEx\interop\Il2Cppmscorlib.dll',
    'Game\BepInEx\unity-libs\2020.3.36.zip','Game\dotnet\coreclr.dll','Runtime\host\fxr\8.0.15\hostfxr.dll') {
    if (!$files.ContainsKey($required)) { throw "缺少必要檔案 $required" }
}
foreach ($path in $files.Values) {
    $source = Get-Item -LiteralPath $path -Force
    if ($source.PSIsContainer -or !$source.Length -or ($source.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "來源檔案無效 $path"
    }
}
foreach ($dir in 'PlayerData','PlayerDataHistory') { Assert-OrdinaryPath (Join-Path $sample $dir) }

$config = 'Game\BepInEx\config\BepInEx.cfg'
$start = 'Start-RealtimeLab.ps1'
$wsb = Join-Path $lab 'SailingEra.wsb'
Assert-OrdinaryPath $wsb
if (Test-Path -LiteralPath $stage) {
    foreach ($entry in Get-ChildItem -LiteralPath $stage -Force -Recurse) {
        $key = [IO.Path]::GetRelativePath($stage,$entry.FullName)
        if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $entry.LinkType -or
            (!$entry.PSIsContainer -and !$files.ContainsKey($key) -and $key -notin $config,$start)) {
            throw "準備目錄有非預期內容，請先核對 $key"
        }
    }
}
foreach ($key in $files.Keys) {
    $destination = Join-Path $stage $key
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
    $hash = (Get-FileHash -LiteralPath $files[$key]).Hash
    if (![IO.File]::Exists($destination) -or (Get-FileHash -LiteralPath $destination).Hash -ne $hash) {
        [IO.File]::Copy($files[$key],$destination,$true)
        if ((Get-FileHash -LiteralPath $destination).Hash -ne $hash) { throw "複製後雜湊不符 $key" }
    }
}
[void][IO.Directory]::CreateDirectory((Join-Path $stage 'Game\BepInEx\config'))
@'
[IL2CPP]
UpdateInteropAssemblies = false
UnityBaseLibrariesSource = 2020.3.36.zip
'@ | Set-Content -LiteralPath (Join-Path $stage $config) -Encoding ascii
# 沙箱內建 Windows PowerShell 5.1 需要 BOM 才能讀取繁體中文。
$scriptText = Get-Content -LiteralPath (Join-Path $PSScriptRoot $start) -Encoding utf8 -Raw
Set-Content -LiteralPath (Join-Path $stage $start) -Value $scriptText -NoNewline -Encoding utf8BOM
@"
<Configuration>
  <Networking>Disable</Networking>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <AudioInput>Disable</AudioInput>
  <VideoInput>Disable</VideoInput>
  <PrinterRedirection>Disable</PrinterRedirection>
  <MemoryInMB>8192</MemoryInMB>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$([Security.SecurityElement]::Escape($game))</HostFolder>
      <SandboxFolder>C:\SailingEraSource</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
    <MappedFolder>
      <HostFolder>$([Security.SecurityElement]::Escape($stage))</HostFolder>
      <SandboxFolder>C:\SailingEraStage</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>powershell.exe -NoProfile -NoExit -ExecutionPolicy RemoteSigned -File C:\SailingEraStage\Start-RealtimeLab.ps1</Command>
  </LogonCommand>
</Configuration>
"@ | Set-Content -LiteralPath $wsb -Encoding utf8BOM
[pscustomobject]@{ Sandbox = $wsb; StagedFiles = $files.Count + 2; Build = $baseline.BuildId }
