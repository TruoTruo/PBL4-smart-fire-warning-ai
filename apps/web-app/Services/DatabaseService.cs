using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MySqlConnector;
using SmartFireWeb.Models;

namespace SmartFireWeb.Services;

/// <summary>
/// Quản lý toàn bộ truy vấn CSDL SmartFireDB trực tiếp từ MySQL (XAMPP / Docker).
/// Không dùng bất kỳ dữ liệu mẫu nào. Bao gồm trọn vẹn 5 bảng chuẩn:
/// Users, Zones, Devices, EnvironmentLogs, AlertHistory.
/// </summary>
public sealed partial class DatabaseService
{
    private readonly string _connectionString;
    private readonly string _activeDbName;
    private readonly string _serverHost;

    /// <param name="connectionString">
    /// Chuỗi kết nối MySQL. Bỏ trống thì đọc từ appsettings.json / appsettings.Local.json /
    /// biến môi trường Database__ConnectionString (xem AppSettings.cs).
    /// </param>
    public DatabaseService(string? connectionString = null)
    {
        _connectionString = connectionString ?? AppSettings.Load().ConnectionString;

        var csb = new MySqlConnectionStringBuilder(_connectionString);
        _activeDbName = string.IsNullOrEmpty(csb.Database) ? "(chưa chọn DB)" : csb.Database;
        _serverHost = $"{csb.Server}:{csb.Port}";
    }

