using MySqlConnector;
using SmartFireWeb.Models;

namespace SmartFireWeb.Services;

/// <summary>
/// Sự cố (bảng Incidents, IncidentSteps) và dữ liệu cho tin Telegram.
/// mqtt-subscriber gom cảnh báo vào sự cố khi ghi AlertHistory; web chỉ đọc, ghi bước xử lý và đóng sự cố.
/// </summary>
public sealed partial class DatabaseService
{
    /// <summary>Các bước xử lý cán bộ đánh dấu trên trang (theo thứ tự hiển thị).</summary>
    public static readonly string[] IncidentActionSteps = ["Verified", "Called114", "PowerCut", "Evacuated", "Contained"];

    private const string IncidentSelectSql = @"
        SELECT i.IncidentId, i.DeviceId, COALESCE(d.DeviceName, i.DeviceId) AS DeviceName,
               d.ZoneId, COALESCE(z.ZoneName, 'Khu vực') AS ZoneName,
               z.ManagerUserId, m.FullName AS ManagerName, m.PhoneNumber AS ManagerPhone,
               i.StartedAt, i.LastAlertAt, i.MaxSeverity, i.AlertCount, i.Status,
               i.Resolution, i.ClosingNote, cb.FullName AS ClosedByName, i.ClosedAt,
               i.NotifiedAt, i.EscalatedAt,
               (SELECT COUNT(*) FROM AlertHistory a WHERE a.IncidentId = i.IncidentId AND a.Acknowledged = FALSE) AS UnackedCount,
               (SELECT MIN(a.AlertTime) FROM AlertHistory a
                 WHERE a.IncidentId = i.IncidentId AND a.Acknowledged = FALSE AND a.Severity = 'High') AS FirstUnackHigh,
               (SELECT MIN(a.AlertTime) FROM AlertHistory a
                 WHERE a.IncidentId = i.IncidentId AND a.Acknowledged = FALSE AND a.Severity = 'Medium') AS FirstUnackMedium,
               (SELECT u.FullName FROM AlertHistory a JOIN Users u ON u.UserId = a.AcknowledgedByUserId
                 WHERE a.IncidentId = i.IncidentId AND a.Acknowledged = TRUE
                 ORDER BY a.AcknowledgedAt ASC LIMIT 1) AS AckByName,
               (SELECT MIN(a.AcknowledgedAt) FROM AlertHistory a
                 WHERE a.IncidentId = i.IncidentId AND a.Acknowledged = TRUE) AS AckAt,
               (SELECT GROUP_CONCAT(DISTINCT s.Step) FROM IncidentSteps s WHERE s.IncidentId = i.IncidentId) AS StepsDone,
               (SELECT MAX(a.AlertId) FROM AlertHistory a
                 WHERE a.IncidentId = i.IncidentId AND a.SnapshotBase64 IS NOT NULL AND a.SnapshotBase64 <> '') AS SnapshotAlertId
        FROM Incidents i
        LEFT JOIN Devices d ON i.DeviceId = d.DeviceId
        LEFT JOIN Zones z ON d.ZoneId = z.ZoneId
        LEFT JOIN Users m ON z.ManagerUserId = m.UserId
        LEFT JOIN Users cb ON i.ClosedByUserId = cb.UserId";

    private static DateTime? GetNullableDate(MySqlDataReader r, string column)
    {
        int i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : r.GetDateTime(i);
    }

