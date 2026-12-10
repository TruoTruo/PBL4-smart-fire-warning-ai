using System.Globalization;
using System.Text;
using System.Text.Json;
using SmartFireWeb.Models;

namespace SmartFireWeb.Services;

/// <summary>Các hàm thuần (không gọi mạng, không CSDL) cho tin Telegram: nút bấm, callback, lệnh, nội dung tin.</summary>
public static class TelegramFormat
{
    public const string AckPrefix = "ack:";
    public const string AckButtonText = "Nhận xử lý";
    public const string OpenWebButtonText = "Mở trang web";
    /// <summary>Giới hạn của Telegram: chú thích ảnh 1024 ký tự, tin chữ 4096 ký tự.</summary>
    public const int CaptionLimit = 1024;
    public const int TextLimit = 4096;

    public static string AckCallbackData(long incidentId) => AckPrefix + incidentId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Đọc callback_data dạng "ack:&lt;incidentId&gt;" (incidentId dương).</summary>
    public static bool TryParseAckCallback(string? data, out long incidentId)
    {
        incidentId = 0;
        if (data is null || !data.StartsWith(AckPrefix, StringComparison.Ordinal)) return false;
        return long.TryParse(data.AsSpan(AckPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out incidentId)
            && incidentId > 0;
    }

    /// <summary>Địa chỉ dùng được cho nút URL của Telegram (chỉ http/https tuyệt đối), không thì null.</summary>
    public static string? WebButtonUrl(string? publicUrl)
    {
        if (string.IsNullOrWhiteSpace(publicUrl)) return null;
        string url = publicUrl.Trim();
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? url : null;
    }

    /// <summary>
    /// reply_markup (inline_keyboard) cho tin báo cháy: nút "Nhận xử lý" (khi ackIncidentId có giá trị)
    /// và nút "Mở trang web" (khi publicUrl là http/https). Không có nút nào thì null.
    /// </summary>
    public static string? BuildKeyboardJson(long? ackIncidentId, string? publicUrl)
    {
        var row = new List<Dictionary<string, string>>();
        if (ackIncidentId is long id)
            row.Add(new() { ["text"] = AckButtonText, ["callback_data"] = AckCallbackData(id) });
        if (WebButtonUrl(publicUrl) is string url)
            row.Add(new() { ["text"] = OpenWebButtonText, ["url"] = url });
        if (row.Count == 0) return null;
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["inline_keyboard"] = new[] { row } });
    }

    /// <summary>Thêm một dòng vào cuối tin, cắt bớt nội dung cũ nếu vượt giới hạn của Telegram.</summary>
    public static string AppendLine(string original, string line, int limit)
    {
        string suffix = "\n" + line;
        if (original.Length + suffix.Length <= limit) return original + suffix;
        int keep = Math.Max(0, limit - suffix.Length - 3);
        return original[..Math.Min(keep, original.Length)] + "..." + suffix;
    }

    public static string AckedLine(string name, DateTime at) =>
        "Đã nhận: " + name + " " + at.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// Tin là lệnh /command không (bỏ qua "@tên_bot" và tham số phía sau), so không phân biệt hoa thường.
    /// </summary>
    public static bool IsCommand(string? text, string command)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string first = text.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries)[0];
        int at = first.IndexOf('@');
        if (at >= 0) first = first[..at];
        return first.Equals("/" + command.TrimStart('/'), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Danh sách sự cố đang mở cho lệnh /sucodangmo.</summary>
    public static string FormatOpenIncidents(IReadOnlyList<FireIncidentModel> incidents)
    {
        if (incidents.Count == 0) return "Không có sự cố nào đang mở.";
        var sb = new StringBuilder($"Sự cố đang mở ({incidents.Count}):");
        foreach (var i in incidents)
        {
            sb.Append("\n\n#").Append(i.IncidentId).Append(" · ").Append(i.ZoneName)
              .Append(i.MaxSeverity == "High" ? " · Mức 2" : i.MaxSeverity == "Medium" ? " · Mức 1" : "")
              .Append(i.Overdue ? " · QUÁ HẠN" : "");
            sb.Append("\nTrạm: ").Append(i.DeviceId).Append(" (").Append(i.DeviceName).Append(')');
            sb.Append("\nBắt đầu: ").Append(i.StartedAt.ToString("HH:mm dd/MM", CultureInfo.InvariantCulture))
              .Append(" · ").Append(i.AlertCount).Append(" cảnh báo");
            sb.Append("\nNhận xử lý: ").Append(i.AckByName is null ? "chưa ai nhận"
                : i.AckByName + (i.AckAt is DateTime t ? " lúc " + t.ToString("HH:mm", CultureInfo.InvariantCulture) : ""));
        }
        string text = sb.ToString();
        return text.Length <= TextLimit ? text : text[..(TextLimit - 3)] + "...";
    }
}
