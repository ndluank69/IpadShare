using System.Text.Json.Nodes;

namespace IpadMonitor;

public enum InputMode { IndependentTouch, LegacyMouse, ViewOnly, VirtualCursor }

internal enum TouchPhase { Down, Update, Up, Cancel }
internal readonly record struct TouchPoint(int X, int Y);
internal readonly record struct TouchFrame(TouchPhase Phase, TouchPoint Point, Box Target);

/// <summary>OpenDisplay chỉ gửi một vị trí cảm ứng chuẩn hóa; không có ID từng ngón tay.</summary>
internal static class TouchCoordinates
{
    public static TouchPoint? Map(Box target, double x, double y)
    {
        if (target.Width <= 0 || target.Height <= 0 || !double.IsFinite(x) || !double.IsFinite(y)) return null;
        // Target đã là pixel vật lý (tiến trình PerMonitorV2), không nhân DPI thêm lần nữa.
        return new(target.X + (int)Math.Round(Math.Clamp(x, 0, 1) * (target.Width - 1)),
                   target.Y + (int)Math.Round(Math.Clamp(y, 0, 1) * (target.Height - 1)));
    }

    // Synthetic Pointer dùng tọa độ tương đối với góc trên trái của virtual desktop,
    // không phải góc màn hình chính. Bao gồm trường hợp màn hình nằm trái/trên laptop.
    public static TouchPoint? ToVirtual(TouchPoint physical, Box virtualDesktop)
    {
        long x = (long)physical.X - virtualDesktop.X, y = (long)physical.Y - virtualDesktop.Y;
        if (x < 0 || y < 0 || x >= virtualDesktop.Width || y >= virtualDesktop.Height) return null;
        return new((int)x, (int)y);
    }

    public static double? Number(JsonObject message, string key)
    {
        if (message[key] is not JsonValue value) return null;
        if (!value.TryGetValue<double>(out var number))
        {
            if (value.TryGetValue<int>(out int integer)) number = integer;
            else if (value.TryGetValue<long>(out long wide)) number = wide;
            else if (value.TryGetValue<float>(out float single)) number = single;
            else if (value.TryGetValue<decimal>(out decimal precise)) number = (double)precise;
            else return null;
        }
        if (!double.IsFinite(number)) return null;
        return number;
    }

    public static string? Text(JsonObject message, string key) =>
        message[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}

/// <summary>Vòng đời một tiếp điểm. Kiểm thử được mà không cần gửi input đến Windows.</summary>
internal sealed class TouchContact(Func<TouchFrame, bool> inject)
{
    TouchFrame? current;
    public bool Active => current.HasValue;

    public void Apply(string? phase, TouchPoint? point, Box target)
    {
        if (phase == "began")
        {
            Cancel(); // Một began mới không thể nối tiếp tiếp điểm đang bị kẹt.
            if (point.HasValue)
            {
                var frame = new TouchFrame(TouchPhase.Down, point.Value, target);
                if (inject(frame)) current = frame;
            }
            return;
        }
        if (!current.HasValue) return; // Bỏ qua moved/ended muộn, không tự tạo tiếp điểm.
        if (current.Value.Target != target || phase == "cancelled") { Cancel(); return; }
        if (phase is not ("moved" or "ended")) return;
        if (point.HasValue && current.Value.Point != point.Value)
        {
            // POINTER_FLAG_UP phải nằm tại vị trí cập nhật cuối cùng.
            var next = new TouchFrame(TouchPhase.Update, point.Value, target);
            if (!inject(next)) { current = null; return; }
            current = next;
        }
        if (phase == "ended")
        {
            var final = current.Value with { Phase = TouchPhase.Up };
            current = null;
            inject(final);
        }
    }

    // Microsoft yêu cầu lặp lại UPDATE tại vị trí cũ trong lúc giữ ngón tay đứng yên.
    public void KeepAlive()
    {
        if (current is { } frame && !inject(frame with { Phase = TouchPhase.Update })) current = null;
    }

