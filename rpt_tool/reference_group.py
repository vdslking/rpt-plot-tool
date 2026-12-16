# -*- coding: utf-8 -*-
"""Reference Group：讓 scatter 資料可減掉指定 reference lot/wafer 的 median，
並以 reference group 作為資料分組呈現。"""
from __future__ import annotations

from typing import Any, Dict, Optional, Tuple

import numpy as np
import pandas as pd

import tkinter as tk
from tkinter import filedialog, ttk, messagebox

# scatter 資料中代表一個 XY 公式配對的欄位
XY_SRC_COL = "xy_src"
# reference 分組顯示時使用的 hue 欄位
REF_HUE_COL = "_RefGroup"


def apply_reference_group(
    df: pd.DataFrame,
    groups: Dict[str, Dict[str, Any]],
    *,
    grouping_enabled: bool,
    refs: Dict[str, Optional[str]],
) -> Tuple[pd.DataFrame, Optional[str]]:
    """套用 reference group 到 scatter 待繪資料。

    Parameters
    ----------
    df : 待繪 scatter 資料（含 lot_wafer、x_plot、y_plot、xy_src）
    groups : {group_name: {"members": [lot_wafer...], "reference": lot_wafer|None}}
    grouping_enabled : True 時用 reference group 取代 GroupName 作為分組呈現
    refs : {"x": group_name|None, "y": group_name|None}；勾選的軸別會減掉
           該 group reference lot/wafer 的 median

    Returns
    -------
    (df_out, hue_col)：hue_col 為 None 表示維持原本分組邏輯。
    """
    refs = {axis: name for axis, name in (refs or {}).items() if name}
    if not groups or (not grouping_enabled and not refs):
        return df, None

    out = df
    hue_col: Optional[str] = None

    # ---- 分組呈現：members 的 GroupName 改以 group 名稱顯示 ----
    if grouping_enabled:
        member_to_group = {
            str(m): name
            for name, info in groups.items()
            for m in info.get("members", [])
        }
        if member_to_group:
            out = out.copy()
            out[REF_HUE_COL] = (
                out["lot_wafer"].astype(str).map(member_to_group)
                .fillna(out["GroupName"].astype(str))
            )
            hue_col = REF_HUE_COL

    # ---- X/Y 軸 median 減法 ----
    has_xy_src = XY_SRC_COL in out.columns
    for axis, group_name in refs.items():
        col = "x_plot" if axis == "x" else "y_plot"
        if col not in out.columns:
            continue
        info = groups.get(group_name) or {}
        reference = info.get("reference")
        if not reference:
            continue
        ref_str = str(reference)

        if out["lot_wafer"].astype(str).eq(ref_str).sum() == 0:
            print(f"[Reference Group] reference {ref_str} 不在目前資料中，"
                  f"{axis.upper()} 軸略過減 median")
            continue

        out = out.copy()
        if out[col].dtype != float:
            out[col] = out[col].astype(float)
        lw = out["lot_wafer"].astype(str)

        # reference wafer 自己的 median（每個 XY 公式配對各算一個）
        ref_mask = lw.eq(ref_str)
        if has_xy_src:
            med_by_xy = out.loc[ref_mask].groupby(XY_SRC_COL)[col].median()
            row_median = out[XY_SRC_COL].map(med_by_xy)
        else:
            row_median = pd.Series(
                out.loc[ref_mask, col].median(), index=out.index
            )

        # group 內所有成員（含 reference 本身）都減掉 reference median
        members = {str(m) for m in info.get("members", [])}
        member_mask = lw.isin(members) if members else ref_mask
        if not member_mask.any():
            member_mask = ref_mask

        out.loc[member_mask, col] = (
            out.loc[member_mask, col] - row_median.loc[member_mask]
        )

    return out, hue_col


