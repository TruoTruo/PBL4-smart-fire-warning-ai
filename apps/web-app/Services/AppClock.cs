namespace SmartFireWeb.Services;

/// <summary>
/// Đồng hồ chung của hệ thống: giờ Việt Nam (UTC+7, không đổi giờ theo mùa).
/// Mọi mốc thời gian (AlertTime, RecordedAt, AcknowledgedAt, quá hạn, hạn bảo trì...) đều lấy từ đây,
/// nên máy chạy web-app / mqtt-subscriber / MySQL đặt múi giờ nào cũng không làm lệch giờ quá hạn.
/// mqtt-subscriber dùng cùng công thức (VietnamNow trong Program.cs).
/// </summary>
public static class AppClock
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(7);

    public static DateTime Now => DateTime.SpecifyKind(DateTime.UtcNow + Offset, DateTimeKind.Unspecified);
}
