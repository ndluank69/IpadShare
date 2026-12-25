using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IpadMonitor;

/// <summary>Một lần nối với iPad, từ lúc chào tới lúc mất kết nối.</summary>
public sealed class Session : IDisposable
{
    const int RotateSettleMs = 150;  // xoay iPad có thể báo vài kích thước trung gian

    // Mặc định "+" trong base64 thành 6 ký tự, có thể đẩy ảnh con trỏ qua giới hạn 32768 byte.
    static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly Socket socket;
    readonly bool mirror;
    readonly Action<Status> report;
    readonly object sendGate = new();
    readonly AutoResetEvent wake = new(false);
    readonly Mouse mouse = new();
    int width, height;  // cỡ của video và màn hình ảo
    (int Width, int Height) panel, active;  // panel iPad: báo mới nhất, và đang dùng
    bool matched;
    long rotateAt;
    string? stopReason;
    volatile Screen? screen;
    volatile Video? video;
    volatile bool closing;
    string known = "";  // các màn hình đang cắm, lần cuối xếp chỗ cho iPad

    /// <summary>Lỗi do phía máy tính (màn hình ảo, bộ nén): thử lại thưa hơn để iPad khỏi nháy.</summary>
    public bool Failed { get; private set; }

    /// <param name="mirror">Chiếu màn hình chính thay vì tạo màn hình phụ; để thử khi chưa cài driver.</param>
    public Session(bool mirror, Action<Status> report)
    {
        (this.mirror, this.report) = (mirror, report);
        int device = Usbmux.FindIpad();
        // Kiểm tra màn hình ảo trước khi gọi iPad: nối rồi ngắt liên tục sẽ làm iPad nháy.
        if (!mirror && !Displays.Installed())
            throw new WaitException("chưa có màn hình ảo, hãy chạy lại install.ps1");
        socket = Usbmux.ConnectApp(device);
        try
        {
            var hello = Framing.Read(socket);
            if ((string?)hello["type"] != "hello")
                throw new WaitException("app trên iPad trả lời không đúng giao thức OpenDisplay");
            (width, height) = active = panel = Touch.PanelSize(hello);
        }
        catch (SocketException)
        {
            socket.Dispose();
            throw new WaitException("mở khóa iPad và để app OpenDisplay ở phía trước");
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Chạy tới khi mất kết nối hoặc bị hủy; trả về lý do.</summary>
    public string Run(CancellationToken cancel)
    {
        Log.Write($"Đã nối iPad qua USB: {width}x{height}.");
        using var registration = cancel.Register(() => Stop("đã tắt"));
        Welcome();
        new Thread(ReadLoop) { IsBackground = true, Name = "read" }.Start();
        Native.timeBeginPeriod(1);  // để vòng đọc con trỏ chạy đúng nhịp
        try
        {
            StartVideo();
            new Thread(PointerLoop) { IsBackground = true, Name = "pointer" }.Start();
            long nextPing = 0, nextLook = Environment.TickCount64 + 1000;
            while (stopReason == null)
            {
                long now = Environment.TickCount64;
                if (now >= nextPing)
                {
                    SendJson(new() { ["type"] = "ping" });
                    nextPing = now + 2000;
                }
                long rotate = Interlocked.Read(ref rotateAt);
                if (rotate != 0 && now >= rotate)
                {
                    Interlocked.Exchange(ref rotateAt, 0);
                    Rotate();
                }
                if (now >= nextLook)
                {
                    if (!mirror) FollowLayout();
                    nextLook = now + 1000;
                }
                wake.WaitOne(rotateAt != 0 ? 20 : 250);
            }
        }
        catch (InvalidOperationException e)
        {
            Failed = true;
            Stop(e.Message);
        }
        finally
        {
            Native.timeEndPeriod(1);
            Close();
        }
        return stopReason!;
    }

    void Stop(string reason)
    {
        Interlocked.CompareExchange(ref stopReason, reason, null);
        wake.Set();
    }

    void Close()
    {
        closing = true;
        socket.Dispose();  // trước tiên, để luồng video đang gửi dở không giữ lại
        video?.Dispose();
        mouse.Release();
        if (!mirror) Displays.Detach();
    }

    public void Dispose() => socket.Dispose();

    // --- gửi / nhận ---

    void Send(byte[] packet)
    {
        try
        {
            lock (sendGate) Framing.SendAll(socket, packet);
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            Stop("mất kết nối iPad");
        }
    }

    void SendJson(JsonObject message) =>
        Send(Framing.Pack([], Encoding.UTF8.GetBytes(message.ToJsonString(Relaxed))));

    void SendFrame(double captured, byte[] frame) =>
        Send(Framing.Pack(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $$"""{"cap":{{captured:F3}},"snd":{{Video.NowMs():F3}}}""")), frame));

