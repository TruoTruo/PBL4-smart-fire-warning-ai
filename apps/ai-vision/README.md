# AI – Nhận diện lửa và khói (YOLOv11n)

Phần này gồm mô hình đang chạy trên Raspberry Pi 5 và bộ công cụ huấn luyện, đánh giá, kiểm tra dữ liệu.
Mọi lệnh bên dưới chạy trong thư mục `apps/ai-vision`.

## 1. Mô hình đang dùng: `best.pt`

File trọng số không đưa lên Git (5,2 MB, xem `.gitignore`). Tải từ thư mục Drive của nhóm
`training/Cấu hình code train AI/best.pt`, rồi chép vào:

- `apps/ai-vision/models/best.pt` để chạy các script đánh giá;
- cạnh `apps/iot-edge/main_iot.py` trên Pi để chạy hệ thống.

Thông tin đọc trực tiếp từ file (`python src/model_info.py models/best.pt`):

| Thông số | Giá trị |
|---|---|
| Kiến trúc | YOLOv11n (`yolo11n.yaml`), khởi tạo từ trọng số COCO `yolo11n.pt` |
| Lớp | `0 = smoke` (khói), `1 = fire` (lửa) |
| Huấn luyện | 100 epoch, ảnh 320 × 320, batch 16, optimizer `auto` (lr0 0,01, momentum 0,937, weight decay 0,0005) |
| Thư viện | Ultralytics 8.4.143, huấn luyện ngày 16/10/2026 trên máy Windows của nhóm (GPU, khoảng 4,5 giờ) |
| Kết quả tập val (ảnh 320, epoch tốt nhất 99) | Precision 75,76 % · Recall 64,27 % · mAP50 71,75 % · mAP50-95 41,02 % |

Kết quả gốc của lần huấn luyện này (do Ultralytics ghi ra) nằm trong `results/yolo11n_100_epochs/`:
`args.yaml` (toàn bộ tham số), `results.csv` (số liệu từng epoch), `results.png`, ma trận nhầm lẫn, các đường
P, R, F1, PR và ảnh dự đoán mẫu trên tập val.

Trên Pi, mô hình chạy ở ảnh 416 × 416 (`main_iot.py`). Muốn có số đo đúng cỡ ảnh đang chạy, dùng
`src/evaluate.py --imgsz 416` (mục 4).

## 2. Dữ liệu: bộ D-Fire

| | |
|---|---|
| Nguồn | D-Fire, bản đã chia train/val/test trên Kaggle: <https://www.kaggle.com/datasets/sayedgamal99/smoke-fire-detection-yolo> |
| Giấy phép | CC0 (dùng tự do) |
| Số ảnh | 21.527 = 14.122 train / 3.099 val / 4.306 test |
| Thành phần | 1.164 ảnh chỉ có lửa, 5.867 chỉ có khói, 4.658 có cả hai, 9.838 ảnh nền (không có lửa/khói) |
| Số khung bao | 14.692 lửa, 11.865 khói (cả bộ) |
| Trích dẫn | P. V. A. B. de Venâncio, A. C. Lisboa, A. V. Barbosa, "An automatic fire detection system based on deep convolutional neural networks for low-power, resource-constrained devices", *Neural Computing and Applications*, 34(18), 15349–15368, 2022. DOI 10.1007/s00521-022-07467-z |

Tải bộ dữ liệu rồi giải nén vào `datasets/d-fire/` sao cho có `datasets/d-fire/data/train/images`,
`.../labels`, tương tự cho `val`, `test`. Đường dẫn khai báo trong `config/data.yaml`.

### So sánh với bài báo

E. H. Alkhammash, "A Comparative Analysis of YOLOv9, YOLOv10, YOLOv11 for Smoke and Fire Detection",
*Fire*, 8(1), 26, 2025. DOI 10.3390/fire8010026 – <https://www.mdpi.com/2571-6255/8/1/26>.

Bài báo dùng hai bộ dữ liệu. Chỉ so với kết quả trên **D-Fire** (Bảng 7 của bài báo), vì `best.pt` huấn luyện
trên D-Fire:

| 100 epoch | Precision | Recall | mAP50 | mAP50-95 |
|---|:-:|:-:|:-:|:-:|
| YOLOv11n – bài báo, D-Fire | 77,2 | 71,8 | 78,0 | 45,8 |
| YOLOv11n – nhóm (`best.pt`, val, ảnh 320) | 75,76 | 64,27 | 71,75 | 41,02 |

Khác biệt chính:
- Ảnh huấn luyện: nhóm dùng 320 để chạy kịp trên Pi 5; cấu hình huấn luyện của bài báo (Bảng 5) dùng 640.
- Cách chia tập val: bài báo dùng 1.723 ảnh, bản Kaggle 3.099 ảnh. Tập test thì giống nhau (4.306 ảnh).

Kết quả YOLOv11n 0,803 / 0,758 / 0,825 / 0,515 trong Bảng 4 của bài báo là trên bộ **Smoke and Fire** (ảnh
cháy rừng), không dùng để so với `best.pt`.

## 3. Cài đặt

```bash
cd apps/ai-vision
python -m venv .venv
source .venv/bin/activate        # Windows: .venv\Scripts\activate
pip install -r requirements.txt
```

## 4. Bộ công cụ

| Script | Chức năng | Lệnh ví dụ |
|---|---|---|
| `src/check_leakage.py` | Kiểm tra rò rỉ dữ liệu giữa train / val / test: trùng tên gốc (bảng băm) và gần trùng nội dung (dHash 64 bit, cả ảnh lật ngang, Hamming ≤ 5). Có thể ghi danh sách ảnh test đã loại ảnh trùng | `python src/check_leakage.py --write-clean` |
| `src/train.py` | Huấn luyện YOLOv11n. Cấu hình `best` (mặc định) lặp lại đúng lần chạy ra `best.pt` theo `results/yolo11n_100_epochs/args.yaml`; cấu hình `bai_bao` là lần chạy theo bài báo (ảnh 640, SGD); cấu hình `pi416` giống `best` nhưng ảnh 416 (mục 5). `--export ncnn/onnx` xuất mô hình ngay sau khi huấn luyện, cùng cỡ ảnh | `python src/train.py --cau-hinh pi416 --export ncnn` |
| `src/train_paper_config.py` | Bản gốc `train.py` của nhóm (thư mục Drive `training/Cấu hình code train AI`), giữ nguyên từng ký tự. Đường dẫn `data` trỏ tới máy huấn luyện của nhóm, chạy ở máy khác thì sửa dòng này hoặc dùng `src/train.py --cau-hinh bai_bao` | `python src/train_paper_config.py` |
| `src/evaluate.py` | Bộ đánh giá: ma trận IoU (NumPy), ghép khung tham lam, AP ở 10 ngưỡng IoU, mAP50, mAP50-95, P, R; ma trận nhầm lẫn ở ngưỡng 0,25 và 0,7 (ngưỡng Pi dùng). `--compare` chạy thêm `model.val()` của Ultralytics để đối chiếu | `python src/evaluate.py --split test --imgsz 416 --compare` |
| `src/visualize.py` | Lưới ảnh đối chiếu: hàng trên nhãn thật, hàng dưới dự đoán | `python src/visualize.py --n 8` |
| `src/model_info.py` | In cấu hình huấn luyện và kết quả lưu trong file trọng số | `python src/model_info.py models/best.pt` |
| `src/export_false_alarms.py` | Lấy ảnh bằng chứng của các cảnh báo cán bộ ghi là báo nhầm (`FalseAlarm`) từ MySQL, ghi thành ảnh âm (nhãn rỗng) cho YOLO (mục 5b) | `python src/export_false_alarms.py --from 2026-11-01 --ai-only` |
| `src/metrics.py`, `src/dhash.py`, `src/common.py` | Các hàm dùng chung: IoU, ghép khung, AP, dHash, Hamming, đọc nhãn YOLO | |
| `tests/test_metrics.py` | Kiểm thử các hàm trên bằng dữ liệu tự tạo | `python -m pytest tests -q` |