    private static FireIncidentModel ReadIncident(MySqlDataReader r)
    {
        // Quá hạn khi còn cảnh báo chưa ai nhận vượt mốc của AlertPolicy (Mức 2: 5 phút, Mức 1: 15 phút)
        var high = GetNullableDate(r, "FirstUnackHigh");
        var medium = GetNullableDate(r, "FirstUnackMedium");
        bool overdue = (high is DateTime h && AlertPolicy.IsOverdue("High", h, false))
                    || (medium is DateTime m && AlertPolicy.IsOverdue("Medium", m, false));
        string? steps = GetNullableString(r, "StepsDone");
        int snapOrdinal = r.GetOrdinal("SnapshotAlertId");
        int zoneOrdinal = r.GetOrdinal("ZoneId");
        int mgrOrdinal = r.GetOrdinal("ManagerUserId");
        return new FireIncidentModel(
            IncidentId: r.GetInt64("IncidentId"),
            DeviceId: r.GetString("DeviceId"),
            DeviceName: r.GetString("DeviceName"),
            ZoneId: r.IsDBNull(zoneOrdinal) ? null : r.GetInt32(zoneOrdinal),
            ZoneName: r.GetString("ZoneName"),
            ManagerUserId: r.IsDBNull(mgrOrdinal) ? null : r.GetInt32(mgrOrdinal),
            ManagerName: GetNullableString(r, "ManagerName"),
            ManagerPhone: GetNullableString(r, "ManagerPhone"),
            StartedAt: r.GetDateTime("StartedAt"),
            LastAlertAt: r.GetDateTime("LastAlertAt"),
            MaxSeverity: r.GetString("MaxSeverity"),
            AlertCount: r.GetInt32("AlertCount"),
            Status: r.GetString("Status"),
            Resolution: GetNullableString(r, "Resolution"),
            ClosingNote: GetNullableString(r, "ClosingNote"),
            ClosedByName: GetNullableString(r, "ClosedByName"),
            ClosedAt: GetNullableDate(r, "ClosedAt"),
            NotifiedAt: GetNullableDate(r, "NotifiedAt"),
            EscalatedAt: GetNullableDate(r, "EscalatedAt"),
            UnackedCount: Convert.ToInt32(r["UnackedCount"]),
            AckByName: GetNullableString(r, "AckByName"),
            AckAt: GetNullableDate(r, "AckAt"),
            Overdue: overdue,
            StepsDone: string.IsNullOrEmpty(steps) ? [] : steps.Split(','),
            SnapshotAlertId: r.IsDBNull(snapOrdinal) ? null : Convert.ToInt64(r.GetValue(snapOrdinal)));
    }

    /// <summary>Sự cố đang mở và sự cố đóng trong 24 giờ qua (cho dashboard). Chưa chạy migration 010 thì trả danh sách rỗng.</summary>
    private async Task<List<FireIncidentModel>> ReadIncidentsAsync(MySqlConnection conn)
    {
        var list = new List<FireIncidentModel>();
        try
        {
            await using var cmd = new MySqlCommand(IncidentSelectSql + @"
                WHERE i.Status = 'Open' OR i.ClosedAt >= @Since
                ORDER BY (i.Status = 'Open') DESC, i.LastAlertAt DESC
                LIMIT 30;", conn);
            cmd.Parameters.AddWithValue("@Since", AppClock.Now.AddHours(-24));
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) list.Add(ReadIncident(r));
        }
        catch (MySqlException ex) when (ex.ErrorCode is MySqlErrorCode.NoSuchTable or MySqlErrorCode.BadFieldError)
        {
            System.Diagnostics.Debug.WriteLine("[Incidents] Chưa chạy migration 010: " + ex.Message);
        }
        return list;
    }

