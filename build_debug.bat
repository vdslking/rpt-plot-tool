@echo off
chcp 65001 >nul
echo [Build Debug] 正在打包 RPT_Plotter_Debug.exe (含 Console 視窗)...
pyinstaller --noconfirm --clean --onedir --console --name "RPT_Plotter_Debug" ^
  --add-data "plot_settings.csv;." ^
  --add-data "SPEC file.csv;." ^
  --add-data "2026_TD3_SD_Template_Internal.pptx;." ^
  main.py
echo [Build Debug] 完成！請查看 dist\RPT_Plotter_Debug\
pause