    private async Task<MySqlConnection> OpenConnectionAsync()
    {
        var conn = new MySqlConnection(_connectionString);
        try
        {
            await conn.OpenAsync();
            return conn;
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Lấy toàn bộ dữ liệu thật từ các bảng trong SmartFireDB để render trực tiếp lên View.
    /// </summary>
    public async Task<RealDashboardData> FetchRealDataAsync()
    {
        var users = new List<UserModel>();
        var devices = new List<DeviceCardModel>();
        var alerts = new List<AlertModel>();
        var logs = new List<EnvironmentLogModel>();
        var zones = new List<ZoneModel>();
        var incidents = new List<FireIncidentModel>();
        int totalDevices = 0;
        int activeDevices = 0;
        int pendingAlerts = 0;
        int totalLogs = 0;
        int totalUsers = 0;
        bool isConnected = false;
        string? error = null;

        try
        {
            await using var conn = await OpenConnectionAsync();

            // 1. Lấy danh sách cán bộ / người dùng từ bảng Users
            const string sqlUsers = @"
                SELECT UserId, Username, FullName, PhoneNumber, Email, Role, CreatedAt, TelegramChatId
                FROM Users
                ORDER BY UserId ASC;";
            await using (var cmd = new MySqlCommand(sqlUsers, conn))
            await using (var r = await cmd.ExecuteReaderAsync())
            {
                while (await r.ReadAsync())
                {
                    totalUsers++;
                    users.Add(new UserModel(
                        UserId: r.GetInt32("UserId"),
                        Username: r.GetString("Username"),
                        FullName: r.GetString("FullName"),
                        PhoneNumber: r.IsDBNull(r.GetOrdinal("PhoneNumber")) ? null : r.GetString("PhoneNumber"),
                        Email: r.IsDBNull(r.GetOrdinal("Email")) ? null : r.GetString("Email"),
                        Role: r.GetString("Role"),
                        CreatedAt: r.GetDateTime("CreatedAt"),
                        TelegramChatId: GetNullableString(r, "TelegramChatId")   // cột của migration 010
                    ));
                }
            }

            // 2. Lấy danh sách thiết bị và số đo mới nhất của từng thiết bị
            const string sqlDevices = @"
                SELECT d.DeviceId, d.DeviceName, COALESCE(z.ZoneName, 'Chưa phân khu') AS ZoneName,
                       d.DeviceType, d.Status, d.IpAddress,
                       latest.Temperature, latest.Humidity,
                       COALESCE(latest.SmokeDetected, FALSE) AS SmokeDetected,
                       latest.SmokeLevel,
                       COALESCE(latest.AlertLevel, 0) AS AlertLevel,
                       COALESCE(latest.AiResult, FALSE) AS AiResult,
                       latest.ConfidenceScore,
                       latest.RecordedAt,
                       d.ZoneId, m.FullName AS ManagerName, m.PhoneNumber AS ManagerPhone,
                       d.PosX, d.PosY, d.InstallDate, d.MaintenanceIntervalDays, d.MaintenanceUntil,
                       (SELECT MAX(ml.PerformedAt) FROM MaintenanceLogs ml WHERE ml.DeviceId = d.DeviceId) AS LastMaintenance
                FROM Devices d
                LEFT JOIN Zones z ON d.ZoneId = z.ZoneId
                LEFT JOIN Users m ON z.ManagerUserId = m.UserId
                LEFT JOIN (
                    SELECT e1.*
                    FROM EnvironmentLogs e1
                    INNER JOIN (
                        SELECT DeviceId, MAX(LogId) AS MaxLogId
                        FROM EnvironmentLogs
                        GROUP BY DeviceId
                    ) e2 ON e1.LogId = e2.MaxLogId
                ) latest ON d.DeviceId = latest.DeviceId
                ORDER BY d.DeviceId ASC;";

            await using (var cmd = new MySqlCommand(sqlDevices, conn))
            await using (var r = await cmd.ExecuteReaderAsync())
            {
                while (await r.ReadAsync())
                {
                    totalDevices++;
                    string status = r.GetString("Status");
                    if (status.Equals("Active", StringComparison.OrdinalIgnoreCase))
                        activeDevices++;

                    devices.Add(new DeviceCardModel(
                        DeviceId: r.GetString("DeviceId"),
                        DeviceName: r.GetString("DeviceName"),
                        ZoneName: r.GetString("ZoneName"),
                        DeviceType: r.GetString("DeviceType"),
                        Status: status,
                        IpAddress: r.IsDBNull(r.GetOrdinal("IpAddress")) ? null : r.GetString("IpAddress"),
                        Temperature: GetNullableDouble(r, "Temperature"),
                        Humidity: GetNullableDouble(r, "Humidity"),
                        SmokeDetected: Convert.ToBoolean(r["SmokeDetected"]),
                        SmokeLevel: GetNullableDouble(r, "SmokeLevel"),
                        AlertLevel: Convert.ToInt32(r["AlertLevel"]),
                        AiResult: Convert.ToBoolean(r["AiResult"]),
                        ConfidenceScore: r.IsDBNull(r.GetOrdinal("ConfidenceScore")) ? null : Convert.ToDouble(r["ConfidenceScore"]),
                        RecordedAt: r.IsDBNull(r.GetOrdinal("RecordedAt")) ? null : r.GetDateTime("RecordedAt"),
                        ZoneId: r.GetInt32("ZoneId"),
                        ManagerName: GetNullableString(r, "ManagerName"),
                        ManagerPhone: GetNullableString(r, "ManagerPhone"),
                        // mqtt-subscriber ghi RecordedAt theo giờ Việt Nam (AppClock), không dùng NOW() của MySQL,
                        // nên tuổi số đo cũng tính theo AppClock
                        AgeSeconds: r.IsDBNull(r.GetOrdinal("RecordedAt")) ? null
                            : (int)Math.Max(0, (AppClock.Now - r.GetDateTime("RecordedAt")).TotalSeconds),
                        PosX: GetNullableDouble(r, "PosX"),
                        PosY: GetNullableDouble(r, "PosY"),
                        InstallDate: r.IsDBNull(r.GetOrdinal("InstallDate")) ? null : r.GetDateTime("InstallDate"),
                        MaintenanceIntervalDays: Convert.ToInt32(r["MaintenanceIntervalDays"]),
                        LastMaintenance: r.IsDBNull(r.GetOrdinal("LastMaintenance")) ? null : r.GetDateTime("LastMaintenance"),
                        MaintenanceUntil: r.IsDBNull(r.GetOrdinal("MaintenanceUntil")) ? null : r.GetDateTime("MaintenanceUntil")
                    ));
                }
            }

            // 3. 20 cảnh báo mới nhất (chỉ cờ có ảnh, không kéo ảnh Base64) + tổng số chưa xử lý
            const string sqlAlerts = AlertSelectSql + @"
                ORDER BY a.AlertTime DESC, a.AlertId DESC
                LIMIT 20;";

            await using (var cmd = new MySqlCommand(sqlAlerts, conn))
            await using (var r = await cmd.ExecuteReaderAsync())
            {
                while (await r.ReadAsync())
                    alerts.Add(ReadAlert(r));
            }

            await using (var cmd = new MySqlCommand("SELECT COUNT(*) FROM AlertHistory WHERE Acknowledged = FALSE;", conn))
                pendingAlerts = Convert.ToInt32(await cmd.ExecuteScalarAsync());

            // 4. Lấy 20 bản ghi mới nhất từ EnvironmentLogs
            const string sqlLogs = @"
                SELECT e.LogId, e.DeviceId, COALESCE(d.DeviceName, e.DeviceId) AS DeviceName,
                       e.Temperature, e.Humidity,
                       COALESCE(e.SmokeDetected, FALSE) AS SmokeDetected,
                       e.SmokeLevel,
                       COALESCE(e.AlertLevel, 0) AS AlertLevel,
                       e.AiResult, e.ConfidenceScore, e.RecordedAt
                FROM EnvironmentLogs e
                LEFT JOIN Devices d ON e.DeviceId = d.DeviceId
                ORDER BY e.RecordedAt DESC
                LIMIT 20;";

            await using (var cmd = new MySqlCommand(sqlLogs, conn))
            await using (var r = await cmd.ExecuteReaderAsync())
            {
                while (await r.ReadAsync())
                {
                    totalLogs++;
                    logs.Add(new EnvironmentLogModel(
                        LogId: r.GetInt64("LogId"),
                        DeviceId: r.GetString("DeviceId"),
                        DeviceName: r.GetString("DeviceName"),
                        Temperature: GetNullableDouble(r, "Temperature"),
                        Humidity: GetNullableDouble(r, "Humidity"),
                        SmokeDetected: Convert.ToBoolean(r["SmokeDetected"]),
                        SmokeLevel: GetNullableDouble(r, "SmokeLevel"),
                        AlertLevel: Convert.ToInt32(r["AlertLevel"]),
                        AiResult: Convert.ToBoolean(r["AiResult"]),
                        ConfidenceScore: r.IsDBNull(r.GetOrdinal("ConfidenceScore")) ? null : Convert.ToDouble(r["ConfidenceScore"]),
                        RecordedAt: r.GetDateTime("RecordedAt")
                    ));
                }
            }

            // 5. Khu vực + cán bộ phụ trách
            zones = await ReadZonesAsync(conn);

            // 6. Sự cố đang mở và mới đóng
            incidents = await ReadIncidentsAsync(conn);

            // Chỉ coi là kết nối tốt khi mọi truy vấn đều chạy xong
            isConnected = true;
        }
        catch (Exception ex)
        {
            error = DescribeDbError(ex);
            System.Diagnostics.Debug.WriteLine($"[MySQL FetchRealData Error] {ex.Message}");
        }

        var kpis = new DatabaseKpis(
            TotalDevices: totalDevices,
            ActiveDevices: activeDevices,
            PendingAlerts: pendingAlerts,
            TotalLogs: totalLogs,
            TotalUsers: totalUsers,
            DatabaseName: _activeDbName,
            ServerHost: _serverHost
        );

        return new RealDashboardData(kpis, users, devices, alerts, logs, isConnected, error, zones, incidents);
    }

    private static double? GetNullableDouble(MySqlDataReader r, string column)
    {
        int i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture);
    }

    private static string? GetNullableString(MySqlDataReader r, string column)
    {
        int i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    private string DescribeDbError(Exception ex) => ex is MySqlException { ErrorCode: MySqlErrorCode.UnableToConnectToHost }
        ? $"Không kết nối được MySQL tại {_serverHost}: {ex.Message}"
        : $"Lỗi truy vấn CSDL {_activeDbName}: {ex.Message}";

    // Cột dùng chung cho mọi truy vấn danh sách cảnh báo
    private const string AlertSelectSql = @"
        SELECT a.AlertId, a.DeviceId, COALESCE(d.DeviceName, a.DeviceId) AS DeviceName,
               COALESCE(z.ZoneName, 'Khu vực') AS ZoneName,
               a.AlertType, a.Severity, a.AlertTime, a.SmsSent, a.Acknowledged,
               (a.SnapshotBase64 IS NOT NULL AND a.SnapshotBase64 <> '') AS HasSnapshot,
               u.FullName AS AcknowledgedByName, a.AcknowledgedAt,
               a.Resolution, a.ResolutionNote, rv.FullName AS ResolvedByName, a.ResolvedAt, z.ManagerUserId
        FROM AlertHistory a
        LEFT JOIN Devices d ON a.DeviceId = d.DeviceId
        LEFT JOIN Zones z ON d.ZoneId = z.ZoneId
        LEFT JOIN Users u ON a.AcknowledgedByUserId = u.UserId
        LEFT JOIN Users rv ON a.ResolvedByUserId = rv.UserId";

    private static AlertModel ReadAlert(MySqlDataReader r) => new(
        AlertId: r.GetInt64("AlertId"),
        DeviceId: r.GetString("DeviceId"),
        DeviceName: r.GetString("DeviceName"),
        ZoneName: r.GetString("ZoneName"),
        AlertType: r.GetString("AlertType"),
        Severity: r.GetString("Severity"),
        AlertTime: r.GetDateTime("AlertTime"),
        SmsSent: r.GetBoolean("SmsSent"),
        Acknowledged: r.GetBoolean("Acknowledged"),
        HasSnapshot: Convert.ToBoolean(r["HasSnapshot"]),
        AcknowledgedByName: r.IsDBNull(r.GetOrdinal("AcknowledgedByName")) ? null : r.GetString("AcknowledgedByName"),
        AcknowledgedAt: r.IsDBNull(r.GetOrdinal("AcknowledgedAt")) ? null : r.GetDateTime("AcknowledgedAt"),
        Resolution: GetNullableString(r, "Resolution"),
        ManagerUserId: r.IsDBNull(r.GetOrdinal("ManagerUserId")) ? null : r.GetInt32("ManagerUserId"),
        PendingSeconds: r.GetBoolean("Acknowledged") ? null : AlertPolicy.PendingSeconds(r.GetDateTime("AlertTime")),
        Overdue: AlertPolicy.IsOverdue(r.GetString("Severity"), r.GetDateTime("AlertTime"), r.GetBoolean("Acknowledged")),
        ResolutionNote: GetNullableString(r, "ResolutionNote"),
        ResolvedByName: GetNullableString(r, "ResolvedByName"),
        ResolvedAt: r.IsDBNull(r.GetOrdinal("ResolvedAt")) ? null : r.GetDateTime("ResolvedAt"));

    /// <summary>
    /// Lọc lịch sử cảnh báo theo khoảng thời gian, loại, mức độ, trạng thái xử lý (tối đa 500 dòng mới nhất).
    /// Lỗi CSDL được ném ra cho nơi gọi xử lý.
    /// </summary>
    public async Task<List<AlertModel>> GetAlertsByDateRangeAsync(
        DateTime? fromDate, DateTime? toDate, string? alertType = null, string? severity = null, bool? acknowledged = null)
    {
        // Chỉ thêm điều kiện cho bộ lọc có giá trị: so sánh thẳng AlertTime để MySQL dùng được chỉ mục IX_AlertHistory_Time
        var where = new List<string>();
        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand { Connection = conn };
        if (fromDate is DateTime from) { where.Add("a.AlertTime >= @FromDate"); cmd.Parameters.AddWithValue("@FromDate", from); }
        if (toDate is DateTime to) { where.Add("a.AlertTime <= @ToDate"); cmd.Parameters.AddWithValue("@ToDate", to); }
        if (!string.IsNullOrWhiteSpace(alertType)) { where.Add("a.AlertType = @AlertType"); cmd.Parameters.AddWithValue("@AlertType", alertType); }
        if (!string.IsNullOrWhiteSpace(severity)) { where.Add("a.Severity = @Severity"); cmd.Parameters.AddWithValue("@Severity", severity); }
        if (acknowledged is bool ack) { where.Add("a.Acknowledged = @Ack"); cmd.Parameters.AddWithValue("@Ack", ack); }

        cmd.CommandText = AlertSelectSql
            + (where.Count > 0 ? "\n        WHERE " + string.Join(" AND ", where) : "")
            + "\n        ORDER BY a.AlertTime DESC, a.AlertId DESC\n        LIMIT 500;";

        var list = new List<AlertModel>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(ReadAlert(r));
        return list;
    }

    /// <summary>
    /// Thống kê số lượng cảnh báo theo từng ngày và loại cảnh báo trong khoảng thời gian đã chọn.
    /// Lỗi CSDL được ném ra cho nơi gọi xử lý.
    /// </summary>
    public async Task<List<AlertStatItem>> GetAlertStatsAsync(DateTime fromDate, DateTime toDate)
    {
        var stats = new List<AlertStatItem>();
        const string sql = @"
            SELECT DATE_FORMAT(AlertTime, '%Y-%m-%d') AS DateLabel, AlertType, COUNT(*) AS Cnt
            FROM AlertHistory
            WHERE AlertTime BETWEEN @FromDate AND @ToDate
            GROUP BY DATE(AlertTime), DATE_FORMAT(AlertTime, '%Y-%m-%d'), AlertType
            ORDER BY DATE(AlertTime) ASC;";

        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@FromDate", fromDate);
        cmd.Parameters.AddWithValue("@ToDate", toDate);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            stats.Add(new AlertStatItem(
                DateLabel: r.GetString("DateLabel"),
                AlertType: r.GetString("AlertType"),
                Count: Convert.ToInt32(r["Cnt"])
            ));
        }
        return stats;
    }

    /// <summary>
    /// Chuỗi nhiệt độ / độ ẩm của một thiết bị từ thời điểm cho trước (trung bình theo khung, tối đa ~maxPoints điểm, tăng dần).
    /// Lỗi CSDL được ném ra cho nơi gọi xử lý.
    /// </summary>
    public async Task<List<EnvironmentPoint>> GetEnvironmentSeriesAsync(string deviceId, DateTime fromTime, int maxPoints = 720)
    {
        var points = new List<EnvironmentPoint>();
        // Gộp theo khung thời gian để khoảng dài (24 giờ) vẫn trả về tối đa ~maxPoints điểm
        maxPoints = Math.Clamp(maxPoints, 10, 5000);
        int spanSeconds = (int)Math.Max(1, (AppClock.Now - fromTime).TotalSeconds);
        int bucket = Math.Max(1, (int)Math.Ceiling(spanSeconds / (double)maxPoints));
        const string sql = @"
            SELECT MIN(RecordedAt) AS StartAt, AVG(Temperature) AS Temperature,
                   AVG(Humidity) AS Humidity, MAX(AlertLevel) AS AlertLevel
            FROM EnvironmentLogs
            WHERE DeviceId = @DeviceId AND RecordedAt >= @From
            GROUP BY TIMESTAMPDIFF(SECOND, @From, RecordedAt) DIV @Bucket
            ORDER BY StartAt ASC
            LIMIT @Max;";

        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@DeviceId", deviceId);
        cmd.Parameters.AddWithValue("@From", fromTime);
        cmd.Parameters.AddWithValue("@Bucket", bucket);
        cmd.Parameters.AddWithValue("@Max", maxPoints + 10);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            points.Add(new EnvironmentPoint(
                RecordedAt: r.GetDateTime("StartAt"),
                Temperature: GetNullableDouble(r, "Temperature"),
                Humidity: GetNullableDouble(r, "Humidity"),
                AlertLevel: Convert.ToInt32(r["AlertLevel"])));
        }
        return points;
    }

