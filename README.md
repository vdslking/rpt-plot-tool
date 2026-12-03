# RPT 互動繪圖工具

半導體 WAT / 電性量測資料的互動式繪圖與報表工具（Tkinter GUI）。
支援 Scatter / Boxtrend 主圖、多種分析子圖（Wafer Map、K-chart、W/L Trend 等），
以及圖片、剪貼簿與 PowerPoint 匯出。

## 介面截圖

> 以下為實際執行本程式取得的 GUI 截圖（資料來源為 `test_data/`、`test_data_full/`
> 與 W/L 合成測試資料，皆為模擬資料，不含真實製程數據）。

### 主圖 Scatter

![主圖 Scatter](docs/screenshots/main_scatter.png)

### 主圖 Box（Boxtrend，含 SPEC 參考線）

![主圖 Boxtrend](docs/screenshots/main_box.png)

### Wafer Map

![Wafer Map](docs/screenshots/wafer_map.png)

### K-chart（含圖表編輯器）

![K-chart](docs/screenshots/k_chart.png)

### W/L Trend（No-Fin 器件）

![W/L Trend](docs/screenshots/wl_trend.png)

## 功能總覽

### 主圖
- **Scatter**：公式化 X/Y 軸（自訂表達式）、IQR  outlier 過濾、Regression line、
  Radius 分組（center/edge）、wafer median 顯示模式、框選 + Del 暫時刪點
- **Box (Boxtrend)**：逐組 boxplot、SPEC LSL / TARGET / USL 參考線、
  資料快取（切換參數即時重繪）、fliers 顯示開關

### 右鍵選單子圖
- **Probability chart (NPP)**：常態機率圖，支援依各組 Avg / Median 歸一化成
  「差異百分比」X 軸，方便比較不同組別的相對分佈
- **Boxplot 子視窗**：多組並列 boxplot，自訂統計資訊（N/Avg/Med/Max/Min/Std）
- **Wafer Map**：依 X/Y 座標繪製 wafer 分佈圖
- **Radius Plot**：依 radius 分區趨勢圖

### 進階分析子視窗
- **K-chart**（含圖表編輯器）
- **W/L Trend**（Fin / No-Fin 器件）
  - 2026-12-03 起加入快取與重用（`WLPlotCache`、token 解析快取、axes/Line2D 重用），
    重繪較快約 1.8～4.4 倍（圖形輸出與優化前逐 line 相同）
- **Well Isolation**
- **NDE / Thru-Vcc plot**（含 SRAM 欄位解析）
- **MM plot**（mismatch：Vtlgm / Vtl / ID8 等，Sigma / MeanDelta）
- **CAP 分析**

### 資料處理
- 載入格式：CSV / Parquet / RPT / LONG / AD5，多檔自動串接
- **可混合選取不同附檔名**（例：一次同時選 `*.rpt` + `*.long` + `*.csv`），
  不再限制「一次只能讀取相同類型的檔案」；檔案順序保留選取先後
- Parquet 讀取自動選擇引擎：有 `fastparquet` 就用它，否則退回 `pyarrow`
- 拖曳載入資料檔與設定檔
- MAP 檔匯入（補 wafer 座標）
- 啟動時 corr_lot / Wafer → GroupName 分組 GUI

### 匯出
- 圖片：PNG / JPEG / PDF / SVG
- Windows 剪貼簿複製
- 圖片批次匯入 PPT、Summary 表格 PPT（python-pptx）

## 環境需求

- Python 3.10+（開發環境為 3.14；Windows 本機亦以 Anaconda Python 3.13 執行）
- Tkinter（Linux 需安裝 `python3-tk`；Windows/macOS 內建）
- `tkinterdnd2`：拖曳載入需要（未安裝時 GUI 啟動會失敗）
- Parquet 檔需要 `pyarrow` 或 `fastparquet` 其中一個（兩者皆無則無法讀 `.parquet`）
- Windows 剪貼簿功能需 `pywin32`（非 Windows 自動略過）

## 安裝

```bash
git clone https://github.com/vdslking/rpt-plot-tool.git
cd rpt-plot-tool

python -m venv .venv
# Windows
.venv\Scripts\activate
# Linux / macOS
source .venv/bin/activate

pip install -r requirements.txt
```

> Linux 若無 tkinter：`sudo apt install python3-tk`

## 使用方式

```bash
python main.py
```

1. 啟動後先選**資料檔**（可多選、可混合附檔名），再選 **`plot_settings.csv`**。
2. 接著出現 **分組設定視窗**（corr_lot / Wafer → GroupName）。
3. 主介面選擇 **Plot Setting**（Scatter）或 **Parameter**（Boxtrend）。
4. 資料檔可直接**拖曳**進視窗，或使用重新載入功能；
   `plot_settings.csv` 為 Scatter 設定檔、`SPEC file.csv` 為 Box 的 SPEC 定義。
