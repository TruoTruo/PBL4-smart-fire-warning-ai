# web-app — Dashboard giám sát cảnh báo cháy (ASP.NET Core)

Trang web + REST API + SignalR, đọc CSDL `SmartFireDB` (MySQL) và nhận bản tin từ broker MQTT. Đây là giao diện
giám sát duy nhất của hệ thống. Code CSDL/MQTT nằm ở `Services/` (`DatabaseService`, `MqttAlertSubscriber`, `AppSettings`),
model ở `Models/DashboardModels.cs`.

## Chạy

```bash
cd apps/web-app
dotnet run            # mở http://localhost:5000 (máy khác trong LAN: http://<IP-máy-chủ>:5000)
```

Cấu hình: `appsettings.json` (hoặc `appsettings.Local.json` không commit, hoặc biến môi trường cùng tên,
dấu `:` đổi thành `__`). Broker chưa chạy lúc khởi động thì web vẫn chạy và tự thử kết nối lại (1 s, 2 s, 4 s ... tối đa 30 s).

| Khóa | Ý nghĩa |
|---|---|
| `MqttBroker:Host`, `MqttBroker:Port` | địa chỉ broker |
| `MqttBroker:Username`, `MqttBroker:Password` | tài khoản MQTT, trùng `MQTT_USERNAME` / `MQTT_PASSWORD` trong `infra/.env` (không ghi trong code) |
| `Database:ConnectionString` | chuỗi kết nối MySQL |
| `Telegram:BotToken` | token bot Telegram gửi báo cháy; rỗng = tắt Telegram |
| `App:PublicUrl` | địa chỉ trang web cho nút "Mở trang web" trong tin Telegram (không bắt buộc; phải bắt đầu bằng `http://` hoặc `https://`, không thì chỉ ghi vào cuối tin) |

Ví dụ `appsettings.Local.json`:

```json
{
  "MqttBroker": { "Username": "smartfire", "Password": "<mật khẩu trong infra/.env>" },
  "Telegram": { "BotToken": "<token từ @BotFather>" },
  "App": { "PublicUrl": "https://<địa chỉ web>" }
}
```

DB cũ phải chạy đủ migration tới `010_incidents_telegram.sql` (xem `services/database-network/README.md`).
Mọi mốc giờ (cảnh báo, quá hạn, nhật ký) tính theo giờ Việt Nam (UTC+7), không phụ thuộc múi giờ máy chạy web.

## Tài khoản demo

Tạo sẵn trong `services/database-network/sql/migrations/seed.sql`:

| Tên đăng nhập | Mật khẩu    | Vai trò       |
|---------------|-------------|---------------|
| `admin`       | `123456`    | Admin         |
| `supervisor1` | `giamsat123` | User (giám sát viên) |

**Đổi mật khẩu ngay sau lần đăng nhập đầu tiên** (nút "Đổi mật khẩu" trên thanh tiêu đề).
Mật khẩu lưu dạng PBKDF2-SHA256, 210.000 vòng, salt ngẫu nhiên 16 byte: `pbkdf2$<vòng>$<salt Base64>$<hash Base64>`.
Tài khoản cũ còn hash SHA-256 không salt vẫn đăng nhập được và được băm lại bằng PBKDF2 ở lần đăng nhập đúng đầu tiên.
CSDL tạo từ seed cũ (hash `$2a$..._placeholder`) thì không đăng nhập được nữa: chạy lại `seed.sql` hoặc cập nhật cột `PasswordHash`.

## Phân quyền

- Chưa đăng nhập: chỉ thấy màn hình đăng nhập. Mọi API (trừ đăng nhập) và SignalR trả `401` dạng JSON.
- User: xem dashboard, xem ảnh bằng chứng và phiếu sự cố. Dữ liệu gửi về trình duyệt (REST và SignalR) không có
  SĐT, email, tên đăng nhập của cán bộ, IP trạm, tên máy chủ / tên CSDL (lọc ở máy chủ, không chỉ ẩn trên giao diện).
  Riêng SĐT người phụ trách khu vực thì mọi cán bộ đều thấy, để liên hệ khi có sự cố.
  Báo cáo "theo cán bộ" (thời gian phản hồi của từng người) chỉ Admin xem.
