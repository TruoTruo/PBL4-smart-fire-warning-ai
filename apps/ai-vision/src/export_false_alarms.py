"""Xuất ảnh bằng chứng của các cảnh báo bị đánh dấu "báo nhầm" để huấn luyện lại YOLO.

Lấy từ bảng AlertHistory các cảnh báo có Resolution = 'FalseAlarm' (cán bộ ghi phiếu sự cố là báo nhầm,
hoặc đóng sự cố là báo nhầm) và có ảnh SnapshotBase64. Mỗi ảnh ghi thành:
    <out>/images/<tên>.jpg     ảnh JPEG giải mã từ Base64
    <out>/labels/<tên>.txt     file nhãn YOLO RỖNG (ảnh nền / ảnh âm: không có lửa, không có khói)
    <out>/manifest.csv         alert_id, device_id, alert_time, alert_type, severity, ai_result, confidence, ...

Mật khẩu MySQL đọc từ biến môi trường (mặc định MYSQL_PWD), không nhận trên dòng lệnh:
    export MYSQL_PWD=...           # hoặc: read -s MYSQL_PWD && export MYSQL_PWD
    python src/export_false_alarms.py --from 2026-11-01 --to 2026-12-31
    python src/export_false_alarms.py --host 127.0.0.1 --port 3307 --ai-only --out datasets/false_alarms

Cần gói PyMySQL (pip install PyMySQL), chỉ nạp khi thật sự kết nối CSDL.
"""
import argparse
import base64
import binascii
import csv
import os
import re
import sys
from datetime import datetime, timedelta
from pathlib import Path

JPEG_MAGIC = b"\xff\xd8\xff"
MANIFEST_FIELDS = ["alert_id", "device_id", "alert_time", "alert_type", "severity",
                   "ai_result", "confidence", "resolved_at", "note", "image", "label"]


def decode_snapshot(text):
    """Base64 (có hoặc không có tiền tố `data:image/jpeg;base64,`) -> bytes JPEG; không hợp lệ thì None."""
    if not text:
        return None
    if isinstance(text, (bytes, bytearray)):
        text = bytes(text).decode("ascii", errors="ignore")
    text = text.strip()
    if text[:5].lower() == "data:":
        comma = text.find(",")
        if comma < 0:
            return None
        text = text[comma + 1:]
    text = re.sub(r"\s+", "", text)
    if not text:
        return None
    text += "=" * (-len(text) % 4)   # một số bộ mã hoá bỏ dấu '=' cuối
    try:
        data = base64.b64decode(text, validate=True)
    except (binascii.Error, ValueError):
        return None
    return data if data.startswith(JPEG_MAGIC) else None


def safe_part(value):
    """Chuỗi an toàn để đặt tên file: chỉ chữ, số, '-', '_'."""
    s = re.sub(r"[^A-Za-z0-9_-]+", "-", str(value or "")).strip("-")
    return s or "unknown"


def image_stem(alert_id, device_id, alert_time):
    """Tên file (không đuôi), sắp được theo thời gian: fa_20261205_143012_PI-01_123."""
    if isinstance(alert_time, datetime):
        stamp = alert_time.strftime("%Y%m%d_%H%M%S")
    else:
        stamp = safe_part(alert_time)
    return f"fa_{stamp}_{safe_part(device_id)}_{int(alert_id)}"


def _fmt_time(value):
    if isinstance(value, datetime):
        return value.strftime("%Y-%m-%d %H:%M:%S")
    return "" if value is None else str(value)


def manifest_row(alert, stem):
    """Một dòng manifest.csv từ một dòng truy vấn (dict) và tên file đã đặt."""
    confidence = alert.get("ConfidenceScore")
    ai_result = alert.get("AiResult")
    return {
        "alert_id": int(alert["AlertId"]),
        "device_id": alert.get("DeviceId") or "",
        "alert_time": _fmt_time(alert.get("AlertTime")),
        "alert_type": alert.get("AlertType") or "",
        "severity": alert.get("Severity") or "",
        "ai_result": "" if ai_result is None else int(bool(ai_result)),
        "confidence": "" if confidence is None else f"{float(confidence):.2f}",
        "resolved_at": _fmt_time(alert.get("ResolvedAt")),
        "note": (alert.get("ResolutionNote") or "").replace("\r", " ").replace("\n", " "),
        "image": f"images/{stem}.jpg",
        "label": f"labels/{stem}.txt",
    }


def parse_day(text):
    """'YYYY-MM-DD' -> date (dùng cho argparse)."""
    try:
        return datetime.strptime(text, "%Y-%m-%d").date()
    except ValueError:
        raise argparse.ArgumentTypeError(f"ngày phải có dạng YYYY-MM-DD (nhận {text!r})")


