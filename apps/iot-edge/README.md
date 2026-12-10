# IoT & Phần cứng Edge (Raspberry Pi 5)

Chương trình `main_iot.py` chạy trên Raspberry Pi 5:

- đọc camera USB, nhận diện lửa và khói bằng mô hình **YOLOv11n** (`best.pt`, 2 lớp: `0 = smoke`, `1 = fire`);
- đọc cảm biến DHT11 (nhiệt độ, độ ẩm) và MQ-2 (khói);
- hợp nhất 3 tín hiệu lửa / khói / nhiệt thành mức cảnh báo 0 – 1 – 2, bật còi ở mức 2;
- gửi kết quả qua MQTT và phát luồng video có khung nhận diện tại `http://<IP-Pi>:5000/video_feed`.

Mỗi việc chạy ở một luồng riêng: đọc camera, YOLO, đọc DHT11, máy chủ video (Flask), và đọc ADC của MQ-2 nếu
có ADS1115 (mục 1.1). Vòng lặp chính đọc chân DO của MQ-2, đánh giá mức cảnh báo, điều khiển còi và gửi MQTT.

Logic cảnh báo (hàm thuần, không đụng phần cứng) và các ngưỡng nằm ở `fire_logic.py`, `main_iot.py` import vào.
Nhờ vậy kiểm thử được trên máy thường, không cần Pi (mục 7).

## 1. Đấu nối

| Thiết bị | Chân trên Pi 5 | Ghi chú |
|---|---|---|
| DHT11 (DATA) | **GPIO17** | VCC 3,3 V, nối thẳng |
| MQ-2 (DO, ngõ ra số) | **GPIO27** | **Active-low**: mức 0 = có khói. MQ-2 chạy 5 V nên DO đi qua mạch chuyển mức TXS0108E (B1 → A1) trước khi vào GPIO27 |
| Còi active buzzer (I/O) | **GPIO22** | **Active-low**: ghi 0 = kêu, 1 = tắt |
| Camera | USB, thiết bị số 0 (`/dev/video0`) | Đọc qua V4L2, MJPG 640 × 480 |

| ADS1115 *(không bắt buộc)* | SDA **GPIO2** (chân 3), SCL **GPIO3** (chân 5) | Đọc ngõ ra AO của MQ-2 để đo % khói, xem 1.1 |

Sơ đồ chi tiết (nguồn, GND, chân OE của TXS0108E): `src/hardware_sensors/pin guide.txt`.

### 1.1. Đo % khói bằng ADS1115 (không bắt buộc)

Chân DO của MQ-2 chỉ báo có/không. Muốn biết nồng độ khói (lưu vào cột `EnvironmentLogs.SmokeLevel`), đọc chân AO
qua ADC 16 bit ADS1115 (I2C). Không lắp hoặc không bật thì chương trình chạy y như cũ (chỉ chân DO, `muc_khoi = null`).

| ADS1115 | Nối tới |
|---|---|
| VDD | **3,3 V** của Pi (chân 1). Không cấp 5 V: SDA/SCL sẽ lên 5 V, hỏng GPIO |
| GND | GND của Pi (ví dụ chân 9), chung GND với MQ-2 |
| SCL | **GPIO3 / SCL1** (chân 5) |
| SDA | **GPIO2 / SDA1** (chân 3) |
| ADDR | GND → địa chỉ `0x48` (mặc định). VDD → `0x49` |
| A0 | Điểm giữa cầu chia áp từ AO của MQ-2 |

**Cầu chia áp bắt buộc**: MQ-2 chạy 5 V nên AO lên tới ~5 V, ADS1115 cấp 3,3 V chỉ chịu tối đa VDD + 0,3 V ở chân
vào. Nối `AO → R1 10 kΩ → A0 → R2 20 kΩ → GND` (A0 = AO × 2/3, 5 V → 3,33 V).
Không nối AO qua TXS0108E (mạch đó chỉ dành cho tín hiệu số).

Bật I2C: `sudo raspi-config` → Interface Options → I2C, rồi kiểm tra `sudo apt install i2c-tools && i2cdetect -y 1`
thấy `48`. Cài thư viện: `pip install adafruit-circuitpython-ads1x15`. Chạy:

```bash
MQ2_ADC=ads1115 MQ2_ADC_THRESHOLD=40 python3 main_iot.py
```

