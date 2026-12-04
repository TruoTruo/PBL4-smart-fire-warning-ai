using System.Text.RegularExpressions;
using MySqlConnector;
using SmartFireWeb.Services;

namespace SmartFire.Tests.Integration;

/// <summary>
/// Tạo một CSDL MySQL dùng một lần (SmartFireTest_xxxxxxxx) từ schema.sql + seed.sql, xoá khi chạy xong.
/// Cần biến môi trường SMARTFIRE_TEST_DB = chuỗi kết nối tới máy chủ MySQL (tên Database trong chuỗi bị bỏ qua),
/// ví dụ: Server=localhost;Port=3307;Uid=root;Pwd=...;
/// Không đặt biến này thì các test tích hợp được bỏ qua (Skipped) kèm lý do.
/// Không bao giờ đụng tới CSDL thật SmartFireDB.
/// </summary>
public sealed class TestDatabaseFixture : IAsyncLifetime
{
    public const string EnvVar = "SMARTFIRE_TEST_DB";

    public bool Available { get; private set; }
    public string SkipReason { get; private set; } =
        $"Bỏ qua test tích hợp MySQL: chưa đặt biến môi trường {EnvVar} (chuỗi kết nối tới MySQL 8 dùng để tạo CSDL thử).";
    public string DatabaseName { get; } = "SmartFireTest_" + Guid.NewGuid().ToString("N")[..8];
    public string ConnectionString { get; private set; } = "";
    public DatabaseService Db { get; private set; } = null!;

    private string _serverConnectionString = "";

