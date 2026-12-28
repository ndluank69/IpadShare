using System.Runtime.InteropServices;

namespace IpadMonitor;

/// <summary>
/// Thiết bị cảm ứng tổng hợp riêng trên Windows 10 1809+.
/// Không gọi SetCursorPos, SendInput hoặc sửa thiết lập chuột.
/// </summary>
internal sealed class SyntheticTouchDevice : IDisposable
{
    const uint TouchType = 2, FeedbackNone = 3;
    const uint InRange = 0x00000002, InContact = 0x00000004, Cancelled = 0x00008000,
        Down = 0x00010000, Update = 0x00020000, Up = 0x00040000;
    const int ErrorNotReady = 21;
    nint device;
    Box? gestureDesktop;
    bool unavailable;
    string? initializationError;

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect { public int Left, Top, Right, Bottom; }

    // winuser.h POINTER_INFO, dùng đúng kích thước UINT32, HANDLE và UINT64.
    [StructLayout(LayoutKind.Sequential)]
    internal struct PointerInfo
    {
        public uint PointerType, PointerId, FrameId, PointerFlags;
        public nint SourceDevice, WindowTarget;
        public NativePoint PixelLocation, HimetricLocation, PixelLocationRaw, HimetricLocationRaw;
        public uint Time, HistoryCount;
        public int InputData;
        public uint KeyStates;
        public ulong PerformanceCount;
        public uint ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TouchInfo
    {
        public PointerInfo Pointer;
        public uint TouchFlags, TouchMask;
        public NativeRect Contact, ContactRaw;
        public uint Orientation, Pressure;
    }

    // POINTER_TYPE_INFO gồm enum 32 bit + union căn theo POINTER_TOUCH_INFO.
    [StructLayout(LayoutKind.Sequential)]
    internal struct PointerTypeInfo { public uint Type; public TouchInfo Touch; }

    [DllImport("user32.dll", SetLastError = true, ExactSpelling = true)]
    static extern nint CreateSyntheticPointerDevice(uint pointerType, uint maxCount, uint feedback);
    [DllImport("user32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool InjectSyntheticPointerInput(nint device, in PointerTypeInfo pointerInfo, uint count);
    [DllImport("user32.dll", ExactSpelling = true)]
    static extern void DestroySyntheticPointerDevice(nint device);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    delegate bool MonitorCallback(nint monitor, nint dc, ref NativeRect rect, nint appData);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);

    public bool TryOpen(out string? warning)
    {
        warning = null;
        if (device != 0) return true;
        if (!unavailable)
        {
            try
            {
                // Giao thức không cung cấp điểm đa chạm; chỉ cho phép một contact.
                device = CreateSyntheticPointerDevice(TouchType, 1, FeedbackNone);
                if (device != 0) return true;
                initializationError = $"Không khởi tạo được cảm ứng độc lập (Win32 {Marshal.GetLastPInvokeError()}).";
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                initializationError = "Phiên bản Windows không hỗ trợ thiết bị cảm ứng tổng hợp.";
            }
            unavailable = true;
        }
        warning = initializationError + " Hãy chọn Giả lập chuột hoặc Chỉ xem nếu cần.";
        return false;
    }

    public bool TryInject(TouchFrame frame, out string? warning)
    {
        if (!TryOpen(out warning)) return false;
        // Kiểm tra màn hình vẫn tồn tại trước khi phát input; không dùng tọa độ đã cũ
        // sau tháo/cắm màn hình, xoay hay thay đổi độ phân giải.
        if (!TryDesktop(frame.Target, out var desktop) ||
            TouchCoordinates.ToVirtual(frame.Point, desktop) is not { } relative ||
            (frame.Phase != TouchPhase.Down && gestureDesktop != desktop))
        {
            return Fail("Bố cục màn hình đã thay đổi; thao tác cảm ứng được hủy.", out warning);
        }
        uint flags = frame.Phase switch
        {
            TouchPhase.Down => InRange | InContact | Down,
            TouchPhase.Update => InRange | InContact | Update,
            TouchPhase.Up => Up,
            _ => Up | Cancelled,
        };
        var info = new PointerTypeInfo
        {
            Type = TouchType,
            Touch = new()
            {
                Pointer = new()
                {
                    PointerType = TouchType, PointerId = 1, PointerFlags = flags,
                    PixelLocation = new() { X = relative.X, Y = relative.Y },
                },
                // Không có dữ liệu áp lực/kích thước vùng chạm thực từ receiver.
                // TouchMask = 0, để Windows dùng mặc định.
            },
        };
        int error = 0;
        // Win32 có thể từ chối các frame quá sát nhau; thử lại đúng frame,
        // không busy-wait và không bao giờ chuyển sang SendInput.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (InjectSyntheticPointerInput(device, in info, 1))
            {
                gestureDesktop = frame.Phase is TouchPhase.Up or TouchPhase.Cancel ? null : desktop;
                return true;
            }
            error = Marshal.GetLastPInvokeError();
            if (error != ErrorNotReady) break;
            Thread.Sleep(1);
        }
        return Fail($"Không gửi được cảm ứng độc lập (Win32 {error}). Hãy chọn Giả lập chuột hoặc Chỉ xem nếu cần.", out warning);
    }

    bool Fail(string message, out string? warning)
    {
        // Hủy thiết bị khi phát input lỗi, tránh tiếp điểm tổng hợp bị giữ.
        Destroy();
        warning = message;
        return false;
    }

    static bool TryDesktop(Box target, out Box desktop)
    {
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        bool found = false;
        bool ok = EnumDisplayMonitors(0, 0, (nint monitor, nint dc, ref NativeRect rect, nint data) =>
        {
            left = Math.Min(left, rect.Left);
            top = Math.Min(top, rect.Top);
            right = Math.Max(right, rect.Right);
            bottom = Math.Max(bottom, rect.Bottom);
            if (target == new Box(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top))
                found = true;
            return true;
        }, 0);
        desktop = found ? new(left, top, right - left, bottom - top) : default;
        return ok && found;
    }

    void Destroy()
    {
        var old = device;
        device = 0;
        gestureDesktop = null;
        if (old != 0) DestroySyntheticPointerDevice(old);
    }

    // Có thể dùng lại sau thay đổi chế độ / layout. Cho phép thử khởi tạo lại có chủ đích.
    public void Release()
    {
        Destroy();
        unavailable = false;
        initializationError = null;
    }

    public void Dispose() => Release();
}