| Biến | Mặc định | Ý nghĩa |
|---|---|---|
| `MQ2_ADC` | (rỗng = tắt) | `ads1115` để bật |
| `MQ2_ADC_CHANNEL` | `0` | Kênh A0..A3 nối với AO |
| `MQ2_ADC_ADDR` | `0x48` | Địa chỉ I2C |
| `MQ2_ADC_BASELINE_V` | (rỗng) | Điện áp ở chân ADC khi không khí sạch = 0 %. Để trống: đo trung bình ~1 s lúc khởi động (cần không khí sạch, MQ-2 đã ủ nóng vài phút). Nên ghi lại giá trị in ra lúc khởi động rồi đặt cố định |
| `MQ2_ADC_FULL_V` | `3.3` | Điện áp ở chân ADC ứng với 100 % (AO = 5 V qua cầu chia 2/3) |
| `MQ2_ADC_THRESHOLD` | (rỗng) | % khói từ đó tính là MQ-2 báo khói, **song song** với chân DO (một trong hai là đủ, vẫn chỉ 1 phiếu MQ-2). Để trống: chỉ gửi số đo, không ảnh hưởng mức cảnh báo |

`% = (V − baseline) / (full − baseline) × 100`, kẹp trong 0..100. Đây là % thang đo, không phải ppm. ADS1115 được đọc
mỗi 0,5 s ở luồng riêng; số đo cũ hơn 5 s thì gửi `null`. Thiếu thư viện, sai cấu hình hay không thấy ADS1115 trên
I2C thì chương trình in một dòng `[MQ-2] ...` và chạy tiếp chỉ với chân DO.

## 2. Mô hình `best.pt`

File trọng số không có trong Git. Tải `best.pt` từ thư mục Drive của nhóm `training/Cấu hình code train AI`,
rồi đặt **cạnh `main_iot.py`** (tức `apps/iot-edge/best.pt`). Chương trình tìm file theo thư mục chứa
`main_iot.py`, nên chạy từ thư mục nào cũng được. Thiếu file thì chương trình báo lỗi, chỉ chỗ cần đặt file và
thoát ngay, chưa mở camera hay GPIO. Thông tin về mô hình và cách huấn luyện: `apps/ai-vision/README.md`.

Chương trình đọc tên lớp từ `model.names`: lớp `fire` dùng cho cờ lửa, lớp `smoke` dùng cho cờ khói của camera.
Lúc khởi động, chương trình in danh sách lớp của mô hình. Nếu mô hình thiếu một trong hai lớp này, chương trình
in cảnh báo.

## 3. Cài đặt và chạy

```bash
sudo apt install swig liblgpio-dev        # cần trước khi pip cài lgpio
cd apps/iot-edge
pip install -r requirements.txt
MQTT_BROKER_HOST=192.168.137.191 MQTT_USERNAME=... MQTT_PASSWORD=... DEVICE_ID=PI-01 python3 main_iot.py
```

Nhấn `Ctrl+C` để dừng. Khi dừng, chương trình tắt còi, gửi trạng thái `offline` và giải phóng GPIO, camera.

Biến môi trường (không bắt buộc):

| Biến | Mặc định | Ý nghĩa |
|---|---|---|
| `MQTT_BROKER_HOST` | `192.168.137.191` | IP máy chạy Mosquitto, phải trùng `MqttBroker:Host` trong `appsettings.json` của mqtt-subscriber, web-app. Dùng `localhost` nếu Mosquitto chạy ngay trên Pi |
| `MQTT_BROKER_PORT` | `1883` | Cổng MQTT |
| `MQTT_USERNAME` | (rỗng) | Tài khoản MQTT, **bắt buộc**, phải trùng `MQTT_USERNAME` trong `infra/.env` của máy chạy broker |
| `MQTT_PASSWORD` | (rỗng) | Mật khẩu MQTT, **bắt buộc**, phải trùng `MQTT_PASSWORD` trong `infra/.env` |
| `DEVICE_ID` | `PI-01` | Mã thiết bị, **phải có trong bảng `Devices`** (MySQL) và không trùng giữa các Pi. Pi thứ hai dùng `PI-02` |

Các thông số khác (FPS, cổng video, chân GPIO…) là hằng số ở mục `0. CAU HINH CHUNG` đầu file `main_iot.py`.
Các ngưỡng cảnh báo (nhiệt 45 °C, số khung xác nhận, thời gian giữ cờ, "lửa rất chắc") ở đầu file `fire_logic.py`. Thư mục `config/` và `src/` là khung cũ, `main_iot.py` không đọc.