def build_query(day_from=None, day_to=None, ai_only=False):
    """Câu SQL + tham số. `day_to` tính trọn ngày (AlertTime < day_to + 1 ngày)."""
    sql = """
        SELECT a.AlertId, a.DeviceId, a.AlertTime, a.AlertType, a.Severity,
               a.ResolutionNote, a.ResolvedAt, a.SnapshotBase64,
               l.AiResult, l.ConfidenceScore
        FROM AlertHistory a
        LEFT JOIN EnvironmentLogs l ON l.LogId = a.LogId
        WHERE a.Resolution = 'FalseAlarm'
          AND a.SnapshotBase64 IS NOT NULL AND a.SnapshotBase64 <> ''"""
    params = []
    if day_from:
        sql += "\n          AND a.AlertTime >= %s"
        params.append(datetime.combine(day_from, datetime.min.time()))
    if day_to:
        sql += "\n          AND a.AlertTime < %s"
        params.append(datetime.combine(day_to + timedelta(days=1), datetime.min.time()))
    if ai_only:
        sql += "\n          AND l.AiResult = 1"
    sql += "\n        ORDER BY a.AlertTime, a.AlertId"
    return sql, params


def export_rows(rows, out_dir):
    """Ghi ảnh + nhãn rỗng + manifest.csv từ các dòng (dict). Trả về (số ảnh ghi được, số ảnh lỗi)."""
    out_dir = Path(out_dir)
    img_dir, lbl_dir = out_dir / "images", out_dir / "labels"
    img_dir.mkdir(parents=True, exist_ok=True)
    lbl_dir.mkdir(parents=True, exist_ok=True)

    written, skipped = 0, 0
    with open(out_dir / "manifest.csv", "w", newline="", encoding="utf-8") as f:
        writer = csv.DictWriter(f, fieldnames=MANIFEST_FIELDS)
        writer.writeheader()
        for alert in rows:
            data = decode_snapshot(alert.get("SnapshotBase64"))
            if data is None:
                skipped += 1
                print(f"Bỏ qua cảnh báo {alert.get('AlertId')}: ảnh không phải JPEG Base64 hợp lệ", file=sys.stderr)
                continue
            stem = image_stem(alert["AlertId"], alert.get("DeviceId"), alert.get("AlertTime"))
            (img_dir / f"{stem}.jpg").write_bytes(data)
            (lbl_dir / f"{stem}.txt").write_text("", encoding="utf-8")   # ảnh âm: không có khung nào
            writer.writerow(manifest_row(alert, stem))
            written += 1
    return written, skipped


def fetch_rows(args, password):
    """Đọc các cảnh báo báo nhầm từ MySQL (từng dòng, không nạp hết ảnh vào bộ nhớ một lúc)."""
    try:
        import pymysql
        import pymysql.cursors
    except ImportError:
        raise SystemExit("Thiếu PyMySQL: pip install PyMySQL")

    sql, params = build_query(args.day_from, args.day_to, args.ai_only)
    conn = pymysql.connect(host=args.host, port=args.port, user=args.user, password=password,
                           database=args.database, charset="utf8mb4",
                           cursorclass=pymysql.cursors.SSDictCursor, connect_timeout=10)
    try:
        with conn.cursor() as cur:
            cur.execute(sql, params)
            for row in cur:
                yield row
    finally:
        conn.close()


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=3307, help="3307 = cổng MySQL của infra/docker-compose.yml")
    ap.add_argument("--user", default="root")
    ap.add_argument("--password-env", default="MYSQL_PWD",
                    help="tên biến môi trường chứa mật khẩu MySQL (mặc định MYSQL_PWD)")
    ap.add_argument("--database", default="SmartFireDB")
    ap.add_argument("--from", dest="day_from", type=parse_day, help="từ ngày (YYYY-MM-DD, tính cả ngày này)")
    ap.add_argument("--to", dest="day_to", type=parse_day, help="đến ngày (YYYY-MM-DD, tính cả ngày này)")
    ap.add_argument("--ai-only", action="store_true",
                    help="chỉ lấy cảnh báo mà YOLO đã báo có lửa (AiResult = 1), bỏ cảnh báo chỉ do cảm biến")
    ap.add_argument("--out", default="datasets/false_alarms", help="thư mục ghi images/, labels/, manifest.csv")
    args = ap.parse_args(argv)

    if args.day_from and args.day_to and args.day_from > args.day_to:
        ap.error("--from phải trước hoặc bằng --to")
    password = os.environ.get(args.password_env)
    if password is None:
        ap.error(f"chưa đặt biến môi trường {args.password_env} (mật khẩu MySQL)")

    written, skipped = export_rows(fetch_rows(args, password), args.out)
    print(f"Đã ghi {written} ảnh báo nhầm vào {Path(args.out).resolve()}"
          + (f", bỏ qua {skipped} ảnh lỗi" if skipped else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
