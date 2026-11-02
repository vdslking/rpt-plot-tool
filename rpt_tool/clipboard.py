# -*- coding: utf-8 -*-
from __future__ import annotations

import io
import platform

from tkinter import filedialog, ttk, messagebox, colorchooser

import matplotlib.pyplot as plt

from PIL import Image

try:
    import win32clipboard
except ImportError:
    win32clipboard = None


def copy_fig_to_clipboard_windows(fig: plt.Figure, dpi: int = 100) -> None:
    if platform.system() != "Windows" or not win32clipboard:
        messagebox.showwarning("不支援", "目前僅支援 Windows + pywin32")
        return
    buf = io.BytesIO()
    fig.savefig(buf, format="png", dpi=dpi)
    buf.seek(0)
    with Image.open(buf) as im:
        im_rgb = im.convert("RGB").copy()
    buf.close()

    bmp_buf = io.BytesIO()
    im_rgb.save(bmp_buf, "BMP")
    data = bmp_buf.getvalue()[14:]  # 去掉 BMP header (14 bytes)
    bmp_buf.close()

    try:
        win32clipboard.OpenClipboard()
        try:
            win32clipboard.EmptyClipboard()
            win32clipboard.SetClipboardData(win32clipboard.CF_DIB, data)
        finally:
            win32clipboard.CloseClipboard()
    except Exception as e:
        messagebox.showerror("錯誤", f"複製到剪貼簿失敗：{e}")
