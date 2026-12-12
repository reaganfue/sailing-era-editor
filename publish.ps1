$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\SailingEra.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
$destination = Join-Path $PSScriptRoot "發行版\$version"
$staging = Join-Path $PSScriptRoot 'src\bin\Release\Package'
dotnet publish $project -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -o $staging
if ($LASTEXITCODE -ne 0) { throw '編譯失敗，未更新發行版。' }
New-Item -ItemType Directory -Path $destination -Force | Out-Null
$exe = Join-Path $destination '風帆紀元修改器.exe'
$notes = Join-Path $destination '使用說明.md'
Copy-Item -LiteralPath (Join-Path $staging 'SailingEra.Editor.exe') -Destination $exe -Force
$guide = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Encoding UTF8 -Raw
Set-Content -LiteralPath $notes -Encoding UTF8 -Value (($guide -split '(?m)^## 開發與測試', 2)[0].TrimEnd())
Compress-Archive -LiteralPath $exe, $notes -DestinationPath (Join-Path $PSScriptRoot "風帆紀元修改器-$version-win-x64.zip") -Force
Write-Output "發行版已建立於 $destination"
