using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SmartFireWeb.Services;

/// <summary>
/// Báo cháy qua Telegram hai chiều, chạy ngầm cùng web (5 giây kiểm tra một lần):
///   - Sự cố lên Mức 2: gửi ảnh chụp + thông tin cho người phụ trách khu vực (chưa có người phụ trách
///     hoặc người đó chưa cài Telegram thì gửi cho quản trị viên).
///   - Quá 5 phút chưa ai nhận xử lý: gửi tiếp cho mọi quản trị viên (leo thang).
///   - Tin có nút "Nhận xử lý": cán bộ bấm là nhận cả sự cố (cùng luật quyền như trên trang web),
///     và nút "Mở trang web" khi đặt App:PublicUrl (http/https).
///   - Cán bộ đã gắn chat id nhắn /sucodangmo: bot trả danh sách sự cố đang mở.
///   - Người khác nhắn bot (ví dụ /start) thì bot trả lời chat id của người đó, để quản trị viên nhập vào tài khoản.
/// Chưa đặt Telegram:BotToken thì dịch vụ không làm gì.
/// </summary>
public sealed class TelegramNotifier : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private const string OpenIncidentsCommand = "sucodangmo";
    private const string ViaTelegram = "qua Telegram";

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
                await HandleUpdatesAsync(stoppingToken);
                await SendPendingAsync(stoppingToken);
                _lastError = null;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // cùng một lỗi (mất mạng, CSDL tắt) chỉ ghi log một lần; không để lộ token
                string message = Mask(ex.Message);
                if (message != _lastError) _logger.LogWarning("Telegram: {Message}", message);
                _lastError = message;
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private string Mask(string s) =>
        string.IsNullOrEmpty(_settings.TelegramBotToken) ? s : s.Replace(_settings.TelegramBotToken, "***");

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
                "Bấm \"Nhận xử lý\" bên dưới hoặc vào trang web để nhận xử lý." + Link();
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

    /// <summary>Địa chỉ trang web trong nội dung tin, chỉ khi không làm được nút "Mở trang web" (không phải http/https).</summary>
    private string Link() =>
        string.IsNullOrWhiteSpace(_settings.PublicUrl) || TelegramFormat.WebButtonUrl(_settings.PublicUrl) is not null
            ? "" : "\n" + _settings.PublicUrl.Trim();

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

        string? keyboard = TelegramFormat.BuildKeyboardJson(job.IncidentId, _settings.PublicUrl);
        var sent = new List<string>();
        var failed = new List<string>();
        foreach (var (name, chatId) in job.Recipients)
        {
            var error = await SendAsync(chatId, text, photo, ct, keyboard);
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

    /// <summary>
    /// Gửi một tin (có ảnh thì sendPhoto, chú thích tối đa 1024 ký tự), replyMarkup là JSON inline_keyboard (không bắt buộc).
    /// Trả về null nếu thành công, ngược lại là lỗi.
    /// </summary>
    public async Task<string?> SendAsync(string chatId, string text, byte[]? photo, CancellationToken ct = default,
        string? replyMarkup = null)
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
                form.Add(new StringContent(text.Length > TelegramFormat.CaptionLimit
                    ? text[..(TelegramFormat.CaptionLimit - 3)] + "..." : text), "caption");
                if (replyMarkup is not null) form.Add(new StringContent(replyMarkup), "reply_markup");
                var file = new ByteArrayContent(photo);
                file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
                form.Add(file, "photo", "canh-bao.jpg");
                res = await client.PostAsync(ApiUrl("sendPhoto"), form, ct);
            }
            else
            {
                var fields = new Dictionary<string, string>
                {
                    ["chat_id"] = chatId,
                    ["text"] = text.Length > TelegramFormat.TextLimit ? text[..(TelegramFormat.TextLimit - 3)] + "..." : text,
                };
                if (replyMarkup is not null) fields["reply_markup"] = replyMarkup;
                using var body = new FormUrlEncodedContent(fields);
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
            return ex is TaskCanceledException ? "quá thời gian chờ" : "lỗi mạng: " + Mask(ex.Message);
        }
    }

    /// <summary>Gọi một phương thức Bot API dạng form (answerCallbackQuery, editMessage...). Lỗi mạng bị bỏ qua, trả về false.</summary>
    private async Task<bool> PostAsync(string method, Dictionary<string, string> fields, CancellationToken ct)
    {
        try
        {
            var client = _httpFactory.CreateClient("telegram");
            using var body = new FormUrlEncodedContent(fields);
            using var res = await client.PostAsync(ApiUrl(method), body, ct);
            return res.IsSuccessStatusCode;
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            return false;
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

    // ============================================================
    // TIN NHẮN TỚI BOT (getUpdates): bấm nút, lệnh, hỏi chat id
    // ============================================================

    private async Task HandleUpdatesAsync(CancellationToken ct)
    {
        var client = _httpFactory.CreateClient("telegram");
        string allowed = Uri.EscapeDataString("[\"message\",\"callback_query\"]");
        using var res = await client.GetAsync(
            ApiUrl($"getUpdates?timeout=0&offset={_updateOffset}&allowed_updates={allowed}"), ct);
        if (!res.IsSuccessStatusCode) return;
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("result", out var updates) || updates.ValueKind != JsonValueKind.Array) return;

        foreach (var u in updates.EnumerateArray())
        {
            // Tăng offset trước khi xử lý: một tin gây lỗi không bị đọc lại mãi
            if (u.TryGetProperty("update_id", out var uid) && uid.TryGetInt64(out long updateId))
                _updateOffset = Math.Max(_updateOffset, updateId + 1);
            try
            {
                if (u.TryGetProperty("callback_query", out var cq)) await HandleCallbackAsync(cq, ct);
                else if (u.TryGetProperty("message", out var msg)) await HandleMessageAsync(msg, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning("Telegram: lỗi khi xử lý tin nhắn tới bot: {Message}", Mask(ex.Message));
            }
        }
    }

    private static string? IdOf(JsonElement parent, string property) =>
        parent.TryGetProperty(property, out var obj) && obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty("id", out var id) ? id.GetRawText() : null;

    /// <summary>Tìm cán bộ theo id người gửi, không có thì theo id cuộc trò chuyện.</summary>
    private async Task<Models.TelegramUser?> FindUserAsync(string? fromId, string? chatId)
    {
        if (fromId is not null && await _db.GetUserByTelegramChatIdAsync(fromId) is { } byFrom) return byFrom;
        if (chatId is not null && chatId != fromId) return await _db.GetUserByTelegramChatIdAsync(chatId);
        return null;
    }

    private async Task HandleMessageAsync(JsonElement msg, CancellationToken ct)
    {
        string? chatId = IdOf(msg, "chat");
        if (chatId is null) return;
        string? text = msg.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

        if (TelegramFormat.IsCommand(text, OpenIncidentsCommand)
            && await FindUserAsync(IdOf(msg, "from"), chatId) is not null)
        {
            var incidents = await _db.GetOpenIncidentsAsync();
            await SendAsync(chatId, TelegramFormat.FormatOpenIncidents(incidents), null, ct);
            return;
        }

        await SendAsync(chatId,
            $"Chat ID của bạn: {chatId}\nGửi số này cho quản trị viên hệ thống cảnh báo cháy để nhận báo cháy qua Telegram." +
            $"\nCán bộ đã gắn Chat ID: nhắn /{OpenIncidentsCommand} để xem các sự cố đang mở.",
            null, ct);
    }

    private async Task HandleCallbackAsync(JsonElement cq, CancellationToken ct)
    {
        if (!cq.TryGetProperty("id", out var idEl)) return;
        string callbackId = idEl.ValueKind == JsonValueKind.String ? idEl.GetString()! : idEl.GetRawText();
        string? data = cq.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
        JsonElement? message = cq.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object ? m : null;

        if (!TelegramFormat.TryParseAckCallback(data, out long incidentId))
        {
            await AnswerCallbackAsync(callbackId, "Nút này không còn dùng được.", true, ct);
            return;
        }

        var user = await FindUserAsync(IdOf(cq, "from"), message is { } mm ? IdOf(mm, "chat") : null);
        if (user is null)
        {
            await AnswerCallbackAsync(callbackId, "Tài khoản Telegram này chưa gắn với cán bộ nào", true, ct);
            return;
        }

        // Cùng luật quyền như trang web (IncidentPermission)
        var access = await _db.CheckIncidentAccessAsync(incidentId, user.UserId, user.IsAdmin);
        switch (access)
        {
            case IncidentAccess.NotFound:
                await AnswerCallbackAsync(callbackId, $"Không tìm thấy sự cố #{incidentId}", true, ct);
                return;
            case IncidentAccess.Closed:
                await AnswerCallbackAsync(callbackId, "Sự cố đã đóng", true, ct);
                if (message is { } closedMsg) await MarkMessageAsync(closedMsg, "Sự cố đã đóng", ct);
                return;
            case IncidentAccess.Forbidden:
                await AnswerCallbackAsync(callbackId, IncidentPermission.ForbiddenMessage, true, ct);
                return;
        }

        var (count, byName, at) = await _db.AcknowledgeIncidentAsync(incidentId, user.UserId, user.FullName, ViaTelegram);
        if (count == 0)
        {
            string who = byName ?? "cán bộ khác";
            await AnswerCallbackAsync(callbackId,
                $"Đã có {who} nhận" + (at is DateTime t ? " lúc " + t.ToString("HH:mm", CultureInfo.InvariantCulture) : ""), true, ct);
            if (message is { } ackedMsg && at is DateTime when)
                await MarkMessageAsync(ackedMsg, TelegramFormat.AckedLine(who, when), ct);
            return;
        }

        string detail = $"Nhận {count} cảnh báo · {ViaTelegram}"
            + (access == IncidentAccess.AllowedEscalated ? " · " + IncidentPermission.EscalatedNote : "");
        await _db.LogActivityAsync(user.UserId, user.FullName, "incident.ack", "incident",
            incidentId.ToString(CultureInfo.InvariantCulture), detail);
        _broadcaster.Request();
        _logger.LogInformation("Sự cố #{Id}: {Name} nhận xử lý qua Telegram ({Count} cảnh báo)", incidentId, user.FullName, count);

        await AnswerCallbackAsync(callbackId, $"Đã nhận xử lý sự cố #{incidentId}", false, ct);
        if (message is { } msg) await MarkMessageAsync(msg, TelegramFormat.AckedLine(user.FullName, AppClock.Now), ct);
    }

    private Task AnswerCallbackAsync(string callbackId, string text, bool alert, CancellationToken ct) =>
        PostAsync("answerCallbackQuery", new()
        {
            ["callback_query_id"] = callbackId,
            ["text"] = text.Length > 200 ? text[..197] + "..." : text,
            ["show_alert"] = alert ? "true" : "false",
        }, ct);

    /// <summary>
    /// Bỏ nút "Nhận xử lý" của tin gốc (giữ nút mở trang web) và thêm một dòng vào cuối tin.
    /// Tin có ảnh thì sửa chú thích, không thì sửa nội dung. Lỗi (tin quá cũ, đã sửa...) bị bỏ qua.
    /// </summary>
    private async Task MarkMessageAsync(JsonElement message, string line, CancellationToken ct)
    {
        string? chatId = IdOf(message, "chat");
        if (chatId is null || !message.TryGetProperty("message_id", out var mid)) return;

        bool isPhoto = message.TryGetProperty("photo", out _) || message.TryGetProperty("caption", out _);
        string original = message.TryGetProperty(isPhoto ? "caption" : "text", out var o) && o.ValueKind == JsonValueKind.String
            ? o.GetString() ?? "" : "";
        string updated = original.Contains(line, StringComparison.Ordinal) ? original
            : TelegramFormat.AppendLine(original, line, isPhoto ? TelegramFormat.CaptionLimit : TelegramFormat.TextLimit);

        var fields = new Dictionary<string, string>
        {
            ["chat_id"] = chatId,
            ["message_id"] = mid.GetRawText(),
            [isPhoto ? "caption" : "text"] = updated,
            ["reply_markup"] = TelegramFormat.BuildKeyboardJson(null, _settings.PublicUrl) ?? "{\"inline_keyboard\":[]}",
        };
        await PostAsync(isPhoto ? "editMessageCaption" : "editMessageText", fields, ct);
    }
}
