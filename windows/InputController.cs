using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace IpadMonitor;

/// <summary>
/// Đồng bộ read loop, vòng đời session, đổi màn hình và heartbeat giữ tiếp điểm.
/// Không âm thầm chuyển sang điều khiển chuột khi cảm ứng thất bại.
/// </summary>
public sealed class InputController : IDisposable
{
    const int HoldIntervalMs = 50;
    const long HoldSafetyTimeoutMs = 60_000;
    readonly object gate = new();
    readonly Mouse mouse = new();
    readonly SyntheticTouchDevice touch = new();
    readonly InputRouter router;
    readonly WindowCursor pointer = new();
    public bool ReadCursor(out (double X,double Y)? at)
    {
        lock (gate)
        {
            at = pointer.Position;
            return !disposed && router.Mode == InputMode.VirtualCursor;
        }
    }
    readonly System.Threading.Timer heartbeat;
    readonly Action<string?>? warn;
    bool timerEnabled, disposed;
    string? warning;
    long lastTouchAt;

    public InputController(Action<string?>? warning = null)
    {
        warn = warning;
        router = new(InjectTouch, mouse.Apply, mouse.Release, touch.Release, WindowScroll.Send);
        heartbeat = new(_ => KeepAlive(), null, Timeout.Infinite, Timeout.Infinite);
        SystemEvents.DisplaySettingsChanged += DisplayChanged;
    }

    public string? Warning { get { lock (gate) return warning; } }

    public void SetMode(InputMode mode)
    {
        lock (gate)
        {
            if (disposed || !router.SetMode(Enum.IsDefined(mode) ? mode : InputMode.ViewOnly)) return;
            pointer.Reset();
            UpdateTimer();
            SetWarning(null);
            if (router.Mode == InputMode.IndependentTouch && !touch.TryOpen(out var error))
                SetWarning(error);
        }
    }

    public void Apply(JsonObject message, Screen screen)
    {
        lock (gate)
        {
            if (disposed) return;
            if (TouchCoordinates.Text(message, "type") == "touch") lastTouchAt = Environment.TickCount64;
            if (router.Mode == InputMode.VirtualCursor)
            {
                if (!pointer.Apply(message, screen.Box, screen.Scale))
                    SetWarning("Không gửi được thao tác con trỏ ảo đến cửa sổ này.");
                else SetWarning(null);
            }
            else router.Apply(message, screen.Box, screen.Scale);
            UpdateTimer();
        }
    }

    bool InjectTouch(TouchFrame frame)
    {
        bool success = touch.TryInject(frame, out var error);
        if (!success) SetWarning(error);
        else if (frame.Phase == TouchPhase.Down) SetWarning(null);
        return success;
    }

    void SetWarning(string? message)
    {
        if (warning == message) return;
        warning = message;
        if (message != null) Log.Write(message);
        warn?.Invoke(message);
    }

    void KeepAlive()
    {
        lock (gate)
        {
            if (disposed) return;
            if (router.Mode == InputMode.VirtualCursor)
            {
                pointer.Tick(Environment.TickCount64);
                UpdateTimer();
                return;
            }
            if (!router.TouchActive) return;
            // Một phiên bất thường có thể vẫn nhận ping nhưng bỏ mất ended/cancelled.
            // Sau 60 giây không có touch mới, hủy contact thay vì giữ vô hạn.
            if (Environment.TickCount64 - lastTouchAt > HoldSafetyTimeoutMs) router.Release();
            else router.KeepAlive();
            UpdateTimer();
        }
    }

    void UpdateTimer()
    {
        bool active = router.TouchActive || pointer.Held;
        if (timerEnabled == active) return;
        timerEnabled = active;
        int interval = timerEnabled ? HoldIntervalMs : Timeout.Infinite;
        heartbeat.Change(interval, interval);
    }

    void DisplayChanged(object? sender, EventArgs e) => Release();

    /// <summary>Hủy ngay mọi thao tác đang giữ khi đổi màn hình/mode hoặc ngắt kết nối.</summary>
    public void Release()
    {
        lock (gate)
        {
            if (disposed) return;
            pointer.Reset();
            router.Release();
            UpdateTimer();
        }
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        lock (gate)
        {
            if (disposed) return;
            pointer.Reset();
            router.Release();
            disposed = true;
            heartbeat.Dispose();
            touch.Dispose();
        }
    }
}
