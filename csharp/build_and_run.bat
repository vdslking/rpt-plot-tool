@echo off
setlocal
echo ========================================================
echo  RPT Plotter C# (.NET 8) Build, Self-Test and Benchmark
echo ========================================================
set "PROJ=%~dp0RptPlotterCs\RptPlotterCs.csproj"
if not exist "%PROJ%" set "PROJ=%~dp0RptPlotterCs.csproj"
if not exist "%PROJ%" (
    echo [ERROR] Cannot find RptPlotterCs.csproj!
    pause
    exit /b 1
)
echo [1/3] Running Core 24-Feature Self-Test (--self-test)...
dotnet run --project "%PROJ%" -c Release -- --self-test
if errorlevel 1 goto :err
echo.
echo [2/3] Running 1,000,000 Rows Benchmark (--benchmark 1000000)...
dotnet run --project "%PROJ%" -c Release -- --benchmark 1000000
if errorlevel 1 goto :err
echo.
echo [3/3] Launching WinForms Interactive GUI...
dotnet run --project "%PROJ%" -c Release
goto :eof
:err
echo.
echo [ERROR] Build or execution failed. Please check the output above.
pause