    public void Cancel()
    {
        if (current is not { } frame) return;
        current = null;
        inject(frame with { Phase = TouchPhase.Cancel });
    }
}

/// <summary>Tách định tuyến chế độ điều khiển khỏi Win32 để kiểm thử an toàn.</summary>
internal sealed class InputRouter(Func<TouchFrame, bool> injectTouch,
    Action<MouseCall, Box, int> injectMouse, Action releaseMouse, Action releaseTouch,
    Action<TouchPoint, int, int> scrollAt)
{
    readonly TouchContact contact = new(injectTouch);
    Box? target;
    bool legacyDown;
    TouchPoint? anchor;
    double remainderX, remainderY;
    void Scroll(JsonObject message, Box box, int scale)
    {
        contact.Cancel();
        if (TouchCoordinates.Number(message, "dx") is not { } dx ||
            TouchCoordinates.Number(message, "dy") is not { } dy) return;
        // OpenDisplay chỉ gửi độ dịch chuyển. Giữ phần lẻ để vuốt chậm không bị mất.
        double units = 200.0 / Math.Max(scale, 100);
        remainderX -= Math.Clamp(dx, -10000, 10000) * units;
        remainderY += Math.Clamp(dy, -10000, 10000) * units;
        int x = (int)remainderX, y = (int)remainderY;
        remainderX -= x; remainderY -= y;
        if (x != 0 || y != 0)
            scrollAt(anchor ?? new(box.X + box.Width / 2, box.Y + box.Height / 2), x, y);
    }
    public InputMode Mode { get; private set; } = InputMode.ViewOnly;
    public bool TouchActive => contact.Active;

    public bool SetMode(InputMode mode)
    {
        if (mode == Mode) return false;
        Release();
        Mode = mode;
        return true;
    }

    public void Apply(JsonObject message, Box box, int scale)
    {
        if (Mode == InputMode.ViewOnly || box.Width <= 0 || box.Height <= 0) return;
        var type = TouchCoordinates.Text(message, "type");
        if (target.HasValue && target != box) Release();
        target = box;

        if (type == "scroll")
        {
            if (Mode == InputMode.LegacyMouse &&
                TouchCoordinates.Number(message, "dx") is { } dx && TouchCoordinates.Number(message, "dy") is { } dy)
                injectMouse(new(MouseKind.Wheel, -Math.Clamp(dx, -10000, 10000), Math.Clamp(dy, -10000, 10000)), box, scale);
            if (Mode == InputMode.IndependentTouch) Scroll(message, box, scale);
            return;
        }
        if (type != "touch") return;
        var phase = TouchCoordinates.Text(message, "phase");
        if (phase is not ("began" or "moved" or "ended" or "cancelled")) return;
        TouchPoint? point = null;
        if (TouchCoordinates.Number(message, "x") is { } x && TouchCoordinates.Number(message, "y") is { } y)
            point = TouchCoordinates.Map(box, x, y);
        if (Mode == InputMode.IndependentTouch)
        {
            if (phase == "began" && point.HasValue)
            {
                anchor = point;
                remainderX = remainderY = 0;
            }
            contact.Apply(phase, point, box);
            return;
        }
        // Giữ cách giả lập chuột cũ, nhưng dữ liệu lỗi không kéo chuột về 0,0.
        // Không nhận moved/ended muộn của phiên cảm ứng trước khi đổi chế độ.
        if (phase == "began") { releaseMouse(); legacyDown = point.HasValue; }
        else if (!legacyDown) return;
        if (point.HasValue)
            injectMouse(new(MouseKind.Move, point.Value.X - box.X, point.Value.Y - box.Y), box, scale);
        if (phase == "began" && point.HasValue) injectMouse(new(MouseKind.Down), box, scale);
        if (phase is "ended" or "cancelled") { releaseMouse(); legacyDown = false; }
    }

    public void KeepAlive() { if (Mode == InputMode.IndependentTouch) contact.KeepAlive(); }

    public void Release()
    {
        contact.Cancel();
        releaseTouch();
        releaseMouse();
        anchor = null;
        remainderX = remainderY = 0;
        target = null;
        legacyDown = false;
    }
}
