using SmartFireWeb.Models;
using SmartFireWeb.Services;

namespace SmartFire.Tests.Integration;

/// <summary>Gom cảnh báo thành sự cố, nhận xử lý cả sự cố, đóng sự cố (thủ công và tự đóng).</summary>
[Collection("MySql")]
public class IncidentTests(TestDatabaseFixture db)
{
    private async Task<(string Status, string? Resolution, int? ClosedBy, int AlertCount, string MaxSeverity)> GetIncidentRowAsync(long id)
    {
        await using var conn = await db.OpenAsync();
        await using var cmd = new MySqlConnector.MySqlCommand(
            "SELECT Status, Resolution, ClosedByUserId, AlertCount, MaxSeverity FROM Incidents WHERE IncidentId = @Id", conn);
        cmd.Parameters.AddWithValue("@Id", id);
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        return (r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetInt32(2),
            r.GetInt32(3), r.GetString(4));
    }

    private async Task<(bool Acked, int? AckBy, string? Resolution, int? ResolvedBy, string? Note)> GetAlertRowAsync(long alertId)
    {
        await using var conn = await db.OpenAsync();
        await using var cmd = new MySqlConnector.MySqlCommand(@"
            SELECT Acknowledged, AcknowledgedByUserId, Resolution, ResolvedByUserId, ResolutionNote
            FROM AlertHistory WHERE AlertId = @Id", conn);
        cmd.Parameters.AddWithValue("@Id", alertId);
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        return (r.GetBoolean(0), r.IsDBNull(1) ? null : r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2),
            r.IsDBNull(3) ? null : r.GetInt32(3), r.IsDBNull(4) ? null : r.GetString(4));
    }

    [SkippableFact]
    public async Task CungTram_Trong30Phut_VaoCungSuCo_CachQua30Phut_MoSuCoMoi()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        string device = await db.CreateDeviceAsync();
        string other = await db.CreateDeviceAsync();
        var t0 = AppClock.Now.AddMinutes(-70);

        var a1 = await db.InsertAlertLikeSubscriberAsync(device, "Medium", t0);
        var a2 = await db.InsertAlertLikeSubscriberAsync(device, "High", t0.AddMinutes(10));
        var a3 = await db.InsertAlertLikeSubscriberAsync(device, "Medium", t0.AddMinutes(30));   // cách cảnh báo trước 20 phút
        var b1 = await db.InsertAlertLikeSubscriberAsync(other, "High", t0.AddMinutes(5));        // trạm khác: sự cố riêng
        var a4 = await db.InsertAlertLikeSubscriberAsync(device, "Medium", t0.AddMinutes(61));   // cách 31 phút: sự cố mới

        Assert.Equal(a1.IncidentId, a2.IncidentId);
        Assert.Equal(a1.IncidentId, a3.IncidentId);
        Assert.NotEqual(a1.IncidentId, b1.IncidentId);
        Assert.NotEqual(a1.IncidentId, a4.IncidentId);

        var first = await GetIncidentRowAsync(a1.IncidentId);
        Assert.Equal(3, first.AlertCount);
        Assert.Equal("High", first.MaxSeverity);   // mức cao nhất được giữ, cảnh báo Medium sau không hạ mức
        Assert.Equal("Open", first.Status);

