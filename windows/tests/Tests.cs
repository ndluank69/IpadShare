// Chạy: dotnet run --project windows/tests (không cần iPad).
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using IpadMonitor;

static void Check(bool ok, [CallerArgumentExpression(nameof(ok))] string what = "", [CallerLineNumber] int line = 0)
{
    if (ok) return;
    Console.WriteLine($"SAI, dòng {line}: {what}");
    Environment.Exit(1);
}

static string? Error(Action action)
{
    try { action(); return null; }
    catch (WaitException e) { return e.Message; }
}

static byte[] B(params object[] parts) => parts.SelectMany(p => p is string s ? Encoding.Latin1.GetBytes(s) : [(byte)(int)p]).ToArray();
const string S3 = "\0\0\x01", S4 = "\0\0\0\x01";

Check(!AndroidFrameCadence.ShouldRepeat(0, 0, 2000, 1000));
Check(AndroidFrameCadence.ShouldRepeat(100, 110, 120, 1000));
Check(!AndroidFrameCadence.ShouldRepeat(100, 2200, 2250, 1000));
Check(AndroidFrameCadence.ShouldRepeat(100, 2200, 2300, 1000));
// AUD (0x09) bị bỏ, mã bắt đầu 3 byte thành 4 byte, thứ tự giữ nguyên.
Check(H264.Normalize(B(S4, 0x09, 0x10, S3, 0x67, "sps", S4, 0x68, "pps", S3, 0x65, "idr"), [])
    .SequenceEqual(B(S4, 0x67, "sps", S4, 0x68, "pps", S4, 0x65, "idr")));
// IDR thiếu SPS/PPS thì lấy từ header; khung thường và IDR đủ thì không thêm.
var header = B(S3, 0x67, "sps", S3, 0x68, "pps");
Check(H264.Normalize(B(S3, 0x65, "idr"), header).SequenceEqual(B(S4, 0x67, "sps", S4, 0x68, "pps", S4, 0x65, "idr")));
Check(H264.Normalize(B(S4, 0x41, "p"), header).SequenceEqual(B(S4, 0x41, "p")));
Check(H264.Normalize(B(S4, 0x67, "a", S4, 0x68, "b", S4, 0x65, "c"), header)
    .SequenceEqual(B(S4, 0x67, "a", S4, 0x68, "b", S4, 0x65, "c")));

// Khung tin.
static (Socket, Socket) Pair()
{
    using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
    listener.Listen();
    var a = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    a.Connect(listener.LocalEndPoint!);
    return (a, listener.Accept());
}
var (a, b) = Pair();
foreach (var text in new[] { "{\"type\":\"kf\"}", "not json", "[1]" }) a.Send(Framing.Pack([], B(text)));
a.Send(new byte[4]);
Check((string?)Framing.Read(b)["type"] == "kf");
Check(Framing.Read(b).Count == 0);
Check(Framing.Read(b).Count == 0);
Check(Error(() => Framing.Read(b))!.Contains("độ dài"));
a.Dispose();
Check(Error(() => Framing.Read(b))!.Contains("đóng"));
Check(Framing.Pack(B("ab"), B("c")).SequenceEqual(B("\0\0\0\x03", "abc")));

// Chạm và cuộn: tọa độ luôn nằm trong màn hình.
static List<MouseCall> T(string phase, double x, double y) =>
    Touch.Calls(new JsonObject { ["type"] = "touch", ["phase"] = phase, ["x"] = x, ["y"] = y }, 2361, 1641);
Check(T("began", .5, .5).SequenceEqual([new(MouseKind.Move, 1180, 820), new(MouseKind.Down)]));
Check(T("moved", 1.5, -1).SequenceEqual([new MouseCall(MouseKind.Move, 2360, 0)]));
Check(T("ended", 0, 0)[1].Kind == MouseKind.Up && T("cancelled", 0, 0)[1].Kind == MouseKind.Up);
Check(Touch.Calls(new JsonObject { ["type"] = "scroll", ["dx"] = 3.0, ["dy"] = -8.5 }, 1, 1)
    .SequenceEqual([new MouseCall(MouseKind.Wheel, -3, -8.5)]));
Check(Touch.PanelSize((JsonObject)JsonNode.Parse(
    """{"pixelsWide":9,"pixelsHigh":9,"panel":{"pixelsWide":1641,"pixelsHigh":2360}}""")!) == (1640, 2360));

// Vị trí iPad: nhớ rồi đặt lại đúng chỗ ở cả bốn phía; xoay dọc vẫn phải chạm màn hình laptop.
var laptop = new Box(0, 0, 1920, 1200);
foreach (var (x, y, side) in new[] { (-1180, 90, "left"), (1920, -50, "right"), (30, -820, "above"), (7, 1200, "below") })
{
    var place = Placement.SideOf(laptop, new(x, y, 1180, 820));
    Check(place.Side == side);
    Check(Placement.Position(laptop, 1180, 820, place.Side, place.Offset) == (x, y));
}
Check(Placement.Position(laptop, 820, 1180, "above", -1100) == (-819, -1180));
Check(Placement.Position(laptop, 820, 1180, "left", 5000) == (-820, 1199));
Check(Placement.Bounds([laptop, new(-1180, 90, 1180, 1300)]) == new Box(-1180, 0, 3100, 1390));

