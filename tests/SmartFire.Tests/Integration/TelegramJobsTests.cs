using SmartFireWeb.Models;
using SmartFireWeb.Services;

namespace SmartFire.Tests.Integration;

/// <summary>
/// Người nhận tin Telegram (GetTelegramJobsAsync):
///   báo cháy lần đầu → người phụ trách khu vực nếu đã cài chat id, không thì mọi quản trị viên;
///   leo thang (cảnh báo Mức 2 chưa ai nhận quá 5 phút) → mọi quản trị viên + người phụ trách, không trùng.
/// </summary>
[Collection("MySql")]
public class TelegramJobsTests(TestDatabaseFixture db)
{
    /// <summary>Xoá chat id của mọi người và đóng sự cố của các test khác để chỉ còn dữ liệu của test này.</summary>
    private async Task ResetAsync()
    {
        await db.ExecAsync("UPDATE Users SET TelegramChatId = NULL;");
        await db.ExecAsync("UPDATE Incidents SET Status = 'Closed' WHERE Status = 'Open';");
    }

    private static string[] Chats(TelegramJob job) => job.Recipients.Select(r => r.ChatId).OrderBy(c => c).ToArray();

    [SkippableFact]
    public async Task BaoChay_NguoiPhuTrachCoChatId_ChiGuiNguoiPhuTrach()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        await ResetAsync();
        await db.CreateUserAsync("Quản trị A", "Admin", "chat-admin-a");
        int manager = await db.CreateUserAsync("Phụ trách khu", "User", "chat-manager");
        string device = await db.CreateDeviceAsync(manager);
        var (_, incident) = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-1));

        var (notify, escalate) = await db.Db.GetTelegramJobsAsync();

        var job = Assert.Single(notify, j => j.IncidentId == incident);
        Assert.Equal(new[] { "chat-manager" }, Chats(job));
        Assert.Equal("Phụ trách khu", job.Recipients[0].Name);
        Assert.Equal(device, job.DeviceId);
        Assert.DoesNotContain(escalate, j => j.IncidentId == incident);   // mới 1 phút: chưa leo thang
    }

    [SkippableFact]
    public async Task BaoChay_NguoiPhuTrachChuaCoChatId_GuiMoiQuanTriVien()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        await ResetAsync();
        await db.CreateUserAsync("Quản trị A", "Admin", "chat-admin-a");
        await db.CreateUserAsync("Quản trị B", "Admin", "chat-admin-b");
        await db.CreateUserAsync("Quản trị chưa cài", "Admin");
        await db.CreateUserAsync("Cán bộ khác", "User", "chat-other-user");
        int manager = await db.CreateUserAsync("Phụ trách chưa cài");
        string device = await db.CreateDeviceAsync(manager);
        var (_, incident) = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-1));

        var (notify, _) = await db.Db.GetTelegramJobsAsync();

        var job = Assert.Single(notify, j => j.IncidentId == incident);
        Assert.Equal(new[] { "chat-admin-a", "chat-admin-b" }, Chats(job));
    }

    [SkippableFact]
    public async Task BaoChay_KhuVucKhongCoNguoiPhuTrach_GuiMoiQuanTriVien()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        await ResetAsync();
        await db.CreateUserAsync("Quản trị A", "Admin", "chat-admin-a");
        string device = await db.CreateDeviceAsync(managerUserId: null);
        var (_, incident) = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-1));

        var (notify, _) = await db.Db.GetTelegramJobsAsync();

        Assert.Equal(new[] { "chat-admin-a" }, Chats(Assert.Single(notify, j => j.IncidentId == incident)));
    }

    [SkippableFact]
    public async Task LeoThang_CanhBaoMuc2ChuaNhanQua5Phut_GuiQuanTriVienVaNguoiPhuTrach()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        await ResetAsync();
        await db.CreateUserAsync("Quản trị A", "Admin", "chat-admin-a");
        await db.CreateUserAsync("Quản trị B", "Admin", "chat-admin-b");
        int manager = await db.CreateUserAsync("Phụ trách khu", "User", "chat-manager");
        string device = await db.CreateDeviceAsync(manager);
        var (_, incident) = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-7));

        var (notify, escalate) = await db.Db.GetTelegramJobsAsync();

        Assert.Equal(new[] { "chat-admin-a", "chat-admin-b", "chat-manager" }, Chats(Assert.Single(escalate, j => j.IncidentId == incident)));
        // Bắt đầu trong 15 phút qua và chưa gửi: vẫn có tin báo cháy lần đầu cho người phụ trách
        Assert.Equal(new[] { "chat-manager" }, Chats(Assert.Single(notify, j => j.IncidentId == incident)));
    }

    [SkippableFact]
    public async Task LeoThang_NguoiPhuTrachCungLaQuanTriVien_KhongGuiTrung()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        await ResetAsync();
        int adminManager = await db.CreateUserAsync("Quản trị phụ trách", "Admin", "chat-admin-a");
        await db.CreateUserAsync("Quản trị B", "Admin", "chat-admin-b");
        string device = await db.CreateDeviceAsync(adminManager);
        var (_, incident) = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-7));

        var (_, escalate) = await db.Db.GetTelegramJobsAsync();

        var job = Assert.Single(escalate, j => j.IncidentId == incident);
        Assert.Equal(new[] { "chat-admin-a", "chat-admin-b" }, Chats(job));
        Assert.Equal(job.Recipients.Count, job.Recipients.Select(r => r.ChatId).Distinct().Count());
    }

    [SkippableFact]
    public async Task KhongLeoThang_KhiDaCoNguoiNhanHoacDaGuiLeoThang()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        await ResetAsync();
        int admin = await db.CreateUserAsync("Quản trị A", "Admin", "chat-admin-a");
        string acked = await db.CreateDeviceAsync();
        string sent = await db.CreateDeviceAsync();
        var a = await db.InsertAlertLikeSubscriberAsync(acked, "High", AppClock.Now.AddMinutes(-8));
        var s = await db.InsertAlertLikeSubscriberAsync(sent, "High", AppClock.Now.AddMinutes(-8));

        await db.Db.AcknowledgeIncidentAsync(a.IncidentId, admin, "Quản trị A");
        await db.Db.MarkTelegramSentAsync(s.IncidentId, "Escalated", "đã leo thang");

        var (_, escalate) = await db.Db.GetTelegramJobsAsync();

        Assert.DoesNotContain(escalate, j => j.IncidentId == a.IncidentId);
        Assert.DoesNotContain(escalate, j => j.IncidentId == s.IncidentId);
    }

    [SkippableFact]
    public async Task SuCoChiMuc1_KhongGuiTelegram()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        await ResetAsync();
        await db.CreateUserAsync("Quản trị A", "Admin", "chat-admin-a");
        string device = await db.CreateDeviceAsync();
        var (_, incident) = await db.InsertAlertLikeSubscriberAsync(device, "Medium", AppClock.Now.AddMinutes(-20));

        var (notify, escalate) = await db.Db.GetTelegramJobsAsync();

        Assert.DoesNotContain(notify, j => j.IncidentId == incident);
        Assert.DoesNotContain(escalate, j => j.IncidentId == incident);
    }

    [SkippableFact]
    public async Task DaGuiBaoChay_KhongGuiLai()
    {
        Skip.IfNot(db.Available, db.SkipReason);
        await ResetAsync();
        await db.CreateUserAsync("Quản trị A", "Admin", "chat-admin-a");
        string device = await db.CreateDeviceAsync();
        var (_, incident) = await db.InsertAlertLikeSubscriberAsync(device, "High", AppClock.Now.AddMinutes(-1));

        Assert.Contains((await db.Db.GetTelegramJobsAsync()).Notify, j => j.IncidentId == incident);
        await db.Db.MarkTelegramSentAsync(incident, "Notified", "đã gửi");
        Assert.DoesNotContain((await db.Db.GetTelegramJobsAsync()).Notify, j => j.IncidentId == incident);
    }
}
