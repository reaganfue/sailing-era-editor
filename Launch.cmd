@echo off
setlocal EnableExtensions DisableDelayedExpansion
rem Run inline so a downloaded .ps1 is not needed to unblock the project.
set "launchRoot=%~dp0"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command ^
  "$ErrorActionPreference = 'Stop';" ^
  "$root = Get-Item -LiteralPath $env:launchRoot -Force;" ^
  "if (!$root.Parent -or $root.LinkType) { throw 'Use a separate project folder.' }" ^
  "foreach ($name in 'SailingEra.sln','src','src\SailingEra.csproj') {" ^
  "  $entry = Get-Item -LiteralPath (Join-Path $root.FullName $name) -Force;" ^
  "  if ($entry.LinkType -or $entry.PSIsContainer -ne ($name -eq 'src')) { throw 'Check the extracted project files.' }" ^
  "}" ^
  "function Unblock-ProjectFiles([string]$folder) {" ^
  "  foreach ($item in Get-ChildItem -LiteralPath $folder -Force) {" ^
  "    if ($item.Name -eq '.git' -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.LinkType) { continue }" ^
  "    if ($item.PSIsContainer) { Unblock-ProjectFiles $item.FullName }" ^
  "    else {" ^
  "      Unblock-File -LiteralPath $item.FullName;" ^
  "      if ('Zone.Identifier' -in (Get-Item -LiteralPath $item.FullName -Force -Stream *).Stream) {" ^
  "        throw ('Cannot unblock file: ' + $item.FullName)" ^
  "      }" ^
  "    }" ^
  "  }" ^
  "}" ^
  "Unblock-ProjectFiles $env:launchRoot"
if errorlevel 1 goto failed

set "buildRoot=%~dp0src\bin"
set "editor=%buildRoot%\Release\net8.0-windows\SailingEra.Editor"
if not exist "%buildRoot%\Launcher*" goto check
for /f %%V in ('powershell.exe -NoProfile -NonInteractive -Command "function Complete([string]$p) { [IO.File]::Exists($p + '.exe') -and [IO.File]::Exists($p + '.dll') -and [IO.File]::Exists($p + '.runtimeconfig.json') }; $latest = [DateTime]::MinValue; if (Complete $env:editor) { $latest = [IO.File]::GetLastWriteTimeUtc($env:editor + '.dll') }; foreach ($folder in (Get-ChildItem -LiteralPath $env:buildRoot -Directory -Filter 'Launcher*')) { if ($folder.Name -notmatch '^Launcher[A-Za-z0-9_-]*$') { continue }; $path = Join-Path $folder.FullName 'bin\SailingEra\release\SailingEra.Editor'; if (Complete $path) { $time = [IO.File]::GetLastWriteTimeUtc($path + '.dll'); if ($time -gt $latest) { $latest = $time; $choice = $folder.Name } } }; if ($choice) { $choice }"') do set "editor=%buildRoot%\%%V\bin\SailingEra\release\SailingEra.Editor"

:check
if exist "%editor%.exe" if exist "%editor%.dll" if exist "%editor%.runtimeconfig.json" goto launch

dotnet build "%~dp0src\SailingEra.csproj" -c Release --nologo
if errorlevel 1 goto failed

:launch
if "%~1"=="" (
    start "" "%editor%.exe"
) else (
    start "" "%editor%.exe" "%~f1"
)
if not errorlevel 1 exit /b 0

:failed
pause
exit /b 1
