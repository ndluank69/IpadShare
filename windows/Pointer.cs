using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using static IpadMonitor.Native;

namespace IpadMonitor;

/// <summary>Biến chạm và cuộn trên iPad thành chuột của Windows.</summary>
public sealed unsafe class Mouse
{
    bool down;
    double wheelX, wheelY;

    public void Apply(MouseCall call, Screen screen) => Apply(call, screen.Box, screen.Scale);

    public void Apply(MouseCall call, Box box, int scale)
    {
        switch (call.Kind)
        {
            case MouseKind.Move:
                SetCursorPos(box.X + (int)Math.Round(call.X), box.Y + (int)Math.Round(call.Y));
                break;
            case MouseKind.Down when !down:
                down = true;
                Send(0x0002, 0);
                break;
            case MouseKind.Up:
                Release();
                break;
            case MouseKind.Wheel:
                // Một nấc chuột (120) cuộn khoảng 60 điểm logic, nên nội dung đi gần bằng ngón tay.
                double units = 120.0 / (60 * Math.Max(scale, 100) / 100.0);
                Wheel(0x1000, ref wheelX, call.X * units);
                Wheel(0x0800, ref wheelY, call.Y * units);
                break;
        }
    }

    static void Wheel(uint flag, ref double pending, double amount)
    {
        pending += amount;
        int whole = (int)pending;
        if (whole == 0) return;
        pending -= whole;
        Send(flag, whole);
    }

    /// <summary>Nhả nút đang giữ; phải gọi khi mất kết nối giữa lúc kéo.</summary>
    public void Release()
    {
        if (!down) return;
        down = false;
        Send(0x0004, 0);
    }

    static void Send(uint flags, int data)
    {
        var input = new MouseInput { Flags = flags, Data = data };
        SendInput(1, &input, sizeof(MouseInput));
    }
}

/// <summary>Vị trí và hình con trỏ, gửi riêng nên không phải chờ nén video.</summary>
public static class Pointer
{
    const int MaxPng = 24_000;  // tin JSON phải dưới 32768 byte sau khi đổi sang base64

    /// <summary>Tọa độ 0..1 trên màn hình iPad, hoặc null khi con trỏ ở nơi khác hay đang ẩn.</summary>
    public static ((double X, double Y)? At, IntPtr Cursor) Poll(Box box)
    {
        var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref info) || (info.Flags & 1) == 0
            || info.X < box.X || info.X >= box.Right || info.Y < box.Y || info.Y >= box.Bottom)
            return (null, 0);
        return (((info.X - box.X) / (double)box.Width, (info.Y - box.Y) / (double)box.Height), info.Cursor);
    }

    /// <summary>Tin cursorImg đúng cỡ Windows vẽ trên màn hình đó.</summary>
    public static JsonObject? Image(IntPtr cursor, Screen screen)
    {
        if (Read(cursor) is not { } small) return null;
        // Con trỏ được làm cho DPI hệ thống, Windows phóng theo DPI từng màn hình.
        double scale = Math.Max(1, screen.Scale * 96 / 100.0 / GetDpiForSystem());
        double width = small.Picture.Width * scale, height = small.Picture.Height * scale;
        var best = small;
        if (scale > 1.05)
        {
            // LR_COPYFROMRESOURCE: lấy bản nét ở cỡ lớn nếu con trỏ có sẵn.
            var copy = CopyImage(cursor, 2, (int)Math.Round(width), (int)Math.Round(height), 0x4000);
            if (copy != 0 && copy != cursor)
            {
                if (Read(copy) is { } large)
                {
                    small.Picture.Dispose();
                    best = large;
                }
                DestroyCursor(copy);
            }
        }
        using (best.Picture)
        {
            using var png = new MemoryStream();
            best.Picture.Save(png, ImageFormat.Png);
            if (png.Length > MaxPng)
            {
                Log.Write($"Bỏ qua hình con trỏ quá lớn ({png.Length} byte).");
                return null;
            }
            return new JsonObject
            {
                ["type"] = "cursorImg",
                ["nw"] = width / screen.Box.Width, ["nh"] = height / screen.Box.Height,
                ["ax"] = best.HotX / (double)best.Picture.Width, ["ay"] = best.HotY / (double)best.Picture.Height,
                ["png"] = Convert.ToBase64String(png.ToArray()),
            };
        }
    }

    static (System.Drawing.Bitmap Picture, int HotX, int HotY)? Read(IntPtr cursor)
    {
        if (cursor == 0 || !GetIconInfo(cursor, out var info)) return null;
        try
        {
            var mask = Pixels(info.Mask);
            var color = info.Color == 0 ? null : Pixels(info.Color);
            if ((color ?? mask) is not { } source) return null;
            int width = source.Width, height = color == null ? source.Height / 2 : source.Height;
            var pixels = new byte[width * height * 4];
            if (color is { } c)
            {
                c.Data.CopyTo(pixels, 0);
                bool alpha = false;
                for (int i = 3; i < pixels.Length && !alpha; i += 4) alpha = pixels[i] != 0;
                if (!alpha)  // con trỏ kiểu cũ: độ trong suốt nằm ở mặt nạ
                    for (int i = 0; i < pixels.Length; i += 4)
                        pixels[i + 3] = (byte)(mask is { } m && i < m.Data.Length && m.Data[i] != 0 ? 0 : 255);
            }
            else
                for (int i = 0; i < pixels.Length; i += 4)  // nửa trên là mặt nạ AND, nửa dưới là XOR
                {
                    bool and = source.Data[i] != 0, xor = source.Data[i + pixels.Length] != 0;
                    byte level = (byte)(xor && !and ? 255 : 0);
                    pixels[i] = pixels[i + 1] = pixels[i + 2] = level;
                    // "Đảo màu nền" (chữ I) không có trong PNG, nên vẽ màu tối.
                    pixels[i + 3] = (byte)(and && !xor ? 0 : and ? 200 : 255);
                }
            var picture = new System.Drawing.Bitmap(width, height, PixelFormat.Format32bppArgb);
            var area = picture.LockBits(new(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(pixels, 0, area.Scan0, pixels.Length);
            picture.UnlockBits(area);
            return (picture, info.HotX, info.HotY);
        }
        finally
        {
            if (info.Mask != 0) DeleteObject(info.Mask);
            if (info.Color != 0) DeleteObject(info.Color);
        }
    }

    static (int Width, int Height, byte[] Data)? Pixels(IntPtr bitmap)
    {
        if (GetObjectW(bitmap, Marshal.SizeOf<Native.Bitmap>(), out var info) == 0) return null;
        var data = new byte[info.Width * info.Height * 4];
        var header = new BitmapHeader { Size = 40, Width = info.Width, Height = -info.Height, Planes = 1, Bits = 32 };
        var dc = GetDC(0);
        int lines = GetDIBits(dc, bitmap, 0, (uint)info.Height, data, ref header, 0);
        ReleaseDC(0, dc);
        return lines == 0 ? null : (info.Width, info.Height, data);
    }
}
