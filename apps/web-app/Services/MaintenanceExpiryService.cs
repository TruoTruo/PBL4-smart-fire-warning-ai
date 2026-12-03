namespace SmartFireWeb.Services;

/// <summary>
/// Chạy ngầm: cứ 30 giây kiểm tra các trạm đặt "Bảo trì đến lúc…" đã quá hạn
/// thì chuyển về Active để báo động hoạt động lại, ghi nhật ký và cập nhật dashboard.
/// Tránh trường hợp quên tắt chế độ bảo trì làm trạm bị tắt báo động mãi.
/// </summary>
public sealed class MaintenanceExpiryService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private readonly DatabaseService _db;
    private readonly DashboardBroadcaster _broadcaster;
    private readonly ILogger<MaintenanceExpiryService> _logger;

    public MaintenanceExpiryService(DatabaseService db, DashboardBroadcaster broadcaster, ILogger<MaintenanceExpiryService> logger)
    {
        _db = db;
        _broadcaster = broadcaster;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                var expired = await _db.ExpireMaintenanceAsync();
                foreach (var id in expired)
                {
                    _logger.LogInformation("Trạm {DeviceId} hết hạn bảo trì, chuyển về Active", id);
                    await _db.LogActivityAsync(null, "Hệ thống", "device.maintenance_expire", "device", id,
                        "Hết hạn bảo trì, tự bật lại báo động");
                }
                if (expired.Count > 0) _broadcaster.Request();
            }
            catch (Exception ex)
            {
                // CSDL tạm mất kết nối: bỏ qua, lần sau thử lại
                _logger.LogWarning("Không kiểm tra được hạn bảo trì: {Message}", ex.Message);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