- Nhận xử lý cảnh báo (xác nhận) và ghi kết quả phiếu sự cố: Admin, hoặc cán bộ phụ trách khu vực của cảnh báo;
  khu vực chưa phân công thì mọi cán bộ đều làm được. Người nhận lấy từ phiên đăng nhập.
  Mỗi cảnh báo chỉ được nhận một lần: người bấm sau nhận `409` kèm tên và giờ của người đã nhận, không ghi đè.
  Phiếu sự cố ghi thêm người ghi kết quả và lúc ghi (`ResolvedByUserId`, `ResolvedAt`).
- **Leo thang**: cảnh báo Mức 2 quá 5 phút, Mức 1 quá 15 phút chưa ai xác nhận thì "quá hạn", mọi cán bộ đều được
  xác nhận / ghi phiếu thay (nhật ký ghi rõ là xử lý do leo thang). Giờ tính theo giờ Việt Nam.
- Sự cố: nhận xử lý, đánh dấu bước, ghi chú, đóng sự cố theo cùng quy tắc với cảnh báo (Admin, người phụ trách khu vực,
  hoặc mọi cán bộ khi sự cố quá hạn). Mọi cán bộ xem được sự cố và dòng thời gian.
- Bảo trì: mọi cán bộ xem và ghi lần bảo trì; Admin đặt ngày lắp đặt, chu kỳ kiểm tra và xoá dòng bảo trì.
- Sơ đồ mặt bằng: mọi cán bộ xem; Admin tải ảnh, xoá ảnh, đặt vị trí trạm. Nhật ký hoạt động: chỉ Admin.
- Admin: thêm/sửa/xoá cán bộ, đổi vai trò, đặt lại mật khẩu; thêm/sửa/xoá trạm và khu vực, phân công người phụ trách.
  Không xoá, không tự đổi vai trò, không tự đặt lại mật khẩu của chính mình (tự đổi ở mục Đổi mật khẩu).
  Đổi vai trò hoặc đặt lại mật khẩu thì các phiên đang mở của cán bộ đó bị đăng xuất.
- Cookie `HttpOnly`, `SameSite=Strict`, hết hạn sau 8 giờ không dùng. Không bật CORS (trang và API cùng origin).
- Đăng nhập tối đa 20 lần/phút/IP.