        var second = await GetIncidentRowAsync(a4.IncidentId);
        Assert.Equal(1, second.AlertCount);
        Assert.Equal("Medium", second.MaxSeverity);
    }

    [SkippableFact]
    public async Task SuCoDaDong_CanhBaoMoiMoSuCoMoi()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        int user = await db.CreateUserAsync("Cán bộ đóng");
        string device = await db.CreateDeviceAsync();
        var a1 = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-5));
        Assert.True(await db.Db.CloseIncidentAsync(a1.IncidentId, user, "Cán bộ đóng", "Test", null));

        var a2 = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now);
        Assert.NotEqual(a1.IncidentId, a2.IncidentId);
    }

    [SkippableFact]
    public async Task NhanXuLySuCo_LanDauTraSoCanhBao_LanSauTra0KemTenNguoiDau()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        int first = await db.CreateUserAsync("Phạm Nhận Sự Cố");
        int second = await db.CreateUserAsync("Võ Đến Sau");
        string device = await db.CreateDeviceAsync();
        var a1 = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-3));
        var a2 = await db.InsertAlertLikeSubscriberAsync(device, "Medium", AppClock.Now.AddMinutes(-2));
        Assert.Equal(a1.IncidentId, a2.IncidentId);

        var r1 = await db.Db.AcknowledgeIncidentAsync(a1.IncidentId, first, "Phạm Nhận Sự Cố");
        Assert.Equal(2, r1.Count);
        Assert.Null(r1.ByName);

        var r2 = await db.Db.AcknowledgeIncidentAsync(a1.IncidentId, second, "Võ Đến Sau");
        Assert.Equal(0, r2.Count);
        Assert.Equal("Phạm Nhận Sự Cố", r2.ByName);
        Assert.NotNull(r2.At);

        Assert.Equal(first, (await GetAlertRowAsync(a1.AlertId)).AckBy);
        Assert.Equal(first, (await GetAlertRowAsync(a2.AlertId)).AckBy);
        var ackSteps = await db.ScalarAsync(
            "SELECT COUNT(*) FROM IncidentSteps WHERE IncidentId = @Id AND Step = 'Ack'", ("@Id", a1.IncidentId));
        Assert.Equal(1L, Convert.ToInt64(ackSteps));
    }

    [SkippableFact]
    public async Task DongSuCo_GhiKetQuaChoCanhBaoChuaCo_GiuKetQuaCu_DongLanHaiTraFalse()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        int early = await db.CreateUserAsync("Cán bộ trực");
        int closer = await db.CreateUserAsync("Trưởng ca");
        string device = await db.CreateDeviceAsync();
        var now = AppClock.Now;
        var resolved = await db.InsertAlertLikeSubscriberAsync(device, "High", now.AddMinutes(-4));
        var ackedOnly = await db.InsertAlertLikeSubscriberAsync(device, "High", now.AddMinutes(-3));
        var untouched = await db.InsertAlertLikeSubscriberAsync(device, "Medium", now.AddMinutes(-2));
        long incident = resolved.IncidentId;

        Assert.True(await db.Db.ResolveAlertAsync(resolved.AlertId, early, "FalseAlarm", "Báo nhầm do hơi nước"));
        Assert.Equal(AckStatus.Ok, (await db.Db.AcknowledgeAlertAsync(ackedOnly.AlertId, early)).Status);

        Assert.True(await db.Db.CloseIncidentAsync(incident, closer, "Trưởng ca", "Handled", "Đã dập lửa"));

        var inc = await GetIncidentRowAsync(incident);
        Assert.Equal("Closed", inc.Status);
        Assert.Equal("Handled", inc.Resolution);
        Assert.Equal(closer, inc.ClosedBy);

        // Cảnh báo đã có kết quả: giữ nguyên kết quả, người ghi, ghi chú
        var r = await GetAlertRowAsync(resolved.AlertId);
        Assert.True(r.Acked);
        Assert.Equal(early, r.AckBy);
        Assert.Equal("FalseAlarm", r.Resolution);
        Assert.Equal(early, r.ResolvedBy);
        Assert.Equal("Báo nhầm do hơi nước", r.Note);

        // Đã xác nhận nhưng chưa có kết quả: giữ người xác nhận, nhận kết quả của sự cố
        var a = await GetAlertRowAsync(ackedOnly.AlertId);
        Assert.True(a.Acked);
        Assert.Equal(early, a.AckBy);
        Assert.Equal("Handled", a.Resolution);
        Assert.Equal(closer, a.ResolvedBy);
        Assert.Equal("Đã dập lửa", a.Note);

        // Chưa ai đụng: được xác nhận và ghi kết quả bởi người đóng
        var u = await GetAlertRowAsync(untouched.AlertId);
        Assert.True(u.Acked);
        Assert.Equal(closer, u.AckBy);
        Assert.Equal("Handled", u.Resolution);
        Assert.Equal(closer, u.ResolvedBy);

        // Đóng lần hai: không có gì thay đổi
        Assert.False(await db.Db.CloseIncidentAsync(incident, early, "Cán bộ trực", "Test", "đóng lại"));
        var again = await GetIncidentRowAsync(incident);
        Assert.Equal("Handled", again.Resolution);
        Assert.Equal(closer, again.ClosedBy);
        var closedSteps = await db.ScalarAsync(
            "SELECT COUNT(*) FROM IncidentSteps WHERE IncidentId = @Id AND Step = 'Closed'", ("@Id", incident));
        Assert.Equal(1L, Convert.ToInt64(closedSteps));
    }

    [SkippableFact]
    public async Task DongSuCoKhongTonTai_TraFalse()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        int user = await db.CreateUserAsync("Người thử");
        Assert.False(await db.Db.CloseIncidentAsync(987654321, user, "Người thử", "Handled", null));
    }

    [SkippableFact]
    public async Task TuDongDong_ChiKhiMoiCanhBaoDaCoKetQua()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        int user = await db.CreateUserAsync("Cán bộ ghi phiếu");
        string device = await db.CreateDeviceAsync();
        var a1 = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-3));
        var a2 = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-2));
        long incident = a1.IncidentId;

        Assert.True(await db.Db.ResolveAlertAsync(a1.AlertId, user, "Handled", null));
        Assert.Null(await db.Db.AutoCloseIncidentForAlertAsync(a1.AlertId, user, "Cán bộ ghi phiếu", "Handled"));
        Assert.Equal("Open", (await GetIncidentRowAsync(incident)).Status);

        Assert.True(await db.Db.ResolveAlertAsync(a2.AlertId, user, "Test", null));
        Assert.Equal(incident, await db.Db.AutoCloseIncidentForAlertAsync(a2.AlertId, user, "Cán bộ ghi phiếu", "Test"));

        var inc = await GetIncidentRowAsync(incident);
        Assert.Equal("Closed", inc.Status);
        Assert.Equal("Test", inc.Resolution);
        Assert.Equal(user, inc.ClosedBy);
        // Kết quả từng phiếu giữ nguyên
        Assert.Equal("Handled", (await GetAlertRowAsync(a1.AlertId)).Resolution);

        // Sự cố đã đóng thì không đóng lại
        Assert.Null(await db.Db.AutoCloseIncidentForAlertAsync(a2.AlertId, user, "Cán bộ ghi phiếu", "Handled"));
    }

}
