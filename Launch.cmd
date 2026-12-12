@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "editor=%~dp0src\bin\Release\net8.0-windows\SailingEra.Editor"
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