| Phương thức | Đường dẫn | Quyền |
|---|---|---|
| POST | `/api/auth/login` | ai cũng gọi được |
| POST | `/api/auth/logout` | ai cũng gọi được |
| GET | `/api/auth/me` | đã đăng nhập |
| POST | `/api/auth/change-password` | đã đăng nhập |
| GET | `/api/dashboard` | đã đăng nhập |
| POST | `/api/alerts/acknowledge` `{ "alertId": 5 }` | Admin hoặc người phụ trách khu vực |
| GET | `/api/alerts/{id}` (phiếu sự cố: số đo gốc, khu vực, người phụ trách, kết quả xử lý) | đã đăng nhập |
| POST | `/api/alerts/{id}/resolve` `{ "resolution": "Handled\|FalseAlarm\|Test", "note": "..." }` | Admin hoặc người phụ trách khu vực |
| GET | `/api/alerts/{id}/snapshot` (ảnh JPEG) | đã đăng nhập |
| GET | `/api/alerts/history?fromDate=2026-11-20&toDate=2026-11-26&alertType=Fire` | đã đăng nhập |
| GET | `/api/alerts/report?fromDate=2026-11-20&toDate=2026-11-26` (hiệu quả xử lý: tổng hợp, theo khu vực, theo cán bộ, theo trạm) | đã đăng nhập |
| GET | `/api/environment/{deviceId}?minutes=60` (chuỗi nhiệt độ / độ ẩm) | đã đăng nhập |
| POST | `/api/devices` (thêm / sửa trạm, `status`: Active, Inactive, Maintenance) | Admin |
| DELETE | `/api/devices/{deviceId}` (xoá kèm nhật ký đo và cảnh báo của trạm) | Admin |
| POST | `/api/zones` `{ "zoneId": null, "zoneName": "...", "description": "...", "managerUserId": 2 }` (thêm / sửa khu vực) | Admin |
| DELETE | `/api/zones/{id}` (chỉ khi khu vực không còn trạm) | Admin |
| POST | `/api/auth/register` | Admin |
| POST | `/api/users/{id}` `{ "fullName", "phone", "email", "role" }` (sửa cán bộ, tên đăng nhập không đổi) | Admin |
| POST | `/api/users/{id}/reset-password` `{ "newPassword": "..." }` | Admin |
| DELETE | `/api/users/{id}` | Admin |
| GET | `/api/zones/{id}/floorplan` (ảnh sơ đồ mặt bằng) | đã đăng nhập |
| POST | `/api/zones/{id}/floorplan` `{ "imageBase64": "data:image/png;base64,..." }` (PNG/JPEG/WebP, tối đa 3 MB) | Admin |
| DELETE | `/api/zones/{id}/floorplan` | Admin |
| POST | `/api/devices/{id}/position` `{ "x": 30.5, "y": 40 }` (% ảnh; `null` = gỡ khỏi sơ đồ) | Admin |
| GET | `/api/devices/{id}/maintenance` (lịch sử bảo trì) | đã đăng nhập |
| POST | `/api/devices/{id}/maintenance` `{ "performedAt": "2026-11-27", "kind": "Inspection\|Clean\|Repair\|Replace", "note": "..." }` | đã đăng nhập |
| DELETE | `/api/maintenance/{id}` | Admin |
| POST | `/api/devices/{id}/maintenance-settings` `{ "installDate": "2026-06-01", "intervalDays": 90 }` | Admin |
| GET | `/api/activity?fromDate&toDate&userId&action=alert.` (nhật ký hoạt động, tối đa 500 dòng) | Admin |
| GET | `/api/camera/{deviceId}/stream` (web chuyển tiếp luồng MJPEG của Pi) | đã đăng nhập |
| GET | `/api/incidents/report?fromDate=2026-11-20&toDate=2026-11-26` (thống kê sự cố bắt đầu trong khoảng: theo mức, kết quả, thời gian nhận / khống chế / đóng, theo khu vực) | đã đăng nhập |
| GET | `/api/incidents/{id}` (sự cố: thông tin, các cảnh báo, dòng thời gian) | đã đăng nhập |
| POST | `/api/incidents/{id}/acknowledge` (nhận mọi cảnh báo chưa nhận của sự cố) | Admin hoặc người phụ trách khu vực |
| POST | `/api/incidents/{id}/steps` `{ "step": "Verified\|Called114\|PowerCut\|Evacuated\|Contained\|Note", "note": "..." }` | Admin hoặc người phụ trách khu vực |
| POST | `/api/incidents/{id}/close` `{ "resolution": "Handled\|FalseAlarm\|Test", "note": "..." }` | Admin hoặc người phụ trách khu vực |
| POST | `/api/telegram/test/{userId}` (gửi tin thử cho cán bộ) | Admin |
| SignalR | `/hubs/firealert` (sự kiện `DashboardUpdated`) | đã đăng nhập |

Sửa cán bộ (`POST /api/users/{id}`) nhận thêm `telegramChatId` (chỉ số, có thể có `-` ở đầu; chuỗi rỗng = bỏ).
Thêm / sửa trạm nhận thêm `maintenanceUntil` (giờ Việt Nam, tối đa 30 ngày) khi `status` là `Maintenance`:
hết giờ web tự chuyển trạm về Active và ghi nhật ký.

## Camera

Bấm "Kết nối camera Pi". Mặc định trang xem qua web: `/api/camera/<mã trạm>/stream`, web lấy luồng từ
`http://<IP trạm trong CSDL>:5000/video_feed` rồi gửi tiếp, nên xem được cả khi ở ngoài mạng LAN (qua HTTPS)
mà không phải mở cổng 5000 của Pi. Cùng mạng LAN vẫn nhập thẳng được `http://<IP-Pi>:5000/video_feed`.
Khung lửa/khói do Pi (YOLOv11n) vẽ sẵn vào ảnh, trang không vẽ thêm. Không nhận được khung hình mới
trong 6 giây (Pi treo camera, mất mạng) thì hiện "Mất tín hiệu camera" và tự thử lại mỗi 5 giây.
FPS hiển thị là số đo thật tại trình duyệt.