Kết quả các script được ghi vào `runs/` (không đưa lên Git).

Đánh giá trên tập test đã làm sạch:

```bash
python src/check_leakage.py --write-clean
python src/evaluate.py --data runs/leakage/data_clean.yaml --split test --imgsz 416
```

## 5. Huấn luyện lại ở 416×416

`best.pt` hiện tại huấn luyện ở ảnh 320 nhưng Pi đưa ảnh 416 vào YOLO (`YOLO_IMGSZ = 416` trong
`main_iot.py`). Cấu hình `pi416` của `src/train.py` giữ nguyên mọi tham số của `best` (yolo11n.pt, 100 epoch,
batch 16, optimizer auto, seed 0), chỉ đổi ảnh thành 416 và tên thư mục kết quả, để so sánh được với `best.pt`.

Cần có: bộ D-Fire ở `datasets/d-fire/` (mục 2; tải thủ công trên trang Kaggle, hoặc dùng Kaggle API với
`kaggle.json` của chính mình, không đưa file này lên Git), khoảng 5 GB trống cho dữ liệu, môi trường Python và
kết quả.

### Lệnh

```bash
cd apps/ai-vision
python src/train.py --cau-hinh pi416 --export ncnn --export onnx              # máy có GPU NVIDIA
python src/train.py --cau-hinh pi416 --device mps --workers 4 --export ncnn   # Mac Apple Silicon
python src/train.py --cau-hinh pi416 --model models/best.pt --epochs 30 --export ncnn   # tinh chỉnh tiếp từ best.pt
```

Kết quả nằm ở `runs/detect/fire_detection_project/yolo11n_416_100_epochs/`: `weights/best.pt`,
`weights/best_ncnn_model/` (đầu vào cố định 1 × 3 × 416 × 416), `weights/best.onnx`, cùng `args.yaml`,
`results.csv` và các đồ thị như `results/yolo11n_100_epochs/`. Nếu thư mục đã có, Ultralytics tạo
`yolo11n_416_100_epochs2`, ...; lệnh in đường dẫn thật ở cuối. Bị ngắt giữa chừng thì chạy tiếp bằng
`yolo train resume model=runs/detect/fire_detection_project/yolo11n_416_100_epochs/weights/last.pt`.

Chạy thử trước khi chạy thật (1 epoch, 2 % tập train, vài phút):
`python src/train.py --cau-hinh pi416 --epochs 1 --fraction 0.02 --device mps --export ncnn`.

### Google Colab (GPU)

Runtime → Change runtime type → T4 GPU, rồi chạy từng ô:

```bash
!git clone <địa chỉ repo của nhóm> pbl4 && cd pbl4/apps/ai-vision && pip install -q -r requirements.txt
# Dữ liệu: tải file zip D-Fire từ Kaggle lên Google Drive một lần, rồi giải nén vào ổ của Colab (nhanh hơn đọc thẳng từ Drive)
from google.colab import drive; drive.mount('/content/drive')
!mkdir -p pbl4/apps/ai-vision/datasets/d-fire && unzip -q "/content/drive/MyDrive/<file zip D-Fire>.zip" -d pbl4/apps/ai-vision/datasets/d-fire
!ls pbl4/apps/ai-vision/datasets/d-fire/data          # phải thấy train  val  test
# Ghi kết quả thẳng vào Drive để không mất khi Colab ngắt kết nối
!mkdir -p /content/drive/MyDrive/pbl4_runs && ln -sfn /content/drive/MyDrive/pbl4_runs pbl4/apps/ai-vision/runs
!cd pbl4/apps/ai-vision && python src/train.py --cau-hinh pi416 --export ncnn --export onnx
```

Nếu zip giải nén ra thêm một cấp thư mục, sửa `path` trong `config/data.yaml` cho khớp. Khi Colab ngắt kết nối:
mount lại Drive, tạo lại symlink `runs`, rồi dùng lệnh `yolo train resume ...` ở trên.

### Thời gian dự kiến (100 epoch, 14.122 ảnh train, 3.099 ảnh val)

