using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IpadMonitor;

/// <summary>Một phiên USB được cấp quyền; không gửi dữ liệu trước bước phê duyệt.</summary>
public sealed class Session : IDisposable
{
    const int RotateSettleMs = 150;
    static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    readonly Socket socket;
    readonly IDisposable? usbTunnel;
    readonly bool mirror;
    readonly Action<Status> report;
    readonly DeviceAuthorization authorization;
    readonly PerformanceMonitor metrics;
    readonly object sendGate = new(), inputGate = new(), stateGate = new();
    readonly AutoResetEvent wake = new(false);
    readonly InputController input;
    readonly CancellationToken cancel;
    Thread? readThread, pointerThread;
    int width, height;
    (int Width, int Height) panel, active;
    JsonObject hello;
    bool matched, attached;
    long rotateAt;
    volatile string? stopReason;
    volatile Screen? screen;
    volatile Video? video;
    bool requestedAdaptive;
    public string AdaptiveStatus => video?.AdaptiveStatus ?? "";
    volatile bool closing;
    string known = "";
    string? inputWarning;
    string? fallback;
    volatile bool configured;
    double? latency;
    int requestedFps, requestedBitrate;
    public bool Failed { get; private set; }

    public Session(bool mirror, Action<Status> report, DeviceAuthorization authorization,
        CancellationToken cancel, PerformanceMonitor metrics)
    {
        (this.mirror, this.report, this.authorization, this.cancel, this.metrics) =
            (mirror, report, authorization, cancel, metrics);
        cancel.ThrowIfCancellationRequested();
        authorization.Revoked.ThrowIfCancellationRequested();
        if (!mirror && !Displays.Installed())
            throw new WaitException("chưa có màn hình ảo, hãy kiểm tra driver hiện tại");
        using var handshakeCancel = CancellationTokenSource.CreateLinkedTokenSource(cancel, authorization.Revoked);
        (socket, usbTunnel) = UsbDevices.Connect(authorization.Device, handshakeCancel.Token);
        try
        {
            // Hủy bắt tay ngay cả khi thiết bị không gửi hello.
            using var c = cancel.Register(socket.Dispose);
            using var r = authorization.Revoked.Register(socket.Dispose);
            socket.ReceiveTimeout = 5000;
            socket.SendTimeout = 5000;
            hello = Framing.Read(socket);
            if ((string?)hello["type"] != "hello")
                throw new WaitException("app trên thiết bị không đúng giao thức OpenDisplay");
            active = panel = Touch.PanelSize(hello);
            if (panel.Width is < 2 or > 8192 || panel.Height is < 2 or > 8192)
                throw new WaitException("kích thước màn hình không hợp lệ");
            (width, height) = active;
            authorization.MarkConnected();
            input = new InputController(warning => { lock (stateGate) inputWarning = warning; ReportConnected(); });
        }
        catch { socket.Dispose(); usbTunnel?.Dispose(); wake.Dispose(); throw; }
    }

    public string Run()
    {
        using var c = cancel.Register(() => Stop("đã tắt"));
        using var r = authorization.Revoked.Register(() => Stop("quyền thiết bị đã bị thu hồi"));
        Native.timeBeginPeriod(1);
        try
        {
            if (stopReason != null) return stopReason;
            Welcome();
            readThread = new Thread(ReadLoop) { IsBackground = true, Name = "read" };
            readThread.Start();
            StartVideo();
            pointerThread = new Thread(PointerLoop) { IsBackground = true, Name = "pointer" };
            pointerThread.Start();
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
                var settings = Settings.Current;
                lock (inputGate) input.SetMode(settings.InputMode);
                if (settings.TargetFps != requestedFps || settings.BitrateMbps != requestedBitrate || settings.Adaptive != requestedAdaptive)
                    Restart();
                if (now >= nextLook)
                {
                    if (!mirror) FollowLayout();
                    nextLook = now + 1000;
                }
                metrics.Snapshot();
                wake.WaitOne(rotateAt != 0 ? 20 : 250);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or SocketException or ObjectDisposedException)
        {
            if (stopReason == null) { Failed = true; Stop(e.Message); }
        }
        finally
        {
            Close();
            Native.timeEndPeriod(1);
        }
        return stopReason ?? "đã ngắt";
    }

