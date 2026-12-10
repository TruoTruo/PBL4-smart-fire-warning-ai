using MySqlConnector;
using SmartFireWeb.Services;

namespace SmartFire.Tests.Integration;

/// <summary>Thống kê sự cố cho trang báo cáo và tự đóng sự cố lâu không có cảnh báo mới.</summary>
[Collection("MySql")]
public class IncidentReportTests(TestDatabaseFixture db)
{
    private async Task<int> ZoneOfAsync(string deviceId) =>
        Convert.ToInt32(await db.ScalarAsync("SELECT ZoneId FROM Devices WHERE DeviceId = @D", ("@D", deviceId)));

    private Task AckAllAsync(long incidentId, int userId, DateTime at) => db.ExecAsync(@"
        UPDATE AlertHistory SET Acknowledged = TRUE, AcknowledgedByUserId = @U, AcknowledgedAt = @At
        WHERE IncidentId = @Id", ("@Id", incidentId), ("@U", userId), ("@At", at));

    private Task CloseAsync(long incidentId, int userId, string resolution, DateTime at) => db.ExecAsync(@"
        UPDATE Incidents SET Status = 'Closed', Resolution = @R, ClosedByUserId = @U, ClosedAt = @At
        WHERE IncidentId = @Id;
        INSERT INTO IncidentSteps (IncidentId, Step, UserId, UserName, CreatedAt) VALUES (@Id, 'Closed', @U, 'Cán bộ', @At);",
        ("@Id", incidentId), ("@U", userId), ("@R", resolution), ("@At", at));

    [SkippableFact]
    public async Task BaoCaoSuCo_DemTheoMucKetQua_ThoiGianNhanKhongCheDong_TheoKhuVuc()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        int user = await db.CreateUserAsync("Cán bộ báo cáo");
        string deviceA = await db.CreateDeviceAsync();
        string deviceB = await db.CreateDeviceAsync();
        int zoneA = await ZoneOfAsync(deviceA), zoneB = await ZoneOfAsync(deviceB);
        // Khoảng ngày riêng (năm 2020) để không lẫn dữ liệu của test khác
        var t = new DateTime(2020, 3, 1, 8, 0, 0);

        // Trạm B: sự cố Mức 2 bị hệ thống tự đóng (không tính vào thời gian đóng trung bình)
        var i4 = await db.InsertAlertLikeSubscriberAsync(deviceB, "High", t.AddHours(1));
        Assert.Contains(i4.IncidentId, await db.Db.AutoCloseStaleIncidentsAsync(24));

        // Trạm A: Mức 2 nhận sau 2 phút, khống chế sau 5 phút, đóng "Đã xử lý" sau 10 phút
        var i1 = await db.InsertAlertLikeSubscriberAsync(deviceA, "High", t);
        await AckAllAsync(i1.IncidentId, user, t.AddSeconds(120));
        await db.ExecAsync(@"INSERT INTO IncidentSteps (IncidentId, Step, UserId, UserName, CreatedAt)
            VALUES (@Id, 'Contained', @U, 'Cán bộ', @At)", ("@Id", i1.IncidentId), ("@U", user), ("@At", t.AddSeconds(300)));
        await CloseAsync(i1.IncidentId, user, "Handled", t.AddSeconds(600));

        // Trạm A: Mức 1 nhận sau 1 phút, đóng "Báo nhầm" sau 3 phút
        var i2 = await db.InsertAlertLikeSubscriberAsync(deviceA, "Medium", t.AddHours(2));
        await AckAllAsync(i2.IncidentId, user, t.AddHours(2).AddSeconds(60));
        await CloseAsync(i2.IncidentId, user, "FalseAlarm", t.AddHours(2).AddSeconds(180));

        // Trạm A: Mức 1 còn mở, chưa ai nhận
        var i3 = await db.InsertAlertLikeSubscriberAsync(deviceA, "Medium", t.AddHours(5));

        // Sự cố ngoài khoảng ngày không được tính
        await db.InsertAlertLikeSubscriberAsync(deviceA, "High", t.AddDays(3));

        var (s, byZone) = await db.Db.GetIncidentReportAsync(t.Date, t.Date.AddDays(1).AddTicks(-1));

        Assert.Equal(4, s.Total);
        Assert.Equal(2, s.High);
        Assert.Equal(2, s.Medium);
        Assert.Equal(1, s.Open);
        Assert.Equal(3, s.Closed);
        Assert.Equal(1, s.Handled);
        Assert.Equal(1, s.FalseAlarm);
        Assert.Equal(0, s.Test);
        Assert.Equal(1, s.NoResolution);
        Assert.Equal(1, s.AutoClosed);
        Assert.Equal(0.5, s.FalseAlarmRate);       // 1 báo nhầm / 2 sự cố đóng có kết quả
        Assert.Equal(2, s.Acknowledged);
        Assert.Equal(90, s.AvgAckSeconds);         // (120 + 60) / 2
        Assert.Equal(120, s.MaxAckSeconds);
        Assert.Equal(1, s.Contained);
        Assert.Equal(300, s.AvgContainSeconds);
        Assert.Equal(390, s.AvgCloseSeconds);      // (600 + 180) / 2, không tính sự cố tự đóng
        Assert.Equal(600, s.MaxCloseSeconds);

        var a = Assert.Single(byZone, z => z.ZoneId == zoneA);
        Assert.Equal(3, a.Total);
        Assert.Equal(1, a.High);
        Assert.Equal(1, a.Open);
        Assert.Equal(1, a.FalseAlarm);
        Assert.Equal(0.5, a.FalseAlarmRate);
        Assert.Equal(90, a.AvgAckSeconds);
        Assert.Equal(390, a.AvgCloseSeconds);

        var b = Assert.Single(byZone, z => z.ZoneId == zoneB);
        Assert.Equal(1, b.Total);
        Assert.Equal(1, b.AutoClosed);
        Assert.Null(b.FalseAlarmRate);
        Assert.Null(b.AvgAckSeconds);
        Assert.Null(b.AvgCloseSeconds);
        Assert.Equal(a, byZone[0]);                // khu vực nhiều sự cố nhất đứng trước

        Assert.NotEqual(i1.IncidentId, i3.IncidentId);
    }

    [SkippableFact]
    public async Task BaoCaoSuCo_KhongCoSuCo_TraSo0VaNull()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        var day = new DateTime(2019, 1, 1);
        var (s, byZone) = await db.Db.GetIncidentReportAsync(day, day.AddDays(1).AddTicks(-1));
        Assert.Equal(0, s.Total);
        Assert.Null(s.FalseAlarmRate);
        Assert.Null(s.AvgAckSeconds);
        Assert.Null(s.MaxAckSeconds);
        Assert.Null(s.AvgCloseSeconds);
        Assert.Empty(byZone);
    }