| Máy | Ước lượng | Ghi chú |
|---|---|---|
| Máy Windows GPU của nhóm | khoảng 5–8 giờ | lần chạy ở ảnh 320 mất khoảng 4,5 giờ; ảnh 416 có số điểm ảnh gấp khoảng 1,7 lần |
| Google Colab T4 | khoảng 4–6 giờ | bản miễn phí có thể ngắt giữa chừng: ghi `runs` vào Drive và resume |
| MacBook M1 Pro (MPS) | khoảng 12–18 giờ | đo được khoảng 2,8 vòng lặp/giây ở batch 16, ảnh 416, trên dữ liệu nhỏ có ảnh nhẹ hơn D-Fire; máy phải cắm sạc, không cho ngủ |
| Tinh chỉnh 30 epoch từ `best.pt` | khoảng 30 % thời gian các dòng trên | nhanh hơn nhưng không còn là lần huấn luyện lặp lại được từ đầu như `best` |

### Kiểm tra rồi đưa lên Pi

```bash
W=runs/detect/fire_detection_project/yolo11n_416_100_epochs/weights
python src/model_info.py $W/best.pt                                   # imgsz phải là 416
python src/evaluate.py --model $W/best.pt --split test --imgsz 416 --out runs/eval_416
python src/evaluate.py --model models/best.pt --split test --imgsz 416 --out runs/eval_320   # mô hình cũ, cùng cỡ ảnh
```

Chỉ thay mô hình trên Pi khi mAP50 và Recall ở ảnh 416 tốt hơn mô hình cũ. Chép sang Pi, giữ bản cũ để quay lại:

```bash
scp $W/best.pt pi@<ip-pi>:<thư mục chứa main_iot.py>/best_416.pt
scp -r $W/best_ncnn_model pi@<ip-pi>:<thư mục chứa main_iot.py>/best_416_ncnn_model
```

Những chỗ cần xem trong `apps/iot-edge/main_iot.py` (`LOP_LUA`, `CONF_RAT_CAO` nằm ở `fire_logic.py`):
- `MODEL_PATH`: trỏ tới `best_416.pt`, hoặc thư mục `best_416_ncnn_model` nếu dùng NCNN (trên Pi cần
  `pip install ncnn`). Tên thư mục NCNN phải kết thúc bằng `_ncnn_model` thì Ultralytics mới nhận ra.
- `YOLO_IMGSZ = 416`: giữ nguyên. Bản NCNN chỉ nhận đúng cỡ 416, không đổi số này nữa.
- `LOP_LUA`: giữ nguyên, mô hình mới vẫn là `0 = smoke`, `1 = fire`.
- `YOLO_CONF = 0.7` và `CONF_RAT_CAO = 85`: mô hình mới cho độ tin cậy khác mô hình cũ. Xem ma trận nhầm lẫn
  ở ngưỡng 0,7 do `evaluate.py` in ra, rồi chỉnh nếu báo động bỏ sót hoặc báo nhầm nhiều hơn.

## 5b. Đưa ảnh báo nhầm vào tập huấn luyện

Khi cán bộ ghi phiếu sự cố (hoặc đóng sự cố) là **báo nhầm**, cảnh báo đó có `AlertHistory.Resolution = 'FalseAlarm'`
và thường kèm ảnh bằng chứng do Pi chụp. Các ảnh này là đúng những cảnh mô hình hay nhầm ở nơi lắp đặt thật
(đèn, áo đỏ/cam, ánh nắng...), nên đưa vào tập train dưới dạng **ảnh âm** (ảnh nền: file nhãn rỗng, không có
khung lửa/khói) để mô hình bớt báo nhầm.

### Xuất ảnh

```bash
cd apps/ai-vision
pip install PyMySQL                      # gói không bắt buộc, đã ghi trong requirements.txt
read -s MYSQL_PWD && export MYSQL_PWD    # mật khẩu root MySQL, không gõ trên dòng lệnh
python src/export_false_alarms.py --host 127.0.0.1 --port 3307 --from 2026-11-01 --to 2026-12-31 --ai-only
```

Kết quả ở `datasets/false_alarms/` (không đưa lên Git):

