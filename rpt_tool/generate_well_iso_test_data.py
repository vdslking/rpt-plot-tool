import pandas as pd
import numpy as np
import time
import os

class WellIsolationTestDataGenerator:
    def __init__(self):
        self.measures = ["IOF", "IOFS", "IOFB", "IOFG", "IOFP", "BVD"]
        self.rule_name = "TEST_RULE"
        self.group_names = [f"Group_{i}" for i in range(50)]  # 預設 50 個群組
        
    def _generate_column_name(self, measure, i, j):
        """
        產生符合 _parse_well_iso_column 邏輯的欄位名稱
        格式: MEASURE_RULE_X_Y (例如: IOF_TESTRULE_1p2_3)
        """
        return f"{measure}_{self.rule_name}_{i}p{j}"

    def generate(self, num_rows, num_groups, num_cols_per_measure, output_name):
        """
        num_rows: 資料列數
        num_groups: 群組數 (GroupName)
        num_cols_per_measure: 每個 Measure 產生的不同 X 軸組合數量
        """
        print(f"正在產生資料: {output_name} ({num_rows} rows, {num_groups} groups, {num_cols_per_measure} cols/measure)...")
        start_time = time.time()

        # 1. 建立基礎資料 (GroupName 與 Index)
        data = {
            'GroupName': np.random.choice(self.group_names[:num_groups], num_rows),
            'Lot': ['LOT_TEST_001'] * num_rows,
            'Wafer': [f"W{i}" for i in np.random.randint(0, 5, num_rows)]
        }
        
        df = pd.DataFrame(data)

        # 2. 產生量測欄位
        for m_idx, measure in enumerate(self.measures):
            for i in range(num_cols_per_measure):
                for j in range(5):  # 模擬 X 軸有 5 個不同的點 (例如 1.0, 1.2, 1.5, 2.0, 2.5)
                    col_name = self._generate_column_name(measure, i, j)
                    
                    # 產生隨機數值，模擬真實數據
                    # 包含正數、接近 0 的數值、以及一些 NaN
                    vals = np.random.normal(loc=10, scale=2, size=num_rows)
                    # 加入一些 Log 軸測試用的極小值
                    vals[np.random.choice(num_rows, int(num_rows*0.05), replace=False)] = np.random.uniform(0.001, 0.01, int(num_rows*0.05))
                    # 加入一些負數 (測試 Log 軸過濾)
                    vals[np.random.choice(num_rows, int(num_rows*0.02), replace=False)] = -1.0
                    # 加入一些 NaN
                    vals[np.random.choice(num_rows, int(num_rows*0.03), replace=False)] = np.nan
                    
                    df[col_name] = vals

        df.to_csv(output_name, index=False)
        end_time = time.time()
        print(f"✅ 成功產生 {output_name}！耗時: {end_time - start_time:.2f} 秒")
        print(f"總欄位數: {len(df.columns)} (包含 GroupName/Lot/Wafer)")

if __name__ == "__main__":
    generator = WellIsolationTestDataGenerator()

    # --- 測試集定義 ---
    
    # 1. 小型集 (Small): 快速驗證功能正確性
    # 100 rows, 5 groups, 5 cols/measure
    generator.generate(num_rows=100, num_groups=5, num_cols_per_measure=5, output_name="test_small.csv")

    # 2. 中型集 (Medium): 模擬一般使用場景
    # 1,000 rows, 10 groups, 20 cols/measure
    generator.generate(num_rows=1000, num_groups=10, num_cols_per_measure=20, output_name="test_medium.csv")

    # 3. 大型集 (Large): 壓力測試 (這就是使用者反應變慢的場景)
    # 5,000 rows, 30 groups, 50 cols/measure (總欄位會非常多)
    generator.generate(num_rows=5000, num_groups=30, num_cols_per_measure=50, output_name="test_large.csv")

    # 4. 極端集 (Extreme): 測試效能極限
    # 10,000 rows, 50 groups, 100 cols/measure
    # generator.generate(num_rows=10000, num_groups=50, num_cols_per_measure=100, output_name="test_extreme.csv")
