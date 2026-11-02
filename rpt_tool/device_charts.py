# -*- coding: utf-8 -*-
from __future__ import annotations

import re
import numpy as np
import pandas as pd
import tkinter as tk
from tkinter import ttk, filedialog, messagebox
from matplotlib.figure import Figure
from matplotlib.backends.backend_tkagg import (
    FigureCanvasTkAgg,
    NavigationToolbar2Tk,
)
from .clipboard import copy_fig_to_clipboard_windows


class DeviceChartMixin:
    def _pnum_to_float(self, s: str) -> float:
        if not s:
            return np.nan
        t = str(s).strip().lower()
        t = re.sub(r"v$", "", t)
        if t.startswith("p"):
            t = "0." + t[1:]
        elif "p" in t:
            t = t.replace("p", ".")
        try:
            return float(t)
        except ValueError:
            return np.nan

    def _parse_pnum_to_float(self, val_str: str) -> float:
        return self._pnum_to_float(val_str)

    def _parse_sram_col(self, col: str):
        if not isinstance(col, str):
            return None
        parts = [p.strip() for p in col.strip().split("_") if p.strip()]
        if len(parts) < 3:
            return None
        cell_idx = None
        for idx, tok in enumerate(parts):
            if len(tok) == 10 and tok.upper().startswith("FFC") and tok.isalnum():
                cell_idx = idx
                break
        if cell_idx is None or cell_idx == 0 or cell_idx + 1 >= len(parts):
            return None

        cell_code = parts[cell_idx]
        v_tok = parts[cell_idx + 1]
        v_val = self._pnum_to_float(v_tok)
        if np.isnan(v_val):
            return None

        prefix_tokens = parts[:cell_idx]
        suffix_tokens = parts[cell_idx + 2 :]
        nodes = {"PG1", "PG2", "PD1", "PD2", "PL1", "PL2"}
        transistor = "CELL"
        item_tokens = []
        for tok in prefix_tokens:
            if tok.upper() in nodes:
                transistor = tok.upper()
            else:
                item_tokens.append(tok)
        for tok in suffix_tokens:
            if tok.upper() in nodes and transistor == "CELL":
                transistor = tok.upper()
            else:
                item_tokens.append(tok)

        item_name = "_".join(item_tokens) if item_tokens else prefix_tokens[0]
        return {
            "col": col,
            "mode": "SRAM",
            "item": item_name,
            "np_type": transistor,
            "fin": cell_code,
            "length": "SRAM",
            "device": cell_code,
            "vcc": float(v_val),
            "vcc_label": f"{v_val:g}V",
        }

    def _parse_thru_vcc_col(self, col: str):
        if not isinstance(col, str):
            return None
        sram_info = self._parse_sram_col(col)
        if sram_info is not None:
            return sram_info

        parts = [p.strip() for p in col.strip().split("_") if p.strip()]
        if len(parts) < 3:
            return None

        raw_item = parts[0]
        m_item = re.match(r"^(Cinv|Cginv|Vtl|Vts|IOND|ION|IOFD|IOF|ILD|IgD|JgD)([NP])?$", raw_item, re.IGNORECASE)
        if not m_item:
            return None
        base_item = m_item.group(1)
        np_type = (m_item.group(2) or "").upper()

        fin_val = ""
        len_val = ""
        vcc_val = np.nan
        device_val = ""

        for tok in parts[1:]:
            tl = tok.lower()
            if tl == "fp":
                continue
            m_fin = re.match(r"^fin(\d+)$", tl)
            if m_fin:
                fin_val = m_fin.group(1)
                continue
            if re.match(r"^\d*p\d+v$", tl):
                vcc_val = self._pnum_to_float(tl[:-1])
                continue
            if tl in ("ud", "od") and np.isnan(vcc_val):
                vcc_val = -0.1 if tl == "ud" else 0.1
                continue
            if re.match(r"^(ncap|pcap)", tl):
                if not np_type:
                    np_type = "N" if tl.startswith("ncap") else "P"
                suffix_dev = tok[4:]
                if suffix_dev:
                    device_val = suffix_dev
                continue
            if tok in ("uL", "L", "R", "H", "IO", "uLVT", "LVT", "RVT", "HVT"):
                device_val = tok
                if tok.upper() == "IO" and np.isnan(vcc_val):
                    vcc_val = 1.8
                continue
            if re.match(r"^\d*p\d+$", tl) and not len_val:
                fv = self._pnum_to_float(tl)
                len_val = f"{fv:g}" if not np.isnan(fv) else tok
                continue

        if np.isnan(vcc_val) or not fin_val:
            return None

        return {
            "col": col,
            "mode": "NORMAL",
            "item": base_item,
            "np_type": np_type or "ALL",
            "fin": fin_val,
            "length": len_val or "ALL",
            "device": device_val or "STD",
            "vcc": float(vcc_val),
            "vcc_label": f"{vcc_val:g}V",
        }

    def open_thru_vcc_window(self):
        if self.df_output is None or self.df_output.empty:
            messagebox.showwarning("警告", "請先載入資料後再開啟 Thru Vcc 分析。")
            return

        parsed_rows = []
        for c in self.df_output.columns:
            info = self._parse_thru_vcc_col(str(c))
            if info:
                parsed_rows.append(info)

        if not parsed_rows:
            messagebox.showinfo("提示", "資料中找不到符合 Thru Vcc 或 SRAM Vcc 格式的欄位。")
            return

        meta_df = pd.DataFrame(parsed_rows)
        hue_col = (
            self.plot_state.hue_col
            if self.plot_state.hue_col in self.df_output.columns
            else ("GroupName" if "GroupName" in self.df_output.columns else None)
        )
        if not hue_col:
            messagebox.showerror("錯誤", "找不到群組分類欄位 (如 GroupName)。")
            return

        hue_order = self.plot_state.hue_order or list(dict.fromkeys(self.df_output[hue_col].dropna().tolist()))
        color_dict = dict(self.plot_state.color_dict or {})

        win = tk.Toplevel(self.root)
        win.title("Thru Vcc 分析")
        win.geometry("1280x950")

        top_frame = tk.Frame(win)
        top_frame.pack(fill=tk.X, padx=8, pady=4)

        has_sram = (meta_df["mode"] == "SRAM").any()
        sram_var = tk.BooleanVar(value=bool(has_sram and (meta_df["mode"] == "NORMAL").sum() == 0))
        tk.Checkbutton(top_frame, text="SRAM Mode", variable=sram_var).pack(side=tk.LEFT, padx=6)

        np_var = tk.StringVar()
        fin_var = tk.StringVar()
        len_var = tk.StringVar()
        dev_var = tk.StringVar()

        for lbl, var in [("N/P / Node:", np_var), ("Fin / Cell:", fin_var), ("Length:", len_var), ("Device:", dev_var)]:
            tk.Label(top_frame, text=lbl).pack(side=tk.LEFT, padx=(6, 2))
            cb = ttk.Combobox(top_frame, textvariable=var, state="readonly", width=12)
            cb.pack(side=tk.LEFT, padx=2)
            if lbl.startswith("N/P"):
                np_cb = cb
            elif lbl.startswith("Fin"):
                fin_cb = cb
            elif lbl.startswith("Len"):
                len_cb = cb
            else:
                dev_cb = cb

        item_frame = tk.LabelFrame(win, text="勾選項目")
        item_frame.pack(fill=tk.X, padx=8, pady=2)
        item_vars = {}

        paned = ttk.PanedWindow(win, orient=tk.VERTICAL)
        paned.pack(fill=tk.BOTH, expand=True, padx=8, pady=4)

        fig_frame = tk.Frame(paned)
        paned.add(fig_frame, weight=3)
        fig = Figure(figsize=(11, 5.5), dpi=100)
        canvas = FigureCanvasTkAgg(fig, master=fig_frame)
        canvas.get_tk_widget().pack(fill=tk.BOTH, expand=True)
        toolbar = NavigationToolbar2Tk(canvas, fig_frame)
        toolbar.update()

        tbl_frame = tk.LabelFrame(paned, text="統計摘要")
        paned.add(tbl_frame, weight=1)
        cols = ("Item", "Group", "Vcc", "N", "Median", "Mean", "Std")
        tree = ttk.Treeview(tbl_frame, columns=cols, show="headings", height=6)
        for c in cols:
            tree.heading(c, text=c)
            tree.column(c, width=110, anchor="center")
        tree.pack(fill=tk.BOTH, expand=True, padx=4, pady=4)

        def refresh_cascading(*_):
            mode_str = "SRAM" if sram_var.get() else "NORMAL"
            sub = meta_df[meta_df["mode"] == mode_str]
            if sub.empty:
                sub = meta_df

            np_choices = sorted(sub["np_type"].unique().tolist())
            np_cb["values"] = np_choices
            if np_var.get() not in np_choices:
                np_var.set(np_choices[0] if np_choices else "")
            sub = sub[sub["np_type"] == np_var.get()]

            fin_choices = sorted(sub["fin"].unique().tolist())
            fin_cb["values"] = fin_choices
            if fin_var.get() not in fin_choices:
                fin_var.set(fin_choices[0] if fin_choices else "")
            sub = sub[sub["fin"] == fin_var.get()]

            len_choices = sorted(sub["length"].unique().tolist())
            len_cb["values"] = len_choices
            if len_var.get() not in len_choices:
                len_var.set(len_choices[0] if len_choices else "")
            sub = sub[sub["length"] == len_var.get()]

            dev_choices = sorted(sub["device"].unique().tolist())
            dev_cb["values"] = dev_choices
            if dev_var.get() not in dev_choices:
                dev_var.set(dev_choices[0] if dev_choices else "")
            sub = sub[sub["device"] == dev_var.get()]

            for child in item_frame.winfo_children():
                child.destroy()
            item_vars.clear()
            for it in sorted(sub["item"].unique().tolist()):
                v = tk.BooleanVar(value=True)
                item_vars[it] = v
                tk.Checkbutton(item_frame, text=it, variable=v, command=draw_plots).pack(side=tk.LEFT, padx=6)

            draw_plots()

        def draw_plots(*_):
            fig.clear()
            for item in tree.get_children():
                tree.delete(item)

            mode_str = "SRAM" if sram_var.get() else "NORMAL"
            sub = meta_df[
                (meta_df["mode"] == mode_str)
                & (meta_df["np_type"] == np_var.get())
                & (meta_df["fin"] == fin_var.get())
                & (meta_df["length"] == len_var.get())
                & (meta_df["device"] == dev_var.get())
            ]
            active_items = [it for it, v in item_vars.items() if v.get()]
            sub = sub[sub["item"].isin(active_items)]

            if sub.empty or not active_items:
                ax = fig.add_subplot(111)
                ax.text(0.5, 0.5, "無符合條件的 Thru Vcc 資料", ha="center", va="center")
                ax.axis("off")
                canvas.draw_idle()
                return

            n_plots = len(active_items)
            ncols = min(3, n_plots)
            nrows = int(np.ceil(n_plots / ncols))
            axes = fig.subplots(nrows, ncols, squeeze=False)

            for idx, it_name in enumerate(active_items):
                r_i, c_i = divmod(idx, ncols)
                ax = axes[r_i][c_i]
                it_sub = sub[sub["item"] == it_name].sort_values("vcc")
                for g in hue_order:
                    gdf = self.df_output[self.df_output[hue_col] == g]
                    if gdf.empty:
                        continue
                    xs, ys = [], []
                    for _, mrow in it_sub.iterrows():
                        s = pd.to_numeric(gdf[mrow["col"]], errors="coerce").dropna()
                        if s.empty:
                            continue
                        med = float(s.median())
                        xs.append(float(mrow["vcc"]))
                        ys.append(med)
                        tree.insert(
                            "",
                            tk.END,
                            values=(
                                it_name,
                                str(g),
                                f"{mrow['vcc']:g}",
                                int(len(s)),
                                f"{med:.4g}",
                                f"{float(s.mean()):.4g}",
                                f"{float(s.std()):.4g}" if len(s) > 1 else "0",
                            ),
                        )
                    if xs:
                        ax.plot(xs, ys, marker="o", linewidth=1.6, label=str(g), color=color_dict.get(g, None))
                ax.set_title(it_name, fontsize=10, fontweight="bold")
                ax.set_xlabel("Vcc (V)", fontsize=9)
                ax.grid(True, linestyle="--", alpha=0.5)
                handles, _ = ax.get_legend_handles_labels()
                if handles:
                    ax.legend(fontsize=8)

            for idx in range(n_plots, nrows * ncols):
                r_i, c_i = divmod(idx, ncols)
                axes[r_i][c_i].set_visible(False)

            fig.suptitle(
                f"Thru Vcc - {np_var.get()} | Fin={fin_var.get()} | L={len_var.get()} | {dev_var.get()}",
                fontsize=12,
                fontweight="bold",
            )
            fig.tight_layout()
            canvas.draw_idle()

        sram_var.trace_add("write", refresh_cascading)
        for cb in (np_cb, fin_cb, len_cb, dev_cb):
            cb.bind("<<ComboboxSelected>>", refresh_cascading)

        tk.Button(top_frame, text="重繪", command=draw_plots, bg="#e0f0ff").pack(side=tk.LEFT, padx=6)
        tk.Button(
            top_frame,
            text="複製圖片",
            command=lambda: copy_fig_to_clipboard_windows(fig),
        ).pack(side=tk.LEFT, padx=4)

        refresh_cascading()

    def _parse_nde_col(self, col: str):
        if not isinstance(col, str):
            return None
        parts = [p.strip() for p in col.strip().split("_") if p.strip()]
        if len(parts) == 11:
            dtype, w_s, l_s, cat, sa, ndeya, ndeyb, ndexa, ndexb, raw_tk, opv = parts
            return {
                "col": col,
                "nde_mode": "MVNDE",
                "dtype": dtype,
                "W": w_s,
                "L": l_s,
                "Fin_or_Cat": cat,
                "SA": sa,
                "NDEYA": ndeya,
                "NDEYB": ndeyb,
                "NDEXA": ndexa,
                "NDEXB": ndexb,
                "testkey_type": "MV",
                "drain_pad": "STD",
                "raw_testkey": raw_tk,
                "opV": opv,
            }
        elif len(parts) == 13:
            dtype, w_s, l_s, fin, sa, ndeya, ndeyb, ndexa, ndexb, tk_type, drain_pad, raw_tk, opv = parts
            return {
                "col": col,
                "nde_mode": "LVNDE",
                "dtype": dtype,
                "W": w_s,
                "L": l_s,
                "Fin_or_Cat": fin,
                "SA": sa,
                "NDEYA": ndeya,
                "NDEYB": ndeyb,
                "NDEXA": ndexa,
                "NDEXB": ndexb,
                "testkey_type": tk_type,
                "drain_pad": drain_pad,
                "raw_testkey": raw_tk,
                "opV": opv,
            }
        return None

    def open_nde_plot_window(self):
        if self.df_output is None or self.df_output.empty:
            messagebox.showwarning("警告", "請先載入資料後再開啟 NDE 圖表。")
            return

        parsed = []
        for c in self.df_output.columns:
            info = self._parse_nde_col(str(c))
            if info:
                parsed.append(info)

        if not parsed:
            messagebox.showinfo("提示", "目前資料中未偵測到符合 NDE (11 或 13 段底線命名) 的欄位。")
            return

        nde_df = pd.DataFrame(parsed)
        hue_col = (
            self.plot_state.hue_col
            if self.plot_state.hue_col in self.df_output.columns
            else ("GroupName" if "GroupName" in self.df_output.columns else None)
        )
        if not hue_col:
            messagebox.showerror("錯誤", "找不到群組分類欄位 (如 GroupName)。")
            return

        hue_order = self.plot_state.hue_order or list(dict.fromkeys(self.df_output[hue_col].dropna().tolist()))
        color_dict = dict(self.plot_state.color_dict or {})

        win = tk.Toplevel(self.root)
        win.title("NDE 分析 (留空 1 個參數作為 X 軸)")
        win.geometry("1100x900")

        ctrl = tk.LabelFrame(win, text="篩選條件 (SA / NDEYA / NDEYB / NDEXA / NDEXB / opV 請留空其中 1 個作為 X 軸)")
        ctrl.pack(fill=tk.X, padx=8, pady=4)

        fixed_keys = ["nde_mode", "dtype", "W", "L", "Fin_or_Cat"]
        sweep_keys = ["SA", "NDEYA", "NDEYB", "NDEXA", "NDEXB", "opV"]
        vars_map = {}

        for idx, k in enumerate(fixed_keys):
            tk.Label(ctrl, text=f"{k}:").grid(row=0, column=idx * 2, sticky="e", padx=2, pady=2)
            vals = sorted(nde_df[k].unique().tolist())
            v = tk.StringVar(value=vals[0] if vals else "")
            vars_map[k] = v
            ttk.Combobox(ctrl, textvariable=v, values=vals, state="readonly", width=10).grid(
                row=0, column=idx * 2 + 1, sticky="w", padx=2, pady=2
            )

        for idx, k in enumerate(sweep_keys):
            tk.Label(ctrl, text=f"{k}:").grid(row=1, column=idx * 2, sticky="e", padx=2, pady=2)
            vals = [""] + sorted(nde_df[k].unique().tolist())
            default_val = "" if idx == 0 else (vals[1] if len(vals) > 1 else "")
            v = tk.StringVar(value=default_val)
            vars_map[k] = v
            ttk.Combobox(ctrl, textvariable=v, values=vals, width=10).grid(
                row=1, column=idx * 2 + 1, sticky="w", padx=2, pady=2
            )

        fig = Figure(figsize=(10, 6), dpi=100)
        canvas = FigureCanvasTkAgg(fig, master=win)
        canvas.get_tk_widget().pack(fill=tk.BOTH, expand=True, padx=8, pady=4)
        toolbar = NavigationToolbar2Tk(canvas, win)
        toolbar.update()

        def draw_nde():
            blank_keys = [k for k in sweep_keys if not vars_map[k].get().strip()]
            if len(blank_keys) != 1:
                messagebox.showwarning("提示", "請在 SA, NDEYA, NDEYB, NDEXA, NDEXB, opV 中「剛好留空 1 個」作為 X 軸！")
                return
            x_key = blank_keys[0]
            sub = nde_df.copy()
            for k in fixed_keys + [sk for sk in sweep_keys if sk != x_key]:
                val = vars_map[k].get().strip()
                if val:
                    sub = sub[sub[k] == val]

            fig.clear()
            ax = fig.add_subplot(111)
            if sub.empty:
                ax.text(0.5, 0.5, "無符合條件的 NDE 欄位", ha="center", va="center")
                ax.axis("off")
                canvas.draw_idle()
                return

            sub = sub.copy()
            sub["_x_num"] = sub[x_key].apply(self._pnum_to_float)
            sub = sub.sort_values("_x_num")

            for g in hue_order:
                gdf = self.df_output[self.df_output[hue_col] == g]
                if gdf.empty:
                    continue
                xs, ys = [], []
                for _, r in sub.iterrows():
                    s = pd.to_numeric(gdf[r["col"]], errors="coerce").dropna()
                    if s.empty:
                        continue
                    xs.append(r["_x_num"] if not np.isnan(r["_x_num"]) else str(r[x_key]))
                    ys.append(float(s.median()))
                if xs:
                    ax.plot(xs, ys, marker="o", linewidth=1.6, label=str(g), color=color_dict.get(g, None))

            ax.set_xlabel(x_key, fontsize=10, fontweight="bold")
            ax.set_ylabel(vars_map["dtype"].get(), fontsize=10, fontweight="bold")
            ax.set_title(f"NDE Trend vs. {x_key}", fontsize=12, fontweight="bold")
            ax.grid(True, linestyle="--", alpha=0.5)
            handles, _ = ax.get_legend_handles_labels()
            if handles:
                ax.legend()
            fig.tight_layout()
            canvas.draw_idle()

        tk.Button(ctrl, text="繪製 NDE 圖", command=draw_nde, bg="#e0f0ff").grid(row=0, column=12, rowspan=2, padx=8)
        draw_nde()
