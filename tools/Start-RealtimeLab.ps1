#requires -Version 5.1
# 僅供 Windows Sandbox 的 LogonCommand 使用，不能從實體電腦啟動。
$ErrorActionPreference = 'Stop'
$stage = 'C:\SailingEraStage'
$source = 'C:\SailingEraSource'
$profileRoot = [Environment]::GetFolderPath('UserProfile')
if ([Environment]::UserName -ne 'WDAGUtilityAccount' -or $profileRoot -ne 'C:\Users\WDAGUtilityAccount' -or
    $PSScriptRoot -ne $stage -or !(Test-Path -LiteralPath "$source\SailingEra.exe" -PathType Leaf)) {
    throw '僅允許從 Windows Sandbox 的專用映射執行。'
}
$data = Join-Path $profileRoot 'AppData\LocalLow\bolingo\SailingEra\GameData'
$work = Join-Path $profileRoot 'Desktop\SailingEraLab'
if ((Test-Path -LiteralPath $data) -or (Test-Path -LiteralPath $work)) {
    throw '已有進度或工作目錄，請關閉沙箱後重新開啟，現有資料未變更。'
}

function Copy-LabFolder([string]$From, [string]$To) {
    & "$env:SystemRoot\System32\robocopy.exe" $From $To /E /XJ /R:1 /W:1 /MT:8 /NFL /NDL /NP /NJH /NJS
    if ($LASTEXITCODE -ge 8) { throw "沙箱複製失敗 $From ($LASTEXITCODE)" }
}

Write-Host '正在沙箱桌面準備獨立遊戲副本，請保留視窗。'
$game = Join-Path $work 'Game'
$editor = Join-Path $work 'Editor'
Copy-LabFolder $source $game
Copy-LabFolder "$stage\Game" $game
Copy-LabFolder "$stage\Editor" $editor
Copy-LabFolder "$stage\Runtime" "$work\Runtime"
if (Test-Path -LiteralPath $data) { throw '偵測到既有進度，停止啟動。' }
Copy-LabFolder "$stage\GameData" $data
$env:DOTNET_ROOT = "$work\Runtime"
$env:DOTNET_MULTILEVEL_LOOKUP = '0'
Write-Host '僅使用沙箱內的測試存檔，關閉沙箱後所有變更與紀錄均會消失。'
Write-Host '請載入第 4 槽，在背包核對犢皮紙 #40001 有 2 件，再從修改器的物品圖鑑讀取當局背包。'
Write-Host '若遊戲需要 Steam 或無法正常載入，請停止測試。'
Start-Process -FilePath "$game\SailingEra.exe" -WorkingDirectory $game
Start-Process -FilePath "$work\Runtime\dotnet.exe" -WorkingDirectory $editor -ArgumentList 'SailingEra.Editor.dll'
