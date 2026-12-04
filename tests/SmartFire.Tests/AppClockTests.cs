using SmartFireWeb.Services;

namespace SmartFire.Tests;

/// <summary>Đồng hồ hệ thống: luôn là giờ Việt Nam (UTC+7), không phụ thuộc múi giờ máy chạy.</summary>
public class AppClockTests
{
    [Fact]
    public void Offset_La7Gio() => Assert.Equal(TimeSpan.FromHours(7), AppClock.Offset);

    [Fact]
    public void Now_BangUtcCong7Gio()
    {
        var before = DateTime.UtcNow.AddHours(7);
        var now = AppClock.Now;
        var after = DateTime.UtcNow.AddHours(7);

        Assert.InRange(DateTime.SpecifyKind(now, DateTimeKind.Utc),
            DateTime.SpecifyKind(before, DateTimeKind.Utc), DateTime.SpecifyKind(after, DateTimeKind.Utc));
    }

    [Fact]
    public void Now_KieuUnspecified_DeMySqlKhongDoiMuiGio() =>
        Assert.Equal(DateTimeKind.Unspecified, AppClock.Now.Kind);

    [Fact]
    public void Now_KhongPhuThuocMuiGioMay()
    {
        // Chênh lệch giữa AppClock và giờ địa phương của máy phải đúng bằng (7 giờ - độ lệch múi giờ máy),
        // tức AppClock không đi theo múi giờ máy (CI chạy UTC, máy nhóm chạy UTC+7 đều cho cùng kết quả)
        var localOffset = TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow);
        var diff = AppClock.Now - DateTime.Now;
        Assert.True(Math.Abs((diff - (AppClock.Offset - localOffset)).TotalSeconds) < 5,
            $"AppClock lệch {diff} so với giờ máy (múi giờ máy {localOffset})");
    }

    [Fact]
    public void Now_GioVietNamTheoTimeZoneInfo()
    {
        // Đối chiếu với múi giờ Asia/Ho_Chi_Minh nếu máy có dữ liệu múi giờ
        TimeZoneInfo vn;
        try { vn = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh"); }
        catch (TimeZoneNotFoundException) { return; }
        catch (InvalidTimeZoneException) { return; }

        var expected = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, vn);
        Assert.True(Math.Abs((AppClock.Now - expected).TotalSeconds) < 5);
    }
}
