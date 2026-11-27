@echo off
setlocal
cd /d "%~dp0"

if exist "publish\ATC-Portable\ATC.App.exe" (
    start "" "publish\ATC-Portable\ATC.App.exe" %*
    exit /b 0
)

dotnet run --project "src\ATC.App\ATC.App.csproj" -c Release -- %*