5. 主圖上按**右鍵**可叫出 Probability chart / Boxplot / Wafer Map / Radius Plot。
6. 統計表格在主圖下方，可選取後 `Ctrl+C` 複製。

### 測試資料

`test_data/`（小量）與 `test_data_full/`（大量）內含模擬量測資料、MAP、
plot_settings 與 SPEC，可直接載入試用。

`rpt_tool/test_small.csv`、`test_medium.csv`、`test_large.csv` 為開發用測試檔，
後兩者可用 `make_test_data.py` / `make_test_data_full.py` 重新產生。

### 自我測試

```bash
python main.py --self-test
```

檢查表達式引擎、聚合、IQR、target 解析等核心邏輯（不需要 GUI 與 `tkinterdnd2`）。
目前已通過的環境：Linux Python 3.14 venv、Windows Anaconda Python 3.13.9、
Windows Store Python 3.12.10。

### 文件

- `PROJECT_HANDOFF.md.txt`：專案交接文件（架構、FIX 項目狀態、已知風險、維護清單）。
  已合併 2026-10-22 舊版與 2026-11-02 稽核版為單一文件，舊版全文收錄於附錄 A。
- `csharp/README.md`：C# 移植說明。
- `well_isolation.docx`：Well Isolation 需求文件。

### 打包為執行檔（Windows）

```bat
build_debug.bat      :: onedir + console（除錯用）
build_release.bat    :: onedir + windowed（正式版）
```

需先安裝 PyInstaller。

## 專案結構

```
rpt_project/
├── main.py                  程式進入點（--self-test 或啟動 GUI）
├── requirements.txt         Python 相依套件
├── PROJECT_HANDOFF.md.txt   交接文件（架構／FIX 狀態／已知風險／維護清單）
├── plot_settings.csv        Scatter 主圖設定檔
├── SPEC file.csv            Box plot SPEC（Lo / TARGET / Hi / FAC）
├── make_test_data*.py       測試資料產生器
├── build_*.bat              PyInstaller 打包腳本
├── test_data/               小量測試資料
├── test_data_full/          大量測試資料
├── csharp/                  C# 移植（見下節）
└── rpt_tool/                主套件（各功能以 Mixin 組合）
    ├── app.py               PlotApp 主類別、繪圖主流程、快取
    ├── bootstrap.py         開檔選檔 → 載入分組 → 啟動 GUI
    ├── ui.py                主介面、控制項、右鍵選單
    ├── data.py              資料載入、前處理、MAP 匯入
    ├── parsers.py           RPT / LONG / AD5 / SPEC 解析
    ├── group_gui.py         corr_lot / Wafer → GroupName 分組視窗
    ├── scatter.py           Scatter 計算、統計、Regression、暫時刪點
    ├── distributions.py     Boxplot / NPP 機率圖子視窗
    ├── wafer.py             Wafer Map / Radius Plot
    ├── kchart.py            K-chart 與圖表編輯器
    ├── wl_trend.py          W/L Trend（Fin / No-Fin）
    ├── device_charts.py     NDE / Thru-Vcc / SRAM 解析
    ├── mm_core.py           MM 純計算（mismatch 統計）
    ├── mm_plot.py           MM (mismatch) plot GUI
    ├── cap_analysis.py      CAP 分析（尺寸表內建）
    ├── well_isolation.py    Well Isolation
    ├── core_fixes.py        表達式引擎、IQR、分組、多檔讀取等核心函式
    ├── summary_layout.py    Summary 表格 PPT 排版
    ├── exports.py           圖片 / 資料 / PPT 匯出
    ├── clipboard.py         Windows 剪貼簿複製圖片
    └── tests_core.py        核心邏輯自我測試
```

> `rpt_tool/well_isolation_fixed.py` 是重命名前的舊檔，全專案零引用（死碼），
> 改 Well Isolation 請只改 `well_isolation.py`。

## C# 移植（`csharp/`）

- `csharp/RptPlotterCs/`：.NET 8 WinForms + ScottPlot 5 移植，
  分層為 Core / Parsers / Analysis / UI / Exporters。
- `csharp/RptHeadless/`：讓核心邏輯（self-test、benchmark）可在 Linux 直接執行。
- Python 端與 C# 端為兩條獨立的線，改一邊不會自動影響另一邊。

## 注意

- 測試資料（SPEC、measurements）為模擬資料，不含真實製程數據。
- 剪貼簿複製圖片僅支援 Windows。
