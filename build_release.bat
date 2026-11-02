@echo off
chcp 65001 >nul
echo [Build Release] 正在打包 RPT_Plotter.exe (視窗版)...
pyinstaller --noconfirm --clean --onedir --windowed --name "RPT_Plotter" ^
  --add-data "plot_settings.csv;." ^
  --add-data "SPEC file.csv;." ^
  --add-data "2026_TD3_SD_Template_Internal.pptx;." ^
  main.py
echo [Build Release] 完成！請查看 dist\RPT_Plotter\
pause
