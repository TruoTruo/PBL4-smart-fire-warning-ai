using System.Text.Json;

namespace SmartFireWeb.Services;

/// <summary>
/// Cấu hình của web-app, dùng ĐÚNG các khóa của mqtt-subscriber:
///   MqttBroker:Host, MqttBroker:Port, MqttBroker:Username, MqttBroker:Password, Database:ConnectionString
///
/// Thứ tự đọc (nguồn sau ghi đè nguồn trước):
///   1. Giá trị mặc định bên dưới (khớp infra/docker-compose.yml)
///   2. appsettings.json cạnh file chạy (có commit)
///   3. appsettings.Local.json (KHÔNG commit) — mỗi máy tự tạo nếu dùng mật khẩu MySQL / IP broker riêng
///   4. Biến môi trường: MqttBroker__Host, MqttBroker__Port, MqttBroker__Username, MqttBroker__Password,
///      Database__ConnectionString, Telegram__BotToken, Telegram__ApiBase, App__PublicUrl,
///      Incidents__AutoCloseHours
/// </summary>
public sealed class AppSettings
{
    public const string DefaultConnectionString =
        "Server=localhost;Port=3307;Database=SmartFireDB;Uid=root;Pwd=YourStrong@Passw0rd;CharSet=utf8mb4;";

    /// <summary>IP máy chạy Mosquitto. PHẢI trùng với BROKER trong main_iot.py và mqtt-subscriber.</summary>
    public const string DefaultMqttHost = "192.168.137.191";
    public const int DefaultMqttPort = 1883;


    public string ConnectionString { get; private set; } = DefaultConnectionString;
    public string MqttHost { get; private set; } = DefaultMqttHost;
    public int MqttPort { get; private set; } = DefaultMqttPort;
    /// <summary>
    /// Tài khoản MQTT, PHẢI trùng MQTT_USERNAME/MQTT_PASSWORD trong infra/.env của broker và Pi.
    /// Không ghi trong code: đặt ở appsettings.Local.json hoặc biến môi trường. Rỗng = kết nối ẩn danh.
    /// </summary>
    public string MqttUsername { get; private set; } = "";
    public string MqttPassword { get; private set; } = "";

    /// <summary>
    /// Bot Telegram gửi báo cháy (tạo bằng @BotFather). Không ghi trong code: đặt Telegram:BotToken
    /// trong appsettings.Local.json hoặc biến môi trường Telegram__BotToken. Rỗng = tắt Telegram.
    /// </summary>
    public string TelegramBotToken { get; private set; } = "";
    /// <summary>Địa chỉ API Telegram (đổi chỉ khi thử nghiệm với máy chủ giả).</summary>
    public string TelegramApiBase { get; private set; } = "https://api.telegram.org";
    /// <summary>Địa chỉ trang web gắn vào tin báo cháy (App:PublicUrl), rỗng thì không gắn.</summary>
    public string PublicUrl { get; private set; } = "";
    public bool TelegramEnabled => !string.IsNullOrWhiteSpace(TelegramBotToken);

    public const int DefaultIncidentAutoCloseHours = 24;
    /// <summary>
    /// Sự cố đang mở quá số giờ này không có cảnh báo mới thì hệ thống tự đóng (Incidents:AutoCloseHours,
    /// biến môi trường Incidents__AutoCloseHours). 0 = tắt. Số âm coi như 0.
    /// </summary>
    public int IncidentAutoCloseHours { get; private set; } = DefaultIncidentAutoCloseHours;

    public static AppSettings Load(string? baseDirectory = null)
    {
        var settings = new AppSettings();
        string dir = baseDirectory ?? AppContext.BaseDirectory;
        settings.ApplyJsonFile(Path.Combine(dir, "appsettings.json"));
        settings.ApplyJsonFile(Path.Combine(dir, "appsettings.Local.json"));
        settings.ApplyEnvironment();
        return settings;
    }

    private void ApplyJsonFile(string path)
    {
        if (!File.Exists(path)) return;

        using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        var root = doc.RootElement;

        if (root.TryGetProperty("MqttBroker", out var mqtt))
        {
            if (mqtt.TryGetProperty("Host", out var host) && host.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(host.GetString()))
                MqttHost = host.GetString()!;
            if (mqtt.TryGetProperty("Port", out var port) && port.ValueKind == JsonValueKind.Number
                && port.TryGetInt32(out var portValue))
                MqttPort = portValue;
            if (mqtt.TryGetProperty("Username", out var user) && user.ValueKind == JsonValueKind.String
                && !string.IsNullOrEmpty(user.GetString()))
                MqttUsername = user.GetString()!;
            if (mqtt.TryGetProperty("Password", out var pass) && pass.ValueKind == JsonValueKind.String
                && !string.IsNullOrEmpty(pass.GetString()))
                MqttPassword = pass.GetString()!;
        }

        if (root.TryGetProperty("Telegram", out var tg))
        {
            if (TryGetString(tg, "BotToken") is string token) TelegramBotToken = token;
            if (TryGetString(tg, "ApiBase") is string apiBase) TelegramApiBase = apiBase;
        }
        if (root.TryGetProperty("App", out var app) && TryGetString(app, "PublicUrl") is string url) PublicUrl = url;
        if (root.TryGetProperty("Incidents", out var inc)
            && inc.TryGetProperty("AutoCloseHours", out var ach) && ach.ValueKind == JsonValueKind.Number
            && ach.TryGetInt32(out var achValue))
            IncidentAutoCloseHours = Math.Max(0, achValue);

        if (root.TryGetProperty("Database", out var db)
            && db.TryGetProperty("ConnectionString", out var cs) && cs.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(cs.GetString()))
            ConnectionString = cs.GetString()!;
    }

    private void ApplyEnvironment()
    {
        string? host = Environment.GetEnvironmentVariable("MqttBroker__Host");
        if (!string.IsNullOrWhiteSpace(host)) MqttHost = host;

        if (int.TryParse(Environment.GetEnvironmentVariable("MqttBroker__Port"), out var port)) MqttPort = port;

        string? user = Environment.GetEnvironmentVariable("MqttBroker__Username");
        if (!string.IsNullOrEmpty(user)) MqttUsername = user;
        string? pass = Environment.GetEnvironmentVariable("MqttBroker__Password");
        if (!string.IsNullOrEmpty(pass)) MqttPassword = pass;

        string? token = Environment.GetEnvironmentVariable("Telegram__BotToken");
        if (!string.IsNullOrWhiteSpace(token)) TelegramBotToken = token;
        string? apiBase = Environment.GetEnvironmentVariable("Telegram__ApiBase");
        if (!string.IsNullOrWhiteSpace(apiBase)) TelegramApiBase = apiBase;
        string? url = Environment.GetEnvironmentVariable("App__PublicUrl");
        if (!string.IsNullOrWhiteSpace(url)) PublicUrl = url;
        if (int.TryParse(Environment.GetEnvironmentVariable("Incidents__AutoCloseHours"), out var autoClose))
            IncidentAutoCloseHours = Math.Max(0, autoClose);

        string? cs = Environment.GetEnvironmentVariable("Database__ConnectionString");
        if (!string.IsNullOrWhiteSpace(cs)) ConnectionString = cs;
    }

    private static string? TryGetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;
}