## Sự cố

mqtt-subscriber gom các cảnh báo liên tiếp của cùng một trạm (cảnh báo sau cách cảnh báo trước không quá 30 phút,
sự cố chưa đóng) thành một **sự cố**. Mục "Sự cố" trên trang Giám sát liệt kê sự cố đang mở và sự cố đóng trong 24 giờ.
Mở một sự cố để:

- xem dòng thời gian: các cảnh báo (kèm ảnh), ai nhận, các bước đã làm, tin Telegram đã gửi;
- "Nhận xử lý cả sự cố": nhận mọi cảnh báo chưa nhận trong sự cố một lần;
- đánh dấu các bước: đã xác minh tại chỗ, đã gọi 114, đã ngắt điện, đã sơ tán, đã khống chế; ghi chú tự do;
- đóng sự cố với kết quả (đã xử lý, báo nhầm, diễn tập): mọi cảnh báo của sự cố được ghi là đã nhận,
  phiếu nào chưa có kết quả nhận kết quả này. Ghi phiếu từng cảnh báo cho tới khi cảnh báo cuối có kết quả
  thì sự cố cũng tự đóng.

**Tự đóng sự cố bị bỏ quên**: cứ 5 phút web đóng các sự cố đang mở mà cảnh báo gần nhất đã cũ hơn
`Incidents:AutoCloseHours` giờ (mặc định 24; biến môi trường `Incidents__AutoCloseHours`; `0` = tắt), ví dụ trong
`appsettings.Local.json`: `{ "Incidents": { "AutoCloseHours": 12 } }`. Sự cố tự đóng không có kết quả
(CSDL chỉ cho Handled / FalseAlarm / Test nên để trống), người đóng để trống, ghi chú
"Hệ thống tự đóng sau N giờ không có cảnh báo mới", dòng thời gian có bước "Đóng" của "Hệ thống",
nhật ký hoạt động ghi `incident.auto_close`. Các cảnh báo trong sự cố giữ nguyên (phiếu đã có kết quả vẫn giữ,
cảnh báo chưa ai nhận vẫn là chưa nhận). Cảnh báo mới của trạm sau đó mở sự cố mới.

### Tắt còi từ xa

Trong cửa sổ sự cố (và trên mỗi sự cố đang mở ở màn hình trực ban) có nút **Tắt còi** kèm chọn 5 / 10 / 30 phút.
Web gọi `POST /api/devices/{deviceId}/silence` với `{"minutes": 10}` (mặc định 10, cho phép 1..60):

- quyền như xử lý sự cố: Admin, người phụ trách khu vực, khu vực chưa có người phụ trách, hoặc ai cũng được khi
  sự cố đang mở của trạm đã quá hạn;
- gửi MQTT (QoS 1, không retain) tới `firealert/command/{deviceId}`:
  `{"lenh":"tat_coi","phut":10,"nguoi":"<tên cán bộ>","luc":"<giờ VN ISO>"}`. Chưa kết nối broker trả **503**;
- nhật ký hoạt động ghi `device.silence`; trạm có sự cố đang mở thì dòng thời gian có bước "Tắt còi từ xa"
  (ghi chú "Tắt còi N phút").

Pi tự cho còi kêu lại khi hết giờ hoặc khi mức cảnh báo tăng cao hơn lúc tắt, và bỏ qua lệnh khi đang mức 0
(xem `apps/iot-edge/README.md`, mục 5.1). Web chỉ biết lệnh đã gửi tới broker, không biết Pi đã nhận hay chưa.

## Báo cháy qua Telegram

