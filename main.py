# -*- coding: utf-8 -*-
from __future__ import annotations

import sys


def run():
    if "--self-test" in sys.argv:
        from rpt_tool.tests_core import self_test_core
        self_test_core()
        return

    import logging
    import matplotlib
    matplotlib.use("TkAgg")

    # 在非 Windows 平台沒有 Calibri 字型時，matplotlib 會重複印 findfont 警告；
    # 文字會自動 fallback 到預設字型，這裡只是壓掉噪音。
    logging.getLogger("matplotlib.font_manager").setLevel(logging.ERROR)

    from rpt_tool.bootstrap import main
    main()


if __name__ == "__main__":
    run()