    [SkippableFact]
    public async Task TuDongDong_ChiDongSuCoQuaHan_KhongGhiKetQua_GhiBuocHeThong()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        string staleDevice = await db.CreateDeviceAsync();
        string freshDevice = await db.CreateDeviceAsync();
        var now = AppClock.Now;

        var s1 = await db.InsertAlertLikeSubscriberAsync(staleDevice, "High", now.AddHours(-26));
        var s2 = await db.InsertAlertLikeSubscriberAsync(staleDevice, "Medium", now.AddHours(-25).AddMinutes(-40));
        Assert.Equal(s1.IncidentId, s2.IncidentId);
        // Một cảnh báo đã có phiếu "Đã xử lý": giữ nguyên
        await db.ExecAsync("UPDATE AlertHistory SET Acknowledged = TRUE, AcknowledgedAt = @At, Resolution = 'Handled' WHERE AlertId = @Id",
            ("@Id", s1.AlertId), ("@At", now.AddHours(-25)));
        var fresh = await db.InsertAlertLikeSubscriberAsync(freshDevice, "High", now.AddHours(-2));

        Assert.Empty(await db.Db.AutoCloseStaleIncidentsAsync(0));   // 0 = tắt
        Assert.Equal("Open", await db.ScalarAsync("SELECT Status FROM Incidents WHERE IncidentId = @Id", ("@Id", s1.IncidentId)));

        var closed = await db.Db.AutoCloseStaleIncidentsAsync(24);
        Assert.Contains(s1.IncidentId, closed);
        Assert.DoesNotContain(fresh.IncidentId, closed);

        await using (var conn = await db.OpenAsync())
        await using (var cmd = new MySqlCommand(
            "SELECT Status, Resolution, ClosedByUserId, ClosingNote, ClosedAt FROM Incidents WHERE IncidentId = @Id", conn))
        {
            cmd.Parameters.AddWithValue("@Id", s1.IncidentId);
            await using var r = await cmd.ExecuteReaderAsync();
            Assert.True(await r.ReadAsync());
            Assert.Equal("Closed", r.GetString(0));
            Assert.True(r.IsDBNull(1));
            Assert.True(r.IsDBNull(2));
            Assert.Equal("Hệ thống tự đóng sau 24 giờ không có cảnh báo mới", r.GetString(3));
            Assert.False(r.IsDBNull(4));
        }
        Assert.Equal(1L, Convert.ToInt64(await db.ScalarAsync(@"
            SELECT COUNT(*) FROM IncidentSteps
            WHERE IncidentId = @Id AND Step = 'Closed' AND UserId IS NULL AND UserName = 'Hệ thống'", ("@Id", s1.IncidentId))));
        Assert.Equal("Handled", await db.ScalarAsync("SELECT Resolution FROM AlertHistory WHERE AlertId = @Id", ("@Id", s1.AlertId)));
        Assert.Null(await db.ScalarAsync("SELECT Resolution FROM AlertHistory WHERE AlertId = @Id", ("@Id", s2.AlertId)));
        Assert.Equal("Open", await db.ScalarAsync("SELECT Status FROM Incidents WHERE IncidentId = @Id", ("@Id", fresh.IncidentId)));

        // Chạy lại không đóng lần nữa; cảnh báo mới của trạm mở sự cố mới
        Assert.DoesNotContain(s1.IncidentId, await db.Db.AutoCloseStaleIncidentsAsync(24));
        var next = await db.InsertAlertLikeSubscriberAsync(staleDevice, "High", now);
        Assert.NotEqual(s1.IncidentId, next.IncidentId);
    }
}