1. Tạo bot: nhắn `/newbot` cho [@BotFather](https://t.me/BotFather), lấy token, đặt vào `Telegram:BotToken`
   (`appsettings.Local.json` hoặc biến `Telegram__BotToken`, không commit), chạy lại web.
2. Mỗi cán bộ nhắn `/start` cho bot: bot trả lời **Chat ID** của người đó.
3. Admin mở "Sửa cán bộ", nhập Chat ID, bấm "Gửi tin thử" để kiểm tra.

Khi chạy:

- Sự cố lên **Mức 2**: gửi tin (kèm ảnh chụp nếu có) cho người phụ trách khu vực; khu vực chưa có người phụ trách
  hoặc người đó chưa cài Telegram thì gửi cho mọi quản trị viên.
- Quá **5 phút** chưa ai nhận: gửi tin "QUÁ HẠN" cho mọi quản trị viên và người phụ trách (leo thang).
- Mỗi sự cố chỉ gửi mỗi loại một lần; gửi lỗi thì thử lại sau 5 giây (tin báo cháy chỉ thử trong 15 phút đầu).
  Kết quả gửi ghi vào dòng thời gian sự cố. Token bot không được ghi ra log.

Nhận xử lý ngay trên Telegram:

- Tin báo cháy và tin "QUÁ HẠN" có nút **Nhận xử lý** (và nút **Mở trang web** khi đặt `App:PublicUrl` dạng http/https).
- Bấm nút: bot tìm cán bộ có Chat ID trùng người bấm. Chưa gắn thì báo "Tài khoản Telegram này chưa gắn với cán bộ nào".
  Quyền giống hệt trang web (`Services/IncidentPermission.cs`): quản trị viên, người phụ trách khu vực, khu vực chưa có
  người phụ trách, hoặc ai cũng được khi sự cố đã quá hạn.
- Nhận được thì cả sự cố được ghi là do người đó nhận (bước "Nhận N cảnh báo qua Telegram" trên dòng thời gian,
  nhật ký hoạt động `incident.ack` ghi "qua Telegram"), trang web cập nhật ngay. Tin gốc bỏ nút "Nhận xử lý"
  và thêm dòng "Đã nhận: <tên> HH:mm".
- Đã có người nhận trước thì bot báo "Đã có <tên> nhận lúc HH:mm"; sự cố đã đóng thì báo "Sự cố đã đóng".
- Cán bộ đã gắn Chat ID nhắn `/sucodangmo`: bot trả danh sách sự cố đang mở (mã, khu vực, trạm, giờ bắt đầu, ai đã nhận).
  Người chưa gắn nhắn bất kỳ tin nào (kể cả `/start`) thì bot trả lời Chat ID như bước 2.
- Bot đọc tin bằng `getUpdates` (5 giây/lần), không cần mở cổng hay webhook. Đừng chạy hai bản web dùng chung một token:
  mỗi tin chỉ một bản đọc được.

Thử không cần Telegram thật: đặt `Telegram:ApiBase` (biến `Telegram__ApiBase`) trỏ tới một máy chủ giả trả lời
`getUpdates`, `sendMessage`, `sendPhoto`, `answerCallbackQuery`, `editMessageText`, `editMessageCaption`.

## Màn hình trực ban

Nút "Trực ban" trên thanh tiêu đề mở chế độ toàn màn hình cho phòng bảo vệ: đồng hồ lớn, mỗi khu một ô màu
(báo cháy, cảnh báo sớm, mất kết nối, tắt báo động, bình thường; khu đang báo cháy xếp lên đầu và nhấp nháy),
nhiệt độ từng trạm, người phụ trách, và các sự cố đang mở với thời gian chưa ai nhận. Còi và cập nhật trực tiếp vẫn chạy.
Esc hoặc nút X để thoát.

## Chạy không cần Internet

Thư viện giao diện đặt sẵn trong `wwwroot/lib`: Tailwind CSS 3.4.17 (bản chạy trên trình duyệt), SignalR 8.0.7 và
icon Material Symbols Outlined (Apache 2.0), chữ Be Vietnam Pro (SIL Open Font License). Demo trong LAN không có Internet vẫn hiện đúng giao diện.

## Âm thanh

Có cảnh báo mới Mức 1/Mức 2 thì trang phát tiếng bíp (Web Audio API) và hiện toast (toast lỗi giữ 12 giây, bấm để đóng).
Còn cảnh báo Mức 2 **đang diễn ra** (chưa ai nhận, báo trong 12 giờ gần nhất, trạm đang bật báo động) mà mình xử lý được
thì còi kêu lặp 4 giây/lần tới khi có người bấm "Nhận xử lý", hoặc bấm "Tạm tắt còi 2 phút". Mức 1 quá hạn: nhắc 2 phút/lần.
Khi có báo cháy, tiêu đề tab trình duyệt đổi thành "(!) BÁO CHÁY · tên khu vực". Trên localhost / HTTPS, nếu cho phép
thông báo thì trang gửi thêm thông báo của hệ điều hành.

Trình duyệt chỉ cho phát âm thanh sau một lần bấm vào trang: mở lại trang khi còn phiên thì trên cùng hiện thanh vàng
"Trình duyệt đang chặn âm thanh", bấm vào đó để bật còi.

## Mất kết nối

- Quá 10 giây không nhận được dữ liệu từ máy chủ web: thanh đỏ "Mất kết nối tới máy chủ web từ HH:MM:SS", trang làm xám,
  chip CSDL/MQTT chuyển "không rõ". Máy chủ lên lại thì tự hết.
- Máy chủ web chạy nhưng mất CSDL: giữ số liệu lần đọc được cuối (thẻ báo cháy không biến mất), làm xám, ghi
  "Số liệu bên dưới dừng lúc …", ẩn nút "Nhận xử lý".
- Trạm mất kết nối: các ô cảm biến của trạm làm xám, ghi "Số đo cũ lúc …", ô còi ghi "Không rõ (mất kết nối)",
  ô Raspberry Pi ghi thời gian mất kết nối. Chip "Cao nhất" không tính trạm mất kết nối.

## Các mục trên trang

- **Giám sát trực tiếp**: camera Pi, thẻ trạm, biểu đồ nhiệt độ / độ ẩm (canvas, không dùng thư viện):
  khi chọn trạm thì lấy số đo trong khoảng đã chọn từ CSDL, sau đó cộng dồn số đo mới (tối đa 240 điểm / trạm).
  Đường nét đứt đỏ là ngưỡng 45 °C của Pi; đường bị ngắt khi mất cảm biến (giá trị null) hoặc quá 60 giây không có số đo.
- **Lịch sử & thống kê**: lọc theo khoảng ngày (mặc định 7 ngày), loại, mức độ, trạng thái; biểu đồ số cảnh báo
  mỗi ngày; "Xuất CSV" (UTF-8 có BOM để Excel hiện đúng tiếng Việt, ô bắt đầu bằng `= + - @` được thêm `'` phía trước;
  có cột người nhận, phản hồi (giây), kết quả, ghi chú, người ghi kết quả và lúc ghi).
  Mục "Hiệu quả xử lý" (cùng khoảng ngày): tỉ lệ đã xác nhận, thời gian phản hồi trung bình / chậm nhất
  (từ lúc ghi cảnh báo đến lúc xác nhận), số xác nhận trong 5 phút, tỉ lệ báo nhầm theo phiếu sự cố;
  bảng theo khu vực (kể cả khu vực không có cảnh báo), theo cán bộ xác nhận và theo trạm
  (số cảnh báo cháy / khói / nhiệt độ cao, lấy từ stored procedure `sp_GetAlertStatistics`).
  Mục "Thống kê sự cố" (sự cố bắt đầu trong cùng khoảng ngày): tổng số theo mức cao nhất, đang mở / đã đóng,
  theo kết quả (đã xử lý, báo nhầm, diễn tập, không ghi kết quả, hệ thống tự đóng), tỉ lệ báo nhầm
  (= báo nhầm / số sự cố đã đóng có kết quả), thời gian nhận xử lý trung bình / chậm nhất (từ lúc bắt đầu đến
  cảnh báo đầu tiên được nhận), thời gian khống chế trung bình (đến bước "Đã khống chế") và thời gian đóng
  trung bình / lâu nhất (chỉ sự cố cán bộ đóng, không tính sự cố hệ thống tự đóng); bảng theo khu vực
  (chỉ khu vực có sự cố). "Xuất CSV sự cố" ra file `su_co_<từ>_den_<đến>.csv` gồm phần tổng hợp và bảng theo khu vực
  (thời gian ghi dạng "x phút y giây" kèm số giây).
- **Cảnh báo gần đây** (tab Giám sát): trên cùng là cảnh báo đang diễn ra (chưa nhận, trong 12 giờ), mới nhất trước;
  cảnh báo chưa nhận cũ hơn 12 giờ gom thành một dòng "N cảnh báo cũ chưa có người nhận · Xem và đóng" (mở Lịch sử lọc
  sẵn); dưới cùng là các cảnh báo đã nhận gần nhất. Cảnh báo quá hạn ghi "Quá hạn, chờ X phút".
- **Thẻ báo cháy**: nút "Nhận xử lý" chỉ nhận các cảnh báo đang diễn ra của những trạm đang báo trên thẻ, không nhận
  cảnh báo cũ hay cảnh báo của khu khác. Trạng thái cảnh báo: "Chưa có người nhận" → "Đã nhận, chưa ghi kết quả" →
  kết quả phiếu (Đã xử lý sự cố / Báo nhầm / Diễn tập). Phiếu bắt chọn kết quả, không có kết quả mặc định.
- **Sơ đồ mặt bằng** (tab Giám sát): chọn khu vực để xem ảnh sơ đồ, mỗi trạm là một chấm màu theo mức
  (xanh bình thường, cam cảnh báo sớm, đỏ nhấp nháy báo cháy, xám đậm mất kết nối, xám nhạt tắt báo động).
  Có trạm báo cháy thì sơ đồ tự chuyển sang khu vực đó. Admin chọn trạm rồi bấm vào ảnh để đặt vị trí.
- **Bảo trì thiết bị**: hạn kiểm tra = lần bảo trì gần nhất (chưa có thì ngày lắp đặt) + chu kỳ; trạm quá hạn tô đỏ
  và hiện trên dải trạng thái. Bấm "Ghi bảo trì, lịch sử" để ghi lần kiểm tra / vệ sinh / sửa chữa / thay thế.
- **Nhật ký hoạt động** (Admin): đăng nhập (cả đăng nhập sai), xác nhận / ghi phiếu, sửa trạm, khu vực, sơ đồ,
  tài khoản, bảo trì; lọc theo ngày, cán bộ, nhóm thao tác.
- **Trạm & cán bộ**: bảng khu vực (mô tả, người phụ trách, số trạm, số cảnh báo chưa xác nhận); Admin thêm / sửa / xoá
  khu vực, trạm và cán bộ. Tài khoản giám sát viên không thấy phần quản lý trạm.
- **Phiếu sự cố**: bấm mã cảnh báo hoặc nút "Phiếu" để xem số đo cảm biến lúc báo, người phụ trách, người xác nhận,
  thời gian phản hồi; người có quyền ghi kết quả (Đã xử lý / Báo nhầm / Diễn tập) và ghi chú.
- **Trạng thái trạm**: trạm đang hoạt động mà quá 60 giây không có số đo mới (Pi gửi 2,5 giây/lần) hoặc Pi báo ngắt
  qua MQTT thì hiện "Mất kết nối" kèm thời điểm số đo cuối; dải trạng thái chuyển sang "MẤT KẾT NỐI TRẠM".
  Trạm mất kết nối khi đang báo cháy vẫn giữ báo cháy (ghi rõ là số đo cũ). Tuổi số đo và hạn xác nhận tính theo
  giờ máy chủ web, nên máy chạy web-app phải để giờ Việt Nam giống MySQL và mqtt-subscriber (chạy trong Docker thì
  đặt `TZ=Asia/Ho_Chi_Minh`), nếu không giờ cảnh báo sẽ lệch 7 tiếng so với đồng hồ trên trang.
- **Trạm bảo trì / ngừng hoạt động**: web tắt báo động của trạm (không phát âm thanh, dải trạng thái không chuyển đỏ,
  cảnh báo ghi nhãn "trạm bảo trì"); CSDL vẫn ghi số đo và cảnh báo làm bằng chứng, còi tại Pi vẫn do Pi điều khiển.
- Thanh tiêu đề có 3 trạng thái: CSDL, MQTT (máy chủ web có đang nối broker không), CAMERA (luồng đang xem
  và `camera_ok` do Pi báo qua MQTT).
