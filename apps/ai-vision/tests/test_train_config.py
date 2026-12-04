"""Kiểm thử cấu hình huấn luyện trong src/train.py (không cần Ultralytics).

    python -m pytest apps/ai-vision/tests -q
"""
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src"))

from train import CAU_HINH, lap_tham_so  # noqa: E402


def test_pi416_giong_best_tru_co_anh_va_ten():
    best, pi = CAU_HINH["best"], CAU_HINH["pi416"]
    assert best["imgsz"] == 320 and pi["imgsz"] == 416
    assert pi["name"] != best["name"]
    khac = {k for k in best if best[k] != pi.get(k)}
    assert khac == {"imgsz", "name"}


def test_lap_tham_so_ghi_de_va_thu_muc_runs():
    ts = lap_tham_so("pi416", epochs=1, batch=8)
    assert ts["epochs"] == 1 and ts["batch"] == 8 and ts["imgsz"] == 416
    assert ts["project"] == "runs/detect/fire_detection_project"
    assert CAU_HINH["pi416"]["epochs"] == 100   # không sửa cấu hình gốc
    assert lap_tham_so("best", imgsz=416)["imgsz"] == 416


def test_lap_tham_so_tu_choi_co_anh_khong_chia_het_32():
    with pytest.raises(SystemExit):
        lap_tham_so("best", imgsz=400)
