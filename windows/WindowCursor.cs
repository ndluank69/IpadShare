using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace IpadMonitor;

// Chỉ thao tác trong cửa sổ nhận lần nhấn đầu tiên, không dùng chuột hệ thống.
internal sealed class WindowCursor(Func<Point,nint>? hitTest = null)
{
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern bool ScreenToClient(nint hwnd, ref Point p);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out Rect r);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint hwnd, uint msg, nuint key, nint pos);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    nint target;
    uint process, thread;
    long last;
    Box? bounds;
    TouchPoint? point;
    double xWheel, yWheel;
    public bool Held => target != 0;
    public (double, double)? Position => point is { } p && bounds is { } b
        ? ((p.X-b.X)/(double)Math.Max(1,b.Width-1), (p.Y-b.Y)/(double)Math.Max(1,b.Height-1)) : null;

    bool Valid() => target != 0 && thread != 0 &&
        GetWindowThreadProcessId(target, out uint pid) == thread && pid == process;

    void Cancel()
    {
        if (Valid())
        {
            PostMessageW(target, 0x001F, 0, 0);
            PostMessageW(target, 0x0202, 0, -1);
        }
        target = 0;
    }

    public void Reset()
    {
        Cancel();
        point = null; bounds = null;
        xWheel = yWheel = 0;
    }

    public void Tick(long now)
    {
        if (Held && now - last > 15000) Cancel();
    }

    public bool Apply(JsonObject msg, Box box, int scale)
    {
        if (bounds != box) Reset();
        bounds = box;
        if (box.Width <= 0 || box.Height <= 0) return false;
        string? type = TouchCoordinates.Text(msg, "type");
        if (type == "scroll")
        {
            Cancel();
            if (TouchCoordinates.Number(msg,"dx") is not double dx ||
                TouchCoordinates.Number(msg,"dy") is not double dy) return false;
            var units = 200.0 / Math.Max(100,scale);
            xWheel -= Math.Clamp(dx,-10000,10000)*units;
            yWheel += Math.Clamp(dy,-10000,10000)*units;
            int wx=(int)xWheel, wy=(int)yWheel;
            xWheel-=wx; yWheel-=wy;
            if (wx!=0 || wy!=0)
                WindowScroll.Send(point ?? new(box.X+box.Width/2,box.Y+box.Height/2),wx,wy);
            return true;
        }
        if (type != "touch") return false;
        var phase = TouchCoordinates.Text(msg,"phase");
        if (phase == "cancelled") { Cancel(); return true; }
        bool down = phase == "began", up = phase == "ended";
        if (down) { Cancel(); xWheel=yWheel=0; }
        else if (!Held || (!up && phase != "moved")) return false;
        if (TouchCoordinates.Number(msg,"x") is not double x ||
            TouchCoordinates.Number(msg,"y") is not double y ||
            TouchCoordinates.Map(box,x,y) is not { } p) { Cancel(); return false; }
        point=p;
        var client=new Point(p.X,p.Y);
        if (down)
        {
            target=hitTest?.Invoke(client) ?? WindowFromPoint(client);
            thread=GetWindowThreadProcessId(target,out process);
        }
        if (!Valid() || !ScreenToClient(target,ref client) ||
            client.X is < short.MinValue or > short.MaxValue ||
            client.Y is < short.MinValue or > short.MaxValue)
        {
            if (down) target=0; else Cancel();
            return false;
        }
        if (down && (!GetClientRect(target,out var area) || client.X<0 || client.Y<0 ||
            client.X>=area.Right || client.Y>=area.Bottom)) { target=0; return false; }
        nint packed=(client.Y<<16)|(ushort)client.X;
        bool sent=PostMessageW(target,down ? 0x0201u : up ? 0x0202u : 0x0200u,
                               up ? 0u : 1u,packed);
        last=Environment.TickCount64;
        if (!sent && !down) Cancel();
        if (up || !sent) target=0;
        return sent;
    }
}