    /// <summary>Chi tiết một sự cố (null nếu không có). Lỗi CSDL được ném ra cho nơi gọi xử lý.</summary>
    public async Task<FireIncidentDetail?> GetFireIncidentAsync(long incidentId)
    {
        await using var conn = await OpenConnectionAsync();
        FireIncidentModel? incident = null;
        await using (var cmd = new MySqlCommand(IncidentSelectSql + " WHERE i.IncidentId = @Id LIMIT 1;", conn))
        {
            cmd.Parameters.AddWithValue("@Id", incidentId);
            await using var r = await cmd.ExecuteReaderAsync();
            if (await r.ReadAsync()) incident = ReadIncident(r);
        }
        if (incident is null) return null;

        var alerts = new List<AlertModel>();
        await using (var cmd = new MySqlCommand(AlertSelectSql + @"
            WHERE a.IncidentId = @Id
            ORDER BY a.AlertTime ASC, a.AlertId ASC
            LIMIT 200;", conn))
        {
            cmd.Parameters.AddWithValue("@Id", incidentId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) alerts.Add(ReadAlert(r));
        }

        var steps = new List<IncidentStepModel>();
        await using (var cmd = new MySqlCommand(@"
            SELECT StepId, Step, Note, UserName, CreatedAt FROM IncidentSteps
            WHERE IncidentId = @Id ORDER BY CreatedAt ASC, StepId ASC;", conn))
        {
            cmd.Parameters.AddWithValue("@Id", incidentId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                steps.Add(new IncidentStepModel(r.GetInt64("StepId"), r.GetString("Step"),
                    GetNullableString(r, "Note"), r.GetString("UserName"), r.GetDateTime("CreatedAt")));
        }
        return new FireIncidentDetail(incident, alerts, steps);
    }

    /// <summary>Người phụ trách khu vực của sự cố, sự cố có quá hạn không, đã đóng chưa (để kiểm tra quyền).</summary>
    public async Task<(bool Exists, int? ManagerUserId, bool Overdue, bool Closed)> GetIncidentAccessAsync(long incidentId)
    {
        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand(IncidentSelectSql + " WHERE i.IncidentId = @Id LIMIT 1;", conn);
        cmd.Parameters.AddWithValue("@Id", incidentId);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return (false, null, false, false);
        var i = ReadIncident(r);
        return (true, i.ManagerUserId, i.Overdue, i.Status == "Closed");
    }

    /// <summary>
    /// Để tắt còi từ xa: trạm có tồn tại không, người phụ trách khu vực của trạm,
    /// và sự cố đang mở mới nhất của trạm (null nếu không có).
    /// </summary>
    public async Task<(bool Exists, int? ManagerUserId, long? OpenIncidentId)> GetDeviceSilenceTargetAsync(string deviceId)
    {
        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand(@"
            SELECT z.ManagerUserId,
                   (SELECT i.IncidentId FROM Incidents i
                     WHERE i.DeviceId = d.DeviceId AND i.Status = 'Open'
                     ORDER BY i.LastAlertAt DESC, i.IncidentId DESC LIMIT 1) AS OpenIncidentId
            FROM Devices d
            LEFT JOIN Zones z ON d.ZoneId = z.ZoneId
            WHERE d.DeviceId = @DeviceId LIMIT 1;", conn);
        cmd.Parameters.AddWithValue("@DeviceId", deviceId);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return (false, null, null);
        return (true,
            r.IsDBNull(0) ? null : r.GetInt32(0),
            r.IsDBNull(1) ? null : Convert.ToInt64(r.GetValue(1)));
    }

    /// <summary>
    /// Nhận xử lý cả sự cố: mọi cảnh báo chưa ai nhận trong sự cố được ghi là do người này nhận.
    /// Trả về số cảnh báo vừa nhận; 0 kèm tên, giờ nếu sự cố đã có người nhận hết trước đó.
    /// via: ghi thêm vào bước xử lý cách nhận (ví dụ "qua Telegram"), null = trên trang web.
    /// </summary>
    public async Task<(int Count, string? ByName, DateTime? At)> AcknowledgeIncidentAsync(long incidentId, int userId, string userName,
        string? via = null)
    {
        await using var conn = await OpenConnectionAsync();
        var now = AppClock.Now;
        int count;
        await using (var cmd = new MySqlCommand(@"
            UPDATE AlertHistory
            SET Acknowledged = TRUE, AcknowledgedByUserId = @UserId, AcknowledgedAt = @Now
            WHERE IncidentId = @Id AND Acknowledged = FALSE;", conn))
        {
            cmd.Parameters.AddWithValue("@Id", incidentId);
            cmd.Parameters.AddWithValue("@UserId", userId);
            cmd.Parameters.AddWithValue("@Now", now);
            count = await cmd.ExecuteNonQueryAsync();
        }
        if (count > 0)
        {
            await InsertStepAsync(conn, incidentId, "Ack", $"Nhận {count} cảnh báo" + (via is null ? "" : " " + via),
                userId, userName, now);
            return (count, null, null);
        }

        await using var who = new MySqlCommand(@"
            SELECT u.FullName, a.AcknowledgedAt FROM AlertHistory a
            LEFT JOIN Users u ON u.UserId = a.AcknowledgedByUserId
            WHERE a.IncidentId = @Id AND a.Acknowledged = TRUE
            ORDER BY a.AcknowledgedAt ASC LIMIT 1;", conn);
        who.Parameters.AddWithValue("@Id", incidentId);
        await using var r = await who.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return (0, null, null);
        return (0, r.IsDBNull(0) ? null : r.GetString(0), r.IsDBNull(1) ? null : r.GetDateTime(1));
    }

    private static async Task InsertStepAsync(MySqlConnection conn, long incidentId, string step, string? note,
        int? userId, string userName, DateTime at, MySqlTransaction? tx = null)
    {
        await using var cmd = new MySqlCommand(@"
            INSERT INTO IncidentSteps (IncidentId, Step, Note, UserId, UserName, CreatedAt)
            VALUES (@Id, @Step, @Note, @UserId, @UserName, @At);", conn, tx);
        cmd.Parameters.AddWithValue("@Id", incidentId);
        cmd.Parameters.AddWithValue("@Step", step);
        cmd.Parameters.AddWithValue("@Note", (object?)note ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@UserId", (object?)userId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@UserName", userName.Length > 100 ? userName[..100] : userName);
        cmd.Parameters.AddWithValue("@At", at);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Ghi một bước xử lý hoặc ghi chú vào dòng thời gian. Lỗi CSDL được ném ra.</summary>
    public async Task AddIncidentStepAsync(long incidentId, string step, string? note, int? userId, string userName)
    {
        await using var conn = await OpenConnectionAsync();
        await InsertStepAsync(conn, incidentId, step, note, userId, userName, AppClock.Now);
    }

    /// <summary>
    /// Đóng sự cố: ghi kết quả cho sự cố, đồng thời các cảnh báo trong sự cố chưa nhận được nhận,
    /// chưa có kết quả thì nhận kết quả này (phiếu của từng cảnh báo vẫn khớp với báo cáo cũ).
    /// False nếu sự cố không có hoặc đã đóng. Lỗi CSDL được ném ra.
    /// </summary>
    public async Task<bool> CloseIncidentAsync(long incidentId, int userId, string userName, string resolution, string? note)
    {
        await using var conn = await OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        bool closed = await CloseIncidentCoreAsync(conn, tx, incidentId, userId, userName, resolution, note, AppClock.Now, null);
        if (!closed) return false;
        await tx.CommitAsync();
        return true;
    }

    /// <summary>
    /// Phần chung của đóng sự cố (cán bộ đóng hoặc hệ thống tự đóng).
    ///   userId null       hệ thống đóng: ClosedByUserId NULL, bước "Closed" ghi tên userName (ví dụ "Hệ thống")
    ///   resolution null   không ghi kết quả: Incidents.Resolution để NULL, cảnh báo giữ nguyên
    ///                     (không ai nhận thay, không ghi phiếu thay — CSDL chỉ cho Handled / FalseAlarm / Test)
    ///   lastAlertBefore   chỉ đóng khi LastAlertAt còn trước mốc này (tránh đóng nhầm sự cố vừa có cảnh báo mới)
    /// </summary>
    private static async Task<bool> CloseIncidentCoreAsync(MySqlConnection conn, MySqlTransaction tx, long incidentId,
        int? userId, string userName, string? resolution, string? note, DateTime now, DateTime? lastAlertBefore)
    {
        await using (var cmd = new MySqlCommand(@"
            UPDATE Incidents
            SET Status = 'Closed', Resolution = @Resolution, ClosingNote = @Note, ClosedByUserId = @UserId, ClosedAt = @Now
            WHERE IncidentId = @Id AND Status = 'Open'" + (lastAlertBefore is null ? ";" : " AND LastAlertAt < @Before;"), conn, tx))
        {
            cmd.Parameters.AddWithValue("@Id", incidentId);
            cmd.Parameters.AddWithValue("@Resolution", (object?)resolution ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Note", (object?)note ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@UserId", (object?)userId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Now", now);
            if (lastAlertBefore is DateTime before) cmd.Parameters.AddWithValue("@Before", before);
            if (await cmd.ExecuteNonQueryAsync() == 0) return false;
        }

        if (resolution is not null)
        {
            await using var cmd = new MySqlCommand(@"
                UPDATE AlertHistory
                SET AcknowledgedByUserId = IF(Acknowledged, AcknowledgedByUserId, @UserId),
                    AcknowledgedAt = IF(Acknowledged, AcknowledgedAt, @Now),
                    Acknowledged = TRUE,
                    ResolutionNote = IF(Resolution IS NULL, @Note, ResolutionNote),
                    ResolvedByUserId = IF(Resolution IS NULL, @UserId, ResolvedByUserId),
                    ResolvedAt = IF(Resolution IS NULL, @Now, ResolvedAt),
                    Resolution = COALESCE(Resolution, @Resolution)
                WHERE IncidentId = @Id;", conn, tx);
            cmd.Parameters.AddWithValue("@Id", incidentId);
            cmd.Parameters.AddWithValue("@Resolution", resolution);
            cmd.Parameters.AddWithValue("@Note", (object?)note ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@UserId", (object?)userId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Now", now);
            await cmd.ExecuteNonQueryAsync();
        }

        await InsertStepAsync(conn, incidentId, "Closed", note, userId, userName, now, tx);
        return true;
    }

    /// <summary>Tên người đóng ghi vào dòng thời gian khi hệ thống tự đóng sự cố.</summary>
    public const string SystemUserName = "Hệ thống";

    /// <summary>
    /// Tự đóng các sự cố đang mở mà cảnh báo gần nhất (LastAlertAt) đã cũ hơn <paramref name="hours"/> giờ.
    /// Không ghi kết quả (Resolution để NULL, phiếu từng cảnh báo giữ nguyên), ClosedByUserId NULL,
    /// ghi chú "Hệ thống tự đóng sau N giờ không có cảnh báo mới", bước "Closed" của "Hệ thống".
    /// hours &lt;= 0 thì không làm gì. Trả về các sự cố vừa đóng. Lỗi CSDL được ném ra.
    /// </summary>
    public async Task<List<long>> AutoCloseStaleIncidentsAsync(int hours)
    {
        var closed = new List<long>();
        if (hours <= 0) return closed;

        var now = AppClock.Now;
        var before = now.AddHours(-hours);
        string note = $"Hệ thống tự đóng sau {hours} giờ không có cảnh báo mới";

        await using var conn = await OpenConnectionAsync();
        var ids = new List<long>();
        await using (var cmd = new MySqlCommand(@"
            SELECT IncidentId FROM Incidents
            WHERE Status = 'Open' AND LastAlertAt < @Before
            ORDER BY LastAlertAt ASC LIMIT 200;", conn))
        {
            cmd.Parameters.AddWithValue("@Before", before);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) ids.Add(r.GetInt64(0));
        }

        foreach (var id in ids)
        {
            await using var tx = await conn.BeginTransactionAsync();
            if (await CloseIncidentCoreAsync(conn, tx, id, null, SystemUserName, null, note, now, before))
            {
                await tx.CommitAsync();
                closed.Add(id);
            }
            else await tx.RollbackAsync();
        }
        return closed;
    }

    /// <summary>
    /// Ghi phiếu từng cảnh báo xong mà mọi cảnh báo của sự cố đã có kết quả thì tự đóng sự cố
    /// với kết quả của phiếu vừa ghi. Lỗi bị bỏ qua (không ảnh hưởng việc ghi phiếu).
    /// </summary>
    public async Task<long?> AutoCloseIncidentForAlertAsync(long alertId, int userId, string userName, string resolution)
    {
        try
        {
            await using var conn = await OpenConnectionAsync();
            long? incidentId;
            await using (var cmd = new MySqlCommand(@"
                SELECT a.IncidentId FROM AlertHistory a
                JOIN Incidents i ON i.IncidentId = a.IncidentId AND i.Status = 'Open'
                WHERE a.AlertId = @AlertId
                  AND NOT EXISTS (SELECT 1 FROM AlertHistory b WHERE b.IncidentId = a.IncidentId AND b.Resolution IS NULL);", conn))
            {
                cmd.Parameters.AddWithValue("@AlertId", alertId);
                var v = await cmd.ExecuteScalarAsync();
                incidentId = v is null or DBNull ? null : Convert.ToInt64(v);
            }
            if (incidentId is not long id) return null;
            return await CloseIncidentAsync(id, userId, userName, resolution, "Tự đóng: mọi cảnh báo đã ghi kết quả") ? id : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[AutoCloseIncident] " + ex.Message);
            return null;
        }
    }

    // ============================================================
    // BÁO CÁO SỰ CỐ
    // ============================================================

    private sealed record IncidentReportItem(int? ZoneId, string ZoneName, string MaxSeverity, bool Closed,
        string? Resolution, bool AutoClosed, int? AckSeconds, int? ContainSeconds, int? CloseSeconds);

    /// <summary>
    /// Thống kê các sự cố bắt đầu trong [from, to]: tổng hợp và theo khu vực.
    /// Chưa chạy migration 010 thì trả về số 0. Lỗi CSDL khác được ném ra.
    /// </summary>
    public async Task<(IncidentReportSummary Summary, List<IncidentZoneReportRow> ByZone)> GetIncidentReportAsync(
        DateTime from, DateTime to)
    {
        var items = new List<IncidentReportItem>();
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using var cmd = new MySqlCommand(@"
                SELECT d.ZoneId, COALESCE(z.ZoneName, 'Khu vực') AS ZoneName, i.MaxSeverity, i.Status, i.Resolution,
                       EXISTS (SELECT 1 FROM IncidentSteps s
                               WHERE s.IncidentId = i.IncidentId AND s.Step = 'Closed'
                                 AND s.UserId IS NULL AND s.UserName = @System) AS AutoClosed,
                       GREATEST(0, TIMESTAMPDIFF(SECOND, i.StartedAt,
                           (SELECT MIN(a.AcknowledgedAt) FROM AlertHistory a
                             WHERE a.IncidentId = i.IncidentId AND a.Acknowledged = TRUE))) AS AckSec,
                       GREATEST(0, TIMESTAMPDIFF(SECOND, i.StartedAt,
                           (SELECT MIN(s.CreatedAt) FROM IncidentSteps s
                             WHERE s.IncidentId = i.IncidentId AND s.Step = 'Contained'))) AS ContainSec,
                       GREATEST(0, TIMESTAMPDIFF(SECOND, i.StartedAt, i.ClosedAt)) AS CloseSec
                FROM Incidents i
                LEFT JOIN Devices d ON i.DeviceId = d.DeviceId
                LEFT JOIN Zones z ON d.ZoneId = z.ZoneId
                WHERE i.StartedAt BETWEEN @From AND @To;", conn);
            cmd.Parameters.AddWithValue("@From", from);
            cmd.Parameters.AddWithValue("@To", to);
            cmd.Parameters.AddWithValue("@System", SystemUserName);
            await using var r = await cmd.ExecuteReaderAsync();
            static int? Sec(MySqlDataReader r, string col) => r[col] == DBNull.Value ? null : Convert.ToInt32(r[col]);
            while (await r.ReadAsync())
            {
                items.Add(new IncidentReportItem(
                    ZoneId: r["ZoneId"] == DBNull.Value ? null : Convert.ToInt32(r["ZoneId"]),
                    ZoneName: r.GetString("ZoneName"),
                    MaxSeverity: r.GetString("MaxSeverity"),
                    Closed: r.GetString("Status") == "Closed",
                    Resolution: GetNullableString(r, "Resolution"),
                    AutoClosed: Convert.ToInt32(r["AutoClosed"]) != 0,
                    AckSeconds: Sec(r, "AckSec"),
                    ContainSeconds: Sec(r, "ContainSec"),
                    CloseSeconds: Sec(r, "CloseSec")));
            }
        }
        catch (MySqlException ex) when (ex.ErrorCode is MySqlErrorCode.NoSuchTable or MySqlErrorCode.BadFieldError)
        {
            System.Diagnostics.Debug.WriteLine("[IncidentReport] Chưa chạy migration 010: " + ex.Message);
        }

        var byZone = items
            .GroupBy(x => (x.ZoneId, x.ZoneName))
            .Select(g => new IncidentZoneReportRow(
                ZoneId: g.Key.ZoneId,
                ZoneName: g.Key.ZoneName,
                Total: g.Count(),
                High: g.Count(x => x.MaxSeverity == "High"),
                Open: g.Count(x => !x.Closed),
                Handled: g.Count(x => x.Closed && x.Resolution == "Handled"),
                FalseAlarm: g.Count(x => x.Closed && x.Resolution == "FalseAlarm"),
                Test: g.Count(x => x.Closed && x.Resolution == "Test"),
                AutoClosed: g.Count(x => x.Closed && x.AutoClosed),
                FalseAlarmRate: FalseAlarmRate(g),
                AvgAckSeconds: Avg(g.Select(x => x.AckSeconds)),
                AvgContainSeconds: Avg(g.Select(x => x.ContainSeconds)),
                AvgCloseSeconds: Avg(g.Where(x => x.Closed && !x.AutoClosed).Select(x => x.CloseSeconds))))
            .OrderByDescending(z => z.Total).ThenBy(z => z.ZoneName, StringComparer.CurrentCulture)
            .ToList();

        var staffClosed = items.Where(x => x.Closed && !x.AutoClosed).ToList();
        var summary = new IncidentReportSummary(
            Total: items.Count,
            High: items.Count(x => x.MaxSeverity == "High"),
            Medium: items.Count(x => x.MaxSeverity == "Medium"),
            Low: items.Count(x => x.MaxSeverity == "Low"),
            Open: items.Count(x => !x.Closed),
            Closed: items.Count(x => x.Closed),
            Handled: items.Count(x => x.Closed && x.Resolution == "Handled"),
            FalseAlarm: items.Count(x => x.Closed && x.Resolution == "FalseAlarm"),
            Test: items.Count(x => x.Closed && x.Resolution == "Test"),
            NoResolution: items.Count(x => x.Closed && x.Resolution is null),
            AutoClosed: items.Count(x => x.Closed && x.AutoClosed),
            FalseAlarmRate: FalseAlarmRate(items),
            Acknowledged: items.Count(x => x.AckSeconds is not null),
            AvgAckSeconds: Avg(items.Select(x => x.AckSeconds)),
            MaxAckSeconds: items.Max(x => x.AckSeconds),
            Contained: items.Count(x => x.ContainSeconds is not null),
            AvgContainSeconds: Avg(items.Select(x => x.ContainSeconds)),
            AvgCloseSeconds: Avg(staffClosed.Select(x => x.CloseSeconds)),
            MaxCloseSeconds: staffClosed.Max(x => x.CloseSeconds));
        return (summary, byZone);

        static double? Avg(IEnumerable<int?> values)
        {
            var list = values.Where(v => v is not null).Select(v => (double)v!.Value).ToList();
            return list.Count == 0 ? null : list.Average();
        }

        static double? FalseAlarmRate(IEnumerable<IncidentReportItem> list)
        {
            int withResult = list.Count(x => x.Closed && x.Resolution is not null);
            return withResult == 0 ? null : (double)list.Count(x => x.Closed && x.Resolution == "FalseAlarm") / withResult;
        }
    }

    // ============================================================
    // TELEGRAM
    // ============================================================

    /// <summary>Đặt chat id Telegram của cán bộ (null = bỏ). Lỗi CSDL được ném ra.</summary>
    public async Task<bool> SetTelegramChatIdAsync(int userId, string? chatId)
    {
        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand("UPDATE Users SET TelegramChatId = @Chat WHERE UserId = @UserId;", conn);
        cmd.Parameters.AddWithValue("@UserId", userId);
        cmd.Parameters.AddWithValue("@Chat", (object?)chatId ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    /// <summary>
    /// Cán bộ gắn với chat id Telegram (null nếu không có). Bảng Users không có cột khoá tài khoản:
    /// tài khoản bị xoá thì không còn dòng nên không tìm thấy. Lỗi CSDL được ném ra.
    /// </summary>
    public async Task<TelegramUser?> GetUserByTelegramChatIdAsync(string chatId)
    {
        if (string.IsNullOrWhiteSpace(chatId)) return null;
        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand(@"
            SELECT UserId, FullName, Role FROM Users
            WHERE TelegramChatId = @Chat
            ORDER BY UserId ASC LIMIT 1;", conn);
        cmd.Parameters.AddWithValue("@Chat", chatId.Trim());
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new TelegramUser(r.GetInt32("UserId"), r.GetString("FullName"), r.GetString("Role"));
    }

    /// <summary>Các sự cố đang mở, mới nhất trước (tối đa limit). Lỗi CSDL được ném ra.</summary>
    public async Task<List<FireIncidentModel>> GetOpenIncidentsAsync(int limit = 20)
    {
        var list = new List<FireIncidentModel>();
        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand(IncidentSelectSql + @"
            WHERE i.Status = 'Open'
            ORDER BY i.StartedAt DESC, i.IncidentId DESC
            LIMIT @Limit;", conn);
        cmd.Parameters.AddWithValue("@Limit", limit);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add(ReadIncident(r));
        return list;
    }

    /// <summary>Chat id Telegram của mọi cán bộ (UserId → chat id), chỉ người đã cài.</summary>
    public async Task<Dictionary<int, string>> GetTelegramChatIdsAsync()
    {
        var map = new Dictionary<int, string>();
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using var cmd = new MySqlCommand(
                "SELECT UserId, TelegramChatId FROM Users WHERE TelegramChatId IS NOT NULL AND TelegramChatId <> '';", conn);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) map[r.GetInt32(0)] = r.GetString(1);
        }
        catch (MySqlException ex) when (ex.ErrorCode is MySqlErrorCode.BadFieldError)
        {
            // chưa chạy migration 010
        }
        return map;
    }

    /// <summary>
    /// Việc gửi Telegram đang chờ:
    ///   notify    sự cố Mức 2 chưa gửi, bắt đầu trong 15 phút qua → người phụ trách khu vực (không có thì quản trị viên)
    ///   escalate  sự cố đang mở còn cảnh báo Mức 2 quá hạn chưa ai nhận, chưa leo thang, bắt đầu trong 24 giờ qua
    ///             → mọi quản trị viên và người phụ trách
    /// </summary>
    public async Task<(List<TelegramJob> Notify, List<TelegramJob> Escalate)> GetTelegramJobsAsync()
    {
        var notify = new List<TelegramJob>();
        var escalate = new List<TelegramJob>();
        var now = AppClock.Now;

        await using var conn = await OpenConnectionAsync();

        var admins = new List<(string Name, string ChatId)>();
        var chats = new Dictionary<int, (string Name, string ChatId)>();
        await using (var cmd = new MySqlCommand(
            "SELECT UserId, FullName, Role, TelegramChatId FROM Users WHERE TelegramChatId IS NOT NULL AND TelegramChatId <> '';", conn))
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            while (await r.ReadAsync())
            {
                var entry = (r.GetString("FullName"), r.GetString("TelegramChatId"));
                chats[r.GetInt32("UserId")] = entry;
                if (r.GetString("Role") == "Admin") admins.Add(entry);
            }
        }

        var candidates = new List<(FireIncidentModel I, bool Notify, bool Escalate)>();
        await using (var cmd = new MySqlCommand(IncidentSelectSql + @"
            WHERE i.Status = 'Open' AND i.MaxSeverity = 'High'
              AND ((i.NotifiedAt IS NULL AND i.StartedAt >= @NotifySince)
                OR (i.EscalatedAt IS NULL AND i.StartedAt >= @EscalateSince))
            ORDER BY i.StartedAt ASC LIMIT 20;", conn))
        {
            cmd.Parameters.AddWithValue("@NotifySince", now.AddMinutes(-15));
            cmd.Parameters.AddWithValue("@EscalateSince", now.AddHours(-24));
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var i = ReadIncident(r);
                bool needNotify = i.NotifiedAt is null && i.StartedAt >= now.AddMinutes(-15);
                var firstHigh = GetNullableDate(r, "FirstUnackHigh");
                bool needEscalate = i.EscalatedAt is null && firstHigh is DateTime fh
                    && AlertPolicy.IsOverdue("High", fh, false);
                if (needNotify || needEscalate) candidates.Add((i, needNotify, needEscalate));
            }
        }

        foreach (var (i, needNotify, needEscalate) in candidates)
        {
            (string Name, string ChatId)? manager =
                i.ManagerUserId is int mid && chats.TryGetValue(mid, out var mc) ? mc : null;
            if (needNotify)
            {
                List<(string Name, string ChatId)> to = manager is { } one ? [one] : admins;
                notify.Add(ToJob(i, to));
            }
            if (needEscalate)
            {
                var to = admins.ToList();
                if (manager is { } one && !to.Any(x => x.ChatId == one.ChatId)) to.Add(one);
                escalate.Add(ToJob(i, to));
            }
        }
        return (notify, escalate);

        static TelegramJob ToJob(FireIncidentModel i, IReadOnlyList<(string Name, string ChatId)> to) => new(
            i.IncidentId, i.DeviceId, i.DeviceName, i.ZoneName, i.ManagerName, i.ManagerPhone,
            i.StartedAt, i.AlertCount, i.SnapshotAlertId, to);
    }

    /// <summary>
    /// Đánh dấu đã gửi (kind = "Notified" hoặc "Escalated"), ghi vào dòng thời gian,
    /// và đặt SmsSent (cờ "đã gửi thông báo") cho các cảnh báo của sự cố.
    /// </summary>
    public async Task MarkTelegramSentAsync(long incidentId, string kind, string note)
    {
        await using var conn = await OpenConnectionAsync();
        var now = AppClock.Now;
        string column = kind == "Escalated" ? "EscalatedAt" : "NotifiedAt";
        await using (var cmd = new MySqlCommand($"UPDATE Incidents SET {column} = @Now WHERE IncidentId = @Id;", conn))
        {
            cmd.Parameters.AddWithValue("@Id", incidentId);
            cmd.Parameters.AddWithValue("@Now", now);
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var cmd = new MySqlCommand("UPDATE AlertHistory SET SmsSent = TRUE WHERE IncidentId = @Id;", conn))
        {
            cmd.Parameters.AddWithValue("@Id", incidentId);
            await cmd.ExecuteNonQueryAsync();
        }
        await InsertStepAsync(conn, incidentId, kind, note, null, "Hệ thống", now);
    }
}
