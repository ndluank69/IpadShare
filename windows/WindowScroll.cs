using System.Runtime.InteropServices;

namespace IpadMonitor;

// Cửa sổ nằm dưới điểm chạm của màn hình phụ. Không gửi wheel toàn hệ thống.
internal static class WindowScroll
{
    [DllImport("user32.dll")]
    static extern nint WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")]
    static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);

    internal static void Send(TouchPoint point, int horizontal, int vertical)
    {
        if (point.X is < short.MinValue or > short.MaxValue ||
            point.Y is < short.MinValue or > short.MaxValue) return;
        var window = WindowFromPoint(new(point.X, point.Y));
        if (window == 0) return;
        nint location = (point.Y << 16) | (ushort)point.X;
        if (vertical != 0) PostMessageW(window, 0x020A, (nuint)(ushort)vertical << 16, location);
        if (horizontal != 0) PostMessageW(window, 0x020E, (nuint)(ushort)horizontal << 16, location);
    }
}
