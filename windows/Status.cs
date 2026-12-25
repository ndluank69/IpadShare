namespace IpadMonitor;

public enum Look { Off, Waiting, Connected }

/// <summary>Trạng thái phần kết nối, để cửa sổ và biểu tượng khay cùng đọc.</summary>
public record Status(bool Running, bool Connected = false, string Message = "",
                     int Width = 0, int Height = 0, double? Latency = null)
{
    public (Look Look, string Heading, string Text) Describe()
    {
        if (!Running) return (Look.Off, "Đang tắt", "Gạt công tắc bên dưới để dùng iPad làm màn hình phụ.");
        if (Connected) return (Look.Connected, "Đã kết nối", "iPad đang là màn hình thứ hai của laptop.");
        var message = Message == "" ? "đang tìm iPad" : Message;
        return (Look.Waiting, "Đang chờ iPad", char.ToUpper(message[0]) + message[1..] + ".");
    }
}
