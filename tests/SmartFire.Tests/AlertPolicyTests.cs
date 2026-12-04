using SmartFireWeb.Services;

namespace SmartFire.Tests;

/// <summary>Quy định quá hạn cảnh báo: Mức 2 (High) quá 5 phút, Mức 1 (Medium) quá 15 phút.</summary>
public class AlertPolicyTests
{
    private static DateTime Ago(int seconds) => AppClock.Now.AddSeconds(-seconds);

    [Theory]
    [InlineData("High", 5 * 60)]
    [InlineData("Medium", 15 * 60)]
    public void OverdueAfterSeconds_DungMoc(string severity, int expected) =>
        Assert.Equal(expected, AlertPolicy.OverdueAfterSeconds(severity));

    [Theory]
    [InlineData("Low")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("high")]   // phân biệt hoa thường như giá trị trong CSDL
    public void OverdueAfterSeconds_MucKhac_KhongCoMoc(string? severity) =>
        Assert.Null(AlertPolicy.OverdueAfterSeconds(severity));

    [Fact]
    public void High_Qua5Phut_LaQuaHan() => Assert.True(AlertPolicy.IsOverdue("High", Ago(5 * 60 + 30), false));

    [Fact]
    public void High_Duoi5Phut_ChuaQuaHan() => Assert.False(AlertPolicy.IsOverdue("High", Ago(4 * 60), false));

    [Fact]
    public void Medium_Qua15Phut_LaQuaHan() => Assert.True(AlertPolicy.IsOverdue("Medium", Ago(15 * 60 + 30), false));

    [Fact]
    public void Medium_Qua5PhutNhungDuoi15Phut_ChuaQuaHan() => Assert.False(AlertPolicy.IsOverdue("Medium", Ago(10 * 60), false));

    [Theory]
    [InlineData("High")]
    [InlineData("Medium")]
    public void DaXacNhan_KhongBaoGioQuaHan(string severity) =>
        Assert.False(AlertPolicy.IsOverdue(severity, Ago(24 * 3600), true));

    [Fact]
    public void Low_KhongBaoGioQuaHan() => Assert.False(AlertPolicy.IsOverdue("Low", Ago(24 * 3600), false));

    [Fact]
    public void PendingSeconds_TinhTheoGioAppClock()
    {
        int pending = AlertPolicy.PendingSeconds(Ago(120));
        Assert.InRange(pending, 119, 125);
    }

    [Fact]
    public void PendingSeconds_GioTrongTuongLai_TraVe0() =>
        Assert.Equal(0, AlertPolicy.PendingSeconds(AppClock.Now.AddMinutes(10)));

    [Fact]
    public void GioCanhBaoGhiTheoGioMayUtc_SeBiLechNeuKhongDungAppClock()
    {
        // Giờ ghi bằng UtcNow (không +7) trông như cảnh báo đã chờ ~7 giờ: nhắc rằng AlertTime phải theo AppClock
        int pending = AlertPolicy.PendingSeconds(DateTime.UtcNow);
        Assert.InRange(pending, 7 * 3600 - 5, 7 * 3600 + 5);
    }
}
