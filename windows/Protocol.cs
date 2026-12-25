using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace IpadMonitor;

/// <summary>Lỗi chờ được: chưa cắm cáp, chưa mở app... Lời nhắn hiện thẳng cho người dùng.</summary>
public class WaitException(string message) : Exception(message);

/// <summary>Nói chuyện với dịch vụ USB của Apple (Apple Mobile Device Service).</summary>
public static class Usbmux
{
    public const int AppPort = 9000;
    public static int ServicePort = 27015;

    /// <summary>Gửi một yêu cầu trên socket mới; trả về socket và trả lời.</summary>
    static (Socket, XElement) Request(string type, params (string Key, int Value)[] fields)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        { NoDelay = true, ReceiveTimeout = 5000, SendTimeout = 5000 };
        try
        {
            socket.Connect(IPAddress.Loopback, ServicePort);
            var dict = new XElement("dict",
                new XElement("key", "MessageType"), new XElement("string", type),
                new XElement("key", "ProgName"), new XElement("string", "ipad-monitor"),
                new XElement("key", "ClientVersionString"), new XElement("string", "1"));
            foreach (var (key, value) in fields)
                dict.Add(new XElement("key", key), new XElement("integer", value));
            var body = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
                + new XElement("plist", new XAttribute("version", "1.0"), dict));
            var packet = new byte[16 + body.Length];
            foreach (var (at, value) in new[] { (0, packet.Length), (4, 1), (8, 8), (12, 1) })
                BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(at), value);
            body.CopyTo(packet, 16);
            Framing.SendAll(socket, packet);
            int size = BinaryPrimitives.ReadInt32LittleEndian(Framing.ReceiveExact(socket, 4));
            if (size is < 16 or > 1 << 20) throw new WaitException("dịch vụ USB của Apple trả lời sai");
            var reply = Framing.ReceiveExact(socket, size - 4).AsSpan(12);
            // Bỏ DOCTYPE: XElement không được tải DTD của Apple từ mạng.
            var text = Encoding.UTF8.GetString(reply);
            return (socket, XElement.Parse(text[text.IndexOf("<plist", StringComparison.Ordinal)..])
                .Element("dict")!);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    static XElement? Get(XElement dict, string key) =>
        dict.Elements("key").FirstOrDefault(k => k.Value == key)?.ElementsAfterSelf().First();

    public static int FindIpad()
    {
        XElement reply;
        try
        {
            (var socket, reply) = Request("ListDevices");
            socket.Dispose();
        }
        catch (SocketException)
        {
            throw new WaitException("cài app Apple Devices từ Microsoft Store rồi cắm iPad");
        }
        foreach (var device in Get(reply, "DeviceList")?.Elements("dict") ?? [])
            if (Get(device, "Properties") is { } properties
                && Get(properties, "ConnectionType")?.Value == "USB")
                return int.Parse(Get(device, "DeviceID")!.Value);
        throw new WaitException("cắm iPad bằng cáp truyền được dữ liệu và mở khóa");
    }

    public static Socket ConnectApp(int device)
    {
        int swapped = BinaryPrimitives.ReverseEndianness((ushort)AppPort);
        var (socket, reply) = Request("Connect", ("DeviceID", device), ("PortNumber", swapped));
        if (Get(reply, "Number")?.Value == "0") return socket;
        socket.Dispose();
        throw new WaitException("mở app OpenDisplay trên iPad và để ở phía trước");
    }
}

/// <summary>Khung tin [độ dài, 4 byte big-endian][nội dung].</summary>
public static class Framing
{
    public static byte[] ReceiveExact(Socket socket, int count)
    {
        var data = new byte[count];
        for (int at = 0; at < count;)
        {
            int got = socket.Receive(data, at, count - at, SocketFlags.None);
            if (got == 0) throw new WaitException("iPad đã đóng kết nối");
            at += got;
        }
        return data;
    }

    public static void SendAll(Socket socket, ReadOnlySpan<byte> data)
    {
        while (data.Length > 0) data = data[socket.Send(data)..];
    }

    /// <summary>Một tin của iPad; tin không phải JSON dạng đối tượng thì trả về đối tượng rỗng.</summary>
    public static JsonObject Read(Socket socket)
    {
        uint size = BinaryPrimitives.ReadUInt32BigEndian(ReceiveExact(socket, 4));
        if (size is 0 or >= 1 << 20) throw new WaitException($"iPad gửi gói tin sai độ dài: {size}");
        var data = ReceiveExact(socket, (int)size);
        try { return JsonNode.Parse(data) as JsonObject ?? []; }
        catch (JsonException) { return []; }
    }