## 4. Mức cảnh báo

Ba tín hiệu:

- **Lửa**: YOLO thấy lớp `fire` ở ≥ 5 lần chạy liên tiếp (ngưỡng tin cậy 70 %), cờ giữ 3 s.
- **Khói**: MQ-2 báo khói qua chân DO, hoặc % khói qua ADS1115 ≥ `MQ2_ADC_THRESHOLD` nếu có đặt (cờ giữ 6 s) **hoặc** YOLO thấy lớp `smoke` ở ≥ 5 lần chạy liên tiếp (cờ giữ 3 s).
- **Nhiệt**: DHT11 đo > 45 °C. Số đo cũ hơn 10 s thì coi như không có, cờ nhiệt = 0.

Thêm đường **"lửa rất chắc"**: lớp `fire` có độ tin cậy ≥ 85 % liên tục 5 s, và kết quả YOLO phải còn mới
(dưới 1 s). Camera treo hoặc YOLO dừng thì bộ đếm 5 s bị xóa.

Khi đếm tín hiệu, **mỗi cảm biến chỉ tính 1 phiếu**: camera (lửa **hoặc** khói camera), MQ-2, DHT11.
Camera thấy cả lửa lẫn khói vẫn chỉ là 1 tín hiệu, muốn lên mức 2 phải có thêm MQ-2 hoặc nhiệt cao
(trừ đường "lửa rất chắc"). Trường `co_khoi` gửi lên MQTT vẫn là MQ-2 **hoặc** camera để hiển thị.

| Camera (lửa hoặc khói) | MQ-2 | Nhiệt > 45 °C | Lửa rất chắc | **Mức** | Còi |
|:-:|:-:|:-:|:-:|:-:|:-:|
| 0 | 0 | 0 | 0 | **0** – bình thường | tắt |
| đúng 1 trong 3 | | | 0 | **1** – cảnh báo sớm | tắt |
| ≥ 2 trong 3 | | | bất kỳ | **2** – báo cháy | **bật** |
| bất kỳ | | | 1 | **2** – báo cháy | **bật** |

Mức cảnh báo được đánh giá và còi được điều khiển mỗi **0,5 s**. DHT11 vẫn đọc mỗi 2,5 s.

**Mất camera** (quá 5 s không có khung mới): chương trình **không dừng**. Cảm biến, còi và MQTT vẫn chạy, luồng
camera tự thử mở lại. Trong lúc mất camera, cờ lửa, cờ khói của camera và bộ đếm "lửa rất chắc" bị xóa, payload
gửi `camera_ok = false`. Mỗi lần mất hoặc có lại camera, log in một dòng. Luồng camera, YOLO hay DHT11 gặp lỗi
thì log lỗi rồi chạy tiếp. Nếu một luồng vẫn dừng, vòng lặp chính phát hiện và khởi động lại luồng đó.

## 5. MQTT

| | |
|---|---|
| Topic dữ liệu | `pbl4/sensors/fire_warning` |
| Tần suất | Mỗi 2,5 s (kể cả mức 0 và khi DHT11 lỗi, dùng làm heartbeat). Gửi ngay khi mức tăng |
| QoS | 1 khi `muc_do > 0`, 0 khi mức 0 |
| Topic trạng thái | `pbl4/status/<DEVICE_ID>`: `online` (retain) khi kết nối. Last will `offline` (retain): broker tự gửi khi Pi mất kết nối |

Broker chưa chạy lúc Pi khởi động thì chương trình vẫn chạy và tự kết nối lại (thử lại sau 1 s, giãn dần tới 30 s).

Payload JSON:

| Trường | Kiểu | Ý nghĩa |
|---|---|---|
| `device_id` | string | Mã thiết bị (`DEVICE_ID`) |
| `nhiet_do` | số hoặc `null` | Nhiệt độ °C, `null` khi DHT11 lỗi hoặc số đo cũ hơn 10 s |
| `do_am` | số hoặc `null` | Độ ẩm %, `null` như trên |
| `co_khoi` | 0/1 | Khói từ MQ-2 **hoặc** camera |
| `co_lua` | 0/1 | Lửa do YOLO xác nhận (chỉ lớp `fire`) |
| `muc_do` | 0/1/2 | Mức cảnh báo (bảng ở mục 4) |
| `confidence` | số hoặc `null` | Độ tin cậy (%) của box lửa lúc xác nhận, `null` khi `co_lua = 0` |
| `snapshot` | string hoặc `null` | Ảnh JPEG 480 × 360 mã hóa Base64, đã vẽ khung YOLO. Chỉ gửi khi mức tăng, hoặc tối đa 10 s một lần khi mức > 0. Các bản tin khác để `null` |
| `khoi_camera` | 0/1 | *(thêm mới, không bắt buộc)* Khói do camera thấy (lớp `smoke`) |
| `camera_ok` | true/false | *(thêm mới, không bắt buộc)* `false` khi quá 5 s không có khung hình mới |
| `muc_khoi` | số hoặc `null` | % khói MQ-2 đọc qua ADS1115 (mục 1.1), subscriber ghi vào `EnvironmentLogs.SmokeLevel`. `null` khi chỉ đọc chân DO |

Ví dụ:

```json
{"device_id": "PI-01", "nhiet_do": 31.0, "do_am": 60.0, "co_khoi": 1, "co_lua": 1, "muc_do": 2,
 "confidence": 88.4, "snapshot": "<base64>", "khoi_camera": 1, "camera_ok": true, "muc_khoi": null}
```

### 5.1. Tắt còi từ xa

Sau khi kết nối (và mỗi lần tự kết nối lại) Pi đăng ký topic `firealert/command/<DEVICE_ID>` (QoS 1). Web gửi lệnh
khi cán bộ bấm "Tắt còi" ở sự cố hoặc màn hình trực ban:

```json
{"lenh": "tat_coi", "phut": 10, "nguoi": "Nguyễn Văn A", "luc": "2026-12-10T10:00:00+07:00"}
```

- Còi im trong `phut` phút (1..60), chỉ chặn chân còi, mức cảnh báo và MQTT vẫn gửi như cũ.
- Mức cảnh báo **tăng cao hơn** mức lúc tắt (ví dụ tắt ở mức 1, sau đó lên mức 2) thì lệnh bị huỷ, còi kêu lại ngay.
- Hết cảnh báo (mức về 0, các cờ đã hết thời gian giữ) thì lệnh tắt cũng hết, để một đám cháy mới sau đó vẫn hú còi.
- Đang ở mức 0 thì bỏ qua lệnh (không có gì để tắt).
- JSON sai hoặc lệnh lạ: in một dòng `[Lenh] Bo qua lenh ...` rồi bỏ qua.

Logic nằm ở `fire_logic.py` (`doc_lenh`, `bat_dau_tat_coi`, `ly_do_het_tat_coi`, `coi_duoc_keu`), kiểm thử ở
`tests/test_tat_coi.py`. Payload cảm biến không đổi (chưa gửi trạng thái tắt còi lên web).

## 6. Log trên màn hình

```
[MUC 0] Binh thuong: Nhiet do 30C, Do am 60%
[MUC 1] Canh bao som! (Lua: 0 | Khoi: 1 | Khoi camera: 0 | Nhiet: 30C)
[MUC 2] BAO CHAY KHAN CAP! (Lua: 1 | Khoi: 1 | Khoi camera: 1 | Nhiet: 31C | Lua rat chac: 0)
   -> da gui MQTT: pbl4/sensors/fire_warning (kem anh)
[Camera] Mat camera (khong co khung moi qua 5 giay). Cam bien, coi va MQTT van chay, dang thu ket noi lai camera...
[Camera] Da co lai camera.
[Coi] TAT COI 10 phut theo lenh cua Nguyễn Văn A (dang muc 2), keu lai luc 10:10:00 hoac khi muc tang.
[Coi] Het thoi gian tat coi tu xa, coi hoat dong lai binh thuong.
[Coi] Muc canh bao tang len 2, huy tat coi tu xa.
```

Có ADS1115 thì cuối mỗi dòng `[MUC ...]` có thêm `| MQ-2: 23%`.

## 7. Kiểm thử

Logic cảnh báo trong `fire_logic.py` có kiểm thử pytest (`tests/`): bảng mức 0/1/2, mỗi cảm biến một phiếu, đường
"lửa rất chắc", xác nhận sau 5 lần YOLO liên tiếp, thời gian giữ cờ, DHT11 cũ, mất camera, payload MQTT, cấu hình và
quy đổi ADS1115. Không cần Pi hay thư viện phần cứng, chạy từ gốc repo:

```bash
pip install pytest
python -m pytest apps/iot-edge/tests -q
```
