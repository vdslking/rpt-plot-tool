# -*- coding: utf-8 -*-
from __future__ import annotations

import pandas as pd

import tkinter as tk

from tkinter import filedialog, ttk, messagebox, colorchooser


def open_group_gui(parent, lot_wafer_df):
    assigned_rows = []

    win = tk.Toplevel(parent)
    win.title("設定 corr_lot / Wafer 的 GroupName")
    win.geometry("900x600")  # 稍微加寬以容納新按鈕
    win.grab_set()

    # ================= 左邊：corr_lot + wafer =================
    frame_left = tk.Frame(win)
    frame_left.pack(side=tk.LEFT, fill=tk.BOTH, expand=True, padx=10, pady=10)

    tk.Label(frame_left, text="選擇 corr_lot:").pack(anchor="w")
    corr_lot_var = tk.StringVar()
    corr_lot_values = sorted(lot_wafer_df['corr_lot'].astype(str).unique())
    combo_corr_lot = ttk.Combobox(frame_left, textvariable=corr_lot_var,
                                  values=corr_lot_values, state="readonly")
    combo_corr_lot.pack(fill=tk.X)

    tk.Label(frame_left, text="選擇 Wafer (可多選):").pack(anchor="w", pady=(10, 0))
    wafer_listbox = tk.Listbox(frame_left, selectmode=tk.MULTIPLE, height=18)
    wafer_listbox.pack(fill=tk.BOTH, expand=True)

    def on_corr_lot_change(event=None):
        sel_corr_lot = combo_corr_lot.get()
        wafer_listbox.delete(0, tk.END)
        if sel_corr_lot:
            wafers = (
                lot_wafer_df[lot_wafer_df['corr_lot'].astype(str) == str(sel_corr_lot)]['Wafer']
                .astype(str)
                .unique()
            )
            for w in wafers:
                wafer_listbox.insert(tk.END, w)

    combo_corr_lot.bind("<<ComboboxSelected>>", on_corr_lot_change)

    # ================= 右邊：GroupName + 已指定清單 =================
    frame_right = tk.Frame(win)
    frame_right.pack(side=tk.LEFT, fill=tk.BOTH, expand=True, padx=10, pady=10)

    tk.Label(frame_right, text="輸入 GroupName:").pack(anchor="w")
    group_var = tk.StringVar()
    entry_group = tk.Entry(frame_right, textvariable=group_var)
    entry_group.pack(fill=tk.X)

    tk.Label(frame_right, text="已指定的 corr_lot / Wafer / GroupName:").pack(anchor="w", pady=(10, 0))
    assigned_listbox = tk.Listbox(frame_right, selectmode=tk.EXTENDED, height=18)  # 支援選取多個
    assigned_listbox.pack(fill=tk.BOTH, expand=True)

    # ================= 底部按鈕與設定區 =================
    frame_bottom = tk.Frame(win)
    frame_bottom.pack(side=tk.BOTTOM, fill=tk.X, padx=10, pady=10)

    exclude_nan_var = tk.BooleanVar(value=True)
    chk_exclude_nan = tk.Checkbutton(
        frame_bottom,
        text="畫圖不畫Others (不屬於群組的Wafer)",
        variable=exclude_nan_var
    )
    chk_exclude_nan.pack(anchor="w", pady=5)

    frame_btn = tk.Frame(frame_bottom)
    frame_btn.pack(fill=tk.X)

    # === 功能函式 ===
    def add_mapping():
        sel_corr_lot = combo_corr_lot.get()
        group_name = entry_group.get().strip()

        if not sel_corr_lot:
            messagebox.showwarning("提醒", "請先選擇 corr_lot", parent=win)
            return
        if not group_name:
            messagebox.showwarning("提醒", "請先輸入 GroupName", parent=win)
            return

        sel_indices = wafer_listbox.curselection()
        if not sel_indices:
            if messagebox.askyesno("確認", "尚未選擇 Wafer，要將此 corr_lot 的全部 Wafer 指定為此 GroupName 嗎？", parent=win):
                wafers = lot_wafer_df[lot_wafer_df['corr_lot'].astype(str) == str(sel_corr_lot)]['Wafer'].astype(str).unique()
            else:
                return
        else:
            wafers = [wafer_listbox.get(i) for i in sel_indices]

        for w in wafers:
            try:
                wafer_int = int(w)
            except ValueError:
                wafer_int = w
            assigned_rows.append({"corr_lot": sel_corr_lot, "Wafer": wafer_int, "GroupName": group_name})
            assigned_listbox.insert(tk.END, f"corr_lot={sel_corr_lot}, Wafer={w}, Group={group_name}")

    def delete_mapping():
        sel_indices = assigned_listbox.curselection()
        if not sel_indices:
            messagebox.showwarning("提醒", "請先選擇要刪除的項目", parent=win)
            return
        for idx in reversed(sel_indices):
            assigned_listbox.delete(idx)
            del assigned_rows[idx]

    # ★★★ 新增：上移功能 ★★★
    def move_up():
        sel_indices = assigned_listbox.curselection()
        if not sel_indices:
            return
        for pos in sel_indices:
            if pos == 0:
                continue  # 已經在最上面了
            # 在 UI 列表上互換
            text = assigned_listbox.get(pos)
            assigned_listbox.delete(pos)
            assigned_listbox.insert(pos - 1, text)
            # 在後台資料列表互換
            assigned_rows[pos], assigned_rows[pos - 1] = assigned_rows[pos - 1], assigned_rows[pos]
            # 保持選取狀態跟著移動
            assigned_listbox.select_set(pos - 1)

    # ★★★ 新增：下移功能 ★★★
    def move_down():
        sel_indices = assigned_listbox.curselection()
        if not sel_indices:
            return
        # 下移必須從最下面的項目開始處理，避免 index 錯亂
        for pos in reversed(sel_indices):
            if pos == assigned_listbox.size() - 1:
                continue  # 已經在最下面了
            text = assigned_listbox.get(pos)
            assigned_listbox.delete(pos)
            assigned_listbox.insert(pos + 1, text)
            assigned_rows[pos], assigned_rows[pos + 1] = assigned_rows[pos + 1], assigned_rows[pos]
            assigned_listbox.select_set(pos + 1)

    def ungroup_all():
        sel_corr_lot = combo_corr_lot.get()
        if not sel_corr_lot:
            messagebox.showwarning("提醒", "請先選擇 corr_lot", parent=win)
            return
        wafers = lot_wafer_df[lot_wafer_df['corr_lot'].astype(str) == str(sel_corr_lot)]['Wafer'].astype(str).unique()
        if len(wafers) == 0:
            return

        for w in wafers:
            group_name = str(w)
            try:
                wafer_int = int(w)
            except ValueError:
                wafer_int = w
            assigned_rows.append({"corr_lot": sel_corr_lot, "Wafer": wafer_int, "GroupName": group_name})
            assigned_listbox.insert(tk.END, f"corr_lot={sel_corr_lot}, Wafer={w}, Group={group_name}")
        messagebox.showinfo("完成", f"已將 corr_lot={sel_corr_lot} 下所有 wafer 各自獨立成 group", parent=win)

    def load_from_csv():
        file_path = filedialog.askopenfilename(title="讀取已儲存的 expanded_group.csv",
                                               filetypes=[("CSV files", "*.csv"), ("All files", "*.*")], parent=win)
        if not file_path:
            return
        try:
            loaded_df = pd.read_csv(file_path)
        except Exception as e:
            messagebox.showerror("錯誤", f"讀取 CSV 失敗：\n{e}", parent=win)
            return

        assigned_rows.clear()
        assigned_listbox.delete(0, tk.END)

        for _, row in loaded_df.iterrows():
            corr_lot, wafer, group_name = str(row["corr_lot"]), row["Wafer"], str(row["GroupName"])
            try:
                wafer_int = int(wafer)
            except (ValueError, TypeError):
                wafer_int = wafer
            assigned_rows.append({"corr_lot": corr_lot, "Wafer": wafer_int, "GroupName": group_name})
            assigned_listbox.insert(tk.END, f"corr_lot={corr_lot}, Wafer={wafer}, Group={group_name}")
        messagebox.showinfo("完成", f"已載入：{file_path}", parent=win)

    def save_and_close():
        if not assigned_rows:
            if not messagebox.askyesno("確認", "尚未指定任何對應，確定要套用(或直接關閉)？", parent=win):
                return
            win.destroy()
            return

        if messagebox.askyesno("儲存設定", "是否要將此次的分組設定儲存為 CSV 供下次使用？", parent=win):
            file_path = filedialog.asksaveasfilename(title="儲存 expanded_group.csv",
                                                     defaultextension=".csv",
                                                     filetypes=[("CSV files", "*.csv"), ("All files", "*.*")],
                                                     parent=win)
            if file_path:
                pd.DataFrame(assigned_rows).to_csv(file_path, index=False, encoding='utf-8-sig')
                messagebox.showinfo("完成", f"已儲存：{file_path}", parent=win)
        win.destroy()

    # === 按鈕排版 (新增上移下移) ===
    btn_add = tk.Button(frame_btn, text="加入到對應列表", command=add_mapping, width=16)
    btn_add.grid(row=0, column=0, padx=5, pady=5)

    btn_delete = tk.Button(frame_btn, text="刪除選取項目", command=delete_mapping, width=16)
    btn_delete.grid(row=0, column=1, padx=5, pady=5)

    btn_move_up = tk.Button(frame_btn, text="▲ 上移", command=move_up, width=6)
    btn_move_up.grid(row=0, column=2, padx=5, pady=5)

    btn_move_down = tk.Button(frame_btn, text="▼ 下移", command=move_down, width=6)
    btn_move_down.grid(row=1, column=2, padx=5, pady=5)

    btn_ungroup = tk.Button(frame_btn, text="每片 wafer 獨立成 Group", command=ungroup_all, width=22)
    btn_ungroup.grid(row=1, column=0, padx=5, pady=5)

    btn_load = tk.Button(frame_btn, text="讀取已儲存的 CSV", command=load_from_csv, width=16)
    btn_load.grid(row=1, column=1, padx=5, pady=5)

    btn_save = tk.Button(frame_btn, text="套用並關閉 (儲存)", command=save_and_close, bg="lightgreen")
    btn_save.grid(row=2, column=0, columnspan=4, sticky="we", padx=5, pady=10)

    if corr_lot_values:
        combo_corr_lot.current(0)
        win.after(0, on_corr_lot_change)

    parent.wait_window(win)

    exclude_nan_bool = exclude_nan_var.get()
    if assigned_rows:
        return pd.DataFrame(assigned_rows), exclude_nan_bool
    else:
        return pd.DataFrame(columns=["corr_lot", "Wafer", "GroupName"]), exclude_nan_bool
