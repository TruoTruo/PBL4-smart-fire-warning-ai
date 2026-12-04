"""Huấn luyện YOLOv11n phát hiện khói / lửa trên bộ D-Fire.

Ba cấu hình:

  best     Lần chạy fire_detection_project/yolo11n_100_epochs, tạo ra best.pt đang chạy trên Pi.
           Tham số lấy đúng từ args.yaml của lần chạy (results/yolo11n_100_epochs/args.yaml):
           yolo11n.pt, 100 epoch, ảnh 320, batch 16, optimizer auto, seed 0.
  bai_bao  Lần chạy fire_detection_paper_replication_true/yolov11n_paper_config, theo Bảng 5
           của bài báo Alkhammash (Fire 2025, 8(1), 26): ảnh 640, SGD, momentum 0.8.
           Cùng tham số với src/train_paper_config.py (bản gốc train.py của nhóm).
  pi416    Giống `best` nhưng ảnh 416 × 416, đúng cỡ ảnh main_iot.py đưa vào YOLO trên Pi.
           Kết quả ở runs/detect/fire_detection_project/yolo11n_416_100_epochs.

Ví dụ:
    python src/train.py                              # lặp lại lần huấn luyện của best.pt
    python src/train.py --cau-hinh bai_bao           # cấu hình theo bài báo
    python src/train.py --cau-hinh pi416 --export ncnn   # huấn luyện ở 416 rồi xuất NCNN cho Pi
    python src/train.py --device cpu --epochs 1 --fraction 0.02   # chạy thử nhanh
"""
import argparse
import sys
from pathlib import Path

from common import load_data_yaml, write_resolved_yaml

CAU_HINH = {
    "best": dict(
        epochs=100, imgsz=320, batch=16, optimizer="auto",
        lr0=0.01, lrf=0.01, momentum=0.937, weight_decay=0.0005,
        warmup_epochs=3.0, warmup_bias_lr=0.1, amp=True, seed=0, deterministic=True,
        project="fire_detection_project", name="yolo11n_100_epochs",
    ),
    "bai_bao": dict(
        epochs=100, imgsz=640, batch=16, optimizer="SGD",
        lr0=0.01, momentum=0.8,
        weight_decay=0.005,   # giữ như train.py của nhóm; Bảng 5 bài báo ghi 0.0005
        warmup_epochs=3.0, warmup_bias_lr=0.1, amp=True,
        project="fire_detection_paper_replication_true", name="yolov11n_paper_config",
    ),
}
CAU_HINH["pi416"] = dict(CAU_HINH["best"], imgsz=416, name="yolo11n_416_100_epochs")

DINH_DANG_XUAT = ("ncnn", "onnx")


def lap_tham_so(cau_hinh, epochs=None, imgsz=None, batch=None):
    """Tham số đưa vào model.train(): cấu hình gốc + các giá trị ghi đè từ dòng lệnh."""
    tham_so = dict(CAU_HINH[cau_hinh])
    for khoa, gia_tri in (("epochs", epochs), ("imgsz", imgsz), ("batch", batch)):
        if gia_tri:
            tham_so[khoa] = gia_tri
    if tham_so["imgsz"] % 32:
        raise SystemExit(f"--imgsz phải là bội số của 32 (nhận {tham_so['imgsz']})")
    tham_so["project"] = f"runs/detect/{tham_so['project']}"
    return tham_so


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--cau-hinh", choices=sorted(CAU_HINH), default="best")
    ap.add_argument("--data", default="config/data.yaml")
    ap.add_argument("--device", default="0", help="0 = GPU đầu tiên, cpu, mps (Mac Apple Silicon)")
    ap.add_argument("--workers", type=int, default=2)
    ap.add_argument("--epochs", type=int, help="ghi đè số epoch của cấu hình")
    ap.add_argument("--model", default="yolo11n.pt",
                    help="trọng số khởi đầu: yolo11n.pt (COCO, mặc định) hoặc models/best.pt để tinh chỉnh tiếp")
    ap.add_argument("--imgsz", type=int, help="ghi đè cỡ ảnh của cấu hình (bội số của 32)")
    ap.add_argument("--batch", type=int, help="ghi đè batch của cấu hình (-1 = tự chọn theo bộ nhớ GPU)")
    ap.add_argument("--fraction", type=float, default=1.0, help="chỉ dùng một phần tập train (chạy thử)")
    ap.add_argument("--export", choices=DINH_DANG_XUAT, action="append", default=[],
                    help="xuất best.pt sau khi huấn luyện, cùng cỡ ảnh huấn luyện (lặp lại được)")
    args = ap.parse_args()

    tham_so = lap_tham_so(args.cau_hinh, args.epochs, args.imgsz, args.batch)

    from ultralytics import YOLO

    # data.yaml có `path` tương đối -> đổi sang đường dẫn tuyệt đối trước khi đưa cho Ultralytics
    data_yaml = write_resolved_yaml(load_data_yaml(args.data), tham_so["project"])

    # Ultralytics 8.4 tự thêm runs/detect/ trước `project` tương đối -> đưa đường dẫn tuyệt đối
    tham_so["project"] = str(Path(tham_so["project"]).resolve())
    model = YOLO(args.model)
    model.train(data=str(data_yaml), device=args.device, workers=args.workers,
                fraction=args.fraction, **tham_so)
    best = model.trainer.best
    print("Trọng số tốt nhất:", best)
    for dinh_dang in args.export:
        # NCNN cần gói ncnn + pnnx, ONNX cần onnx: Ultralytics tự cài khi thiếu
        duong_dan = YOLO(str(best)).export(format=dinh_dang, imgsz=tham_so["imgsz"])
        print(f"Đã xuất {dinh_dang} (ảnh {tham_so['imgsz']}):", duong_dan)
    return 0


if __name__ == "__main__":
    sys.exit(main())
