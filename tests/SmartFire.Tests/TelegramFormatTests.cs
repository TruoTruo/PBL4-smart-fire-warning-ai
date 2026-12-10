using System.Text.Json;
using SmartFireWeb.Models;
using SmartFireWeb.Services;

namespace SmartFire.Tests;

/// <summary>Nút bấm, callback_data, lệnh và nội dung tin Telegram (hàm thuần, không gọi mạng).</summary>
public class TelegramFormatTests
{
    [Theory]
    [InlineData("ack:1", 1L)]
    [InlineData("ack:9876543210", 9876543210L)]
    public void TryParseAckCallback_HopLe(string data, long expected)
    {
        Assert.True(TelegramFormat.TryParseAckCallback(data, out long id));
        Assert.Equal(expected, id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ack:")]
    [InlineData("ack:0")]
    [InlineData("ack:-5")]
    [InlineData("ack: 5")]
    [InlineData("ack:5x")]
    [InlineData("ACK:5")]
    [InlineData("close:5")]
    [InlineData("ack:99999999999999999999")]
    public void TryParseAckCallback_KhongHopLe(string? data) =>
        Assert.False(TelegramFormat.TryParseAckCallback(data, out _));

    [Fact]
    public void AckCallbackData_DocLaiDuoc()
    {
        string data = TelegramFormat.AckCallbackData(42);
        Assert.Equal("ack:42", data);
        Assert.True(TelegramFormat.TryParseAckCallback(data, out long id));
        Assert.Equal(42, id);
    }

    private static JsonElement[] Buttons(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("inline_keyboard").EnumerateArray()
            .SelectMany(row => row.EnumerateArray()).Select(b => b.Clone()).ToArray();
    }

    [Fact]
    public void Keyboard_CoNutNhanVaNutWeb()
    {
        string? json = TelegramFormat.BuildKeyboardJson(7, " https://canhbao.example/ ");
        Assert.NotNull(json);
        var b = Buttons(json!);
        Assert.Equal(2, b.Length);
        Assert.Equal("Nhận xử lý", b[0].GetProperty("text").GetString());
        Assert.Equal("ack:7", b[0].GetProperty("callback_data").GetString());
        Assert.False(b[0].TryGetProperty("url", out _));
        Assert.Equal("Mở trang web", b[1].GetProperty("text").GetString());
        Assert.Equal("https://canhbao.example/", b[1].GetProperty("url").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("192.168.1.10:5000")]   // thiếu http(s): Telegram từ chối nút URL
    [InlineData("ftp://may-chu/")]
    [InlineData("/duong-dan")]
    public void Keyboard_UrlKhongPhaiHttp_ChiCoNutNhan(string? url)
    {
        var b = Buttons(TelegramFormat.BuildKeyboardJson(3, url)!);
        Assert.Single(b);
        Assert.Equal("ack:3", b[0].GetProperty("callback_data").GetString());
    }

    [Fact]
    public void Keyboard_KhongNutNhan_ChiConNutWeb()
    {
        var b = Buttons(TelegramFormat.BuildKeyboardJson(null, "http://10.0.0.5:5000")!);
        Assert.Single(b);
        Assert.Equal("http://10.0.0.5:5000", b[0].GetProperty("url").GetString());
    }

    [Fact]
    public void Keyboard_KhongCoNutNao_TraNull() => Assert.Null(TelegramFormat.BuildKeyboardJson(null, "abc"));

    [Fact]
    public void AppendLine_ThemDongCuoi() =>
        Assert.Equal("Báo cháy\nĐã nhận: An 08:05",
            TelegramFormat.AppendLine("Báo cháy", TelegramFormat.AckedLine("An", new DateTime(2026, 1, 1, 8, 5, 0)), 1024));

    [Fact]
    public void AppendLine_VuotGioiHan_CatNoiDungCuGiuDongMoi()
    {
        string result = TelegramFormat.AppendLine(new string('x', 1100), "Đã nhận: An 08:05", 1024);
        Assert.Equal(1024, result.Length);
        Assert.EndsWith("...\nĐã nhận: An 08:05", result);
    }

    [Theory]
    [InlineData("/sucodangmo", true)]
    [InlineData("  /SuCoDangMo  ", true)]
    [InlineData("/sucodangmo@SmartFireBot", true)]
    [InlineData("/sucodangmo tat ca", true)]
    [InlineData("/start", false)]
    [InlineData("sucodangmo", false)]
    [InlineData("/sucodangmoxyz", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsCommand(string? text, bool expected) =>
        Assert.Equal(expected, TelegramFormat.IsCommand(text, "sucodangmo"));

    private static FireIncidentModel Incident(long id, string? ackBy, DateTime? ackAt, bool overdue = false) => new(
        IncidentId: id, DeviceId: "T-01", DeviceName: "Trạm kho", ZoneId: 1, ZoneName: "Kho A",
        ManagerUserId: null, ManagerName: null, ManagerPhone: null,
        StartedAt: new DateTime(2026, 12, 10, 14, 30, 0), LastAlertAt: new DateTime(2026, 12, 10, 14, 35, 0),
        MaxSeverity: "High", AlertCount: 3, Status: "Open", Resolution: null, ClosingNote: null, ClosedByName: null,
        ClosedAt: null, NotifiedAt: null, EscalatedAt: null, UnackedCount: ackBy is null ? 3 : 0,
        AckByName: ackBy, AckAt: ackAt, Overdue: overdue, StepsDone: [], SnapshotAlertId: null);

    [Fact]
    public void FormatOpenIncidents_Rong() =>
        Assert.Equal("Không có sự cố nào đang mở.", TelegramFormat.FormatOpenIncidents([]));

    [Fact]
    public void FormatOpenIncidents_CoThongTinChinh()
    {
        string text = TelegramFormat.FormatOpenIncidents([
            Incident(12, null, null, overdue: true),
            Incident(13, "Trần Bình", new DateTime(2026, 12, 10, 14, 40, 0)),
        ]);
        Assert.StartsWith("Sự cố đang mở (2):", text);
        Assert.Contains("#12 · Kho A · Mức 2 · QUÁ HẠN", text);
        Assert.Contains("Trạm: T-01 (Trạm kho)", text);
        Assert.Contains("Bắt đầu: 14:30 10/12 · 3 cảnh báo", text);
        Assert.Contains("Nhận xử lý: chưa ai nhận", text);
        Assert.Contains("Nhận xử lý: Trần Bình lúc 14:40", text);
    }

    [Theory]
    [InlineData(true, 5, 9, false, false, IncidentAccess.Allowed)]           // Admin: mọi khu vực
    [InlineData(false, 5, 5, false, false, IncidentAccess.Allowed)]          // người phụ trách
    [InlineData(false, 5, null, false, false, IncidentAccess.Allowed)]       // khu vực chưa có người phụ trách
    [InlineData(false, 5, 9, true, false, IncidentAccess.AllowedEscalated)]  // khu khác nhưng quá hạn
    [InlineData(false, 5, 9, false, false, IncidentAccess.Forbidden)]
    [InlineData(true, 5, null, false, true, IncidentAccess.Closed)]
    public void IncidentPermission_Decide(bool isAdmin, int userId, int? managerUserId, bool overdue, bool closed,
        IncidentAccess expected) =>
        Assert.Equal(expected, IncidentPermission.Decide(true, managerUserId, overdue, closed, isAdmin, userId));

    [Fact]
    public void IncidentPermission_KhongCoSuCo() =>
        Assert.Equal(IncidentAccess.NotFound, IncidentPermission.Decide(false, null, false, false, true, 1));

    [Fact]
    public void IncidentPermission_ChoPhepSuCoDaDong() =>
        Assert.Equal(IncidentAccess.Allowed, IncidentPermission.Decide(true, null, false, true, false, 1, allowClosed: true));
}
