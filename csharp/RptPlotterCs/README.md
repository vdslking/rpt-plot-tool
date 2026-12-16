# RPT Plotter C# (.NET 8 + ScottPlot 5) - 24 項全功能完整實作版

本專案完整重現並加速原 Python `rpt_project` 的全部 **24 項核心功能**，並針對 Windows 繁體中文環境 (CP950/UTF-8) 與您本機已快取之 `ScottPlot.WinForms 5.0.39` 進行零衝突最佳化。

## 快速執行方式
1. 解壓縮至任意資料夾（例如 `C:\Users\User\anaconda3\Scripts\RptPlotterCs`）。
2. 直接雙擊或於命令提示字元執行：
   ```cmd
   build_and_run.bat
   ```
   將依序執行：
   - `[1/3]` 24 項核心功能自我驗證 (`--self-test`)
   - `[2/3]` 1,000,000 筆 (1 Million Rows) 效能基準測試 (`--benchmark 1000000`)
   - `[3/3]` 啟動 WinForms 互動式主視窗 GUI
3. 若需打包為免安裝單一執行檔 (`publish\RptPlotterCs.exe`)：
   ```cmd
   publish_single_exe.bat
   ```
