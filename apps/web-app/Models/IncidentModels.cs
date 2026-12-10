namespace SmartFireWeb.Models;

/// <summary>
/// Sự cố: các cảnh báo liên tiếp của cùng một trạm (cách nhau không quá 30 phút) gom lại,
/// có dòng thời gian, các bước xử lý và kết quả khi đóng.
/// (Khác "phiếu sự cố" cũ: phiếu là của từng cảnh báo.)
/// </summary>
public sealed record FireIncidentModel(
    long IncidentId,
    string DeviceId,
    string DeviceName,
    int? ZoneId,
    string ZoneName,
    int? ManagerUserId,
    string? ManagerName,
    string? ManagerPhone,
    DateTime StartedAt,
    DateTime LastAlertAt,
    string MaxSeverity,
    int AlertCount,
    string Status,                // Open / Closed
    string? Resolution,
    string? ClosingNote,
    string? ClosedByName,
    DateTime? ClosedAt,
    DateTime? NotifiedAt,         // đã gửi Telegram cho người phụ trách
    DateTime? EscalatedAt,        // đã gửi Telegram leo thang
    int UnackedCount,             // số cảnh báo trong sự cố chưa ai nhận
    string? AckByName,            // người nhận xử lý đầu tiên
    DateTime? AckAt,
    bool Overdue,                 // còn cảnh báo quá hạn chưa ai nhận (AlertPolicy)
    IReadOnlyList<string> StepsDone,
    long? SnapshotAlertId);       // cảnh báo có ảnh mới nhất của sự cố (để xem ảnh)

/// <summary>Một dòng trên dòng thời gian sự cố (bước xử lý, ghi chú, tin Telegram đã gửi).</summary>
public sealed record IncidentStepModel(
    long StepId,
    string Step,
    string? Note,
    string UserName,
    DateTime CreatedAt);

/// <summary>Chi tiết sự cố: thông tin chung, các cảnh báo, các bước đã làm.</summary>
public sealed record FireIncidentDetail(
    FireIncidentModel Incident,
    IReadOnlyList<AlertModel> Alerts,
    IReadOnlyList<IncidentStepModel> Steps);

/// <summary>Một tin Telegram cần gửi cho sự cố (báo cháy lần đầu hoặc leo thang).</summary>
public sealed record TelegramJob(
    long IncidentId,
    string DeviceId,
    string DeviceName,
    string ZoneName,
    string? ManagerName,
    string? ManagerPhone,
    DateTime StartedAt,
    int AlertCount,
    long? SnapshotAlertId,
    IReadOnlyList<(string Name, string ChatId)> Recipients);

/// <summary>Cán bộ gắn với một chat Telegram (để nhận xử lý sự cố ngay trên Telegram).</summary>
public sealed record TelegramUser(int UserId, string FullName, string Role)
{
    public bool IsAdmin => Role == "Admin";
}

/// <summary>
/// Thống kê sự cố bắt đầu trong khoảng ngày của báo cáo (thời gian tính bằng giây).
///   nhận xử lý   từ lúc bắt đầu tới lúc cảnh báo đầu tiên của sự cố được nhận
///   khống chế    từ lúc bắt đầu tới bước "Contained" đầu tiên
///   đóng         từ lúc bắt đầu tới lúc cán bộ đóng (sự cố hệ thống tự đóng không tính)
///   FalseAlarmRate = số báo nhầm / số sự cố đã đóng có ghi kết quả (null nếu chưa có)
/// </summary>
public sealed record IncidentReportSummary(
    int Total,
    int High,
    int Medium,
    int Low,
    int Open,
    int Closed,
    int Handled,
    int FalseAlarm,
    int Test,
    int NoResolution,             // đã đóng nhưng không có kết quả (thường là hệ thống tự đóng)
    int AutoClosed,               // hệ thống tự đóng vì lâu không có cảnh báo mới
    double? FalseAlarmRate,
    int Acknowledged,             // số sự cố đã có người nhận
    double? AvgAckSeconds,
    int? MaxAckSeconds,
    int Contained,                // số sự cố có bước "Đã khống chế"
    double? AvgContainSeconds,
    double? AvgCloseSeconds,
    int? MaxCloseSeconds);

/// <summary>Một dòng thống kê sự cố theo khu vực (chỉ khu vực có sự cố trong kỳ).</summary>
public sealed record IncidentZoneReportRow(
    int? ZoneId,
    string ZoneName,
    int Total,
    int High,
    int Open,
    int Handled,
    int FalseAlarm,
    int Test,
    int AutoClosed,
    double? FalseAlarmRate,
    double? AvgAckSeconds,
    double? AvgContainSeconds,
    double? AvgCloseSeconds);
