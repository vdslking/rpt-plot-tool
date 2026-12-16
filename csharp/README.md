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

## 與 Python 版功能對照與同步更新紀錄（2026-11-24）

本目錄為 Python `rpt_project` 的 C# 移植版（.NET 8 WinForms + ScottPlot 5 + Parquet.Net 6）。
已與最新 Python 版（含 2026-11-02 以後更新與 `plot_settings_bjt.csv` 多組配對規格）逐項比對並補齊以下功能：

### 本次補齊的核心與 UI 功能
1. **暫時刪除資料點（框選刪除模式）**：主圖支援切換框選刪除模式（自動鎖定圖表拖曳）、左鍵拖拉紅色虛線選取框、`Del`/`Backspace` 暫時移除點並以紅色 `X` 標記、`Esc` 取消選取、一鍵恢復刪除，切換標題/資料/模式時自動重置。
2. **多公式逗號拆分（Multi-XY Scatter）**：實作 `ExpressionEngine.SplitTopLevel` 與 `EvaluateMultiPairScatter`，完整支援 `x_col="A,mean(A)"` 與 BJT Gummel 曲線（如 `"0.001,0.01,0.1,1,10,100"` 對應 6 欄）一列多 XY 配對，保留 `xy_src` 與 `_src_key` 來源標記，並修正反引號欄位名稱（`` `欄位 含空白` ``）與 FIX-05 全 NaN 遮罩保護。
3. **標準 Apache Parquet (`PAR1`) 讀寫**：整合 `Parquet.Net 6.1.0`，可直接讀寫 Python (`pandas`/`pyarrow`) 產生的標準 `.parquet` 檔案（含 nullable/non-nullable 各數值型別與數值型 metadata 欄位），同時保留舊版自有 `RPTB` 讀取相容性。
4. **公司格式解析對齊**：`.rpt`（`LOT=` + `*** WAFER` 轉置區塊）、`.long`（機台軸向 `AHC1Y`/`AHC1X` + `<Lot_ID> :` + `No./DataType` + `<w-idx>(ad5_x,ad5_y)` → SHOT → Site）、`.ad5`（`#HS`/`#SN`/`#SV` 三元組）全面對齊 Python 解析邏輯，並保留通用 fallback。
5. **Scatter / Boxtrend 視覺與過濾對齊**：
   - 真正 `Log10` 座標轉換與刻度格式化（Scatter / Boxtrend / 子視窗）
   - Scatter 整體依序 X → Y IQR 過濾（`FilterIqrSequentialXY`）與 **啟用 IQR filter** 開關
   - **顯示 fliers**（Boxtrend 離群值顯示開關）、**顯示 marker 框線**（`ShowMarkerEdge`）、**Corner 1/2/3 多框獨立顏色與線寬**、**Target 三角形與自訂顏色**、調色盤重置
   - 預設關閉 Regression（與 Python `ui.py` 一致）、Boxtrend 參數下拉即時前綴篩選、FIX-15 繪圖錯誤清圖、FIX-19 `plot_settings.csv` 空白標題停止批次匯出
6. **分組編輯視窗強化**：自動於載入 `.rpt`/`.long`/`.ad5`/`.parquet` 時彈出，新增「每片 wafer 獨立成 Group」、群組順序 `▲ 上移`/`▼ 下移`、「畫圖不畫 Others」。
7. **PPTX 匯出對齊**：
   - 圖片 PPTX 支援依連續 `layout_type`（1=2×3, 2=2×2, 3=1×2, 4=2×4, 5=1×4, 6=3×3）自動排版並產生 `Fig menu` 目錄頁
   - Summary Table PPTX 完整支援 `Summarytable.csv` schema（`Table Number`/`table name`/`Dataframe Column name`/`Device`/`MOS Type`）、多層標籤 forward-fill、垂直合併儲存格（`rowSpan`/`vMerge`）、`Diff.%`/`Diff.` 與 `#FFFFCC` 黃底高光、橫向與縱向自動分頁與頁碼
8. **子視窗全面對齊**：
   - `Boxplot` / `NPP` / `Wafer Map` / `Radius` 直接取用 `LastPlottedDf` (`x_plot`/`y_plot`)，並支援 Log 軸與真實 `SHOT_X*X_step+offset_X` Die 框線
   - `MM Plot` 修正過原點與自由截距皆採用 centered $R^2$，補齊 Log X/Y 與字型/網格選項
   - `K-chart` 新增多張 K-chart 切換並完整套用 6 分頁編輯器設定；`W/L Trend` 新增 No-Fin 固定維度選擇與多選 WAT 項目；`Well Isolation` 升級為真實 Boxplot + Median 連線 + 依 Group 分區顯示（`split_by_hue`）+ 圖上統計文字與存圖

### 注意事項
- Windows GUI 視覺排版與滑鼠框選刪點操作需在 Windows 環境執行 `build_and_run.bat` 實際互動驗證；Linux 環境可透過 `RptHeadless --self-test` 驗證所有核心計算、檔案解析與 PPTX 匯出邏輯。
