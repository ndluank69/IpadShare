namespace IpadMonitor;

public enum Look { Off, Waiting, Connected }
public enum ConnectionPhase { Idle, Waiting, Approval, Connecting, Streaming, Recovering, Error }

/// <summary>Trạng thái phần kết nối, để cửa sổ và biểu tượng khay cùng đọc.</summary>
public record Status(bool Running, bool Connected = false, string Message = "",
                     int Width = 0, int Height = 0, double? Latency = null,
                     ConnectionPhase Phase = ConnectionPhase.Idle, string Device = "", bool Trusted = false,
                     string? InputWarning = null, string DeviceMaskedId = "")
{
    public (Look Look, string Heading, string Text) Describe()
    {
        if (!Running) return (Look.Off, "Đang tắt", "Gạt công tắc bên dưới để dùng iPad làm màn hình phụ.");
        if (Connected) return (Look.Connected, "Đã kết nối", Message == "" ? "Thiết bị đang là màn hình thứ hai của laptop." : Message);
        if (Phase is ConnectionPhase.Approval or ConnectionPhase.Connecting or ConnectionPhase.Recovering or ConnectionPhase.Error)
            return (Look.Waiting, Phase switch { ConnectionPhase.Approval => "Đang chờ xác nhận", ConnectionPhase.Connecting => "Đang kết nối", ConnectionPhase.Recovering => "Đang khôi phục", _ => "Gặp lỗi" }, Message);
        var message = Message == "" ? "đang tìm iPad" : Message;
        return (Look.Waiting, "Đang chờ iPad", char.ToUpper(message[0]) + message[1..] + ".");
    }
}
