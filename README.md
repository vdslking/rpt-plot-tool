# RPT 互動繪圖工具

半導體 WAT / 電性量測資料的互動式繪圖與報表工具（Tkinter GUI）。
支援 Scatter / Boxtrend 主圖、多種分析子圖（Wafer Map、K-chart、W/L Trend 等），
以及圖片、剪貼簿與 PowerPoint 匯出。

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
- **Well Isolation**
- **NDE / Thru-Vcc plot**（含 SRAM 欄位解析）
- **MM plot**（mismatch：Vtlgm / Vtl / ID8 等，Sigma / MeanDelta）
- **CAP 分析**

### 資料處理
- 載入格式：CSV / Parquet / RPT / LONG / AD5，多檔自動串接
- 拖曳載入資料檔與設定檔
- MAP 檔匯入（補 wafer 座標）
- 啟動時 corr_lot / Wafer → GroupName 分組 GUI

### 匯出
- 圖片：PNG / JPEG / PDF / SVG
- Windows 剪貼簿複製
- 圖片批次匯入 PPT、Summary 表格 PPT（python-pptx）

## 環境需求

- Python 3.10+（開發環境為 3.14）
- Tkinter（Linux 需安裝 `python3-tk`；Windows/macOS 內建）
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

1. 啟動後先出現 **分組設定視窗**（corr_lot / Wafer → GroupName）。
2. 主介面選擇 **Plot Setting**（Scatter）或 **Parameter**（Boxtrend）。
3. 資料檔可直接**拖曳**進視窗，或使用重新載入功能；
   `plot_settings.csv` 為 Scatter 設定檔、`SPEC file.csv` 為 Box 的 SPEC 定義。
4. 主圖上按**右鍵**可叫出 Probability chart / Boxplot / Wafer Map / Radius Plot。
5. 統計表格在主圖下方，可選取後 `Ctrl+C` 複製。

### 測試資料

`test_data/`（小量）與 `test_data_full/`（大量）內含模擬量測資料、MAP、
plot_settings 與 SPEC，可直接載入試用。

`rpt_tool/test_small.csv`、`test_medium.csv`、`test_large.csv` 為開發用測試檔，
後兩者可用 `make_test_data.py` / `make_test_data_full.py` 重新產生。

### 自我測試

```bash
python main.py --self-test
```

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
├── plot_settings.csv        Scatter 主圖設定檔
├── SPEC file.csv            Box plot SPEC（Lo / TARGET / Hi / FAC）
├── make_test_data*.py       測試資料產生器
├── build_*.bat              PyInstaller 打包腳本
├── test_data/               小量測試資料
├── test_data_full/          大量測試資料
└── rpt_tool/                主套件（各功能以 Mixin 組合）
    ├── app.py               PlotApp 主類別、繪圖主流程、快取
    ├── ui.py                主介面、控制項、右鍵選單
    ├── data.py              資料載入、前處理、MAP 匯入
    ├── scatter.py           Scatter 計算、統計、Regression
    ├── distributions.py     Boxplot / NPP 機率圖子視窗
    ├── wafer.py             Wafer Map / Radius Plot
    ├── kchart.py            K-chart 與圖表編輯器
    ├── wl_trend.py          W/L Trend（Fin / No-Fin）
    ├── device_charts.py     NDE / Thru-Vcc / SRAM 解析
    ├── mm_plot.py           MM (mismatch) plot
    ├── cap_analysis.py      CAP 分析
    ├── well_isolation.py    Well Isolation
    ├── core_fixes.py        表達式引擎、IQR、分組等核心函式
    ├── exports.py           圖片 / PPT 匯出
    └── tests_core.py        核心邏輯自我測試
```

## 注意

- 測試資料（SPEC、measurements）為模擬資料，不含真實製程數據。
- 剪貼簿複製圖片僅支援 Windows。