    public async Task InitializeAsync()
    {
        string? raw = Environment.GetEnvironmentVariable(EnvVar);
        if (string.IsNullOrWhiteSpace(raw)) return;

        var server = new MySqlConnectionStringBuilder(raw) { Database = "", AllowUserVariables = true, CharacterSet = "utf8mb4" };
        _serverConnectionString = server.ConnectionString;
        ConnectionString = new MySqlConnectionStringBuilder(raw)
        {
            Database = DatabaseName,
            CharacterSet = "utf8mb4",
            Pooling = false,
        }.ConnectionString;

        await RunScriptAsync("schema.sql");
        await RunScriptAsync("seed.sql");

        Db = new DatabaseService(ConnectionString);
        Available = true;
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_serverConnectionString)) return;
        await using var conn = new MySqlConnection(_serverConnectionString);
        await conn.OpenAsync();
        await using var cmd = new MySqlCommand($"DROP DATABASE IF EXISTS `{DatabaseName}`;", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Chạy file SQL trong thư mục sql/ cạnh file test, đổi mọi chỗ SmartFireDB thành CSDL thử.</summary>
    private async Task RunScriptAsync(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "sql", fileName);
        string sql = await File.ReadAllTextAsync(path);
        sql = Regex.Replace(sql, @"\bSmartFireDB\b", DatabaseName);
        if (!sql.Contains(DatabaseName))
            throw new InvalidOperationException($"{fileName} không còn chọn CSDL bằng USE SmartFireDB, kiểm tra lại fixture.");

        await using var conn = new MySqlConnection(_serverConnectionString);
        await conn.OpenAsync();
        await using var cmd = new MySqlCommand(sql, conn) { CommandTimeout = 120 };
        await cmd.ExecuteNonQueryAsync();
    }

    // ------------------------------------------------------------
    // Tiện ích ghi dữ liệu trực tiếp bằng SQL
    // ------------------------------------------------------------

    public async Task<MySqlConnection> OpenAsync()
    {
        var conn = new MySqlConnection(ConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    public async Task<int> ExecAsync(string sql, params (string Name, object? Value)[] args)
    {
        await using var conn = await OpenAsync();
        await using var cmd = new MySqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await cmd.ExecuteNonQueryAsync();
    }

    public async Task<object?> ScalarAsync(string sql, params (string Name, object? Value)[] args)
    {
        await using var conn = await OpenAsync();
        await using var cmd = new MySqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var v = await cmd.ExecuteScalarAsync();
        return v is DBNull ? null : v;
    }

    private static int _seq;
    public static string Unique(string prefix) => $"{prefix}{Interlocked.Increment(ref _seq):D3}{Random.Shared.Next(1000):D3}";

    public async Task<int> CreateUserAsync(string fullName, string role = "User", string? telegramChatId = null)
    {
        await using var conn = await OpenAsync();
        await using var cmd = new MySqlCommand(@"
            INSERT INTO Users (Username, PasswordHash, FullName, Role, TelegramChatId)
            VALUES (@U, 'khong-dang-nhap', @F, @R, @C);
            SELECT LAST_INSERT_ID();", conn);
        cmd.Parameters.AddWithValue("@U", Unique("u"));
        cmd.Parameters.AddWithValue("@F", fullName);
        cmd.Parameters.AddWithValue("@R", role);
        cmd.Parameters.AddWithValue("@C", (object?)telegramChatId ?? DBNull.Value);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    /// <summary>Tạo khu vực (có thể có người phụ trách) và một trạm trong khu vực đó, trả về DeviceId.</summary>
    public async Task<string> CreateDeviceAsync(int? managerUserId = null)
    {
        string deviceId = Unique("T-");
        await using var conn = await OpenAsync();
        await using var cmd = new MySqlCommand(@"
            INSERT INTO Zones (ZoneName, ManagerUserId) VALUES (@Z, @M);
            INSERT INTO Devices (DeviceId, DeviceName, ZoneId) VALUES (@D, @N, LAST_INSERT_ID());", conn);
        cmd.Parameters.AddWithValue("@Z", "Khu thử " + deviceId);
        cmd.Parameters.AddWithValue("@M", (object?)managerUserId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@D", deviceId);
        cmd.Parameters.AddWithValue("@N", "Trạm thử " + deviceId);
        await cmd.ExecuteNonQueryAsync();
        return deviceId;
    }

    /// <summary>
    /// Ghi một cảnh báo đúng như mqtt-subscriber (InsertEnvironmentLogAsync + InsertAlertAsync trong
    /// services/database-network/mqtt-subscriber/Program.cs): trạm còn sự cố đang mở có cảnh báo gần nhất
    /// cách không quá 30 phút thì vào sự cố đó, không thì mở sự cố mới. Trả về (AlertId, IncidentId).
    /// Sửa cách gom sự cố ở subscriber thì sửa cả ở đây.
    /// </summary>
    public async Task<(long AlertId, long IncidentId)> InsertAlertLikeSubscriberAsync(
        string deviceId, string severity, DateTime alertTime, string alertType = "Fire")
    {
        const int IncidentGapMinutes = 30;
        alertTime = alertTime.AddTicks(-(alertTime.Ticks % TimeSpan.TicksPerSecond));   // cột DATETIME chỉ lưu tới giây

        await using var conn = await OpenAsync();

        long logId;
        await using (var log = new MySqlCommand(@"
            INSERT INTO EnvironmentLogs (DeviceId, Temperature, Humidity, SmokeDetected, AlertLevel, AiResult, RecordedAt)
            VALUES (@DeviceId, 50, 30, TRUE, @Level, TRUE, @At);
            SELECT LAST_INSERT_ID();", conn))
        {
            log.Parameters.AddWithValue("@DeviceId", deviceId);
            log.Parameters.AddWithValue("@Level", severity == "High" ? 2 : 1);
            log.Parameters.AddWithValue("@At", alertTime);
            logId = Convert.ToInt64(await log.ExecuteScalarAsync());
        }

        await using var tx = await conn.BeginTransactionAsync();
        long incidentId;
        await using (var find = new MySqlCommand(@"
            SELECT IncidentId FROM Incidents
            WHERE DeviceId = @DeviceId AND Status = 'Open' AND LastAlertAt >= @Since
            ORDER BY LastAlertAt DESC LIMIT 1 FOR UPDATE", conn, tx))
        {
            find.Parameters.AddWithValue("@DeviceId", deviceId);
            find.Parameters.AddWithValue("@Since", alertTime.AddMinutes(-IncidentGapMinutes));
            var found = await find.ExecuteScalarAsync();
            incidentId = found is null or DBNull ? 0 : Convert.ToInt64(found);
        }

        if (incidentId > 0)
        {
            await using var upd = new MySqlCommand(@"
                UPDATE Incidents
                SET LastAlertAt = GREATEST(LastAlertAt, @AlertTime), AlertCount = AlertCount + 1,
                    MaxSeverity = CASE WHEN @Severity = 'High' OR MaxSeverity = 'High' THEN 'High'
                                       WHEN @Severity = 'Medium' OR MaxSeverity = 'Medium' THEN 'Medium'
                                       ELSE MaxSeverity END
                WHERE IncidentId = @IncidentId", conn, tx);
            upd.Parameters.AddWithValue("@AlertTime", alertTime);
            upd.Parameters.AddWithValue("@Severity", severity);
            upd.Parameters.AddWithValue("@IncidentId", incidentId);
            await upd.ExecuteNonQueryAsync();
        }
        else
        {
            await using var ins = new MySqlCommand(@"
                INSERT INTO Incidents (DeviceId, StartedAt, LastAlertAt, MaxSeverity, AlertCount, Status)
                VALUES (@DeviceId, @AlertTime, @AlertTime, @Severity, 1, 'Open');
                SELECT LAST_INSERT_ID();", conn, tx);
            ins.Parameters.AddWithValue("@DeviceId", deviceId);
            ins.Parameters.AddWithValue("@AlertTime", alertTime);
            ins.Parameters.AddWithValue("@Severity", severity);
            incidentId = Convert.ToInt64(await ins.ExecuteScalarAsync());
        }

        long alertId;
        await using (var cmd = new MySqlCommand(@"
            INSERT INTO AlertHistory
                (DeviceId, LogId, AlertType, Severity, SnapshotBase64, AlertTime, SmsSent, Acknowledged, IncidentId)
            VALUES (@DeviceId, @LogId, @AlertType, @Severity, NULL, @AlertTime, FALSE, FALSE, @IncidentId);
            SELECT LAST_INSERT_ID();", conn, tx))
        {
            cmd.Parameters.AddWithValue("@DeviceId", deviceId);
            cmd.Parameters.AddWithValue("@LogId", logId);
            cmd.Parameters.AddWithValue("@AlertType", alertType);
            cmd.Parameters.AddWithValue("@Severity", severity);
            cmd.Parameters.AddWithValue("@AlertTime", alertTime);
            cmd.Parameters.AddWithValue("@IncidentId", incidentId);
            alertId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }

        await tx.CommitAsync();
        return (alertId, incidentId);
    }
}

/// <summary>Mọi test tích hợp dùng chung một CSDL thử và chạy tuần tự.</summary>
[CollectionDefinition("MySql", DisableParallelization = true)]
public class MySqlCollection : ICollectionFixture<TestDatabaseFixture> { }
