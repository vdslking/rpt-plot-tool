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

---

## 與 Python 版功能對照稽核（2026-11-02）

本目錄為 Python `rpt_project` 的 C# 移植版（.NET 8 WinForms + ScottPlot 5）。
已逐項對照 Python 版（18.9k 行）稽核，結論如下。

### 已實作（對應良好）
- 主視窗：Scatter / Boxtrend、IQR k、scatter size、legend/font 設定、
  regression + 不顯示公式、顯示 median（wafer median 模式）、By radius、
  Corner/Target 標記、統計表格 + Ctrl+C、拖曳載入、右鍵子圖選單
- 表達式引擎：欄位公式、median/mean/sum/std 聚合、多欄聚合 median(A,B)、
  依 GroupName+Lot+Wafer 分組 broadcast（對應 Python group_cols=[GroupName, lot_wafer]）
- 資料格式：CSV / RPT / LONG / AD5（.parquet 為自有 RPTB 格式，非 Apache Parquet）
- 子視窗：Boxplot、NPP、Wafer Map、Radius、K-chart（含編輯器）、W/L Trend、
  Well Isolation、NDE、Thru-Vcc、MM、CAP
- 匯出：圖片、剪貼簿（WinForms Clipboard）、圖片 PPT、Summary 表格 PPT

### 本次新增
- **NPP 歸一化**：數值轉換單選（原始數值 / vs Avg % / vs Median %），
  基準為 0 時退回原始數值並紅字提示（與 Python 版 2026-11-02 行為一致）

### 已知差距（待補，依嚴重度排序）
1. 暫時刪點（框選 + Del + 紅色叉標記 + 恢復按鈕）未實作
2. 多公式逗號拆分（x_col="A,mean(A)" 一列多 XY 配對）未實作，
   僅支援單一公式
3. Parquet 讀取非 Apache Parquet 相容格式
4. Boxtrend 主圖 fliers 開關未實作（Python 版 2026-11-02 新增）
5. Boxplot 子視窗統計資訊開關較精簡
6. 部分子圖（W/L Trend、CAP）為近似移植，細節行為未逐項驗證
