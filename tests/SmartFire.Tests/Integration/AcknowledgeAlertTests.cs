using SmartFireWeb.Models;
using SmartFireWeb.Services;

namespace SmartFire.Tests.Integration;

[Collection("MySql")]
public class AcknowledgeAlertTests(TestDatabaseFixture db)
{
    [SkippableFact]
    public async Task XacNhanHaiLan_NguoiSauNhanAlreadyAcknowledged_KhongGhiDeNguoiDau()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        int first = await db.CreateUserAsync("Trần Thị Nhận Trước");
        int second = await db.CreateUserAsync("Lê Văn Nhận Sau");
        string device = await db.CreateDeviceAsync();
        var (alertId, _) = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-1));

        var r1 = await db.Db.AcknowledgeAlertAsync(alertId, first);
        var r2 = await db.Db.AcknowledgeAlertAsync(alertId, second);

        Assert.Equal(AckStatus.Ok, r1.Status);
        Assert.Equal(AckStatus.AlreadyAcknowledged, r2.Status);
        Assert.Equal("Trần Thị Nhận Trước", r2.ByName);
        Assert.NotNull(r2.At);

        var ackBy = await db.ScalarAsync("SELECT AcknowledgedByUserId FROM AlertHistory WHERE AlertId = @Id", ("@Id", alertId));
        Assert.Equal(first, Convert.ToInt32(ackBy));
    }

    [SkippableFact]
    public async Task XacNhanCanhBaoKhongTonTai_TraVeNotFound()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        int user = await db.CreateUserAsync("Người thử");
        var r = await db.Db.AcknowledgeAlertAsync(987654321, user);
        Assert.Equal(AckStatus.NotFound, r.Status);
    }
}
