using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using IpadMonitor;

internal static class InputTests
{
    static void Check(bool ok, [CallerArgumentExpression(nameof(ok))] string? condition = null)
    {
        if (!ok) throw new InvalidOperationException("Input test FAIL: " + condition);
    }

    static JsonObject Touch(string phase, double x = .5, double y = .5) =>
        new() { ["type"] = "touch", ["phase"] = phase, ["x"] = x, ["y"] = y };

    public static void Run()
    {
        // 4 phía, tọa độ âm, hướng dọc/ngang và pixel vật lý ở nhiều DPI.
        var left = new Box(-1178, 90, 1178, 2556);
        var above = new Box(20, -2556, 1178, 2556);
        var right = new Box(1920, -50, 2556, 1178);
        var below = new Box(0, 1200, 2556, 1178);
        Check(TouchCoordinates.Map(left, 0, 0) == new TouchPoint(-1178, 90));
        Check(TouchCoordinates.Map(left, 1, 1) == new TouchPoint(-1, 2645));
        Check(TouchCoordinates.Map(above, .5, 0) == new TouchPoint(608, -2556));
        Check(TouchCoordinates.Map(right, 1.5, -.5) == new TouchPoint(4475, -50));
        Check(TouchCoordinates.Map(below, 0, 1) == new TouchPoint(0, 2377));
        Check(TouchCoordinates.Map(right, double.NaN, 0) is null);
        Check(TouchCoordinates.Map(new(0, 0, 0, 0), 0, 0) is null);
        Check(TouchCoordinates.ToVirtual(new(-100, -200), new(-100, -200, 2100, 1400)) == new TouchPoint(0, 0));
        Check(TouchCoordinates.ToVirtual(new(1999, 1199), new(-100, -200, 2100, 1400)) == new TouchPoint(2099, 1399));
        Check(TouchCoordinates.ToVirtual(new(2000, 1200), new(-100, -200, 2100, 1400)) is null);

        // Mỗi chế độ định tuyến độc lập, không gọi chuột ở IndependentTouch.
        List<TouchFrame> touch = [];
        List<MouseCall> mouse = [];
        int mouseRelease = 0, touchRelease = 0;
        List<(TouchPoint Point, int X, int Y)> wheels = [];
        var router = new InputRouter(frame => { touch.Add(frame); return true; },
            (call, _, _) => mouse.Add(call), () => mouseRelease++, () => touchRelease++, (p,x,y) => wheels.Add((p,x,y)));
        router.Apply(Touch("began"), left, 175);
        Check(touch.Count == 0 && mouse.Count == 0); // Mặc định chỉ xem trước khi chọn mode.
        Check(router.SetMode(InputMode.IndependentTouch));
        router.Apply(Touch("moved"), left, 100); // moved thiếu began.
        Check(touch.Count == 0);
        foreach (int dpi in new[] { 100, 125, 150, 175, 200 })
        {
            touch.Clear();
            router.Apply(Touch("began", 0, 0), left, dpi);
            Check(router.TouchActive);
            router.KeepAlive(); // giữ không di chuyển.
            router.Apply(Touch("moved", 1, 1), left, dpi);
            router.Apply(Touch("ended", .5, .5), left, dpi);
            Check(!router.TouchActive);
            Check(touch.Select(f => f.Phase).SequenceEqual([
                TouchPhase.Down, TouchPhase.Update, TouchPhase.Update, TouchPhase.Update, TouchPhase.Up]));
            Check(touch[0].Point == new TouchPoint(left.X, left.Y));
            Check(touch[1].Point == touch[0].Point);
            Check(touch[2].Point == new TouchPoint(left.Right - 1, left.Bottom - 1));
            Check(touch[3].Point == touch[4].Point); // UP phải trùng tọa độ UPDATE cuối.
        }
        router.Apply(new JsonObject { ["type"] = "scroll", ["dx"] = 3, ["dy"] = 2 }, left, 175);
        Check(mouse.Count == 0);
        router.Apply(Touch("began"), left, 175);
        router.Apply(new JsonObject { ["type"] = "scroll", ["dx"] = 3, ["dy"] = 2 }, left, 175);
        Check(!router.TouchActive && touch[^1].Phase == TouchPhase.Cancel && mouse.Count == 0);
        router.Apply(Touch("began"), left, 175);
        router.Apply(Touch("cancelled"), left, 175);
        Check(!router.TouchActive && touch[^1].Phase == TouchPhase.Cancel);
        router.Apply(Touch("began"), left, 175);
        router.Apply(Touch("began"), left, 175); // bắt đầu lại, hủy contact cũ.
        Check(touch[^2].Phase == TouchPhase.Cancel && touch[^1].Phase == TouchPhase.Down);
        router.Apply(Touch("moved"), above, 175); // thay đổi bố cục giữa thao tác.
        Check(!router.TouchActive && touch[^1].Phase == TouchPhase.Cancel);
        router.Apply(Touch("began"), above, 175);
        Check(router.SetMode(InputMode.LegacyMouse));
        Check(!router.TouchActive && touch[^1].Phase == TouchPhase.Cancel);
        router.Apply(Touch("moved"), above, 175); // Tin muộn từ mode cũ.
        Check(mouse.Count == 0);
        router.Apply(Touch("began", 0, 0), above, 175);
        router.Apply(Touch("moved", 1, 1), above, 175);
        router.Apply(Touch("ended", 1, 1), above, 175);
        router.Apply(new JsonObject { ["type"] = "scroll", ["dx"] = 3.0, ["dy"] = -8.5 }, above, 175);
        Check(mouse.SequenceEqual([new(MouseKind.Move, 0, 0), new(MouseKind.Down),
            new(MouseKind.Move, 1177, 2555), new(MouseKind.Move, 1177, 2555), new(MouseKind.Wheel, -3, -8.5)]));
        int touches = touch.Count, mice = mouse.Count;
        Check(router.SetMode(InputMode.ViewOnly));
        router.Apply(Touch("began"), right, 175);
        Check(touch.Count == touches && mouse.Count == mice);
        Check(!router.SetMode(InputMode.ViewOnly));
        Check(mouseRelease > 0 && touchRelease > 0);

        var swipe = new JsonObject { ["type"]="scroll", ["dx"]=3, ["dy"]=-8 };
        wheels.Clear();
        router.Apply(swipe, left, 100);
        Check(wheels.Count == 0);
        router.SetMode(InputMode.IndependentTouch);
        router.Apply(swipe, left, 100);
        Check(wheels.Single() == (new TouchPoint(left.X+left.Width/2, left.Y+left.Height/2), -6, -16));
        router.Apply(Touch("began",0,1), left, 200);
        router.Apply(swipe,left,200);
        Check(!router.TouchActive && wheels[^1] == (new TouchPoint(left.X,left.Bottom-1), -3,-8));
        router.Apply(swipe,right,200);
        Check(wheels[^1].Point == new TouchPoint(right.X+right.Width/2,right.Y+right.Height/2));
        var fine = new JsonObject { ["type"]="scroll", ["dx"]=0, ["dy"]=.25 };
        for (int i=0; i<4; i++) router.Apply(fine,right,200);
        Check(wheels.Count == 4 && wheels[^1].Y == 1 && mouse.Count == mice);
        router.Apply(new JsonObject { ["type"]="scroll", ["dx"]=double.NaN, ["dy"]=4 },right,100);
        Check(wheels.Count == 4);
        // Lỗi bộ phát làm reset state; contact muộn không tự bắt đầu một gesture mới.
        List<TouchFrame> frames = [];
        var faulty = new TouchContact(frame => { frames.Add(frame); return frame.Phase != TouchPhase.Update; });
        faulty.Apply("began", new(0, 0), below);
        faulty.Apply("moved", new(1, 1), below);
        Check(!faulty.Active);
        faulty.Apply("ended", new(2, 2), below);
        Check(frames.Count == 2);

        // Xác nhận ABI Win32 x64; không gọi vào user32.dll trong unit test.
        if (IntPtr.Size == 8)
        {
            Check(Marshal.SizeOf<SyntheticTouchDevice.PointerInfo>() == 96);
            Check(Marshal.SizeOf<SyntheticTouchDevice.TouchInfo>() == 144);
            Check(Marshal.SizeOf<SyntheticTouchDevice.PointerTypeInfo>() == 152);
            Check(Marshal.OffsetOf<SyntheticTouchDevice.PointerTypeInfo>("Touch") == (IntPtr)8);
        }
        Console.WriteLine("Input logic: OK (mô phỏng, không gửi thao tác thật)");
    }
}
