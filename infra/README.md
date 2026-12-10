# infra — chạy hệ thống bằng Docker Compose

| Service | Container | Profile | Vai trò |
|---|---|---|---|
| `mqtt-broker` | `smartfire-mqtt` | (mặc định) | Mosquitto, có tài khoản `MQTT_USERNAME` / `MQTT_PASSWORD` |
| `mysql-db` | `smartfire-mysql` | (mặc định) | MySQL 8, CSDL `SmartFireDB`, cổng máy chủ 3307 |
| `mqtt-subscriber` | `smartfire-subscriber` | (mặc định) | ghi bản tin của Pi vào MySQL |
| `web` | `smartfire-web-prod` | `prod` | web-app bản chạy thật (build từ `apps/web-app/Dockerfile`) |
| `tunnel` | `smartfire-tunnel-prod` | `tunnel` | Cloudflare Tunnel có tên, đưa web ra Internet qua HTTPS |

`docker compose up -d` (không profile) chỉ chạy 3 service đầu, như trước. Container dev `smartfire-web`
(`sdk:10.0` + `dotnet run`, gắn thư mục mã nguồn, cổng 5050) và quick tunnel `smartfire-tunnel` chạy ngoài compose,
compose không đụng tới. Muốn chạy bản `prod` song song trên cùng máy thì đặt `WEB_PORT` khác 5050.

## Chạy local / demo

```bash
cp infra/.env.example infra/.env   # rồi sửa MQTT_PASSWORD
cd infra
docker compose up -d --build
```

## Triển khai lên VPS

Yêu cầu: VPS Linux có Docker Engine + plugin Compose v2, mở cổng 1883 cho các Pi (hoặc dùng VPN).

1. Lấy mã nguồn và tạo `infra/.env`:

   ```bash
   git clone <repo> smartfire && cd smartfire
   cp infra/.env.example infra/.env
   chmod 600 infra/.env
   ```

   Sửa `infra/.env`: `MQTT_PASSWORD`, `MYSQL_ROOT_PASSWORD` (đặt **trước** lần chạy đầu), `PUBLIC_URL`
   (ví dụ `https://canhbao.example.com`), `TELEGRAM_BOT_TOKEN` (tạo bằng @BotFather), và `WEB_BIND=127.0.0.1`
   nếu web chỉ ra Internet qua reverse proxy / tunnel.

2. Chạy:

   ```bash
   cd infra
   docker compose --profile prod up -d --build
   docker compose --profile prod ps        # web: healthy
   docker compose logs -f web              # thấy "Đã kết nối MQTT Broker mqtt-broker:1883"
   ```

   DB tạo mới từ `schema.sql` đã có đủ bảng, cột của mọi migration. Đổi mật khẩu tài khoản demo
   (`admin`, `supervisor1`) ngay sau lần đăng nhập đầu.

3. **DB đã có từ trước** (chuyển volume cũ sang, hoặc đã chạy bản cũ): chạy lần lượt các migration chưa chạy
   `002` → `010` (thứ tự và ý nghĩa từng file: `services/database-network/README.md`, mục Nâng cấp DB cũ).
   Từ thư mục gốc repo, đọc mật khẩu từ `infra/.env` thay vì gõ trên dòng lệnh:

   ```bash
   set -a; . infra/.env; set +a
   # DB rất cũ (chưa có SmokeDetected / SmokeLevel / SnapshotBase64) thì thêm 002 003 004 vào đầu danh sách
   for n in 005 006 007 008 009 010; do
     f=$(ls services/database-network/sql/migrations/${n}_*.sql); echo "== $f"
     docker exec -i -e MYSQL_PWD="${MYSQL_ROOT_PASSWORD:-YourStrong@Passw0rd}" smartfire-mysql \
       mysql -uroot --default-character-set=utf8mb4 SmartFireDB < "$f"
   done
   ```

   `002`–`004` chỉ được chạy đúng một lần (chạy lại sẽ lỗi hoặc làm hỏng dữ liệu cũ), `005`–`010` chạy lại không lỗi.
   Chạy xong thì `docker compose --profile prod restart web mqtt-subscriber`.

4. HTTPS — chọn một trong hai:

   - **Cloudflare Tunnel** (không cần mở cổng 80/443, không cần IP tĩnh): trên Cloudflare Zero Trust tạo tunnel,
     thêm Public Hostname trỏ tới `http://web:5000`, chép token vào `CLOUDFLARE_TUNNEL_TOKEN`, rồi
     `docker compose --profile prod --profile tunnel up -d`.
   - **Reverse proxy trên VPS** (Caddy, Nginx...): đặt `WEB_BIND=127.0.0.1`, proxy tới `127.0.0.1:${WEB_PORT}`.
     Proxy phải chuyển tiếp WebSocket (SignalR `/hubs/...`). Ví dụ Caddy: `canhbao.example.com { reverse_proxy 127.0.0.1:5050 }`.

   `PUBLIC_URL` phải là địa chỉ HTTPS này để link trong tin Telegram mở đúng trang.

5. Cập nhật bản mới: `git pull && cd infra && docker compose --profile prod up -d --build`
   (chạy migration mới, nếu có, trước khi khởi động lại web).

## Ghi chú bảo mật

- Cổng MySQL 3307 đang mở ra mọi địa chỉ (để máy Windows trong LAN dùng). Trên VPS nên chặn 3307 bằng tường lửa
  (`ufw deny 3307`), hoặc chỉ dùng qua `docker exec`. Lưu ý Docker tự thêm luật iptables, có thể đi vòng qua `ufw`:
  chắc nhất là đổi `"3307:3306"` thành `"127.0.0.1:3307:3306"` trên máy chủ.
- Mosquitto chưa bật TLS: bản tin MQTT (kể cả mật khẩu) đi dạng rõ. Pi ở ngoài LAN nên kết nối qua VPN.
- Image web chạy bằng user thường `app`, không chứa `appsettings.Local.json`; mọi bí mật truyền qua biến môi trường
  từ `infra/.env`. Khoá mã hoá cookie đăng nhập nằm trong volume `web-keys`, giữ lại khi build lại image.
- Sao lưu DB: `docker exec -e MYSQL_PWD=... smartfire-mysql mysqldump -uroot SmartFireDB > backup.sql`.