    void Stop(string reason)
    {
        if (Interlocked.CompareExchange(ref stopReason, reason, null) == null)
        {
            // Đóng socket để chặn ngay luồng video/điều khiển khi thu hồi hoặc dừng.
            socket.Dispose();
            wake.Set();
        }
    }

    void Close()
    {
        if (closing) return;
        closing = true;
        socket.Dispose();
        lock (inputGate) { screen = null; input.Release(); }
        readThread?.Join();
        pointerThread?.Join();
        video?.Dispose();
        input.Dispose();
        metrics.End();
        usbTunnel?.Dispose();
        if (attached) Displays.Detach();
    }
    public void Dispose() { Close(); wake.Dispose(); }

    bool Send(ReadOnlySpan<byte> packet)
    {
        try
        {
            lock (sendGate)
            {
                if (closing || stopReason != null || authorization.Revoked.IsCancellationRequested)
                    return false;
                Framing.SendAll(socket, packet);
                return true;
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or WaitException)
        {
            Stop("mất kết nối thiết bị");
            return false;
        }
    }

    void SendJson(JsonObject message) => Send(Framing.Pack([], Encoding.UTF8.GetBytes(message.ToJsonString(Relaxed))));
    void SendFrame(double captured, byte[] frame)
    {
        long begin = Stopwatch.GetTimestamp();
        // Một lần gửi mỗi khung. Trả bộ đệm sau khi SendAll đồng bộ hoàn tất.
        int size = checked(frame.Length + 128);
        var packet = System.Buffers.ArrayPool<byte>.Shared.Rent(size);
        try
        {
            int length = Framing.WriteFrame(packet, frame, captured, Video.NowMs());
            if (Send(packet.AsSpan(0, length)))
                metrics.RecordSend(frame.Length, Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(packet); }
    }
    void Welcome() => SendJson(new() { ["type"] = "welcome", ["pv"] = 3, ["min"] = 1 });

    void ReadLoop()
    {
        try
        {
            while (!closing && stopReason == null && !authorization.Revoked.IsCancellationRequested)
            {
                var message = Framing.Read(socket);
                switch ((string?)message["type"])
                {
                    case "ping":
                        SendJson(new() { ["type"] = "pong", ["t"] = message["t"]?.DeepClone(), ["mt"] = Video.NowMs() });
                        break;
                    case "kf": video?.ForceKeyframe(); break;
                    case "hello":
                        var size = Touch.PanelSize(message);
                        if (size.Width is < 2 or > 8192 || size.Height is < 2 or > 8192)
                            throw new WaitException("kích thước màn hình không hợp lệ");
                        lock (stateGate) { hello = message; panel = size; }
                        lock (inputGate) input.Release();
                        Welcome();
                        Interlocked.Exchange(ref rotateAt, Environment.TickCount64 + RotateSettleMs);
                        wake.Set();
                        break;
                    case "touch" or "scroll":
                        lock (inputGate)
                        {
                            if (screen is { } target && configured && !closing && stopReason == null && rotateAt == 0
                                && !authorization.Revoked.IsCancellationRequested)
                            {
                                input.SetMode(Settings.Current.InputMode);
                                input.Apply(message, target);
                            }
                        }
                        break;
                    case "stats": OnStats(message); break;
                    case "sleeping" or "closing": Stop("thiết bị đã khóa hoặc đóng app"); return;
                }
            }
        }
        catch (WaitException e) { Stop(e.Message); }
        catch (Exception e) when (e is SocketException or ObjectDisposedException) { Stop("mất kết nối thiết bị"); }
        catch (Exception e)
        {
            Log.Write($"Tin giao thức không hợp lệ: {e.GetType().Name}");
            Stop("thiết bị gửi tin không hợp lệ");
        }
    }

    static double? Stat(JsonObject message, string key)
    {
        if (message[key] is JsonValue v && v.TryGetValue<double>(out var n) && double.IsFinite(n) && n >= 0)
            return n;
        return null;
    }
    void OnStats(JsonObject stats)
    {
        bool offsetKnown = !(stats["offsetKnown"] is JsonValue value && value.TryGetValue<bool>(out var ok) && !ok);
        double? p50 = offsetKnown ? Stat(stats, "e2e50") : null;
        metrics.RecordReceiver(Stat(stats, "fps"), Stat(stats, "mbps"), p50,
            offsetKnown ? Stat(stats, "e2e95") : null, Stat(stats, "rtt"));
        lock (stateGate) latency = p50;
        ReportConnected();
    }

    void ReportConnected()
    {
        lock (stateGate)
        {
            if (!configured || closing || stopReason != null) return;
            report(new(true, true, fallback ?? "", width, height, latency, ConnectionPhase.Streaming,
                authorization.Device.DisplayName, authorization.IsPersistent, inputWarning, authorization.Device.MaskedId));
        }
    }

    void PointerLoop()
    {
        (double, double)? last = null;
        Screen? shownOn = null;
        IntPtr shape = 0;
        bool first = true;
        try
        {
            while (!closing && stopReason == null)
            {
                if (screen is { } target)
                {
                    IntPtr cursor;
                    if (input.ReadCursor(out var at))
                        cursor = System.Windows.Forms.Cursors.Arrow.Handle;
                    else
                    {
                        var physical = Pointer.Poll(target.Box);
                        at = video?.PointerDrawn == true ? null : physical.At;
                        cursor = physical.Cursor;
                    }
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
        catch (Exception e) { Log.Write($"Lỗi con trỏ: {e.GetType().Name}"); Stop("lỗi xử lý con trỏ"); }
    }

    void StartVideo()
    {
        if (stopReason != null) return;
        var settings = Settings.Current;
        requestedAdaptive = settings.Adaptive;
        (requestedFps, requestedBitrate, matched) = (settings.TargetFps, settings.BitrateMbps, settings.Match);
        JsonObject currentHello;
        lock (stateGate) currentHello = hello;
        Screen target;
        if (mirror) target = Displays.All().First(s => s.Primary);
        else
        {
            attached = true;
            target = Displays.Arrange(active.Width, active.Height, settings, requestedFps, currentHello);
            (width, height) = (target.Box.Width, target.Box.Height);
        }
        if (stopReason != null) return;
        known = Others();
        lock (stateGate) { configured = false; latency = null; fallback = null; }
        lock (inputGate) { input.SetMode(settings.InputMode); screen = target; }
        report(new(true, Message: "Đang chuẩn bị bộ mã hóa", Phase: ConnectionPhase.Connecting,
            Device: authorization.Device.DisplayName, Trusted: authorization.IsPersistent, DeviceMaskedId: authorization.Device.MaskedId));
        video = new Video(target.Name, width, height, requestedFps, requestedBitrate,
            target.RefreshHz, VideoRate.ReceiverFps(currentHello, width, height), metrics,
            (applied, note) =>
            {
                if (stopReason != null || closing) return;
                SendJson(new() { ["type"] = "streamConfig", ["codec"] = "h264", ["width"] = width,
                    ["height"] = height, ["framesPerSecond"] = applied });
                lock (stateGate) { fallback = note; configured = true; }
                ReportConnected();
            }, SendFrame, reason => { Failed = true; Stop(reason); }, reason =>
            {
                if (closing || stopReason != null) return;
                configured = false;
                lock (inputGate) input.Release();
                report(new(true, Message: reason, Phase: ConnectionPhase.Recovering,
                    Device: authorization.Device.DisplayName, Trusted: authorization.IsPersistent,
                    DeviceMaskedId: authorization.Device.MaskedId));
            }, androidReceiver: authorization.Device.AndroidTransport != null);
    }

    void Rotate()
    {
        (int Width, int Height) next;
        lock (stateGate) next = panel;
        if (next != (active.Height, active.Width)) return;
        active = next;
        if (mirror) (width, height) = active;
        Restart();
    }
    void Restart()
    {
        lock (stateGate) configured = false;
        lock (inputGate) { screen = null; input.Release(); }
        video?.Dispose();
        video = null;
        StartVideo();
    }
    static string Others() => Describe(Displays.All().Where(s => !s.Virtual));
    static string Describe(IEnumerable<Screen> screens) => string.Join("|", screens.Select(s => $"{s.Path} {s.Scale}").Order());
    void FollowLayout()
    {
        var all = Displays.All();
        var ipad = all.FirstOrDefault(s => s.Virtual);
        var others = all.Where(s => !s.Virtual).ToList();
        if (ipad == null) return;
        if (!ipad.Primary && (Describe(others) != known || Settings.Current.Match != matched
            || (screen is { } previous && (previous.Box.Width != ipad.Box.Width || previous.Box.Height != ipad.Box.Height
                || previous.RefreshHz != ipad.RefreshHz))))
        { Restart(); return; }
        if (ipad == screen) return;
        lock (inputGate) { input.Release(); screen = ipad; }
        if (ipad.Primary || others.Count == 0) { known = ""; return; }
        var (side, offset) = Placement.SideOf(Placement.Bounds(others.Select(s => s.Box)), ipad.Box);
        Settings.Change(s => s with { Side = side, Offset = offset, Scale = matched ? s.Scale : ipad.Scale });
    }
}

/// <summary>Vòng đời phiên; mỗi phiên có bộ đo riêng và một quyền thiết bị đang hoạt động.</summary>
public sealed class Service(bool mirror)
{
    const int RetryMs = 2000;
    volatile Session? activeSession;
    public string AdaptiveStatus => activeSession?.AdaptiveStatus ?? "";
    readonly object gate = new();
    CancellationTokenSource? cancel;
    Thread? thread;
    volatile Status status = new(false);
    volatile PerformanceMonitor? monitor;
    public DeviceTrustStore Trust { get; } = new();
    public Func<IReadOnlyList<AppleUsbDevice>, CancellationToken, DeviceApproval?>? ApprovalPrompt { get; set; }
    public Status Status => status;
    public PerformanceMonitor? Monitor => monitor;
    public event Action? Changed;

    void Report(Status next)
    {
        if (next == status) return;
        status = next;
        Changed?.Invoke();
    }
    public void Start()
    {
        lock (gate)
        {
            if (thread != null) return;
            cancel = new();
            Trust.AllowPromptAgain();
            var token = cancel.Token;
            thread = new Thread(() => Loop(token)) { IsBackground = true, Name = "service" };
            thread.Start();
        }
    }
    public void Stop()
    {
        Thread? running;
        lock (gate) { running = thread; cancel?.Cancel(); }
        if (running == null) return;
        running.Join();
        lock (gate)
        {
            if (thread != running) return;
            cancel?.Dispose();
            cancel = null; thread = null;
            Report(new(false));
        }
    }

    void Loop(CancellationToken token)
    {
        Report(new(true, Phase: ConnectionPhase.Waiting));
        string shown = "";
        int failures = 0;
        bool reconnect = false;
        while (!token.IsCancellationRequested)
        {
            string reason;
            bool failed = false;
            try
            {
                var devices = UsbDevices.List(token);
                using var authorization = Trust.Authorize(devices, (choices, ct) =>
                {
                    Report(new(true, Message: "Chọn và cấp quyền thiết bị trước khi chia sẻ màn hình.", Phase: ConnectionPhase.Approval));
                    return ApprovalPrompt?.Invoke(choices, ct);
                }, token);
                token.ThrowIfCancellationRequested();
                Report(new(true, Message: "Đang kết nối USB", Phase: ConnectionPhase.Connecting,
                    Device: authorization.Device.DisplayName, Trusted: authorization.IsPersistent, DeviceMaskedId: authorization.Device.MaskedId));
                var sessionMetrics = new PerformanceMonitor();
                monitor = sessionMetrics;
                using var session = new Session(mirror, Report, authorization, token, sessionMetrics);
                shown = "";
                activeSession = session;
                long started = Environment.TickCount64;
                try { reason = session.Run(); }
                finally { activeSession = null; }
                if (Environment.TickCount64 - started > 15000)
                {
                    failures = 0;
                    reconnect = true;
                }
                failed = session.Failed;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception e) when (e is WaitException or SocketException or OperationCanceledException or ObjectDisposedException)
            { reason = e is OperationCanceledException ? "quyền thiết bị đã bị thu hồi hoặc phiên đã hủy" : e.Message; }
            catch (Exception e)
            {
                (reason, failed) = ("Không thể kết nối: " + e.GetType().Name, true);
                Log.Write($"Lỗi phiên: {e.GetType().Name}");
            }
            monitor?.End();
            if (token.IsCancellationRequested) break;
            if (reason != shown) Log.Write($"Đang chờ thiết bị: {shown = reason}");
            Report(new(true, Message: reason, Phase: failed ? ConnectionPhase.Error : ConnectionPhase.Waiting));
            int delay = reconnect ? 500 : failed ? Math.Min(10000, RetryMs << Math.Min(3, failures)) : RetryMs;
            failures = failed ? Math.Min(3, failures+1) : 0;
            reconnect = false;
            token.WaitHandle.WaitOne(delay);
        }
    }
}
