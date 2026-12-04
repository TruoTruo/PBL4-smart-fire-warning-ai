using System.Text.Json;
using MqttSubscriber;

namespace MqttSubscriber.Tests;

/// <summary>Luật quyết định cảnh báo của mqtt-subscriber (AlertRules.CheckAlertCondition / NormalizePayload).</summary>
public class AlertRulesTests
{
    private const double Threshold = 45;

    // Cùng tuỳ chọn JSON với Program.cs của subscriber
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static SensorPayload Parse(string json, string topic = "firealert/sensor-data/PI-09")
    {
        var p = JsonSerializer.Deserialize<SensorPayload>(json, JsonOptions)!;
        AlertRules.NormalizePayload(p, topic, "PI-01");
        return p;
    }

    // ---------- Cách 1: Pi gửi alert_level ----------

    [Fact]
    public void Muc2_LuonLaChayMucHigh()
    {
        var p = new SensorPayload { AlertLevel = 2 };
        Assert.Equal((true, "Fire", "High"), AlertRules.CheckAlertCondition(p, Threshold));
    }

    [Fact]
    public void Muc3TroLen_CungLaChayMucHigh()
    {
        var p = new SensorPayload { AlertLevel = 3 };
        Assert.Equal((true, "Fire", "High"), AlertRules.CheckAlertCondition(p, Threshold));
    }

    [Fact]
    public void Muc1_AiThayLua_LaChayMucMedium()
    {
        var p = new SensorPayload { AlertLevel = 1, AiResult = true, SmokeDetected = true };
        Assert.Equal((true, "Fire", "Medium"), AlertRules.CheckAlertCondition(p, Threshold));
    }

    [Fact]
    public void Muc1_CoKhoiMq2_LaKhoiMucMedium()
    {
        var p = new SensorPayload { AlertLevel = 1, SmokeDetected = true };
        Assert.Equal((true, "Smoke", "Medium"), AlertRules.CheckAlertCondition(p, Threshold));
    }

    [Fact]
    public void Muc1_CameraThayKhoi_LaKhoiMucMedium()
    {
        var p = new SensorPayload { AlertLevel = 1, SmokeDetected = false, KhoiCamera = true };
        Assert.Equal((true, "Smoke", "Medium"), AlertRules.CheckAlertCondition(p, Threshold));
    }

    [Fact]
    public void Muc1_KhongLuaKhongKhoi_LaNhietCaoMucMedium()
    {
        var p = new SensorPayload { AlertLevel = 1, Temperature = 30 };
        Assert.Equal((true, "HighTemperature", "Medium"), AlertRules.CheckAlertCondition(p, Threshold));
    }

    [Fact]
    public void Muc0_KhongCanhBao_DuCamBienVuotNguong()
    {
        // Có alert_level thì tin theo Pi, không dùng xác thực kép
        var p = new SensorPayload { AlertLevel = 0, AiResult = true, SmokeDetected = true, Temperature = 80 };
        Assert.Equal((false, "", ""), AlertRules.CheckAlertCondition(p, Threshold));
    }

    // ---------- Cách 2: không có alert_level, xác thực kép ----------

    [Fact]
    public void XacThucKep_AiVaNhietVuotNguong_LaChayHigh()
    {
        var p = new SensorPayload { AiResult = true, Temperature = 50 };
        Assert.Equal((true, "Fire", "High"), AlertRules.CheckAlertCondition(p, Threshold));
    }

    [Fact]
    public void XacThucKep_AiVaKhoi_NhietBinhThuong_LaKhoiHigh()
    {
        var p = new SensorPayload { AiResult = true, SmokeDetected = true, Temperature = 30 };
        Assert.Equal((true, "Smoke", "High"), AlertRules.CheckAlertCondition(p, Threshold));
    }

    [Fact]
    public void XacThucKep_NhietBangNguong_KhongTinhLaVuot()
    {
        var p = new SensorPayload { AiResult = true, Temperature = 45 };
        Assert.Equal((false, "", ""), AlertRules.CheckAlertCondition(p, Threshold));
    }

    [Fact]
    public void XacThucKep_ChiCoAi_KhongCanhBao()
    {
        var p = new SensorPayload { AiResult = true };
        Assert.Equal((false, "", ""), AlertRules.CheckAlertCondition(p, Threshold));
    }

    [Fact]
    public void XacThucKep_CamBienVuotNhungAiKhongThay_KhongCanhBao()
    {
        var p = new SensorPayload { AiResult = false, SmokeDetected = true, Temperature = 90 };
        Assert.Equal((false, "", ""), AlertRules.CheckAlertCondition(p, Threshold));
    }

    // ---------- Chuẩn hoá bản tin (định dạng cũ / mới) ----------

    [Fact]
    public void DinhDangCu_QuyVeDinhDangChuan_VaDungThietBiMacDinh()
    {
        var p = Parse("""{"nhiet_do": 50.5, "do_am": 40, "co_khoi": 1, "co_lua": true, "muc_do": 2, "muc_khoi": 150}""",
            "pbl4/sensors/fire_warning");

        Assert.Equal("PI-01", p.DeviceId);
        Assert.Equal(50.5, p.Temperature);
        Assert.Equal(40, p.Humidity);
        Assert.True(p.SmokeDetected);
        Assert.True(p.AiResult);
        Assert.Equal(2, p.AlertLevel);
        Assert.Equal(100, p.SmokeLevel);   // ép về 0..100
        Assert.Equal((true, "Fire", "High"), AlertRules.CheckAlertCondition(p, Threshold));
    }

    [Fact]
    public void ThieuDeviceId_LayTuDuoiTopic()
    {
        var p = Parse("""{"temperature": 25}""", "firealert/sensor-data/PI-07");
        Assert.Equal("PI-07", p.DeviceId);
    }

    [Fact]
    public void DinhDangMoi_GiuDeviceIdVaAlertLevel()
    {
        var p = Parse("""{"device_id": "PI-02", "alert_level": 1, "smoke_detected": false, "khoi_camera": 1, "ai_result": false}""");
        Assert.Equal("PI-02", p.DeviceId);
        Assert.Equal((true, "Smoke", "Medium"), AlertRules.CheckAlertCondition(p, Threshold));
    }

    [Fact]
    public void HeartbeatNullVaCoKieuLa_KhongLamHongBanTin()
    {
        // nhiệt độ/độ ẩm null (mất DHT), camera_ok kiểu chuỗi lạ -> coi như không có
        var p = Parse("""{"nhiet_do": null, "do_am": null, "muc_do": 0, "camera_ok": "abc"}""", "pbl4/sensors/fire_warning");
        Assert.Null(p.Temperature);
        Assert.Null(p.Humidity);
        Assert.Null(p.CameraOk);
        Assert.Equal((false, "", ""), AlertRules.CheckAlertCondition(p, Threshold));
    }

    [Fact]
    public void SmokeDetectedMoi_KhongBiCoKhoiCuGhiDe()
    {
        var p = Parse("""{"device_id": "PI-03", "smoke_detected": false, "co_khoi": 1}""");
        Assert.False(p.SmokeDetected);
    }
}
