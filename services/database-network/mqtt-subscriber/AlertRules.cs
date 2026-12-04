// ============================================================
// AlertRules.cs  (mqtt-subscriber)
// Luật quyết định cảnh báo và chuẩn hoá bản tin cảm biến, tách khỏi Program.cs
// để kiểm thử được (tests/MqttSubscriber.Tests). Nội dung giữ nguyên như trước khi tách.
// ============================================================

using System.Text.Json;
using System.Text.Json.Serialization;

namespace MqttSubscriber;

public static class AlertRules
{
    public static void NormalizePayload(SensorPayload p, string topic, string defaultDeviceId)
    {
        // Định dạng cũ của main_iot.py -> định dạng chuẩn
        p.Temperature ??= p.NhietDo;
        p.Humidity ??= p.DoAm;
        if (p.CoLua is bool lua) p.AiResult = p.AiResult || lua;
        if (p.SmokeDetected is null && p.CoKhoi is bool khoi) p.SmokeDetected = khoi;
        p.AlertLevel ??= p.MucDo;
        p.SmokeLevel ??= p.MucKhoi;
        // Cột SmokeLevel là DECIMAL(5,2): ép về 0..100 để dữ liệu lạ không làm lỗi INSERT
        if (p.SmokeLevel is double lv) p.SmokeLevel = Math.Clamp(lv, 0, 100);

        // Không có device_id trong message: lấy từ đuôi topic (firealert/sensor-data/PI-02 -> PI-02),
        // nếu topic cũ (không có tên thiết bị) thì dùng thiết bị mặc định
        if (string.IsNullOrWhiteSpace(p.DeviceId))
        {
            p.DeviceId = topic.StartsWith("firealert/sensor-data/")
                ? topic[(topic.LastIndexOf('/') + 1)..]
                : defaultDeviceId;
        }
    }

    public static (bool hasAlert, string alertType, string severity) CheckAlertCondition(
        SensorPayload payload, double tempThreshold)
    {
        // Cách 1: Pi đã tự đánh giá (sensor fusion) -> tin theo Pi
        if (payload.AlertLevel is int level)
        {
            if (level >= 2) return (true, "Fire", "High");
            if (level == 1)
            {
                // Mức 1 = chỉ có 1 tín hiệu: AI thấy lửa, hoặc có khói (MQ-2 / camera), hoặc nhiệt cao
                if (payload.AiResult) return (true, "Fire", "Medium");
                bool anySmoke = (payload.SmokeDetected ?? false) || (payload.KhoiCamera ?? false);
                string type = anySmoke ? "Smoke" : "HighTemperature";
                return (true, type, "Medium");
            }
            return (false, "", "");
        }

        // Cách 2 (dự phòng, message không có alert_level): xác thực kép
        bool smoke = payload.SmokeDetected ?? false;
        bool tempExceeded = (payload.Temperature ?? 0) > tempThreshold;

        if (payload.AiResult && (smoke || tempExceeded))
        {
            string alertType = tempExceeded ? "Fire" : "Smoke";
            return (true, alertType, "High");
        }
        return (false, "", "");
    }
}

// ------------------------------------------------------------
// Model dữ liệu JSON
// ------------------------------------------------------------

public class SensorPayload
{
    public string DeviceId { get; set; } = string.Empty;
    public double? Temperature { get; set; }
    public double? Humidity { get; set; }
    public bool AiResult { get; set; }
    public double? Confidence { get; set; }
    public string? Timestamp { get; set; }
 
    // Do Pi tính (main_iot.py): 0 = bình thường, 1 = cảnh báo sớm, 2 = cháy
    public int? AlertLevel { get; set; }
    public bool? SmokeDetected { get; set; }
    public double? SmokeLevel { get; set; }   // mức khói/gas (%) từ MQ-2 qua ADC; null nếu Pi chỉ đọc chân DO
 
    // --- Định dạng CŨ của main_iot.py (nhiet_do, do_am, co_khoi, co_lua, muc_do) ---
    public double? NhietDo { get; set; }
    public double? DoAm { get; set; }
    [JsonConverter(typeof(FlagConverter))] public bool? CoKhoi { get; set; }
    public double? MucKhoi { get; set; }
    [JsonConverter(typeof(FlagConverter))] public bool? CoLua { get; set; }
    public int? MucDo { get; set; }
    public string? Snapshot { get; set; }

    // Tùy chọn (Pi bản mới): camera còn chạy không, camera có thấy khói không. Không lưu CSDL
    [JsonConverter(typeof(FlagConverter))] public bool? CameraOk { get; set; }
    [JsonConverter(typeof(FlagConverter))] public bool? KhoiCamera { get; set; }
}

// Cờ nhận cả true/false lẫn 0/1; kiểu lạ thì coi như không có (không bỏ cả message)
public class FlagConverter : JsonConverter<bool?>
{
    public override bool? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.True: return true;
            case JsonTokenType.False: return false;
            case JsonTokenType.Number: return reader.GetDouble() != 0;
            default: reader.Skip(); return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, bool? value, JsonSerializerOptions options)
    {
        if (value is bool b) writer.WriteBooleanValue(b);
        else writer.WriteNullValue();
    }
}
