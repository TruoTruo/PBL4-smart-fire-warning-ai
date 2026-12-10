using SmartFireWeb.Services;

namespace SmartFire.Tests;

/// <summary>Biến môi trường dùng chung cả tiến trình: các lớp đụng tới chúng không chạy song song.</summary>
[CollectionDefinition("BienMoiTruong", DisableParallelization = true)]
public class EnvironmentCollection { }

/// <summary>
/// Thứ tự đọc cấu hình: mặc định → appsettings.json → appsettings.Local.json → biến môi trường.
/// Mỗi test dùng thư mục tạm riêng và xoá sạch các biến môi trường liên quan trước/sau khi chạy.
/// </summary>
[Collection("BienMoiTruong")]
public sealed class AppSettingsTests : IDisposable
{
    private static readonly string[] EnvKeys =
    [
        "MqttBroker__Host", "MqttBroker__Port", "MqttBroker__Username", "MqttBroker__Password",
        "Database__ConnectionString", "Telegram__BotToken", "Telegram__ApiBase", "App__PublicUrl",
        "Incidents__AutoCloseHours",
    ];

    private readonly Dictionary<string, string?> _saved = new();
    private readonly string _dir;

    public AppSettingsTests()
    {
        foreach (var key in EnvKeys)
        {
            _saved[key] = Environment.GetEnvironmentVariable(key);
            Environment.SetEnvironmentVariable(key, null);
        }
        _dir = Path.Combine(Path.GetTempPath(), "smartfire-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        foreach (var (key, value) in _saved) Environment.SetEnvironmentVariable(key, value);
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private void WriteJson(string fileName, string json) => File.WriteAllText(Path.Combine(_dir, fileName), json);

    [Fact]
    public void KhongCoFile_DungGiaTriMacDinh()
    {
        var s = AppSettings.Load(_dir);
        Assert.Equal(AppSettings.DefaultConnectionString, s.ConnectionString);
        Assert.Equal(AppSettings.DefaultMqttHost, s.MqttHost);
        Assert.Equal(AppSettings.DefaultMqttPort, s.MqttPort);
        Assert.Equal("", s.MqttUsername);
        Assert.Equal("", s.MqttPassword);
        Assert.Equal("", s.TelegramBotToken);
        Assert.False(s.TelegramEnabled);
        Assert.Equal("https://api.telegram.org", s.TelegramApiBase);
        Assert.Equal("", s.PublicUrl);
    }

    [Fact]
    public void FileJson_GhiDeMacDinh_VaLocalGhiDeJson()
    {
        WriteJson("appsettings.json", """
            {
              // chú thích và dấu phẩy thừa vẫn đọc được
              "MqttBroker": { "Host": "10.0.0.1", "Port": 1884, "Username": "pi", "Password": "p1", },
              "Database": { "ConnectionString": "Server=db;Database=A;" },
              "Telegram": { "BotToken": " tok-json ", "ApiBase": "http://fake-telegram" },
              "App": { "PublicUrl": "https://canhbao.example" }
            }
            """);
        WriteJson("appsettings.Local.json", """
            { "MqttBroker": { "Host": "10.0.0.2", "Password": "p2" } }
            """);

        var s = AppSettings.Load(_dir);
        Assert.Equal("10.0.0.2", s.MqttHost);          // Local ghi đè
        Assert.Equal(1884, s.MqttPort);                // giữ từ appsettings.json
        Assert.Equal("pi", s.MqttUsername);
        Assert.Equal("p2", s.MqttPassword);
        Assert.Equal("Server=db;Database=A;", s.ConnectionString);
        Assert.Equal("tok-json", s.TelegramBotToken);  // được cắt khoảng trắng
        Assert.True(s.TelegramEnabled);
        Assert.Equal("http://fake-telegram", s.TelegramApiBase);
        Assert.Equal("https://canhbao.example", s.PublicUrl);
    }

    [Fact]
    public void GiaTriRongTrongJson_KhongGhiDe()
    {
        WriteJson("appsettings.json", """
            {
              "MqttBroker": { "Host": "10.0.0.1", "Username": "pi", "Password": "p1" },
              "Database": { "ConnectionString": "Server=db;Database=A;" },
              "Telegram": { "BotToken": "tok-json" }
            }
            """);
        // File Local để trống các khoá (mẫu chưa điền) thì không được xoá cấu hình đã có
        WriteJson("appsettings.Local.json", """
            {
              "MqttBroker": { "Host": "", "Port": "abc", "Username": "", "Password": "" },
              "Database": { "ConnectionString": "   " },
              "Telegram": { "BotToken": "", "ApiBase": " " },
              "App": { "PublicUrl": "" }
            }
            """);

        var s = AppSettings.Load(_dir);
        Assert.Equal("10.0.0.1", s.MqttHost);
        Assert.Equal(AppSettings.DefaultMqttPort, s.MqttPort);
        Assert.Equal("pi", s.MqttUsername);
        Assert.Equal("p1", s.MqttPassword);
        Assert.Equal("Server=db;Database=A;", s.ConnectionString);
        Assert.Equal("tok-json", s.TelegramBotToken);
        Assert.Equal("https://api.telegram.org", s.TelegramApiBase);
        Assert.Equal("", s.PublicUrl);
    }

    [Fact]
    public void BienMoiTruong_GhiDeTatCaFileJson()
    {
        WriteJson("appsettings.json", """
            {
              "MqttBroker": { "Host": "10.0.0.1", "Port": 1884, "Username": "pi", "Password": "p1" },
              "Database": { "ConnectionString": "Server=db;Database=A;" },
              "Telegram": { "BotToken": "tok-json" }
            }
            """);
        Environment.SetEnvironmentVariable("MqttBroker__Host", "mqtt");
        Environment.SetEnvironmentVariable("MqttBroker__Port", "8883");
        Environment.SetEnvironmentVariable("MqttBroker__Username", "web");
        Environment.SetEnvironmentVariable("MqttBroker__Password", "secret");
        Environment.SetEnvironmentVariable("Database__ConnectionString", "Server=mysql;Database=B;");
        Environment.SetEnvironmentVariable("Telegram__BotToken", "tok-env");
        Environment.SetEnvironmentVariable("Telegram__ApiBase", "http://env-telegram");
        Environment.SetEnvironmentVariable("App__PublicUrl", "https://env.example");

        var s = AppSettings.Load(_dir);
        Assert.Equal("mqtt", s.MqttHost);
        Assert.Equal(8883, s.MqttPort);
        Assert.Equal("web", s.MqttUsername);
        Assert.Equal("secret", s.MqttPassword);
        Assert.Equal("Server=mysql;Database=B;", s.ConnectionString);
        Assert.Equal("tok-env", s.TelegramBotToken);
        Assert.Equal("http://env-telegram", s.TelegramApiBase);
        Assert.Equal("https://env.example", s.PublicUrl);
    }

    [Fact]
    public void TelegramBotToken_TuBienMoiTruong_BatTelegram()
    {
        Assert.False(AppSettings.Load(_dir).TelegramEnabled);
        Environment.SetEnvironmentVariable("Telegram__BotToken", "123:abc");
        var s = AppSettings.Load(_dir);
        Assert.True(s.TelegramEnabled);
        Assert.Equal("123:abc", s.TelegramBotToken);
    }

    [Fact]
    public void TaiKhoanMqtt_ChiTuBienMoiTruong_KhongCanFile()
    {
        Environment.SetEnvironmentVariable("MqttBroker__Username", "pi-node");
        Environment.SetEnvironmentVariable("MqttBroker__Password", "p@ss word");
        var s = AppSettings.Load(_dir);
        Assert.Equal("pi-node", s.MqttUsername);
        Assert.Equal("p@ss word", s.MqttPassword);
    }

    [Fact]
    public void BienMoiTruongRongHoacSai_KhongGhiDe()
    {
        WriteJson("appsettings.json", """
            { "MqttBroker": { "Host": "10.0.0.1", "Port": 1884, "Username": "pi" }, "Telegram": { "BotToken": "tok-json" } }
            """);
        Environment.SetEnvironmentVariable("MqttBroker__Host", "   ");
        Environment.SetEnvironmentVariable("MqttBroker__Port", "khong-phai-so");
        Environment.SetEnvironmentVariable("Telegram__BotToken", " ");

        var s = AppSettings.Load(_dir);
        Assert.Equal("10.0.0.1", s.MqttHost);
        Assert.Equal(1884, s.MqttPort);
        Assert.Equal("pi", s.MqttUsername);
        Assert.Equal("tok-json", s.TelegramBotToken);
    }

    [Fact]
    public void TuDongSuCo_MacDinh24Gio_JsonVaBienMoiTruongGhiDe()
    {
        Assert.Equal(24, AppSettings.Load(_dir).IncidentAutoCloseHours);

        WriteJson("appsettings.json", """{ "Incidents": { "AutoCloseHours": 12 } }""");
        Assert.Equal(12, AppSettings.Load(_dir).IncidentAutoCloseHours);

        Environment.SetEnvironmentVariable("Incidents__AutoCloseHours", "0");   // 0 = tắt
        Assert.Equal(0, AppSettings.Load(_dir).IncidentAutoCloseHours);

        Environment.SetEnvironmentVariable("Incidents__AutoCloseHours", "-5");  // số âm coi như tắt
        Assert.Equal(0, AppSettings.Load(_dir).IncidentAutoCloseHours);

        Environment.SetEnvironmentVariable("Incidents__AutoCloseHours", "khong-phai-so");   // sai thì giữ giá trị file
        Assert.Equal(12, AppSettings.Load(_dir).IncidentAutoCloseHours);
    }
}
