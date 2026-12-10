"""Kiểm thử phần không cần CSDL của export_false_alarms.py (giải mã ảnh, đặt tên, manifest, SQL, ghi file).

    python -m pytest apps/ai-vision/tests/test_export_false_alarms.py -q
"""
import base64
import csv
import io
import sys
from datetime import date, datetime
from pathlib import Path

import pytest
from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src"))

from export_false_alarms import (build_query, decode_snapshot, export_rows, image_stem,  # noqa: E402
                                 main, manifest_row, parse_day)


def _jpeg_bytes():
    buf = io.BytesIO()
    Image.new("RGB", (8, 8), (200, 80, 20)).save(buf, format="JPEG")
    return buf.getvalue()


JPEG = _jpeg_bytes()
B64 = base64.b64encode(JPEG).decode("ascii")


def test_decode_plain_and_data_url():
    assert decode_snapshot(B64) == JPEG
    assert decode_snapshot("data:image/jpeg;base64," + B64) == JPEG
    assert decode_snapshot("DATA:image/jpeg;base64," + B64) == JPEG


def test_decode_tolerates_whitespace_and_missing_padding():
    wrapped = "\n".join(B64[i:i + 76] for i in range(0, len(B64), 76))
    assert decode_snapshot("  " + wrapped + "\r\n") == JPEG
    assert decode_snapshot(B64.rstrip("=")) == JPEG
    assert decode_snapshot(B64.encode("ascii")) == JPEG


@pytest.mark.parametrize("bad", [None, "", "   ", "data:image/jpeg;base64", "not base64 !!",
                                 base64.b64encode(b"\x89PNG\r\n\x1a\n....").decode()])
def test_decode_rejects_invalid(bad):
    assert decode_snapshot(bad) is None


def test_image_stem():
    t = datetime(2026, 12, 5, 14, 30, 12)
    assert image_stem(123, "PI-01", t) == "fa_20261205_143012_PI-01_123"
    assert image_stem(7, "../tram 2/x", t) == "fa_20261205_143012_tram-2-x_7"
    assert image_stem(8, None, "2026-12-05 14:30:12") == "fa_2026-12-05-14-30-12_unknown_8"


def test_manifest_row():
    alert = {"AlertId": 5, "DeviceId": "PI-01", "AlertTime": datetime(2026, 12, 5, 8, 0, 0),
             "AlertType": "Fire", "Severity": "High", "AiResult": 1, "ConfidenceScore": 91.5,
             "ResolvedAt": None, "ResolutionNote": "đèn đỏ\nphản chiếu"}
    row = manifest_row(alert, "fa_x_5")
    assert row["alert_id"] == 5
    assert row["alert_time"] == "2026-12-05 08:00:00"
    assert row["ai_result"] == 1
    assert row["confidence"] == "91.50"
    assert row["resolved_at"] == ""
    assert row["note"] == "đèn đỏ phản chiếu"
    assert row["image"] == "images/fa_x_5.jpg" and row["label"] == "labels/fa_x_5.txt"

    row = manifest_row({"AlertId": 6, "AiResult": None, "ConfidenceScore": None}, "s")
    assert row["ai_result"] == "" and row["confidence"] == ""


def test_build_query_filters():
    sql, params = build_query()
    assert "Resolution = 'FalseAlarm'" in sql and params == []
    assert "AiResult = 1" not in sql

    sql, params = build_query(date(2026, 11, 1), date(2026, 11, 30), ai_only=True)
    assert params == [datetime(2026, 11, 1), datetime(2026, 12, 1)]   # --to tính trọn ngày
    assert sql.count("%s") == 2 and "AiResult = 1" in sql


def test_parse_day():
    assert parse_day("2026-12-01") == date(2026, 12, 1)
    with pytest.raises(Exception):
        parse_day("01/12/2026")


def test_export_rows_writes_images_labels_manifest(tmp_path):
    rows = [
        {"AlertId": 1, "DeviceId": "PI-01", "AlertTime": datetime(2026, 12, 1, 9, 0, 0),
         "AlertType": "Fire", "Severity": "High", "SnapshotBase64": "data:image/jpeg;base64," + B64,
         "AiResult": 1, "ConfidenceScore": 88.0},
        {"AlertId": 2, "DeviceId": "PI-02", "AlertTime": datetime(2026, 12, 2, 9, 0, 0),
         "AlertType": "Smoke", "Severity": "Medium", "SnapshotBase64": "hỏng"},
    ]
    written, skipped = export_rows(iter(rows), tmp_path / "out")
    assert (written, skipped) == (1, 1)

    imgs = list((tmp_path / "out" / "images").glob("*.jpg"))
    lbls = list((tmp_path / "out" / "labels").glob("*.txt"))
    assert [p.stem for p in imgs] == [p.stem for p in lbls] == ["fa_20261201_090000_PI-01_1"]
    assert imgs[0].read_bytes() == JPEG
    assert lbls[0].read_text() == ""

    with open(tmp_path / "out" / "manifest.csv", encoding="utf-8") as f:
        rows_out = list(csv.DictReader(f))
    assert len(rows_out) == 1 and rows_out[0]["alert_id"] == "1" and rows_out[0]["confidence"] == "88.00"


def test_main_requires_password_env(monkeypatch, capsys):
    monkeypatch.delenv("SMARTFIRE_TEST_NO_SUCH_VAR", raising=False)
    with pytest.raises(SystemExit):
        main(["--password-env", "SMARTFIRE_TEST_NO_SUCH_VAR"])
    assert "SMARTFIRE_TEST_NO_SUCH_VAR" in capsys.readouterr().err


def test_main_rejects_reversed_dates(monkeypatch):
    monkeypatch.setenv("SMARTFIRE_TEST_PWD", "x")
    with pytest.raises(SystemExit):
        main(["--password-env", "SMARTFIRE_TEST_PWD", "--from", "2026-12-02", "--to", "2026-12-01"])
