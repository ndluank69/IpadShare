using System.Runtime.InteropServices;

namespace IpadMonitor;

/// <summary>Khai báo Win32 cho màn hình, chuột và con trỏ.</summary>
static unsafe class Native
{
    public delegate bool MonitorProc(IntPtr monitor, IntPtr dc, Rect* rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MonitorInfo
    {
        public int Size;
        public Rect Monitor, Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [StructLayout(LayoutKind.Explicit, Size = 220)]
    public struct DevMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(76)] public int X;
        [FieldOffset(80)] public int Y;
        [FieldOffset(172)] public uint Width;
        [FieldOffset(176)] public uint Height;
        [FieldOffset(184)] public uint Frequency;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PathEnd { public long Adapter; public uint Id, ModeIndex; }

    /// <summary>DISPLAYCONFIG_PATH_INFO, chỉ đặt tên cho các trường cần dùng.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 72, Pack = 4)]
    public struct DisplayPath
    {
        [FieldOffset(0)] public long SourceAdapter;
        [FieldOffset(8)] public uint SourceId;
        [FieldOffset(12)] public uint SourceMode;
        [FieldOffset(20)] public long TargetAdapter;
        [FieldOffset(28)] public uint TargetId;
        [FieldOffset(32)] public uint TargetMode;
        [FieldOffset(60)] public int TargetAvailable;
        [FieldOffset(68)] public uint Flags;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64, Pack = 4)]
    public struct DisplayMode { [FieldOffset(0)] public uint Type; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct DeviceInfoHeader { public int Type, Size; public long Adapter; public uint Id; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct SourceName { public DeviceInfoHeader Header; public fixed char Device[32]; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct TargetName
    {
        public DeviceInfoHeader Header;
        public uint Flags, Technology;
        public ushort Manufacturer, Product;
        public uint Connector;
        public fixed char Friendly[64];
        public fixed char Path[128];
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct ScaleInfo { public DeviceInfoHeader Header; public int Minimum, Current, Maximum; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct ScaleChange { public DeviceInfoHeader Header; public int Relative; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MouseInput
    {
        public uint Type, Padding;
        public int X, Y, Data;
        public uint Flags, Time;
        public IntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct IconInfo { public int IsIcon, HotX, HotY; public IntPtr Mask, Color; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Bitmap { public int Type, Width, Height, WidthBytes; public ushort Planes, Bits; public IntPtr Data; }

    [StructLayout(LayoutKind.Sequential)]
    public struct BitmapHeader
    {
        public int Size, Width, Height;
        public ushort Planes, Bits;
        public int Compression, ImageSize, XPels, YPels, Used, Important;
        public fixed int Colors[4];
    }

    [DllImport("user32")] public static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
    [DllImport("shcore")] public static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32")] public static extern uint GetDpiForSystem();
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern int ChangeDisplaySettingsExW(string? device, DevMode* mode, IntPtr window, uint flags, IntPtr param);
    [DllImport("user32", CharSet = CharSet.Unicode)] public static extern bool EnumDisplaySettingsW(string device, int index, DevMode* mode);
    [DllImport("user32")] public static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32")] public static extern int QueryDisplayConfig(uint flags, ref uint paths, DisplayPath* path, ref uint modes, DisplayMode* mode, IntPtr topology);
    [DllImport("user32")] public static extern int SetDisplayConfig(uint paths, DisplayPath* path, uint modes, DisplayMode* mode, uint flags);
    [DllImport("user32")] public static extern int DisplayConfigGetDeviceInfo(void* packet);
    [DllImport("user32")] public static extern int DisplayConfigSetDeviceInfo(void* packet);

    [DllImport("user32")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] public static extern uint SendInput(uint count, MouseInput* inputs, int size);
    [DllImport("user32")] public static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32")] public static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
    [DllImport("user32")] public static extern IntPtr CopyImage(IntPtr image, uint type, int width, int height, uint flags);
    [DllImport("user32")] public static extern bool DestroyCursor(IntPtr cursor);
    [DllImport("user32")] public static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32")] public static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32")] public static extern int GetObjectW(IntPtr handle, int size, out Bitmap bitmap);
    [DllImport("gdi32")] public static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] data, ref BitmapHeader header, uint usage);
    [DllImport("gdi32")] public static extern bool DeleteObject(IntPtr handle);
    [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32")] static extern bool SetProcessInformation(IntPtr process, int kind, uint* data, int size);

    /// <summary>
    /// Windows 11 cho tiến trình không có cửa sổ chạy chậm và bỏ qua timeBeginPeriod để tiết kiệm
    /// điện; hình ảnh thì cần đúng nhịp.
    /// </summary>
    public static void KeepFullSpeed()
    {
        // PROCESS_POWER_THROTTLING_STATE: phiên bản 1, EXECUTION_SPEED | IGNORE_TIMER_RESOLUTION, tắt cả hai
        uint* state = stackalloc uint[] { 1, 1 | 4, 0 };
        SetProcessInformation(GetCurrentProcess(), 4, state, 12);
    }

    [DllImport("winmm")] public static extern uint timeBeginPeriod(uint milliseconds);
    [DllImport("winmm")] public static extern uint timeEndPeriod(uint milliseconds);
}
