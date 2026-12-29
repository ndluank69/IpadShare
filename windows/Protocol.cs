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
    static (Socket, XElement) Request(string type, CancellationToken cancel, params (string Key, int Value)[] fields)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        { NoDelay = true, ReceiveTimeout = 5000, SendTimeout = 5000 };
        try
        {
            using var registration = cancel.Register(() => socket.Dispose());
            cancel.ThrowIfCancellationRequested();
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
            int start = text.IndexOf("<plist", StringComparison.Ordinal);
            if (start < 0) throw new WaitException("Dịch vụ USB của Apple trả lời sai");
            XElement? root;
            try { root = XElement.Parse(text[start..]).Element("dict"); }
            catch (System.Xml.XmlException) { throw new WaitException("Dịch vụ USB của Apple trả lời XML không hợp lệ"); }
            if (root == null) throw new WaitException("Dịch vụ USB của Apple trả lời sai");
            cancel.ThrowIfCancellationRequested();
            return (socket, root);
        }
        catch
        {
            socket.Dispose();
            cancel.ThrowIfCancellationRequested();
            throw;
        }
    }

    static XElement? Get(XElement dict, string key) =>
        dict.Elements("key").FirstOrDefault(k => k.Value == key)?.ElementsAfterSelf().FirstOrDefault();

    /// <summary>Enumerate USB only; DeviceID is a handle, not a durable identity.</summary>
    public static IReadOnlyList<AppleUsbDevice> ListDevices(CancellationToken cancel = default)
    {
        XElement reply;
        try
        {
            (var socket, reply) = Request("ListDevices", cancel);
            socket.Dispose();
        }
        catch (SocketException)
        {
            throw new WaitException("cài app Apple Devices từ Microsoft Store rồi cắm iPad");
        }
        return ParseDevices(reply);
    }

    internal static IReadOnlyList<AppleUsbDevice> ParseDevices(XElement reply)
    {
        var devices = new List<AppleUsbDevice>();
        foreach (var device in Get(reply, "DeviceList")?.Elements("dict") ?? [])
        {
            if (Get(device, "Properties") is not { } properties ||
                Get(properties, "ConnectionType") is not { Name.LocalName: "string", Value: "USB" } ||
                !int.TryParse(Get(device, "DeviceID")?.Value, out int id) || id < 0)
                continue;
            string? StringProperty(string key) => Get(properties, key) is { Name.LocalName: "string" } value
                ? value.Value : null;
            var fingerprint = AppleUsbDevice.FingerprintOf(StringProperty("UDID"))
                ?? AppleUsbDevice.FingerprintOf(StringProperty("SerialNumber"));
            string? name = StringProperty("DeviceName");
            if (string.IsNullOrWhiteSpace(name) &&
                int.TryParse(Get(properties, "ProductID")?.Value, out int product) && product is > 0 and <= 65535)
                name = $"Thiết bị Apple (0x{product:X4})";
            devices.Add(new(id, fingerprint, AppleUsbDevice.SafeName(name)));
        }
        // A duplicate handle is ambiguous; never pick one arbitrarily.
        if (devices.GroupBy(d => d.DeviceId).Any(g => g.Count() > 1))
            throw new WaitException("Dịch vụ USB trả về mã thiết bị trùng lặp");
        // Duplicate stable identities cannot safely authorize persistently.
        var repeated = devices.Where(d => d.Fingerprint != null).GroupBy(d => d.Fingerprint)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return devices.Select(d => repeated.Contains(d.Fingerprint) ? d with { Fingerprint = null } : d)
            .OrderBy(d => d.DeviceId).ToArray();
    }

    // Retained for legacy source/tests only. Production Session authorizes a selected AppleUsbDevice.
    public static int FindIpad()
    {
        if (ListDevices().FirstOrDefault() is { } device) return device.DeviceId;
        throw new WaitException("cắm iPad bằng cáp truyền được dữ liệu và mở khóa");
    }

    public static Socket ConnectApp(int device, CancellationToken cancel = default)
    {
        int swapped = BinaryPrimitives.ReverseEndianness((ushort)AppPort);
        var (socket, reply) = Request("Connect", cancel, ("DeviceID", device), ("PortNumber", swapped));
        if (Get(reply, "Number")?.Value == "0") return socket;
        socket.Dispose();
        throw new WaitException("mở app OpenDisplay trên iPad và để ở phía trước");
    }

    /// <summary>Match the approved selection before and after opening the USB tunnel.</summary>
    public static Socket ConnectApp(AppleUsbDevice device, CancellationToken cancel = default)
    {
        void VerifySelection()
        {
            if (!ListDevices(cancel).Any(d => d.DeviceId == device.DeviceId && d.Fingerprint == device.Fingerprint))
                throw new WaitException("Thiết bị USB đã thay đổi. Hãy xác nhận lại.");
        }
        VerifySelection();
        var socket = ConnectApp(device.DeviceId, cancel);
        try
        {
            VerifySelection();
            cancel.ThrowIfCancellationRequested();
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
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
        while (data.Length > 0)
        {
            int sent = socket.Send(data);
            if (sent <= 0) throw new WaitException("Đã mất kết nối khi gửi dữ liệu");
            data = data[sent..];
        }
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

    internal static int WriteFrame(Span<byte> packet, ReadOnlySpan<byte> frame, double captured, double sent)
    {
        if (!System.Text.Unicode.Utf8.TryWrite(packet.Slice(4, 124), System.Globalization.CultureInfo.InvariantCulture,
            $$"""{"cap":{{captured:F3}},"snd":{{sent:F3}}}""", out int prefix))
            throw new InvalidOperationException("Không ghi được thời gian khung hình");
        int length = prefix + frame.Length;
        BinaryPrimitives.WriteInt32BigEndian(packet, length);
        frame.CopyTo(packet[(4 + prefix)..]);
        return 4 + length;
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

    // Only metadata, never encoded picture bytes. Used to diagnose receiver startup.
    internal static string Describe(ReadOnlySpan<byte> data)
    {
        var items = new List<string>();
        foreach (var range in Units(data))
        {
            var unit = data[range];
            if (unit.IsEmpty) continue;
            int kind = unit[0] & 31;
            items.Add(kind is 7 or 8
                ? $"{kind}:{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(unit).AsSpan(0, 4))}"
                : kind.ToString());
        }
        return string.Join(",", items);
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
        int mask = 0;
        foreach (var range in units)
            if (!data[range].IsEmpty) mask |= 1 << (data[range][0] & 31);
        const int parameters = (1 << 7) | (1 << 8);
        var extra = (mask & (1 << 5)) != 0 && (mask & parameters) != parameters
            ? Units(header) : null;
        int size = CountOrCopy(data, units, false, default);
        if (extra != null) size += CountOrCopy(header, extra, true, default);
        if (size == 0) return [];
        var output = new byte[size];
        int offset = extra == null ? 0 : CountOrCopy(header, extra, true, output);
        CountOrCopy(data, units, false, output.AsSpan(offset));
        return output;
    }

    // Dùng lại các biên NAL, cấp phát đúng một mảng kết quả.
    static int CountOrCopy(ReadOnlySpan<byte> data, List<Range> units, bool parameters, Span<byte> output)
    {
        int offset = 0;
        foreach (var range in units)
        {
            var unit = data[range];
            if (unit.IsEmpty) continue;
            int kind = unit[0] & 31;
            if (kind == 9 || (parameters && kind is not (7 or 8))) continue;
            if (!output.IsEmpty)
            {
                Start.CopyTo(output[offset..]);
                unit.CopyTo(output[(offset + 4)..]);
            }
            offset += 4 + unit.Length;
        }
        return offset;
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