    public static byte[] Pack(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> body)
    {
        var packet = new byte[4 + prefix.Length + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(packet, prefix.Length + body.Length);
        prefix.CopyTo(packet.AsSpan(4));
        body.CopyTo(packet.AsSpan(4 + prefix.Length));
        return packet;
    }
}

public static class H264
{
    static readonly byte[] Start = [0, 0, 0, 1];

    static List<Range> Units(ReadOnlySpan<byte> data)
    {
        var units = new List<Range>();
        int begin = -1;
        for (int i = 0; i + 2 < data.Length;)
        {
            int next = data[i..].IndexOf((ReadOnlySpan<byte>)[0, 0, 1]);
            if (next < 0) break;
            i += next;
            if (begin >= 0) units.Add(begin..TrimZeros(data, begin, i));
            i = begin = i + 3;
        }
        if (begin >= 0) units.Add(begin..TrimZeros(data, begin, data.Length));
        return units;
    }

    // NAL không bao giờ kết thúc bằng byte 0; số 0 ở cuối thuộc về mã bắt đầu kế tiếp.
    static int TrimZeros(ReadOnlySpan<byte> data, int begin, int end)
    {
        while (end > begin && data[end - 1] == 0) end--;
        return end;
    }

    /// <summary>
    /// Đưa đầu ra của bộ nén về dạng giao thức bắt buộc: mã bắt đầu luôn 4 byte, bỏ AUD,
    /// mỗi IDR có SPS và PPS (lấy từ <paramref name="header"/> nếu bộ nén không kèm).
    /// </summary>
    public static byte[] Normalize(ReadOnlySpan<byte> data, ReadOnlySpan<byte> header)
    {
        var units = Units(data);
        var kinds = new HashSet<int>();
        foreach (var unit in units) if (!data[unit].IsEmpty) kinds.Add(data[unit][0] & 0x1F);
        using var output = new MemoryStream(data.Length + header.Length + 32);
        if (kinds.Contains(5) && !(kinds.Contains(7) && kinds.Contains(8)))
            Append(output, header, only: [7, 8]);
        Append(output, data, only: null);
        return output.ToArray();
    }

    static void Append(MemoryStream output, ReadOnlySpan<byte> data, int[]? only)
    {
        foreach (var range in Units(data))
        {
            var unit = data[range];
            if (unit.IsEmpty) continue;
            int kind = unit[0] & 0x1F;
            if (kind == 9 || only?.Contains(kind) == false) continue;
            output.Write(Start);
            output.Write(unit);
        }
    }
}

public enum MouseKind { Move, Down, Up, Wheel }
public readonly record struct MouseCall(MouseKind Kind, double X = 0, double Y = 0);

public static class Touch
{
    public static (int Width, int Height) PanelSize(JsonObject hello)
    {
        var panel = hello["panel"] as JsonObject ?? hello;
        // H.264 4:2:0 cần kích thước chẵn.
        return ((int)(double)panel["pixelsWide"]! & ~1, (int)(double)panel["pixelsHigh"]! & ~1);
    }

    /// <summary>Đổi một tin chạm/cuộn thành lệnh chuột. x, y là điểm ảnh tính từ góc màn hình iPad.</summary>
    public static List<MouseCall> Calls(JsonObject message, int width, int height)
    {
        double Number(string key) => (double?)message[key] ?? 0;
        // Cuộn tự nhiên: nội dung đi theo ngón tay. Windows coi số dương là cuộn lên và sang phải.
        if ((string?)message["type"] == "scroll")
            return [new(MouseKind.Wheel, -Number("dx"), Number("dy"))];
        var calls = new List<MouseCall>
        {
            new(MouseKind.Move, Math.Clamp(Number("x"), 0, 1) * (width - 1),
                Math.Clamp(Number("y"), 0, 1) * (height - 1)),
        };
        switch ((string?)message["phase"])
        {
            case "began": calls.Add(new(MouseKind.Down)); break;
            case "ended" or "cancelled": calls.Add(new(MouseKind.Up)); break;
        }
        return calls;
    }
}