    void Welcome() => SendJson(new() { ["type"] = "welcome", ["pv"] = 3, ["min"] = 1 });

    void ReadLoop()
    {
        try
        {
            while (true)
            {
                var message = Framing.Read(socket);
                switch ((string?)message["type"])
                {
                    case "ping":
                        SendJson(new() { ["type"] = "pong", ["t"] = message["t"]?.DeepClone(), ["mt"] = Video.NowMs() });
                        break;
                    case "kf":
                        video?.ForceKeyframe();
                        break;
                    case "hello":
                        Welcome();
                        panel = Touch.PanelSize(message);
                        Interlocked.Exchange(ref rotateAt, Environment.TickCount64 + RotateSettleMs);
                        wake.Set();
                        break;
                    case "touch" or "scroll":
                        if (screen is { } target && !closing)
                            foreach (var call in Touch.Calls(message, target.Box.Width, target.Box.Height))
                                mouse.Apply(call, target);
                        break;
                    case "stats":
                        OnStats(message);
                        break;
                    case "sleeping" or "closing":
                        Stop("iPad đã khóa hoặc đóng app");
                        return;
                }
            }
        }
        catch (WaitException e) { Stop(e.Message); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { Stop("mất kết nối iPad"); }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        {
            Stop($"iPad gửi tin không hiểu được ({e.Message})");
        }
    }

    void OnStats(JsonObject stats)
    {
        report(new(true, true, "", width, height, (double?)stats["e2e50"]));
        // fps là số lần hình đổi (phim 24 hình/giây thì ra 24), nên chỉ "bỏ" mới là mất khung.
        var (captured, sent) = video?.TakeCounts() ?? default;
        if (Log.Verbose)
            Log.Write($"Hình đổi {stats["fps"]} lần/giây | bỏ {Math.Max(0, captured - sent - 1)} khung | "
                + $"trễ {stats["e2e50"]} ms, tệ nhất {stats["e2e95"]} ms | {stats["mbps"]} Mbps");
    }

    // --- con trỏ ---

    void PointerLoop()
    {
        (double, double)? last = null;
        Screen? shownOn = null;
        IntPtr shape = 0;
        bool first = true;
        while (!closing && stopReason == null)
        {
            if (screen is { } target)
            {
                var (at, cursor) = Pointer.Poll(target.Box);
                if (video?.PointerDrawn == true) at = null;  // đã nằm sẵn trong hình
                if (at != null && (cursor != shape || target != shownOn))
                {
                    (shape, shownOn) = (cursor, target);
                    if (Pointer.Image(cursor, target) is { } image) SendJson(image);
                }
                if (first || at != last)
                {
                    (first, last) = (false, at);
                    SendJson(at is { } p
                        ? new() { ["type"] = "cursor", ["v"] = 1, ["x"] = p.X, ["y"] = p.Y }
                        : new() { ["type"] = "cursor", ["v"] = 0 });
                }
            }
            Thread.Sleep(4);
        }
    }

    // --- màn hình và video ---

    void StartVideo()
    {
        if (mirror) screen = Displays.All().First(s => s.Primary);
        else
        {
            var place = Settings.Current;
            matched = place.Match;
            screen = Displays.Arrange(active.Width, active.Height, place);
            (width, height) = (screen.Box.Width, screen.Box.Height);
        }
        known = Others();
        SendJson(new()
        {
            ["type"] = "streamConfig", ["codec"] = "h264",
            ["width"] = width, ["height"] = height, ["framesPerSecond"] = Video.Fps,
        });
        video = new Video(screen.Name, width, height, SendFrame, reason =>
        {
            Failed = true;
            Stop(reason);
        });
        report(new(true, true, "", width, height));
    }

    /// <summary>Đổi chế độ ngang/dọc của cùng một màn hình ảo, nên cửa sổ trên iPad vẫn ở lại.</summary>
    void Rotate()
    {
        // iPad chia đôi màn hình thì hình chỉ thu nhỏ lại có viền đen, giống bản Ubuntu.
        if (panel != (active.Height, active.Width)) return;
        active = panel;
        if (mirror) (width, height) = active;
        Restart();
    }

    void Restart()
    {
        mouse.Release();
        video?.Dispose();
        video = null;
        StartVideo();
    }

    static string Others() => Describe(Displays.All().Where(s => !s.Virtual));

    static string Describe(IEnumerable<Screen> screens) =>
        string.Join("|", screens.Select(s => $"{s.Path} {s.Scale}").Order());

    /// <summary>Vừa cắm/rút màn hình khác, đổi tỉ lệ laptop hoặc gạt "khớp cỡ" thì xếp lại iPad; còn lại là người dùng kéo trong Settings.</summary>
    void FollowLayout()
    {
        var all = Displays.All();
        var ipad = all.FirstOrDefault(s => s.Virtual);
        var others = all.Where(s => !s.Virtual).ToList();
        if (ipad == null) return;  // đang chuyển đổi
        if (ipad.Primary)  // laptop tắt màn hình: iPad là màn hình chính, không nhớ chỗ này
        {
            screen = ipad;
            known = "";
            return;
        }
        if (Describe(others) != known || Settings.Current.Match != matched)
        {
            Restart();
            return;
        }
        if (ipad == screen) return;
        screen = ipad;
        var (side, offset) = Placement.SideOf(Placement.Bounds(others.Select(s => s.Box)), ipad.Box);
        // Khi khớp cỡ, tỉ lệ là của laptop; giữ lại tỉ lệ người dùng đã chọn cho chế độ nét.
        Settings.Change(s => s with { Side = side, Offset = offset, Scale = matched ? s.Scale : ipad.Scale });
    }
}

/// <summary>Chờ iPad và tự nối lại mãi, cho tới khi bị tắt.</summary>
public sealed class Service(bool mirror)
{
    const int RetryMs = 2000, FailedRetryMs = 10_000;
    CancellationTokenSource? cancel;
    Thread? thread;

