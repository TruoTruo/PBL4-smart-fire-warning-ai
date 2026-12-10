using SmartFireWeb.Services;

namespace SmartFire.Tests.Integration;

/// <summary>Tắt còi từ xa: tìm người phụ trách và sự cố đang mở của trạm, ghi bước "Silenced" vào sự cố.</summary>
[Collection("MySql")]
public class DeviceSilenceTests(TestDatabaseFixture db)
{
    [SkippableFact]
    public async Task TramKhongTonTai_TraExistsFalse()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        var (exists, manager, incident) = await db.Db.GetDeviceSilenceTargetAsync("KHONG-CO-" + TestDatabaseFixture.Unique(""));
        Assert.False(exists);
        Assert.Null(manager);
        Assert.Null(incident);
    }

    [SkippableFact]
    public async Task TramChuaCoSuCo_TraNguoiPhuTrach_KhongCoSuCo()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        int manager = await db.CreateUserAsync("Phụ trách còi");
        string device = await db.CreateDeviceAsync(manager);

        var (exists, mgr, incident) = await db.Db.GetDeviceSilenceTargetAsync(device);
        Assert.True(exists);
        Assert.Equal(manager, mgr);
        Assert.Null(incident);
    }

    [SkippableFact]
    public async Task TramCoSuCoMo_TraSuCoDangMo_SuCoDongThiKhongTra()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        int user = await db.CreateUserAsync("Cán bộ tắt còi");
        string device = await db.CreateDeviceAsync();
        var a1 = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-2));

        var (exists, mgr, incident) = await db.Db.GetDeviceSilenceTargetAsync(device);
        Assert.True(exists);
        Assert.Null(mgr);
        Assert.Equal(a1.IncidentId, incident);

        await db.Db.AddIncidentStepAsync(a1.IncidentId, "Silenced", "Tắt còi 10 phút", user, "Cán bộ tắt còi");
        var detail = await db.Db.GetFireIncidentAsync(a1.IncidentId);
        Assert.NotNull(detail);
        Assert.Contains(detail!.Steps, s => s.Step == "Silenced" && s.Note == "Tắt còi 10 phút");
        Assert.Contains("Silenced", detail.Incident.StepsDone);

        Assert.True(await db.Db.CloseIncidentAsync(a1.IncidentId, user, "Cán bộ tắt còi", "Test", null));
        var after = await db.Db.GetDeviceSilenceTargetAsync(device);
        Assert.Null(after.OpenIncidentId);
    }
}
