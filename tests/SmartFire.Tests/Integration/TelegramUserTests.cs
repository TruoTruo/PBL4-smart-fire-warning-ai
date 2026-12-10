using SmartFireWeb.Services;

namespace SmartFire.Tests.Integration;

/// <summary>Nhận xử lý sự cố từ Telegram: tìm cán bộ theo chat id, kiểm tra quyền, ghi bước "qua Telegram", lệnh /sucodangmo.</summary>
[Collection("MySql")]
public class TelegramUserTests(TestDatabaseFixture db)
{
    [SkippableFact]
    public async Task TimCanBoTheoChatId()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        string chat = TestDatabaseFixture.Unique("99");
        int admin = await db.CreateUserAsync("Quản trị Telegram", "Admin", chat);

        var found = await db.Db.GetUserByTelegramChatIdAsync(" " + chat + " ");
        Assert.NotNull(found);
        Assert.Equal(admin, found!.UserId);
        Assert.Equal("Quản trị Telegram", found.FullName);
        Assert.True(found.IsAdmin);

        Assert.Null(await db.Db.GetUserByTelegramChatIdAsync("khong-co-" + chat));
        Assert.Null(await db.Db.GetUserByTelegramChatIdAsync(""));
    }

    [SkippableFact]
    public async Task CanBoBiXoa_KhongConTimThay()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        string chat = TestDatabaseFixture.Unique("98");
        int user = await db.CreateUserAsync("Sẽ bị xoá", "User", chat);
        Assert.NotNull(await db.Db.GetUserByTelegramChatIdAsync(chat));

        await db.ExecAsync("DELETE FROM Users WHERE UserId = @Id;", ("@Id", user));
        Assert.Null(await db.Db.GetUserByTelegramChatIdAsync(chat));
    }

    [SkippableFact]
    public async Task QuyenVaNhanXuLyQuaTelegram()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        int manager = await db.CreateUserAsync("Phụ trách", "User", TestDatabaseFixture.Unique("97"));
        int other = await db.CreateUserAsync("Cán bộ khu khác", "User", TestDatabaseFixture.Unique("96"));
        string device = await db.CreateDeviceAsync(manager);
        var (_, incident) = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-1));

        Assert.Equal(IncidentAccess.Forbidden, await db.Db.CheckIncidentAccessAsync(incident, other, isAdmin: false));
        Assert.Equal(IncidentAccess.Allowed, await db.Db.CheckIncidentAccessAsync(incident, manager, isAdmin: false));
        Assert.Equal(IncidentAccess.NotFound, await db.Db.CheckIncidentAccessAsync(long.MaxValue, manager, isAdmin: true));

        var open = await db.Db.GetOpenIncidentsAsync(100);
        var row = Assert.Single(open, i => i.IncidentId == incident);
        Assert.Null(row.AckByName);

        var (count, _, _) = await db.Db.AcknowledgeIncidentAsync(incident, manager, "Phụ trách", "qua Telegram");
        Assert.Equal(1, count);
        Assert.Equal("Nhận 1 cảnh báo qua Telegram", await db.ScalarAsync(
            "SELECT Note FROM IncidentSteps WHERE IncidentId = @Id AND Step = 'Ack';", ("@Id", incident)));

        // Bấm lần nữa: đã có người nhận
        var again = await db.Db.AcknowledgeIncidentAsync(incident, manager, "Phụ trách", "qua Telegram");
        Assert.Equal(0, again.Count);
        Assert.Equal("Phụ trách", again.ByName);

        row = Assert.Single(await db.Db.GetOpenIncidentsAsync(100), i => i.IncidentId == incident);
        Assert.Equal("Phụ trách", row.AckByName);

        await db.Db.CloseIncidentAsync(incident, manager, "Phụ trách", "Test", null);
        Assert.Equal(IncidentAccess.Closed, await db.Db.CheckIncidentAccessAsync(incident, manager, isAdmin: false));
        Assert.DoesNotContain(await db.Db.GetOpenIncidentsAsync(100), i => i.IncidentId == incident);
    }

    [SkippableFact]
    public async Task SuCoQuaHan_CanBoKhuKhacDuocNhanThay()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        int manager = await db.CreateUserAsync("Phụ trách", "User");
        int other = await db.CreateUserAsync("Cán bộ khu khác", "User");
        string device = await db.CreateDeviceAsync(manager);
        var (_, incident) = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-7));

        Assert.Equal(IncidentAccess.AllowedEscalated, await db.Db.CheckIncidentAccessAsync(incident, other, isAdmin: false));
    }
}