class ReferenceMixin:
    """掛在 PlotApp 上的 Reference Group 功能（UI + 狀態）。"""

    def _ensure_ref_state(self):
        if not hasattr(self, "ref_groups"):
            self.ref_groups = {}
        if not hasattr(self, "ref_version"):
            self.ref_version = 0

    def _bump_ref_version(self):
        self._ensure_ref_state()
        self.ref_version += 1
        # reference 設定改變會影響 scatter cache key，清掉避免髒資料
        cache = getattr(self, "_scatter_cache", None)
        if cache is not None:
            cache.clear()
        self._update_ref_summary_label()

    def _update_ref_summary_label(self):
        label = getattr(self, "ref_summary_label", None)
        if label is None:
            return
        n = len(self.ref_groups)
        if n:
            with_ref = sum(1 for info in self.ref_groups.values() if info.get("reference"))
            text = f"{n} 組（{with_ref} 組已選 reference）"
            color = "black"
        else:
            text = "尚未設定"
            color = "gray"
        try:
            label.config(text=text, fg=color)
        except tk.TclError:
            pass

    def _ref_lot_wafer_values(self):
        df = self.df_output
        return sorted(
            df["lot_wafer"].astype(str).unique().tolist(),
            key=lambda s: tuple(
                int(p) if p.isdigit() else -1 for p in s.split("_", 1)[:1]
            ) if s.split("_", 1)[0].isdigit() else s,
        )

    def _ref_axis_enabled(self, axis: str) -> bool:
        var = self.ref_x_enabled_var if axis == "x" else self.ref_y_enabled_var
        return bool(var and var.get())

    def _ref_axis_group(self, axis: str) -> Optional[str]:
        var = self.ref_x_group_var if axis == "x" else self.ref_y_group_var
        return var.get() if var else None

    def _apply_reference_group(self, df: pd.DataFrame) -> Tuple[pd.DataFrame, Optional[str]]:
        """依 GUI 狀態套用 reference group（供 draw_plot 呼叫）。"""
        self._ensure_ref_state()
        refs = {}
        for axis in ("x", "y"):
            if self._ref_axis_enabled(axis):
                refs[axis] = self._ref_axis_group(axis)
        return apply_reference_group(
            df,
            self.ref_groups,
            grouping_enabled=bool(self.ref_group_enabled_var.get()),
            refs=refs,
        )

    def _refresh_ref_combos(self):
        names = sorted(self.ref_groups.keys())
        for combo in (getattr(self, "ref_x_combo", None),
                      getattr(self, "ref_y_combo", None)):
            if combo is not None:
                combo["values"] = names
        for var in (getattr(self, "ref_x_group_var", None),
                    getattr(self, "ref_y_group_var", None)):
            if var is not None and var.get() not in names:
                var.set(names[0] if names else "")

    def _ref_prune_after_reload(self):
        """資料重載後：移除已不存在的 lot/wafer 成員，必要時清除 reference。"""
        self._ensure_ref_state()
        valid = set(self._ref_lot_wafer_values())
        changed = False
        for name in list(self.ref_groups.keys()):
            info = self.ref_groups[name]
            members = [m for m in info.get("members", []) if str(m) in valid]
            reference = info.get("reference")
            if reference is not None and str(reference) not in valid:
                reference = None
                changed = True
            if not members and reference is None:
                del self.ref_groups[name]
                changed = True
                continue
            if members != info.get("members", []) or reference != info.get("reference"):
                info["members"] = members
                info["reference"] = reference
                changed = True
        if changed:
            self._bump_ref_version()
            if hasattr(self, "ref_x_group_var"):
                self._refresh_ref_combos()

    # ================= Reference Group 設定對話窗 =================
    def open_reference_group_window(self):
        self._ensure_ref_state()
        df = self.df_output
        if df is None or df.empty:
            messagebox.showwarning("提醒", "尚未載入資料，無法設定 Reference Group",
                                   parent=self.root)
            return

        all_pairs = self._ref_lot_wafer_values()
        groups = self.ref_groups

        win = tk.Toplevel(self.root)
        win.title("Reference Group 設定")
        win.geometry("900x560")
        win.grab_set()

        def current_lot_wafers():
            return sorted(df["lot_wafer"].astype(str).unique().tolist())

        # ---------- 左側：可用 lot/wafer ----------
        frame_left = tk.Frame(win)
        frame_left.pack(side=tk.LEFT, fill=tk.BOTH, padx=10, pady=10)

        tk.Label(frame_left, text="目前資料的 Lot/Wafer:").pack(anchor="w")
        avail_listbox = tk.Listbox(frame_left, selectmode=tk.MULTIPLE,
                                   height=24, width=28)
        avail_listbox.pack(fill=tk.BOTH, expand=True)

        def refresh_avail():
            avail_listbox.delete(0, tk.END)
            for lw in current_lot_wafers():
                avail_listbox.insert(tk.END, lw)

        refresh_avail()

        # ---------- 右側：groups tree ----------
        frame_right = tk.Frame(win)
        frame_right.pack(side=tk.LEFT, fill=tk.BOTH, expand=True, padx=(0, 10), pady=10)

        name_row = tk.Frame(frame_right)
        name_row.pack(fill=tk.X)
        tk.Label(name_row, text="Group 名稱:").pack(side=tk.LEFT)
        group_name_var = tk.StringVar()
        ttk.Entry(name_row, textvariable=group_name_var, width=24).pack(
            side=tk.LEFT, padx=(4, 8))
        tk.Button(name_row, text="新增 Group", command=lambda: add_group()).pack(side=tk.LEFT)

        tree = ttk.Treeview(
            frame_right,
            columns=("info",),
            show="tree headings",
            selectmode=tk.BROWSE,
            height=18,
        )
        tree.heading("#0", text="Reference Group / 成員")
        tree.heading("info", text="說明")
        tree.column("#0", width=300)
        tree.column("info", width=260, anchor="w")
        tree.pack(fill=tk.BOTH, expand=True, pady=(6, 4))

        def refresh_tree(select_iid=None):
            prev = select_iid or (tree.selection()[0] if tree.selection() else None)
            tree.delete(*tree.get_children())
            for name in sorted(groups.keys()):
                info = groups[name]
                gid = tree.insert("", tk.END, iid=f"g|{name}", text=name,
                                  values=(f"{len(info['members'])} 個成員",), open=True)
                ref = info.get("reference")
                if ref:
                    tree.insert(gid, tk.END, iid=f"ref|{name}",
                                text=f"★ Reference: {ref}", values=("<- 減掉此 wafer 的 median",))
                else:
                    tree.insert(gid, tk.END, iid=f"noreq|{name}",
                                text="(尚未設定 reference)", values=("請選成員按「設為 Reference」",))
                for m in info["members"]:
                    if str(m) == str(ref):
                        continue
                    tree.insert(gid, tk.END, iid=f"m|{name}|{m}", text=str(m), values=("成員",))
            if prev and tree.exists(prev):
                tree.selection_set(prev)

        def add_group():
            name = group_name_var.get().strip()
            if not name:
                messagebox.showwarning("提醒", "請輸入 Group 名稱", parent=win)
                return
            if name in groups:
                messagebox.showwarning("提醒", f"Group「{name}」已存在", parent=win)
                return
            groups[name] = {"members": [], "reference": None}
            group_name_var.set("")
            refresh_tree(f"g|{name}")

        def selected_group():
            sel = tree.selection()
            if not sel:
                return None
            iid = sel[0]
            parts = iid.split("|", 2)
            return parts[1] if len(parts) >= 2 and parts[0] in ("g", "ref", "noreq", "m") else None

        def add_selected_to_group():
            name = selected_group()
            if name is None:
                messagebox.showwarning("提醒", "請先在右側選擇一個 Group", parent=win)
                return
            sel = avail_listbox.curselection()
            if not sel:
                messagebox.showwarning("提醒", "請先在左側選擇 lot/wafer", parent=win)
                return
            members = groups[name]["members"]
            for i in sel:
                lw = avail_listbox.get(i)
                if lw not in members:
                    members.append(lw)
            refresh_tree(f"g|{name}")

        def remove_selected_member():
            sel = tree.selection()
            if not sel:
                return
            iid = sel[0]
            if iid.startswith("m|"):
                _, name, member = iid.split("|", 2)
                groups[name]["members"] = [
                    m for m in groups[name]["members"] if str(m) != member
                ]
                refresh_tree(f"g|{name}")
            elif iid.startswith("ref|"):
                name = iid.split("|", 1)[1]
                groups[name]["reference"] = None
                refresh_tree(f"g|{name}")

        def set_as_reference():
            sel = tree.selection()
            if not sel or not sel[0].startswith("m|"):
                messagebox.showwarning("提醒", "請選擇一個成員（非 Reference 列）", parent=win)
                return
            _, name, member = sel[0].split("|", 2)
            groups[name]["reference"] = member
            refresh_tree(f"ref|{name}")

        def delete_group():
            name = selected_group()
            if name is None:
                messagebox.showwarning("提醒", "請先選擇要刪除的 Group", parent=win)
                return
            del groups[name]
            refresh_tree()

        btn_row = tk.Frame(frame_right)
        btn_row.pack(fill=tk.X, pady=(2, 0))
        tk.Button(btn_row, text="加入選取 lot/wafer →", command=add_selected_to_group).pack(
            side=tk.LEFT, padx=(0, 4))
        tk.Button(btn_row, text="設為 Reference", command=set_as_reference).pack(
            side=tk.LEFT, padx=4)
        tk.Button(btn_row, text="移除選取項目", command=remove_selected_member).pack(
            side=tk.LEFT, padx=4)
        tk.Button(btn_row, text="刪除整個 Group", command=delete_group).pack(
            side=tk.LEFT, padx=4)

        # ---------- 底部：載入 / 儲存 / 套用 ----------
        frame_bottom = tk.Frame(win)
        frame_bottom.pack(side=tk.BOTTOM, fill=tk.X, padx=10, pady=8)

        def save_csv():
            if not groups:
                messagebox.showinfo("提醒", "目前沒有可儲存的 Reference Group", parent=win)
                return
            path = filedialog.asksaveasfilename(
                parent=win, title="儲存 Reference Group 設定",
                defaultextension=".csv",
                filetypes=[("CSV files", "*.csv"), ("All files", "*.*")])
            if not path:
                return
            rows = []
            for name, info in groups.items():
                for m in info["members"]:
                    rows.append({
                        "group": name,
                        "lot_wafer": m,
                        "is_reference": str(m) == str(info.get("reference")),
                    })
            pd.DataFrame(rows).to_csv(path, index=False, encoding="utf-8-sig")
            messagebox.showinfo("完成", f"已儲存：{path}", parent=win)

        def load_csv():
            path = filedialog.askopenfilename(
                parent=win, title="讀取 Reference Group 設定",
                filetypes=[("CSV files", "*.csv"), ("All files", "*.*")])
            if not path:
                return
            try:
                loaded = pd.read_csv(path, dtype=str).fillna("")
            except Exception as exc:
                messagebox.showerror("錯誤", f"讀取 CSV 失敗：\n{exc}", parent=win)
                return
            loaded_groups: Dict[str, Dict[str, Any]] = {}
            for _, row in loaded.iterrows():
                name = str(row.get("group", "")).strip()
                lw = str(row.get("lot_wafer", "")).strip()
                if not name or not lw:
                    continue
                info = loaded_groups.setdefault(name, {"members": [], "reference": None})
                if lw not in info["members"]:
                    info["members"].append(lw)
                if str(row.get("is_reference", "")).strip().lower() in ("true", "1", "yes"):
                    info["reference"] = lw
            groups.clear()
            groups.update(loaded_groups)
            refresh_tree()

        def apply_and_close():
            self._bump_ref_version()
            self._refresh_ref_combos()
            self.request_draw()
            win.destroy()

        tk.Button(frame_bottom, text="讀取 CSV", command=load_csv).pack(side=tk.LEFT, padx=(0, 6))
        tk.Button(frame_bottom, text="儲存 CSV", command=save_csv).pack(side=tk.LEFT, padx=(0, 6))
        tk.Button(frame_bottom, text="套用並關閉", bg="lightgreen",
                  command=apply_and_close).pack(side=tk.RIGHT)

        refresh_tree()
