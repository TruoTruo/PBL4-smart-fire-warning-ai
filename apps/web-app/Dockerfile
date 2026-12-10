# ============================================================
# Dockerfile (web-app, bản chạy thật)
# Build bằng SDK 10.0, chạy bằng ASP.NET runtime 10.0 (không có SDK, không có mã nguồn),
# chạy bằng user thường `app` (UID 1654) có sẵn trong image Microsoft, nghe cổng 5000 (Program.cs).
#
# Dùng qua infra/docker-compose.yml (service `web`, profile `prod`):
#   cd infra && docker compose --profile prod up -d --build
# Hoặc tự build:
#   docker build -t smartfire-web apps/web-app
#
# Cấu hình truyền bằng biến môi trường (appsettings.Local.json KHÔNG vào image, xem .dockerignore):
#   Database__ConnectionString, MqttBroker__Host, MqttBroker__Port, MqttBroker__Username, MqttBroker__Password,
#   Telegram__BotToken, Telegram__ApiBase, App__PublicUrl, Incidents__AutoCloseHours
# ============================================================

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Restore riêng để Docker cache gói NuGet khi chỉ sửa code
COPY SmartFireWeb.csproj ./
RUN dotnet restore
COPY . ./
# Chặn thêm một lớp: dù .dockerignore bị sửa, file cấu hình riêng cũng không vào bản publish
RUN rm -f appsettings.Local.json \
 && dotnet publish SmartFireWeb.csproj -c Release -o /app --no-restore /p:UseAppHost=false \
 && rm -f /app/appsettings.Local.json

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
ENV TZ=Asia/Ho_Chi_Minh \
    DOTNET_RUNNING_IN_CONTAINER=true
# Khoá mã hoá cookie đăng nhập (ASP.NET Data Protection) lưu ở đây; compose gắn volume để
# khởi động lại container không làm mọi người bị đăng xuất.
RUN mkdir -p /home/app/.aspnet/DataProtection-Keys && chown -R app:app /home/app/.aspnet
COPY --from=build --chown=root:root /app ./
USER app
EXPOSE 5000
ENTRYPOINT ["dotnet", "SmartFireWeb.dll"]