    public Status Status { get; private set; } = new(false);
    public event Action? Changed;

    void Report(Status status)
    {
        if (status == Status) return;
        Status = status;
        Changed?.Invoke();
    }

    public void Start()
    {
        if (thread != null) return;
        cancel = new();
        var token = cancel.Token;
        thread = new Thread(() => Loop(token)) { IsBackground = true, Name = "service" };
        thread.Start();
    }

    /// <summary>Ngắt iPad và gỡ màn hình ảo rồi mới trả về.</summary>
    public void Stop()
    {
        if (thread == null) return;
        cancel!.Cancel();
        thread.Join();
        thread = null;
        Report(new(false));
    }

    void Loop(CancellationToken token)
    {
        Report(new(true));
        if (!mirror) Displays.Detach();  // còn sót lại nếu lần trước chương trình bị tắt đột ngột
        string shown = "";
        while (!token.IsCancellationRequested)
        {
            string reason;
            bool failed = false;
            try
            {
                using var session = new Session(mirror, Report);
                shown = "";
                reason = session.Run(token);
                failed = session.Failed;
            }
            catch (Exception e) when (e is WaitException or SocketException) { reason = e.Message; }
            catch (Exception e)
            {
                (reason, failed) = ($"gặp lỗi: {e.Message}", true);
                Log.Write(e.ToString());
            }
            if (token.IsCancellationRequested) break;
            if (reason != shown) Log.Write($"Đang chờ iPad: {shown = reason}");
            Report(new(true, Message: reason));
            token.WaitHandle.WaitOne(failed ? FailedRetryMs : RetryMs);
        }
    }
}