    // PBKDF2-SHA256, salt ngẫu nhiên 16 byte. Lưu dạng: pbkdf2$<số vòng>$<salt Base64>$<hash Base64>
    private const string Pbkdf2Prefix = "pbkdf2$";
    private const int Pbkdf2Iterations = 210_000;
    private const int SaltSize = 16;
    private const int HashSize = 32;

    // Hash giả để so sánh khi sai tên đăng nhập, tránh đoán tài khoản qua thời gian phản hồi
    private static readonly Lazy<string> DummyHash = new(() => HashPassword(Guid.NewGuid().ToString("N")));

    public static string HashPassword(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt,
            Pbkdf2Iterations, HashAlgorithmName.SHA256, HashSize);
        return Pbkdf2Prefix + Pbkdf2Iterations.ToString(CultureInfo.InvariantCulture)
            + "$" + Convert.ToBase64String(salt) + "$" + Convert.ToBase64String(hash);
    }

    public static bool VerifyPassword(string inputPassword, string storedHash)
    {
        if (string.IsNullOrEmpty(inputPassword) || string.IsNullOrEmpty(storedHash)) return false;

        if (storedHash.StartsWith(Pbkdf2Prefix, StringComparison.Ordinal))
        {
            if (!TryParsePbkdf2(storedHash, out int iterations, out byte[] salt, out byte[] expected)) return false;
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(inputPassword), salt,
                iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }

        // Hash cũ: SHA-256 hex không salt (tài khoản tạo bằng bản trước). Đăng nhập đúng sẽ được băm lại bằng PBKDF2.
        if (IsLegacySha256(storedHash))
        {
            byte[] actual = SHA256.HashData(Encoding.UTF8.GetBytes(inputPassword));
            return CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(storedHash));
        }

        // Mọi dạng khác (chuỗi placeholder, mật khẩu thô...) đều bị từ chối
        return false;
    }

    /// <summary>Hash cũ (SHA-256) hoặc PBKDF2 ít vòng hơn hiện tại thì nên băm lại.</summary>
    public static bool NeedsRehash(string storedHash) =>
        !TryParsePbkdf2(storedHash, out int iterations, out _, out _) || iterations < Pbkdf2Iterations;

    private static bool IsLegacySha256(string storedHash) =>
        storedHash.Length == 64 && storedHash.All(Uri.IsHexDigit);

    private static bool TryParsePbkdf2(string storedHash, out int iterations, out byte[] salt, out byte[] hash)
    {
        iterations = 0;
        salt = hash = Array.Empty<byte>();
        if (!storedHash.StartsWith(Pbkdf2Prefix, StringComparison.Ordinal)) return false;

        string[] parts = storedHash.Split('$');
        if (parts.Length != 4
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out iterations)
            || iterations < 10_000 || iterations > 5_000_000)
            return false;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            hash = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }
        return salt.Length >= 8 && hash.Length >= 16;
    }

    /// <summary>
    /// Đăng nhập tài khoản bằng Username và Password từ bảng Users.
    /// </summary>
    public async Task<UserModel?> LoginUserAsync(string username, string password) =>
        (await TryLoginAsync(username, password)).User;

    /// <summary>
    /// Như LoginUserAsync nhưng phân biệt "sai mật khẩu" (User = null, Error = null) với lỗi CSDL (Error khác null).
    /// </summary>
    public async Task<(UserModel? User, string? Error)> TryLoginAsync(string username, string password)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password)) return (null, null);

        const string sql = @"
            SELECT UserId, Username, PasswordHash, FullName, PhoneNumber, Email, Role, CreatedAt
            FROM Users
            WHERE Username = @Username
            LIMIT 1;";

        try
        {
            await using var conn = await OpenConnectionAsync();
            UserModel? user = null;
            string? storedHash = null;

            await using (var cmd = new MySqlCommand(sql, conn))
            {
                cmd.Parameters.AddWithValue("@Username", username.Trim());
                await using var r = await cmd.ExecuteReaderAsync();
                if (await r.ReadAsync())
                {
                    storedHash = r.GetString("PasswordHash");
                    user = ReadUser(r);
                }
            }

            if (user == null || storedHash == null)
            {
                VerifyPassword(password, DummyHash.Value);
                return (null, null);
            }

            if (!VerifyPassword(password, storedHash)) return (null, null);

            if (NeedsRehash(storedHash))
            {
                try
                {
                    await using var up = new MySqlCommand("UPDATE Users SET PasswordHash = @Hash WHERE UserId = @UserId;", conn);
                    up.Parameters.AddWithValue("@Hash", HashPassword(password));
                    up.Parameters.AddWithValue("@UserId", user.UserId);
                    await up.ExecuteNonQueryAsync();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[MySQL Rehash Error] {ex.Message}");
                }
            }

            return (user, null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MySQL LoginUser Error] {ex.Message}");
            return (null, DescribeDbError(ex));
        }
    }

    /// <summary>Đổi mật khẩu: phải nhập đúng mật khẩu hiện tại.</summary>
    public async Task<(bool Success, string? Error)> ChangePasswordAsync(int userId, string currentPassword, string newPassword)
    {
        if (string.IsNullOrEmpty(newPassword) || newPassword.Length < 6)
            return (false, "Mật khẩu mới phải có ít nhất 6 ký tự.");

        try
        {
            await using var conn = await OpenConnectionAsync();
            string? storedHash;
            await using (var cmd = new MySqlCommand("SELECT PasswordHash FROM Users WHERE UserId = @UserId LIMIT 1;", conn))
            {
                cmd.Parameters.AddWithValue("@UserId", userId);
                storedHash = await cmd.ExecuteScalarAsync() as string;
            }
            if (storedHash == null) return (false, "Tài khoản không còn tồn tại.");
            if (!VerifyPassword(currentPassword, storedHash)) return (false, "Mật khẩu hiện tại không đúng.");

            await using var up = new MySqlCommand("UPDATE Users SET PasswordHash = @Hash WHERE UserId = @UserId;", conn);
            up.Parameters.AddWithValue("@Hash", HashPassword(newPassword));
            up.Parameters.AddWithValue("@UserId", userId);
            await up.ExecuteNonQueryAsync();
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, DescribeDbError(ex));
        }
    }

    /// <summary>Lấy một tài khoản theo UserId (null nếu không còn). Lỗi CSDL được ném ra cho nơi gọi xử lý.</summary>
    public async Task<UserModel?> GetUserByIdAsync(int userId)
    {
        const string sql = @"
            SELECT UserId, Username, FullName, PhoneNumber, Email, Role, CreatedAt
            FROM Users
            WHERE UserId = @UserId
            LIMIT 1;";

        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@UserId", userId);
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync() ? ReadUser(r) : null;
    }

    private static UserModel ReadUser(MySqlDataReader r) => new(
        UserId: r.GetInt32("UserId"),
        Username: r.GetString("Username"),
        FullName: r.GetString("FullName"),
        PhoneNumber: r.IsDBNull(r.GetOrdinal("PhoneNumber")) ? null : r.GetString("PhoneNumber"),
        Email: r.IsDBNull(r.GetOrdinal("Email")) ? null : r.GetString("Email"),
        Role: r.GetString("Role"),
        CreatedAt: r.GetDateTime("CreatedAt"));

    /// <summary>Ảnh bằng chứng (Base64) của một cảnh báo, null nếu không có. Lỗi CSDL được ném ra.</summary>
    public async Task<string?> GetAlertSnapshotAsync(long alertId)
    {
        const string sql = "SELECT SnapshotBase64 FROM AlertHistory WHERE AlertId = @AlertId LIMIT 1;";
        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@AlertId", alertId);
        var value = await cmd.ExecuteScalarAsync();
        return value is string b64 && b64.Length > 0 ? b64 : null;
    }

    /// <summary>
    /// Đăng ký tài khoản mới và lưu trực tiếp vào bảng Users.
    /// </summary>
    public async Task<(bool Success, UserModel? User, string? Error)> RegisterUserAsync(
        string username, string password, string fullName, string? phoneNumber, string? email, string role = "User")
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(fullName))
        {
            return (false, null, "Vui lòng nhập đầy đủ tên đăng nhập, mật khẩu và họ tên.");
        }

        username = username.Trim();
        fullName = fullName.Trim();
        phoneNumber = string.IsNullOrWhiteSpace(phoneNumber) ? null : phoneNumber.Trim();
        email = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
        role = string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase) ? "Admin" : "User";

        string passwordHash = HashPassword(password);

        try
        {
            await using var conn = await OpenConnectionAsync();

            // 1. Kiểm tra trùng username
            const string checkSql = "SELECT COUNT(*) FROM Users WHERE Username = @Username;";
            await using (var checkCmd = new MySqlCommand(checkSql, conn))
            {
                checkCmd.Parameters.AddWithValue("@Username", username);
                long exists = Convert.ToInt64(await checkCmd.ExecuteScalarAsync());
                if (exists > 0)
                {
                    return (false, null, $"Tên đăng nhập '{username}' đã tồn tại trong hệ thống.");
                }
            }

            // 2. Chèn tài khoản mới
            const string insertSql = @"
                INSERT INTO Users (Username, PasswordHash, FullName, PhoneNumber, Email, Role, CreatedAt)
                VALUES (@Username, @PasswordHash, @FullName, @PhoneNumber, @Email, @Role, @Now);";

            await using (var insertCmd = new MySqlCommand(insertSql, conn))
            {
                insertCmd.Parameters.AddWithValue("@Username", username);
                insertCmd.Parameters.AddWithValue("@PasswordHash", passwordHash);
                insertCmd.Parameters.AddWithValue("@FullName", fullName);
                insertCmd.Parameters.AddWithValue("@PhoneNumber", (object?)phoneNumber ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@Email", (object?)email ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("@Role", role);
                insertCmd.Parameters.AddWithValue("@Now", AppClock.Now);

                await insertCmd.ExecuteNonQueryAsync();
                int newId = (int)insertCmd.LastInsertedId;

                var newUser = new UserModel(
                    UserId: newId,
                    Username: username,
                    FullName: fullName,
                    PhoneNumber: phoneNumber,
                    Email: email,
                    Role: role,
                    CreatedAt: AppClock.Now
                );

                return (true, newUser, null);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MySQL RegisterUser Error] {ex.Message}");
            return (false, null, "Lỗi CSDL khi đăng ký: " + ex.Message);
        }
    }

    /// <summary>
    /// Xóa tài khoản khỏi bảng Users theo UserId.
    /// </summary>
    public async Task<bool> DeleteUserAsync(int userId)
    {
        const string sql = "DELETE FROM Users WHERE UserId = @UserId;";
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using var cmd = new MySqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@UserId", userId);
            int rows = await cmd.ExecuteNonQueryAsync();
            return rows > 0;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MySQL DeleteUser Error] {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Xác nhận đã nhận cảnh báo. Chỉ cảnh báo CHƯA xác nhận mới được ghi: người xác nhận sau không ghi đè
    /// người xác nhận trước (hai cán bộ cùng bấm thì người đầu tiên được giữ).
    /// </summary>
    public async Task<AckResult> AcknowledgeAlertAsync(long alertId, int userId)
    {
        const string sql = @"
            UPDATE AlertHistory
            SET Acknowledged = TRUE, AcknowledgedByUserId = @UserId, AcknowledgedAt = @Now
            WHERE AlertId = @AlertId AND Acknowledged = FALSE;";
        const string whoSql = @"
            SELECT a.Acknowledged, u.FullName, a.AcknowledgedAt
            FROM AlertHistory a LEFT JOIN Users u ON a.AcknowledgedByUserId = u.UserId
            WHERE a.AlertId = @AlertId;";

        try
        {
            await using var conn = await OpenConnectionAsync();
            await using (var cmd = new MySqlCommand(sql, conn))
            {
                cmd.Parameters.AddWithValue("@AlertId", alertId);
                cmd.Parameters.AddWithValue("@UserId", userId);
                cmd.Parameters.AddWithValue("@Now", AppClock.Now);
                if (await cmd.ExecuteNonQueryAsync() > 0)
                    return new AckResult(AckStatus.Ok);
            }

            await using var who = new MySqlCommand(whoSql, conn);
            who.Parameters.AddWithValue("@AlertId", alertId);
            await using var r = await who.ExecuteReaderAsync();
            if (!await r.ReadAsync())
                return new AckResult(AckStatus.NotFound);
            return new AckResult(AckStatus.AlreadyAcknowledged,
                r.IsDBNull(1) ? null : r.GetString(1),
                r.IsDBNull(2) ? null : r.GetDateTime(2));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MySQL AcknowledgeAlert Error] {ex.Message}");
            return new AckResult(AckStatus.Error);
        }
    }

    /// <summary>
    /// Thêm mới hoặc cập nhật thông tin trạm giám sát (Devices + tự tạo Zone nếu chưa có).
    /// </summary>
    public async Task<(bool Success, string? Error)> UpsertDeviceAsync(
        string deviceId, string deviceName, string zoneName, string deviceType, string status, string? ipAddress, bool isEdit,
        DateTime? maintenanceUntil = null)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(deviceName) || string.IsNullOrWhiteSpace(zoneName))
            return (false, "Vui lòng nhập đầy đủ Mã thiết bị, Tên trạm và Khu vực.");

        deviceId = deviceId.Trim().ToUpperInvariant();
        deviceName = deviceName.Trim();
        zoneName = zoneName.Trim();
        deviceType = string.IsNullOrWhiteSpace(deviceType) ? "RaspberryPi-Node" : deviceType.Trim();
        status = NormalizeDeviceStatus(status);
        ipAddress = string.IsNullOrWhiteSpace(ipAddress) ? null : ipAddress.Trim();
        // Hạn bảo trì chỉ có nghĩa khi trạng thái là Maintenance
        if (status != "Maintenance") maintenanceUntil = null;

        try
        {
            await using var conn = await OpenConnectionAsync();

            // 1. Tìm hoặc tạo mới Zone theo tên nhập vào
            int zoneId;
            const string findZoneSql = "SELECT ZoneId FROM Zones WHERE ZoneName = @ZoneName LIMIT 1;";
            await using (var findCmd = new MySqlCommand(findZoneSql, conn))
            {
                findCmd.Parameters.AddWithValue("@ZoneName", zoneName);
                var existingZone = await findCmd.ExecuteScalarAsync();
                if (existingZone != null && existingZone != DBNull.Value)
                {
                    zoneId = Convert.ToInt32(existingZone);
                }
                else
                {
                    const string insZoneSql = "INSERT INTO Zones (ZoneName) VALUES (@ZoneName); SELECT LAST_INSERT_ID();";
                    await using var insZoneCmd = new MySqlCommand(insZoneSql, conn);
                    insZoneCmd.Parameters.AddWithValue("@ZoneName", zoneName);
                    zoneId = Convert.ToInt32(await insZoneCmd.ExecuteScalarAsync());
                }
            }

            // 2. Thêm mới hoặc cập nhật Devices
            if (!isEdit)
            {
                const string checkSql = "SELECT COUNT(*) FROM Devices WHERE DeviceId = @DeviceId;";
                await using var chkCmd = new MySqlCommand(checkSql, conn);
                chkCmd.Parameters.AddWithValue("@DeviceId", deviceId);
                if (Convert.ToInt64(await chkCmd.ExecuteScalarAsync()) > 0)
                    return (false, $"Mã thiết bị '{deviceId}' đã tồn tại!");

                const string insertSql = """
                    INSERT INTO Devices (DeviceId, DeviceName, ZoneId, DeviceType, Status, IpAddress, MaintenanceUntil)
                    VALUES (@DeviceId, @DeviceName, @ZoneId, @DeviceType, @Status, @IpAddress, @MaintenanceUntil);
                    """;
                await using var cmd = new MySqlCommand(insertSql, conn);
                cmd.Parameters.AddWithValue("@DeviceId", deviceId);
                cmd.Parameters.AddWithValue("@DeviceName", deviceName);
                cmd.Parameters.AddWithValue("@ZoneId", zoneId);
                cmd.Parameters.AddWithValue("@DeviceType", deviceType);
                cmd.Parameters.AddWithValue("@Status", status);
                cmd.Parameters.AddWithValue("@IpAddress", (object?)ipAddress ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@MaintenanceUntil", (object?)maintenanceUntil ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync();
            }
            else
            {
                const string updateSql = """
                    UPDATE Devices
                    SET DeviceName = @DeviceName, ZoneId = @ZoneId, DeviceType = @DeviceType, Status = @Status, IpAddress = @IpAddress,
                        MaintenanceUntil = @MaintenanceUntil
                    WHERE DeviceId = @DeviceId;
                    """;
                await using var cmd = new MySqlCommand(updateSql, conn);
                cmd.Parameters.AddWithValue("@DeviceId", deviceId);
                cmd.Parameters.AddWithValue("@DeviceName", deviceName);
                cmd.Parameters.AddWithValue("@ZoneId", zoneId);
                cmd.Parameters.AddWithValue("@DeviceType", deviceType);
                cmd.Parameters.AddWithValue("@Status", status);
                cmd.Parameters.AddWithValue("@IpAddress", (object?)ipAddress ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@MaintenanceUntil", (object?)maintenanceUntil ?? DBNull.Value);
                if (await cmd.ExecuteNonQueryAsync() == 0)
                    return (false, $"Không tìm thấy thiết bị '{deviceId}' để sửa.");
            }

            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, "Lỗi CSDL: " + ex.Message);
        }
    }

    // CSDL chỉ nhận Active / Inactive / Maintenance (CK_Devices_Status); "Offline" của giao diện cũ = Inactive
    private static string NormalizeDeviceStatus(string? status) => status?.Trim().ToLowerInvariant() switch
    {
        "inactive" or "offline" => "Inactive",
        "maintenance" => "Maintenance",
        _ => "Active",
    };

    /// <summary>
    /// Xóa trạm giám sát (xóa kèm log/cảnh báo liên quan để tránh lỗi khóa ngoại).
    /// </summary>
    public async Task<(bool Success, string? Error)> DeleteDeviceAsync(string deviceId)
    {
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();

            const string checkSql = "SELECT COUNT(*) FROM Devices WHERE DeviceId = @DeviceId FOR UPDATE;";
            await using (var chk = new MySqlCommand(checkSql, conn, tx))
            {
                chk.Parameters.AddWithValue("@DeviceId", deviceId);
                if (Convert.ToInt64(await chk.ExecuteScalarAsync()) == 0)
                    return (false, "Không tìm thấy thiết bị để xóa.");
            }

            // Xoá cả ba bảng trong một giao dịch để không còn log / cảnh báo mồ côi
            const string sql = """
                DELETE FROM AlertHistory WHERE DeviceId = @DeviceId;
                DELETE FROM EnvironmentLogs WHERE DeviceId = @DeviceId;
                DELETE FROM Devices WHERE DeviceId = @DeviceId;
                """;
            await using (var cmd = new MySqlCommand(sql, conn, tx))
            {
                cmd.Parameters.AddWithValue("@DeviceId", deviceId);
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, "Không thể xóa thiết bị: " + ex.Message);
        }
    }

    // ============================================================
    // KHU VỰC (Zones) + CÁN BỘ PHỤ TRÁCH
    // ============================================================

    private static async Task<List<ZoneModel>> ReadZonesAsync(MySqlConnection conn)
    {
        const string sql = @"
            SELECT z.ZoneId, z.ZoneName, z.Description, z.ManagerUserId,
                   m.FullName AS ManagerName, m.PhoneNumber AS ManagerPhone,
                   (SELECT COUNT(*) FROM Devices d WHERE d.ZoneId = z.ZoneId) AS DeviceCount,
                   (SELECT COUNT(*) FROM AlertHistory a
                      JOIN Devices d ON a.DeviceId = d.DeviceId
                     WHERE d.ZoneId = z.ZoneId AND a.Acknowledged = FALSE) AS PendingAlerts,
                   COALESCE(LENGTH(z.FloorPlan), 0) AS FloorPlanSize
            FROM Zones z
            LEFT JOIN Users m ON z.ManagerUserId = m.UserId
            ORDER BY z.ZoneName ASC;";
        var zones = new List<ZoneModel>();
        await using var cmd = new MySqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            zones.Add(new ZoneModel(
                ZoneId: r.GetInt32("ZoneId"),
                ZoneName: r.GetString("ZoneName"),
                Description: GetNullableString(r, "Description"),
                ManagerUserId: r.IsDBNull(r.GetOrdinal("ManagerUserId")) ? null : r.GetInt32("ManagerUserId"),
                ManagerName: GetNullableString(r, "ManagerName"),
                ManagerPhone: GetNullableString(r, "ManagerPhone"),
                DeviceCount: Convert.ToInt32(r["DeviceCount"]),
                PendingAlerts: Convert.ToInt32(r["PendingAlerts"]),
                FloorPlanSize: Convert.ToInt32(r["FloorPlanSize"])));
        }
        return zones;
    }

    /// <summary>Thêm (zoneId = null) hoặc sửa khu vực. Tên khu vực không được trùng.</summary>
    public async Task<(bool Success, string? Error)> UpsertZoneAsync(
        int? zoneId, string zoneName, string? description, int? managerUserId)
    {
        try
        {
            await using var conn = await OpenConnectionAsync();

            await using (var dup = new MySqlCommand(
                "SELECT COUNT(*) FROM Zones WHERE ZoneName = @Name AND (@Id IS NULL OR ZoneId <> @Id);", conn))
            {
                dup.Parameters.AddWithValue("@Name", zoneName);
                dup.Parameters.AddWithValue("@Id", (object?)zoneId ?? DBNull.Value);
                if (Convert.ToInt64(await dup.ExecuteScalarAsync()) > 0)
                    return (false, $"Khu vực '{zoneName}' đã tồn tại.");
            }

            if (managerUserId is int mid)
            {
                await using var chk = new MySqlCommand("SELECT COUNT(*) FROM Users WHERE UserId = @Uid;", conn);
                chk.Parameters.AddWithValue("@Uid", mid);
                if (Convert.ToInt64(await chk.ExecuteScalarAsync()) == 0)
                    return (false, "Cán bộ phụ trách không còn tồn tại.");
            }

            string sql = zoneId is null
                ? "INSERT INTO Zones (ZoneName, Description, ManagerUserId) VALUES (@Name, @Desc, @Mgr);"
                : "UPDATE Zones SET ZoneName = @Name, Description = @Desc, ManagerUserId = @Mgr WHERE ZoneId = @Id;";
            await using var cmd = new MySqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@Name", zoneName);
            cmd.Parameters.AddWithValue("@Desc", (object?)description ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Mgr", (object?)managerUserId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Id", (object?)zoneId ?? DBNull.Value);
            if (await cmd.ExecuteNonQueryAsync() == 0)
                return (false, "Không tìm thấy khu vực để sửa.");
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, DescribeDbError(ex));
        }
    }

    /// <summary>
    /// Xoá khu vực. Chỉ xoá được khi không còn trạm nào thuộc khu vực
    /// (FK Devices → Zones là ON DELETE CASCADE, xoá thẳng sẽ mất cả trạm và dữ liệu của trạm).
    /// </summary>
    public async Task<(bool Success, string? Error)> DeleteZoneAsync(int zoneId)
    {
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using (var chk = new MySqlCommand("SELECT COUNT(*) FROM Devices WHERE ZoneId = @Id;", conn))
            {
                chk.Parameters.AddWithValue("@Id", zoneId);
                long n = Convert.ToInt64(await chk.ExecuteScalarAsync());
                if (n > 0)
                    return (false, $"Khu vực còn {n} trạm. Chuyển hoặc xoá các trạm trước khi xoá khu vực.");
            }
            await using var cmd = new MySqlCommand("DELETE FROM Zones WHERE ZoneId = @Id;", conn);
            cmd.Parameters.AddWithValue("@Id", zoneId);
            return await cmd.ExecuteNonQueryAsync() > 0
                ? (true, null)
                : (false, "Không tìm thấy khu vực để xoá.");
        }
        catch (Exception ex)
        {
            return (false, DescribeDbError(ex));
        }
    }

    // ============================================================
    // PHIẾU SỰ CỐ
    // ============================================================

    /// <summary>
    /// Cảnh báo có tồn tại không và ai phụ trách khu vực của nó (null = khu vực chưa có người phụ trách).
    /// Lỗi CSDL được ném ra cho nơi gọi xử lý.
    /// </summary>
    public async Task<(bool Exists, int? ManagerUserId, bool Overdue)> GetAlertManagerAsync(long alertId)
    {
        const string sql = @"
            SELECT z.ManagerUserId, a.Severity, a.AlertTime, a.Acknowledged
            FROM AlertHistory a
            LEFT JOIN Devices d ON a.DeviceId = d.DeviceId
            LEFT JOIN Zones z ON d.ZoneId = z.ZoneId
            WHERE a.AlertId = @AlertId
            LIMIT 1;";
        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@AlertId", alertId);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return (false, null, false);
        return (true, r.IsDBNull(0) ? null : r.GetInt32(0),
            AlertPolicy.IsOverdue(r.GetString("Severity"), r.GetDateTime("AlertTime"), r.GetBoolean("Acknowledged")));
    }

    /// <summary>Phiếu sự cố của một cảnh báo (null nếu không có). Lỗi CSDL được ném ra cho nơi gọi xử lý.</summary>
    public async Task<IncidentModel?> GetIncidentAsync(long alertId)
    {
        const string sql = @"
            SELECT a.AlertId, a.DeviceId, COALESCE(d.DeviceName, a.DeviceId) AS DeviceName,
                   z.ZoneId, COALESCE(z.ZoneName, 'Chưa phân khu') AS ZoneName, z.Description AS ZoneDescription,
                   z.ManagerUserId, m.FullName AS ManagerName, m.PhoneNumber AS ManagerPhone,
                   a.AlertType, a.Severity, a.AlertTime, a.SmsSent,
                   (a.SnapshotBase64 IS NOT NULL AND a.SnapshotBase64 <> '') AS HasSnapshot,
                   a.Acknowledged, u.FullName AS AcknowledgedByName, a.AcknowledgedAt,
                   TIMESTAMPDIFF(SECOND, a.AlertTime, a.AcknowledgedAt) AS ResponseSeconds,
                   a.Resolution, a.ResolutionNote, rv.FullName AS ResolvedByName, a.ResolvedAt,
                   e.LogId, e.Temperature, e.Humidity, e.SmokeDetected, e.SmokeLevel,
                   e.AlertLevel, e.AiResult, e.ConfidenceScore, e.RecordedAt
            FROM AlertHistory a
            LEFT JOIN Devices d ON a.DeviceId = d.DeviceId
            LEFT JOIN Zones z ON d.ZoneId = z.ZoneId
            LEFT JOIN Users m ON z.ManagerUserId = m.UserId
            LEFT JOIN Users u ON a.AcknowledgedByUserId = u.UserId
            LEFT JOIN Users rv ON a.ResolvedByUserId = rv.UserId
            LEFT JOIN EnvironmentLogs e ON a.LogId = e.LogId
            WHERE a.AlertId = @AlertId
            LIMIT 1;";
        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@AlertId", alertId);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;

        bool hasLog = !r.IsDBNull(r.GetOrdinal("LogId"));
        int? NullInt(string c) => r.IsDBNull(r.GetOrdinal(c)) ? null : Convert.ToInt32(r[c]);
        return new IncidentModel(
            AlertId: r.GetInt64("AlertId"),
            DeviceId: r.GetString("DeviceId"),
            DeviceName: r.GetString("DeviceName"),
            ZoneId: NullInt("ZoneId"),
            ZoneName: r.GetString("ZoneName"),
            ZoneDescription: GetNullableString(r, "ZoneDescription"),
            ManagerUserId: NullInt("ManagerUserId"),
            ManagerName: GetNullableString(r, "ManagerName"),
            ManagerPhone: GetNullableString(r, "ManagerPhone"),
            AlertType: r.GetString("AlertType"),
            Severity: r.GetString("Severity"),
            AlertTime: r.GetDateTime("AlertTime"),
            SmsSent: r.GetBoolean("SmsSent"),
            HasSnapshot: Convert.ToBoolean(r["HasSnapshot"]),
            Acknowledged: r.GetBoolean("Acknowledged"),
            AcknowledgedByName: GetNullableString(r, "AcknowledgedByName"),
            AcknowledgedAt: r.IsDBNull(r.GetOrdinal("AcknowledgedAt")) ? null : r.GetDateTime("AcknowledgedAt"),
            ResponseSeconds: NullInt("ResponseSeconds"),
            Resolution: GetNullableString(r, "Resolution"),
            ResolutionNote: GetNullableString(r, "ResolutionNote"),
            ResolvedByName: GetNullableString(r, "ResolvedByName"),
            ResolvedAt: r.IsDBNull(r.GetOrdinal("ResolvedAt")) ? null : r.GetDateTime("ResolvedAt"),
            LogId: hasLog ? r.GetInt64("LogId") : null,
            Temperature: GetNullableDouble(r, "Temperature"),
            Humidity: GetNullableDouble(r, "Humidity"),
            SmokeDetected: hasLog ? Convert.ToBoolean(r["SmokeDetected"]) : null,
            SmokeLevel: GetNullableDouble(r, "SmokeLevel"),
            AlertLevel: NullInt("AlertLevel"),
            AiResult: hasLog ? Convert.ToBoolean(r["AiResult"]) : null,
            ConfidenceScore: GetNullableDouble(r, "ConfidenceScore"),
            RecordedAt: r.IsDBNull(r.GetOrdinal("RecordedAt")) ? null : r.GetDateTime("RecordedAt"));
    }

    /// <summary>
    /// Ghi kết quả xử lý vào phiếu sự cố, kèm người ghi và thời điểm ghi (ResolvedByUserId / ResolvedAt).
    /// Cảnh báo chưa xác nhận thì xác nhận luôn bằng người ghi phiếu;
    /// đã xác nhận rồi thì giữ nguyên người và thời điểm xác nhận ban đầu.
    /// </summary>
    public async Task<bool> ResolveAlertAsync(long alertId, int userId, string resolution, string? note)
    {
        const string sql = @"
            UPDATE AlertHistory
            SET Resolution = @Resolution,
                ResolutionNote = @Note,
                ResolvedByUserId = @UserId,
                ResolvedAt = @Now,
                AcknowledgedByUserId = IF(Acknowledged, AcknowledgedByUserId, @UserId),
                AcknowledgedAt = IF(Acknowledged, AcknowledgedAt, @Now),
                Acknowledged = TRUE
            WHERE AlertId = @AlertId;";
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using var cmd = new MySqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@AlertId", alertId);
            cmd.Parameters.AddWithValue("@UserId", userId);
            cmd.Parameters.AddWithValue("@Resolution", resolution);
            cmd.Parameters.AddWithValue("@Note", (object?)note ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Now", AppClock.Now);
            return await cmd.ExecuteNonQueryAsync() > 0;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MySQL ResolveAlert Error] {ex.Message}");
            return false;
        }
    }

    // ============================================================
    // THỐNG KÊ HIỆU QUẢ XỬ LÝ
    // ============================================================

    // Thời gian phản hồi (giây) của một cảnh báo đã xác nhận; NULL nếu chưa xác nhận
    private const string RespSql = "CASE WHEN a.Acknowledged AND a.AcknowledgedAt IS NOT NULL "
        + "THEN GREATEST(0, TIMESTAMPDIFF(SECOND, a.AlertTime, a.AcknowledgedAt)) END";

    private static int ToInt(object v) => v == DBNull.Value ? 0 : Convert.ToInt32(v);
    private static double? ToNullableDouble(object v) => v == DBNull.Value ? null : Convert.ToDouble(v, CultureInfo.InvariantCulture);

    /// <summary>
    /// Báo cáo trong khoảng [from, to]: tổng hợp, theo khu vực, theo cán bộ xác nhận.
    /// Lỗi CSDL được ném ra cho nơi gọi xử lý.
    /// </summary>
    public async Task<(AlertReportSummary Summary, List<ZoneReportRow> ByZone, List<UserReportRow> ByUser)> GetAlertReportAsync(
        DateTime from, DateTime to)
    {
        await using var conn = await OpenConnectionAsync();

        string summarySql = $@"
            SELECT COUNT(*) AS Total,
                   SUM(a.Severity = 'High') AS High,
                   SUM(a.Acknowledged) AS Acked,
                   SUM(NOT a.Acknowledged) AS Pending,
                   AVG({RespSql}) AS AvgResp,
                   MAX({RespSql}) AS MaxResp,
                   SUM({RespSql} <= 300) AS Within5,
                   SUM(a.Resolution = 'Handled') AS Handled,
                   SUM(a.Resolution = 'FalseAlarm') AS FalseAlarm,
                   SUM(a.Resolution = 'Test') AS TestCnt,
                   SUM(a.Acknowledged AND a.Resolution IS NULL) AS NoRes
            FROM AlertHistory a
            WHERE a.AlertTime BETWEEN @From AND @To;";
        AlertReportSummary summary;
        await using (var cmd = new MySqlCommand(summarySql, conn))
        {
            cmd.Parameters.AddWithValue("@From", from);
            cmd.Parameters.AddWithValue("@To", to);
            await using var r = await cmd.ExecuteReaderAsync();
            await r.ReadAsync();
            summary = new AlertReportSummary(
                Total: ToInt(r["Total"]),
                HighSeverity: ToInt(r["High"]),
                Acknowledged: ToInt(r["Acked"]),
                Pending: ToInt(r["Pending"]),
                AvgResponseSeconds: ToNullableDouble(r["AvgResp"]),
                MaxResponseSeconds: r["MaxResp"] == DBNull.Value ? null : ToInt(r["MaxResp"]),
                AckWithin5Min: ToInt(r["Within5"]),
                Handled: ToInt(r["Handled"]),
                FalseAlarm: ToInt(r["FalseAlarm"]),
                Test: ToInt(r["TestCnt"]),
                NoResolution: ToInt(r["NoRes"]));
        }

        // Liệt kê mọi khu vực, kể cả khu vực không có cảnh báo trong kỳ (Devices.ZoneId bắt buộc nên không có cảnh báo mồ côi)
        string zoneSql = $@"
            SELECT z.ZoneId, z.ZoneName, m.FullName AS ManagerName,
                   COUNT(a.AlertId) AS Total,
                   SUM(a.Severity = 'High') AS High,
                   SUM(NOT a.Acknowledged) AS Pending,
                   AVG({RespSql}) AS AvgResp,
                   SUM(a.Resolution = 'FalseAlarm') AS FalseAlarm,
                   SUM(a.Resolution IS NOT NULL) AS Resolved
            FROM Zones z
            LEFT JOIN Users m ON z.ManagerUserId = m.UserId
            LEFT JOIN Devices d ON d.ZoneId = z.ZoneId
            LEFT JOIN AlertHistory a ON a.DeviceId = d.DeviceId AND a.AlertTime BETWEEN @From AND @To
            GROUP BY z.ZoneId, z.ZoneName, m.FullName
            ORDER BY Total DESC, ZoneName ASC;";
        var byZone = new List<ZoneReportRow>();
        await using (var cmd = new MySqlCommand(zoneSql, conn))
        {
            cmd.Parameters.AddWithValue("@From", from);
            cmd.Parameters.AddWithValue("@To", to);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                byZone.Add(new ZoneReportRow(
                    ZoneId: r["ZoneId"] == DBNull.Value ? null : ToInt(r["ZoneId"]),
                    ZoneName: r.GetString("ZoneName"),
                    ManagerName: GetNullableString(r, "ManagerName"),
                    Total: ToInt(r["Total"]),
                    HighSeverity: ToInt(r["High"]),
                    Pending: ToInt(r["Pending"]),
                    AvgResponseSeconds: ToNullableDouble(r["AvgResp"]),
                    FalseAlarm: ToInt(r["FalseAlarm"]),
                    Resolved: ToInt(r["Resolved"])));
            }
        }

        string userSql = $@"
            SELECT u.UserId, u.FullName,
                   COUNT(*) AS Acked,
                   AVG({RespSql}) AS AvgResp,
                   SUM({RespSql} <= 300) AS Within5,
                   SUM(a.Resolution IS NOT NULL) AS Resolved
            FROM AlertHistory a
            JOIN Users u ON a.AcknowledgedByUserId = u.UserId
            WHERE a.AlertTime BETWEEN @From AND @To AND a.Acknowledged
            GROUP BY u.UserId, u.FullName
            ORDER BY Acked DESC, u.FullName ASC;";
        var byUser = new List<UserReportRow>();
        await using (var cmd = new MySqlCommand(userSql, conn))
        {
            cmd.Parameters.AddWithValue("@From", from);
            cmd.Parameters.AddWithValue("@To", to);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                byUser.Add(new UserReportRow(
                    UserId: ToInt(r["UserId"]),
                    FullName: r.GetString("FullName"),
                    Acknowledged: ToInt(r["Acked"]),
                    AvgResponseSeconds: ToNullableDouble(r["AvgResp"]),
                    AckWithin5Min: ToInt(r["Within5"]),
                    Resolved: ToInt(r["Resolved"])));
            }
        }

        return (summary, byZone, byUser);
    }

    // ============================================================
    // SỬA CÁN BỘ
    // ============================================================

    /// <summary>Sửa họ tên, SĐT, email, vai trò của một tài khoản (tên đăng nhập giữ nguyên).</summary>
    public async Task<(bool Success, string? Error)> UpdateUserAsync(
        int userId, string fullName, string? phoneNumber, string? email, string role)
    {
        const string sql = @"
            UPDATE Users
            SET FullName = @FullName, PhoneNumber = @Phone, Email = @Email, Role = @Role
            WHERE UserId = @UserId;";
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using var cmd = new MySqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@UserId", userId);
            cmd.Parameters.AddWithValue("@FullName", fullName);
            cmd.Parameters.AddWithValue("@Phone", (object?)phoneNumber ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Email", (object?)email ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Role", role);
            // MySQL trả số dòng khớp điều kiện (UseAffectedRows mặc định false), nên lưu không đổi gì vẫn > 0
            return await cmd.ExecuteNonQueryAsync() > 0
                ? (true, null)
                : (false, "Không tìm thấy tài khoản để sửa.");
        }
        catch (Exception ex)
        {
            return (false, DescribeDbError(ex));
        }
    }

    /// <summary>Quản trị viên đặt mật khẩu mới cho tài khoản khác (không cần mật khẩu cũ).</summary>
    public async Task<(bool Success, string? Error)> ResetPasswordAsync(int userId, string newPassword)
    {
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using var cmd = new MySqlCommand("UPDATE Users SET PasswordHash = @Hash WHERE UserId = @UserId;", conn);
            cmd.Parameters.AddWithValue("@Hash", HashPassword(newPassword));
            cmd.Parameters.AddWithValue("@UserId", userId);
            return await cmd.ExecuteNonQueryAsync() > 0
                ? (true, null)
                : (false, "Không tìm thấy tài khoản.");
        }
        catch (Exception ex)
        {
            return (false, DescribeDbError(ex));
        }
    }

    // ============================================================
    // NHẬT KÝ HOẠT ĐỘNG
    // ============================================================

    /// <summary>Ghi một dòng nhật ký. Lỗi CSDL bị bỏ qua để không làm hỏng thao tác chính.</summary>
    public async Task LogActivityAsync(int? userId, string userName, string action,
        string? targetType = null, string? targetId = null, string? detail = null, string? ipAddress = null)
    {
        const string sql = @"
            INSERT INTO ActivityLog (UserId, UserName, Action, TargetType, TargetId, Detail, IpAddress, CreatedAt)
            VALUES (@UserId, @UserName, @Action, @TargetType, @TargetId, @Detail, @Ip, @CreatedAt);";
        static string? Cut(string? v, int max) => v is null ? null : v.Length <= max ? v : v[..max];
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using var cmd = new MySqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@UserId", (object?)userId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@UserName", Cut(string.IsNullOrWhiteSpace(userName) ? "(không rõ)" : userName, 100));
            cmd.Parameters.AddWithValue("@Action", Cut(action, 40));
            cmd.Parameters.AddWithValue("@TargetType", (object?)Cut(targetType, 20) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@TargetId", (object?)Cut(targetId, 40) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Detail", (object?)Cut(detail, 500) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Ip", (object?)Cut(ipAddress, 45) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@CreatedAt", AppClock.Now);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MySQL LogActivity Error] {ex.Message}");
        }
    }

    /// <summary>Nhật ký trong khoảng thời gian (tối đa 500 dòng mới nhất). Lỗi CSDL được ném ra.</summary>
    public async Task<List<ActivityModel>> GetActivityAsync(DateTime from, DateTime to, int? userId, string? actionPrefix)
    {
        var where = new List<string> { "CreatedAt BETWEEN @From AND @To" };
        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand { Connection = conn };
        cmd.Parameters.AddWithValue("@From", from);
        cmd.Parameters.AddWithValue("@To", to);
        if (userId is int uid) { where.Add("UserId = @UserId"); cmd.Parameters.AddWithValue("@UserId", uid); }
        if (!string.IsNullOrWhiteSpace(actionPrefix)) { where.Add("Action LIKE @Prefix"); cmd.Parameters.AddWithValue("@Prefix", actionPrefix.Replace("%", "") + "%"); }
        cmd.CommandText = "SELECT ActivityId, UserId, UserName, Action, TargetType, TargetId, Detail, IpAddress, CreatedAt "
            + "FROM ActivityLog WHERE " + string.Join(" AND ", where) + " ORDER BY CreatedAt DESC, ActivityId DESC LIMIT 500;";

        var list = new List<ActivityModel>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new ActivityModel(
                ActivityId: r.GetInt64("ActivityId"),
                UserId: r.IsDBNull(r.GetOrdinal("UserId")) ? null : r.GetInt32("UserId"),
                UserName: r.GetString("UserName"),
                Action: r.GetString("Action"),
                TargetType: GetNullableString(r, "TargetType"),
                TargetId: GetNullableString(r, "TargetId"),
                Detail: GetNullableString(r, "Detail"),
                IpAddress: GetNullableString(r, "IpAddress"),
                CreatedAt: r.GetDateTime("CreatedAt")));
        }
        return list;
    }

    // ============================================================
    // SƠ ĐỒ MẶT BẰNG
    // ============================================================

    /// <summary>Lưu (dataUrl khác null) hoặc xoá ảnh sơ đồ của khu vực.</summary>
    public async Task<(bool Success, string? Error)> SetFloorPlanAsync(int zoneId, string? dataUrl)
    {
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using var cmd = new MySqlCommand("UPDATE Zones SET FloorPlan = @Plan WHERE ZoneId = @Id;", conn);
            cmd.Parameters.AddWithValue("@Plan", (object?)dataUrl ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Id", zoneId);
            return await cmd.ExecuteNonQueryAsync() > 0 ? (true, null) : (false, "Không tìm thấy khu vực.");
        }
        catch (Exception ex)
        {
            return (false, DescribeDbError(ex));
        }
    }

    /// <summary>Ảnh sơ đồ (data URL) của khu vực, null nếu chưa có. Lỗi CSDL được ném ra.</summary>
    public async Task<string?> GetFloorPlanAsync(int zoneId)
    {
        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand("SELECT FloorPlan FROM Zones WHERE ZoneId = @Id LIMIT 1;", conn);
        cmd.Parameters.AddWithValue("@Id", zoneId);
        return await cmd.ExecuteScalarAsync() is string s && s.Length > 0 ? s : null;
    }

    /// <summary>Đặt (x, y tính theo % ảnh) hoặc gỡ (null) vị trí trạm trên sơ đồ.</summary>
    public async Task<(bool Success, string? Error)> SetDevicePositionAsync(string deviceId, double? x, double? y)
    {
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using var cmd = new MySqlCommand("UPDATE Devices SET PosX = @X, PosY = @Y WHERE DeviceId = @Id;", conn);
            cmd.Parameters.AddWithValue("@X", x is double vx ? Math.Round(vx, 2) : DBNull.Value);
            cmd.Parameters.AddWithValue("@Y", y is double vy ? Math.Round(vy, 2) : DBNull.Value);
            cmd.Parameters.AddWithValue("@Id", deviceId);
            return await cmd.ExecuteNonQueryAsync() > 0 ? (true, null) : (false, "Không tìm thấy trạm.");
        }
        catch (Exception ex)
        {
            return (false, DescribeDbError(ex));
        }
    }

    // ============================================================
    // BẢO TRÌ THIẾT BỊ
    // ============================================================

    /// <summary>Lịch sử bảo trì của một trạm (mới nhất trước). Lỗi CSDL được ném ra.</summary>
    public async Task<List<MaintenanceModel>> GetMaintenanceAsync(string deviceId)
    {
        const string sql = @"
            SELECT ml.MaintenanceId, ml.DeviceId, u.FullName AS UserName, ml.PerformedAt, ml.Kind, ml.Note, ml.CreatedAt
            FROM MaintenanceLogs ml
            LEFT JOIN Users u ON ml.UserId = u.UserId
            WHERE ml.DeviceId = @Id
            ORDER BY ml.PerformedAt DESC, ml.MaintenanceId DESC
            LIMIT 200;";
        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("@Id", deviceId);
        var list = new List<MaintenanceModel>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new MaintenanceModel(
                MaintenanceId: r.GetInt32("MaintenanceId"),
                DeviceId: r.GetString("DeviceId"),
                UserName: GetNullableString(r, "UserName"),
                PerformedAt: r.GetDateTime("PerformedAt"),
                Kind: r.GetString("Kind"),
                Note: GetNullableString(r, "Note"),
                CreatedAt: r.GetDateTime("CreatedAt")));
        }
        return list;
    }

    public async Task<(bool Success, string? Error)> AddMaintenanceAsync(
        string deviceId, int userId, DateTime performedAt, string kind, string? note)
    {
        const string sql = @"
            INSERT INTO MaintenanceLogs (DeviceId, UserId, PerformedAt, Kind, Note, CreatedAt)
            SELECT DeviceId, @UserId, @At, @Kind, @Note, @Now FROM Devices WHERE DeviceId = @Id;";
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using var cmd = new MySqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("@Id", deviceId);
            cmd.Parameters.AddWithValue("@UserId", userId);
            cmd.Parameters.AddWithValue("@At", performedAt.Date);
            cmd.Parameters.AddWithValue("@Kind", kind);
            cmd.Parameters.AddWithValue("@Note", (object?)note ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Now", AppClock.Now);
            return await cmd.ExecuteNonQueryAsync() > 0 ? (true, null) : (false, "Không tìm thấy trạm.");
        }
        catch (Exception ex)
        {
            return (false, DescribeDbError(ex));
        }
    }

    /// <summary>Xoá một lần bảo trì; trả về mã trạm của dòng đã xoá (null nếu không có).</summary>
    public async Task<string?> DeleteMaintenanceAsync(int maintenanceId)
    {
        await using var conn = await OpenConnectionAsync();
        string? deviceId;
        await using (var find = new MySqlCommand("SELECT DeviceId FROM MaintenanceLogs WHERE MaintenanceId = @Id;", conn))
        {
            find.Parameters.AddWithValue("@Id", maintenanceId);
            deviceId = await find.ExecuteScalarAsync() as string;
        }
        if (deviceId == null) return null;
        await using var cmd = new MySqlCommand("DELETE FROM MaintenanceLogs WHERE MaintenanceId = @Id;", conn);
        cmd.Parameters.AddWithValue("@Id", maintenanceId);
        await cmd.ExecuteNonQueryAsync();
        return deviceId;
    }

    /// <summary>Ngày lắp đặt và chu kỳ kiểm tra định kỳ (ngày) của trạm.</summary>
    public async Task<(bool Success, string? Error)> UpdateMaintenanceSettingsAsync(string deviceId, DateTime installDate, int intervalDays)
    {
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using var cmd = new MySqlCommand(
                "UPDATE Devices SET InstallDate = @Install, MaintenanceIntervalDays = @Days WHERE DeviceId = @Id;", conn);
            cmd.Parameters.AddWithValue("@Install", installDate.Date);
            cmd.Parameters.AddWithValue("@Days", intervalDays);
            cmd.Parameters.AddWithValue("@Id", deviceId);
            return await cmd.ExecuteNonQueryAsync() > 0 ? (true, null) : (false, "Không tìm thấy trạm.");
        }
        catch (Exception ex)
        {
            return (false, DescribeDbError(ex));
        }
    }

    /// <summary>
    /// Thống kê cảnh báo theo trạm, dùng stored procedure sp_GetAlertStatistics (theo trạm, ngày, loại) rồi gộp theo trạm.
    /// CSDL chưa cài stored_procedures.sql thì trả danh sách rỗng.
    /// </summary>
    public async Task<List<DeviceReportRow>> GetDeviceAlertStatsAsync(DateTime from, DateTime to)
    {
        var rows = new Dictionary<string, (string Name, string Zone, int Fire, int Smoke, int Temp, int Other)>();
        try
        {
            await using var conn = await OpenConnectionAsync();
            await using var cmd = new MySqlCommand("sp_GetAlertStatistics", conn) { CommandType = System.Data.CommandType.StoredProcedure };
            cmd.Parameters.AddWithValue("p_from_date", from);
            cmd.Parameters.AddWithValue("p_to_date", to);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                string id = r.GetString("DeviceId");
                int n = Convert.ToInt32(r["AlertCount"]);
                var cur = rows.TryGetValue(id, out var v) ? v : (r.GetString("DeviceName"), r.GetString("ZoneName"), 0, 0, 0, 0);
                switch (r.GetString("AlertType"))
                {
                    case "Fire": cur.Item3 += n; break;
                    case "Smoke": cur.Item4 += n; break;
                    case "HighTemperature": cur.Item5 += n; break;
                    default: cur.Item6 += n; break;
                }
                rows[id] = cur;
            }
        }
        catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.StoredProcedureDoesNotExist)
        {
            return [];
        }
        return rows
            .Select(kv => new DeviceReportRow(kv.Key, kv.Value.Name, kv.Value.Zone, kv.Value.Fire, kv.Value.Smoke, kv.Value.Temp, kv.Value.Other,
                kv.Value.Fire + kv.Value.Smoke + kv.Value.Temp + kv.Value.Other))
            .OrderByDescending(x => x.Total).ThenBy(x => x.DeviceId)
            .ToList();
    }

    /// <summary>
    /// Trạm đặt "Bảo trì đến lúc…" mà đã quá hạn: chuyển về Active (bật lại báo động).
    /// Trả về danh sách mã trạm vừa được chuyển để ghi nhật ký hoạt động.
    /// </summary>
    public async Task<List<string>> ExpireMaintenanceAsync()
    {
        var ids = new List<string>();
        await using var conn = await OpenConnectionAsync();
        var now = AppClock.Now;
        await using (var sel = new MySqlCommand(
            "SELECT DeviceId FROM Devices WHERE Status = 'Maintenance' AND MaintenanceUntil IS NOT NULL AND MaintenanceUntil <= @Now;", conn))
        {
            sel.Parameters.AddWithValue("@Now", now);
            await using var r = await sel.ExecuteReaderAsync();
            while (await r.ReadAsync()) ids.Add(r.GetString(0));
        }
        if (ids.Count == 0) return ids;

        var done = new List<string>();
        foreach (var id in ids)
        {
            // Điều kiện lặp lại trong UPDATE: nếu quản trị viên vừa sửa trạm thì không ghi đè
            await using var upd = new MySqlCommand(
                "UPDATE Devices SET Status = 'Active', MaintenanceUntil = NULL WHERE DeviceId = @Id AND Status = 'Maintenance' AND MaintenanceUntil IS NOT NULL AND MaintenanceUntil <= @Now;", conn);
            upd.Parameters.AddWithValue("@Id", id);
            upd.Parameters.AddWithValue("@Now", now);
            if (await upd.ExecuteNonQueryAsync() > 0) done.Add(id);
        }
        return done;
    }

    /// <summary>IP của trạm (để web chuyển tiếp luồng camera); null nếu không có trạm hoặc chưa nhập IP.</summary>
    public async Task<string?> GetDeviceIpAsync(string deviceId)
    {
        await using var conn = await OpenConnectionAsync();
        await using var cmd = new MySqlCommand("SELECT IpAddress FROM Devices WHERE DeviceId = @Id LIMIT 1;", conn);
        cmd.Parameters.AddWithValue("@Id", deviceId);
        var v = await cmd.ExecuteScalarAsync();
        return v == null || v == DBNull.Value ? null : v.ToString();
    }
}
