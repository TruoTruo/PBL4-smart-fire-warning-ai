namespace SmartFireWeb.Services;

/// <summary>Kết quả kiểm tra quyền xử lý một sự cố.</summary>
public enum IncidentAccess
{
    Allowed,
    /// <summary>Được xử lý thay khu vực khác vì sự cố đã quá hạn (leo thang).</summary>
    AllowedEscalated,
    NotFound,
    Closed,
    Forbidden,
}

/// <summary>
/// Quyền xử lý sự cố, dùng chung cho trang web (/api/incidents) và nút "Nhận xử lý" trên Telegram:
/// Admin xử lý mọi khu vực; cán bộ thường chỉ xử lý khu vực mình phụ trách hoặc khu vực chưa có người phụ trách;
/// sự cố quá hạn thì cán bộ nào cũng xử lý được (leo thang). Sự cố đã đóng thì không xử lý được nữa.
/// </summary>
public static class IncidentPermission
{
    /// <summary>Ghi chú thêm vào nhật ký khi xử lý thay khu vực khác.</summary>
    public const string EscalatedNote = "Leo thang: xử lý thay khu vực khác vì quá hạn";

    public const string ForbiddenMessage =
        "Chỉ cán bộ phụ trách khu vực này hoặc quản trị viên mới được xử lý sự cố (trừ khi sự cố đã quá hạn).";

    public static bool CanHandleZone(bool isAdmin, int userId, int? managerUserId) =>
        isAdmin || managerUserId is null || managerUserId == userId;

    public static IncidentAccess Decide(bool exists, int? managerUserId, bool overdue, bool closed,
        bool isAdmin, int userId, bool allowClosed = false)
    {
        if (!exists) return IncidentAccess.NotFound;
        if (closed && !allowClosed) return IncidentAccess.Closed;
        if (CanHandleZone(isAdmin, userId, managerUserId)) return IncidentAccess.Allowed;
        return overdue ? IncidentAccess.AllowedEscalated : IncidentAccess.Forbidden;
    }
}

public sealed partial class DatabaseService
{
    /// <summary>Kiểm tra quyền xử lý sự cố của một cán bộ (xem <see cref="IncidentPermission"/>). Lỗi CSDL được ném ra.</summary>
    public async Task<IncidentAccess> CheckIncidentAccessAsync(long incidentId, int userId, bool isAdmin, bool allowClosed = false)
    {
        var (exists, managerUserId, overdue, closed) = await GetIncidentAccessAsync(incidentId);
        return IncidentPermission.Decide(exists, managerUserId, overdue, closed, isAdmin, userId, allowClosed);
    }
}
