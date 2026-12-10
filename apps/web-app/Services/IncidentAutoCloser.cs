using MySqlConnector;

namespace SmartFireWeb.Services;

/// <summary>
/// Chạy ngầm: cứ 5 phút đóng các sự cố đang mở đã quá Incidents:AutoCloseHours giờ (mặc định 24)
/// không có cảnh báo mới, để danh sách sự cố đang mở không bị đọng mãi vì quên đóng.
/// Sự cố tự đóng không có kết quả (Resolution NULL), người đóng là "Hệ thống".
/// Đặt Incidents:AutoCloseHours = 0 để tắt.
/// </summary>
public sealed class IncidentAutoCloser : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly DatabaseService _db;
    private readonly DashboardBroadcaster _broadcaster;
    private readonly AppSettings _settings;
    private readonly ILogger<IncidentAutoCloser> _logger;

    public IncidentAutoCloser(DatabaseService db, DashboardBroadcaster broadcaster, AppSettings settings,
        ILogger<IncidentAutoCloser> logger)
    {
        _db = db;
        _broadcaster = broadcaster;
        _settings = settings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int hours = _settings.IncidentAutoCloseHours;
        if (hours <= 0)
        {
            _logger.LogInformation("Tự đóng sự cố đang tắt (Incidents:AutoCloseHours = 0)");
            return;
        }

        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                var closed = await _db.AutoCloseStaleIncidentsAsync(hours);
                foreach (var id in closed)
                {
                    _logger.LogInformation("Tự đóng sự cố {IncidentId} sau {Hours} giờ không có cảnh báo mới", id, hours);
                    await _db.LogActivityAsync(null, DatabaseService.SystemUserName, "incident.auto_close", "incident",
                        id.ToString(), $"Tự đóng sau {hours} giờ không có cảnh báo mới");
                }
                if (closed.Count > 0) _broadcaster.Request();
            }
            catch (MySqlException ex) when (ex.ErrorCode is MySqlErrorCode.NoSuchTable or MySqlErrorCode.BadFieldError)
            {
                // chưa chạy migration 010: không có sự cố để đóng
            }
            catch (Exception ex)
            {
                // CSDL tạm mất kết nối: bỏ qua, lần sau thử lại
                _logger.LogWarning("Không tự đóng được sự cố: {Message}", ex.Message);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
