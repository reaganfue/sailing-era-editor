<#
.SYNOPSIS
唯讀比對《風帆紀元》Steam 安裝與本機 Build 12609440 觀測基準。
.DESCRIPTION
只讀安裝目錄及對應的 Steam 清單，不存取存檔、不執行或載入遊戲程式。
BaselineMatches 僅表示指定欄位與檔案相符。LoaderMarkers 是獨立列出的檔案跡象，
無法證明載入器已啟用或遊戲支援即時修改。雜湊並非官方簽章。
.PARAMETER GameRoot
包含 SailingEra.exe 的目錄，可指定其他 Steam 程式庫。
.EXAMPLE
.\Test-RealtimeEnvironment.ps1 -GameRoot 'D:\SteamLibrary\steamapps\common\Sailing Era'
#>
[CmdletBinding()]
param([string]$GameRoot = 'C:\Program Files (x86)\Steam\steamapps\common\Sailing Era')

$issues = [System.Collections.Generic.List[string]]::new()
$result = [ordered]@{
    GameRoot = $GameRoot
    ManifestPath = $null
    AppId = $null
    InstallDir = $null
    BuildId = $null
    AppInfo = $null
    AppInfoSha256 = $null
    GameAssemblySha256 = $null
    MetadataSha256 = $null
    LoaderMarkers = @()
    BaselineMatches = $false
    Issues = @()
    RealtimeStatus = '未驗證。安裝基準與載入器檔案跡象無法判定即時功能是否可用。'
}

function Get-BaselineFileHash([string]$RelativePath, [string]$Expected) {
    $path = [IO.Path]::Combine($result.GameRoot, $RelativePath)
    if (-not [IO.File]::Exists($path)) {
        $issues.Add("找不到檔案或無權讀取 $RelativePath")
        return
    }
    try {
        $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256 -ErrorAction Stop).Hash
        if ($hash -ne $Expected) { $issues.Add("$RelativePath 的 SHA256 與本機基準不同") }
        return $hash
    } catch { $issues.Add("無法計算 $RelativePath 的 SHA256，$($_.Exception.Message)") }
}

# 僅取 AppState 第一層欄位，排除 TargetBuildID 與子區塊。
function Read-SailingEraManifest([string[]]$Lines) {
    if ($Lines.Count -lt 3 -or $Lines[0].Trim() -ne '"AppState"' -or $Lines[1].Trim() -ne '{') {
        throw '非標準 AppState 清單。'
    }
    $depth = 0
    $manifest = @{}
    foreach ($line in $Lines) {
        if ($line.Trim() -eq '{') { $depth++ }
        if ($line.Trim() -eq '}') { $depth-- }
        if ($depth -eq 1 -and $line -match '^\s*"(appid|installdir|buildid)"\s+"([^"]+)"\s*$') {
            if ($manifest.ContainsKey($Matches[1])) { throw "欄位重複 $($Matches[1])" }
            $manifest[$Matches[1]] = $Matches[2]
        }
    }
    if ($depth -ne 0) { throw 'Steam 清單括號不成對。' }
    return $manifest
}

try {
    $root = Get-Item -LiteralPath $GameRoot -Force -ErrorAction Stop
    if ($root -isnot [IO.DirectoryInfo]) { throw '請指定遊戲安裝資料夾。' }
    $result.GameRoot = $root.FullName
    if (-not $root.Parent -or $root.Parent.Name -ne 'common' -or $root.Parent.Parent.Name -ne 'steamapps') {
        $issues.Add('目錄不符合 steamapps\common\遊戲資料夾 結構，無法確認 Steam 清單。')
    } else {
        $result.ManifestPath = [IO.Path]::Combine($root.Parent.Parent.FullName, 'appmanifest_2161440.acf')
        try {
            $manifest = Read-SailingEraManifest ([IO.File]::ReadAllLines($result.ManifestPath))
            $result.AppId = $manifest['appid']
            $result.InstallDir = $manifest['installdir']
            $result.BuildId = $manifest['buildid']
            if ($result.AppId -ne '2161440') { $issues.Add('Steam AppID 缺漏或不符 2161440。') }
            if ($result.InstallDir -ne $root.Name) { $issues.Add('Steam installdir 缺漏或與目錄名稱不符。') }
            if ($result.BuildId -ne '12609440') { $issues.Add('Steam Build 缺漏或不符 12609440。') }
        } catch { $issues.Add("無法讀取 Steam 清單，$($_.Exception.Message)") }
    }

    if (-not [IO.File]::Exists([IO.Path]::Combine($root.FullName, 'SailingEra.exe'))) {
        $issues.Add('找不到 SailingEra.exe 或無權讀取。')
    }
    $result.AppInfoSha256 = Get-BaselineFileHash 'SailingEra_Data\app.info' 'BEFB8A90EE2129DC2EC36B8E637F9548B5EBD7F1E95CE41C4892CC71A8D827A2'
    if ($result.AppInfoSha256) {
        $result.AppInfo = [IO.File]::ReadAllLines([IO.Path]::Combine($root.FullName, 'SailingEra_Data\app.info')) -join ' / '
    }
    $result.GameAssemblySha256 = Get-BaselineFileHash 'GameAssembly.dll' '3509793B6B9EC542A5AE36B277D7EDC56A2EB4C8ABD43B0B5CE55ED1F2ABEBA2'
    $result.MetadataSha256 = Get-BaselineFileHash 'SailingEra_Data\il2cpp_data\Metadata\global-metadata.dat' 'F25D129FE68F65AAC5D3BFE35F47F695EEAD4E73993133D1F3931879D8BD198A'
    foreach ($marker in 'BepInEx', 'MelonLoader', 'doorstop_config.ini', 'winhttp.dll', 'version.dll') {
        if (Test-Path -LiteralPath ([IO.Path]::Combine($root.FullName, $marker)) -ErrorAction Stop) {
            $result.LoaderMarkers += $marker
        }
    }
} catch { $issues.Add("無法完成安裝目錄檢查，$($_.Exception.Message)") }

$result.Issues = $issues.ToArray()
$result.BaselineMatches = $issues.Count -eq 0
[pscustomobject]$result
