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
