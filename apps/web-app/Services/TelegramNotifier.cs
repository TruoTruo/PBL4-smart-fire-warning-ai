using System.Net.Http.Headers;
using System.Text.Json;

namespace SmartFireWeb.Services;

/// <summary>
/// Gửi báo cháy qua Telegram, chạy ngầm cùng web (5 giây kiểm tra một lần):
///   - Sự cố lên Mức 2: gửi ảnh chụp + thông tin cho người phụ trách khu vực (chưa có người phụ trách
///     hoặc người đó chưa cài Telegram thì gửi cho quản trị viên).
///   - Quá 5 phút chưa ai nhận xử lý: gửi tiếp cho mọi quản trị viên (leo thang).
///   - Ai nhắn cho bot (ví dụ /start) thì bot trả lời chat id của người đó, để quản trị viên nhập vào tài khoản.
/// Chưa đặt Telegram:BotToken thì dịch vụ không làm gì.
/// </summary>
public sealed class TelegramNotifier : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private readonly DatabaseService _db;
    private readonly AppSettings _settings;
    private readonly IHttpClientFactory _httpFactory;
    private readonly DashboardBroadcaster _broadcaster;
    private readonly ILogger<TelegramNotifier> _logger;
    private long _updateOffset;
    private string? _lastError;

    public TelegramNotifier(DatabaseService db, AppSettings settings, IHttpClientFactory httpFactory,
        DashboardBroadcaster broadcaster, ILogger<TelegramNotifier> logger)
    {
        _db = db;
        _settings = settings;
        _httpFactory = httpFactory;
        _broadcaster = broadcaster;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.TelegramEnabled)
        {
            _logger.LogInformation("Chưa đặt Telegram:BotToken, không gửi báo cháy qua Telegram");
            return;
        }
        _logger.LogInformation("Đã bật gửi báo cháy qua Telegram");

        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await AnswerChatIdRequestsAsync(stoppingToken);
                await SendPendingAsync(stoppingToken);
                _lastError = null;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // cùng một lỗi (mất mạng, CSDL tắt) chỉ ghi log một lần
                if (ex.Message != _lastError) _logger.LogWarning("Telegram: {Message}", ex.Message);
                _lastError = ex.Message;
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task SendPendingAsync(CancellationToken ct)
    {
        var (notify, escalate) = await _db.GetTelegramJobsAsync();
        bool changed = false;

        foreach (var job in notify)
        {
            string text =
                $"BÁO CHÁY MỨC 2 · {job.ZoneName}\n" +
                $"Trạm: {job.DeviceId} ({job.DeviceName})\n" +
                $"Bắt đầu: {job.StartedAt:HH:mm:ss dd/MM/yyyy} · {job.AlertCount} cảnh báo\n" +
                Contact(job) +
                "Vào trang web để nhận xử lý." + Link();
            changed |= await DeliverAsync(job, text, "Notified", ct);
        }

        foreach (var job in escalate)
        {
            int minutes = (int)Math.Max(1, (AppClock.Now - job.StartedAt).TotalMinutes);
            string text =
                $"QUÁ HẠN: báo cháy ở {job.ZoneName} đã {minutes} phút chưa ai nhận xử lý\n" +
                $"Trạm: {job.DeviceId} ({job.DeviceName})\n" +
                $"Bắt đầu: {job.StartedAt:HH:mm:ss dd/MM/yyyy} · {job.AlertCount} cảnh báo\n" +
                Contact(job) +
                "Mọi cán bộ đều nhận xử lý được." + Link();
            changed |= await DeliverAsync(job, text, "Escalated", ct);
        }

        if (changed) _broadcaster.Request();
    }

    private static string Contact(Models.TelegramJob job) =>
        job.ManagerName is null ? "Khu vực chưa có người phụ trách\n"
            : $"Người phụ trách: {job.ManagerName}" + (job.ManagerPhone is null ? "" : $" · {job.ManagerPhone}") + "\n";

    private string Link() => string.IsNullOrWhiteSpace(_settings.PublicUrl) ? "" : "\n" + _settings.PublicUrl.Trim();

    /// <summary>Gửi cho từng người nhận; có ít nhất một người nhận được (hoặc không có ai để gửi) thì đánh dấu đã gửi.</summary>
    private async Task<bool> DeliverAsync(Models.TelegramJob job, string text, string kind, CancellationToken ct)
    {
        if (job.Recipients.Count == 0)
        {
            await _db.MarkTelegramSentAsync(job.IncidentId, kind, "Không gửi Telegram: chưa có cán bộ nào cài chat id");
            return true;
        }

        byte[]? photo = null;
        if (job.SnapshotAlertId is long alertId && await _db.GetAlertSnapshotAsync(alertId) is string b64)
        {
            try { photo = Convert.FromBase64String(StripDataUrl(b64)); } catch (FormatException) { photo = null; }
        }

        var sent = new List<string>();
        var failed = new List<string>();
        foreach (var (name, chatId) in job.Recipients)
        {
            var error = await SendAsync(chatId, text, photo, ct);
            if (error is null) sent.Add(name);
            else
            {
                failed.Add(name);
                _logger.LogWarning("Không gửi được Telegram sự cố #{Id} cho {Name}: {Error}", job.IncidentId, name, error);
            }
        }
        if (sent.Count == 0) return false;   // lần sau thử lại

        string note = "Đã gửi Telegram cho " + string.Join(", ", sent) + (photo is null ? "" : " (kèm ảnh)")
            + (failed.Count > 0 ? "; không gửi được cho " + string.Join(", ", failed) : "");
        await _db.MarkTelegramSentAsync(job.IncidentId, kind, note);
        _logger.LogInformation("Sự cố #{Id}: {Note}", job.IncidentId, note);
        return true;
    }

    private static string StripDataUrl(string s)
    {
        int comma = s.IndexOf(',');
        return s.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0 ? s[(comma + 1)..] : s;
    }

    private string ApiUrl(string method) =>
        $"{_settings.TelegramApiBase.TrimEnd('/')}/bot{_settings.TelegramBotToken}/{method}";

    /// <summary>Gửi một tin (có ảnh thì sendPhoto, chú thích tối đa 1024 ký tự). Trả về null nếu thành công, ngược lại là lỗi.</summary>
    public async Task<string?> SendAsync(string chatId, string text, byte[]? photo, CancellationToken ct = default)
    {
        if (!_settings.TelegramEnabled) return "Chưa đặt Telegram:BotToken";
        try
        {
            var client = _httpFactory.CreateClient("telegram");
            HttpResponseMessage res;
            if (photo is not null)
            {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(chatId), "chat_id");
                form.Add(new StringContent(text.Length > 1024 ? text[..1021] + "..." : text), "caption");
                var file = new ByteArrayContent(photo);
                file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                form.Add(file, "photo", "canh-bao.jpg");
                res = await client.PostAsync(ApiUrl("sendPhoto"), form, ct);
            }
            else
            {
                using var body = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["chat_id"] = chatId,
                    ["text"] = text,
                });
                res = await client.PostAsync(ApiUrl("sendMessage"), body, ct);
            }
            using (res)
            {
                if (res.IsSuccessStatusCode) return null;
                string detail = await res.Content.ReadAsStringAsync(ct);
                return $"HTTP {(int)res.StatusCode} {Describe(detail)}";
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // không đưa token (nằm trong URL) vào thông báo lỗi
            return ex is TaskCanceledException ? "quá thời gian chờ" : "lỗi mạng: " + ex.Message.Replace(_settings.TelegramBotToken, "***");
        }
    }

    private static string Describe(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
        }
        catch (JsonException) { return ""; }
    }

    /// <summary>Đọc tin người dùng nhắn cho bot, trả lời chat id để quản trị viên nhập vào tài khoản.</summary>
    private async Task AnswerChatIdRequestsAsync(CancellationToken ct)
    {
        var client = _httpFactory.CreateClient("telegram");
        using var res = await client.GetAsync(ApiUrl($"getUpdates?timeout=0&offset={_updateOffset}"), ct);
        if (!res.IsSuccessStatusCode) return;
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("result", out var updates)) return;

        foreach (var u in updates.EnumerateArray())
        {
            _updateOffset = Math.Max(_updateOffset, u.GetProperty("update_id").GetInt64() + 1);
            if (!u.TryGetProperty("message", out var msg) || !msg.TryGetProperty("chat", out var chat)) continue;
            string chatId = chat.GetProperty("id").GetRawText();
            await SendAsync(chatId,
                $"Chat ID của bạn: {chatId}\nGửi số này cho quản trị viên hệ thống cảnh báo cháy để nhận báo cháy qua Telegram.",
                null, ct);
        }
    }
}