```
datasets/false_alarms/
├── images/fa_20261205_143012_PI-01_123.jpg   # fa_<giờ cảnh báo>_<trạm>_<AlertId>
├── labels/fa_20261205_143012_PI-01_123.txt   # rỗng
└── manifest.csv   # alert_id, device_id, alert_time, alert_type, severity, ai_result, confidence, resolved_at, note
```

- `--ai-only`: chỉ lấy cảnh báo mà YOLO đã báo có lửa (`EnvironmentLogs.AiResult = 1`). Cảnh báo báo nhầm chỉ do
  cảm biến (nhiệt, MQ-2) thì ảnh không giúp gì cho mô hình.
- `--password-env TEN_BIEN`: đọc mật khẩu từ biến môi trường khác (mặc định `MYSQL_PWD`).
- Chạy lại sẽ ghi đè ảnh trùng tên và viết lại `manifest.csv` theo khoảng ngày mới. Ảnh của lần chạy trước (khoảng ngày khác) vẫn nằm trong `images/`; muốn chỉ dùng khoảng ngày mới thì xoá thư mục `--out` trước khi chạy.

**Xem lại từng ảnh trước khi dùng**: nhãn rỗng nghĩa là "trong ảnh không có lửa, không có khói". Ảnh có lửa/khói
thật (bật lửa, nến, khói thuốc...) mà vẫn bị ghi báo nhầm thì xoá cả ảnh và file nhãn, hoặc gán nhãn bằng tay.
Nên giữ số ảnh âm ở mức vài phần trăm tập train (D-Fire đã có sẵn ảnh không lửa/khói).

### Huấn luyện lại

Tạo `config/data_negatives.yaml` (chép từ `config/data.yaml`, chỉ đổi dòng `train` thành danh sách;
đường dẫn tính theo `path`, tức `datasets/d-fire`):

```yaml
path: ../datasets/d-fire
train:
  - data/train/images
  - ../false_alarms/images        # Ultralytics tự tìm nhãn ở ../false_alarms/labels
val: data/val/images
test: data/test/images
names: ["smoke", "fire"]
```

```bash
python src/train.py --cau-hinh pi416 --data config/data_negatives.yaml --export ncnn
# hoặc tinh chỉnh tiếp từ mô hình đang dùng, nhanh hơn:
python src/train.py --cau-hinh pi416 --data config/data_negatives.yaml --model models/best.pt --epochs 30 --export ncnn
```

Tập val/test giữ nguyên D-Fire để so được với `best.pt`. Đánh giá thêm riêng trên ảnh báo nhầm bằng cách đếm số ảnh
mô hình mới còn phát hiện lửa ở ngưỡng 0,7, ví dụ
`yolo predict model=<best.pt mới> source=datasets/false_alarms/images imgsz=416 conf=0.7`.
`check_leakage.py` dùng với `config/data.yaml` gốc (chỉ nhận `train` là một thư mục).
Kiểm tra trên Pi như mục 5 trước khi thay mô hình.

## 6. Cấu trúc thư mục

```
ai-vision/
├── config/data.yaml      # khai báo dataset D-Fire, 2 lớp smoke/fire
├── results/              # kết quả gốc lần huấn luyện best.pt (args.yaml, results.csv, đồ thị)
├── datasets/             # dữ liệu (không commit)
├── models/               # best.pt (không commit)
├── src/                  # các script ở mục 4
├── tests/                # kiểm thử
└── runs/                 # kết quả chạy (không commit)
```

## 7. Hướng phát triển

- Xuất NCNN để tăng tốc trên Pi: `yolo export model=models/best.pt format=ncnn imgsz=416`, rồi trỏ `MODEL_PATH`
  trong `main_iot.py` tới thư mục `best_ncnn_model`.
- Huấn luyện lại ở ảnh 416 để cỡ ảnh lúc huấn luyện và lúc chạy giống nhau: đã có sẵn lệnh, xem mục 5.
- Bổ sung ảnh tự chụp trong phòng, ban đêm và các vật dễ nhầm (đèn, áo đỏ/cam) vào tập huấn luyện.
