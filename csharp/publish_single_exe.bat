@echo off
setlocal
echo ========================================================
echo  Publishing Standalone Single-File RptPlotterCs.exe
echo ========================================================
set "PROJ=%~dp0RptPlotterCs\RptPlotterCs.csproj"
if not exist "%PROJ%" set "PROJ=%~dp0RptPlotterCs.csproj"
dotnet publish "%PROJ%" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "%~dp0publish"
if errorlevel 1 (
    echo [ERROR] Publish failed!
    pause
    exit /b 1
)
copy /Y "%~dp0plot_settings.csv" "%~dp0publish\" >nul 2>&1
copy /Y "%~dp0SPEC file.csv" "%~dp0publish\" >nul 2>&1
copy /Y "%~dp0Summarytable.csv" "%~dp0publish\" >nul 2>&1
echo.
echo [SUCCESS] Standalone executable published to: %~dp0publish\RptPlotterCs.exe
pause