// Khớp cỡ với laptop: cỡ luôn chẵn, và laptop từ 200% trở lên thì giữ nguyên panel.
Check(Placement.MatchedSize(2360, 1640, 100) == (1180, 820));
Check(Placement.MatchedSize(1640, 2360, 125) == (1024, 1474));
Check(Placement.MatchedSize(2360, 1640, 250) == (2360, 1640));

// Cửa sổ.
Check(new Status(true, true).Describe().Look == Look.Connected);
Check(new Status(false, true).Describe().Look == Look.Off);
Check(new Status(true, Message: "cắm iPad").Describe().Text == "Cắm iPad.");
Check(new Status(true).Describe().Look == Look.Waiting);

// Dịch vụ USB giả: chưa chạy, chưa cắm, chỉ có Wi-Fi, app chưa mở, rồi nối được.
static string Devices(params string[] kinds) => "<key>DeviceList</key><array>" + string.Concat(kinds.Select((k, i) =>
    $"<dict><key>DeviceID</key><integer>{i}</integer><key>Properties</key><dict><key>ConnectionType</key><string>{k}</string></dict></dict>")) + "</array>";
static string Number(int n) => $"<key>MessageType</key><string>Result</string><key>Number</key><integer>{n}</integer>";
static string? Connect() => Error(() => Usbmux.ConnectApp(Usbmux.FindIpad()).Dispose());

var server = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
server.Bind(new IPEndPoint(IPAddress.Loopback, 0));
Usbmux.ServicePort = ((IPEndPoint)server.LocalEndPoint!).Port;
Check(Connect()!.Contains("Apple Devices"));
server.Listen();
var requests = new List<string>();
var serving = Task.Run(() =>
{
    foreach (var reply in new[] { Devices(), Devices("Network"), Devices("USB"), Number(3), Devices("Network", "USB"), Number(0) })
    {
        using var client = server.Accept();
        int size = BinaryPrimitives.ReadInt32LittleEndian(Framing.ReceiveExact(client, 4));
        requests.Add(Encoding.UTF8.GetString(Framing.ReceiveExact(client, size - 4).AsSpan(12)));
        var body = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" "
            + $"\"http://www.apple.com/DTDs/PropertyList-1.0.dtd\"><plist version=\"1.0\"><dict>{reply}</dict></plist>");
        var head = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(head, 16 + body.Length);
        client.Send(head);
        client.Send(body);
    }
});
Check(Connect()!.Contains("cáp"));
Check(Connect()!.Contains("cáp"));
Check(Connect()!.Contains("OpenDisplay"));
Check(Connect() == null);
serving.Wait();
var last = string.Concat(requests[^1].Where(c => !char.IsWhiteSpace(c)));
Check(last.Contains("<integer>10275</integer>") && last.Contains("<key>DeviceID</key><integer>1</integer>"));
// So sánh từng byte với giao thức cũ khi dùng lại bộ đệm có dữ liệu thừa.
var reused = new byte[131072];
foreach (var length in new[]{ 100000, 3, 1250, 0 })
{
    byte[] sample = new byte[length];
    new Random(7).NextBytes(sample);
    var expected = Framing.Pack("""{"cap":1.250,"snd":23456789.125}"""u8, sample);
    int written = Framing.WriteFrame(reused, sample, 1.25, 23456789.125);
    Check(reused.AsSpan(0, written).SequenceEqual(expected));
}
Check(H264.Normalize(B(S4, 9, 1), []).Length == 0);
Check(H264.Normalize([], header).Length == 0);
if (args.Contains("--bench"))
{
    var body = new byte[37500]; // 18 Mbps / 60 FPS
    long Measure(bool pool)
    {
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i=0; i<1000; i++)
        {
            if (pool)
            {
                var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(body.Length+128);
                Framing.WriteFrame(buffer, body, i, i+1);
                System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
            }
            else
            {
                var stamp = Encoding.UTF8.GetBytes(FormattableString.Invariant(
                    $$"""{"cap":{{(double)i:F3}},"snd":{{(double)(i+1):F3}}}"""));
                GC.KeepAlive(Framing.Pack(stamp,body));
            }
        }
        return GC.GetAllocatedBytesForCurrentThread()-start;
    }
    Measure(true); Measure(false);
    Console.WriteLine($"1000 packets, managed allocation bytes: original={Measure(false)}, pooled={Measure(true)}");
}
AndroidUsbTests.Run();
DeviceTrustTests.Run();
InputTests.Run();
SettingsTests.Run();
VideoMetricsTests.Run();
PhoneModeTests.Run();
Console.WriteLine("OK");
