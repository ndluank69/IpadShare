using System.Text.Json.Nodes;
using IpadMonitor;

sealed class Probe : Control
{
    readonly List<(int Id, int X, int Y)> events = [];
    protected override void WndProc(ref Message m)
    {
        if (m.Msg is 0x0200 or 0x0201 or 0x0202 or 0x001F)
        {
            events.Add((m.Msg, (short)m.LParam, (short)(m.LParam >> 16)));
            return;
        }
        base.WndProc(ref m);
    }

    public static void Run(Form host)
    {
        using var probe = new Probe { Width = 200, Height = 150 };
        host.Controls.Add(probe);
        probe.BringToFront();
        Application.DoEvents();
        var origin=probe.PointToScreen(Point.Empty);
        var box=new Box(origin.X,origin.Y,101,101);
        var pointer=new WindowCursor(_ => probe.Handle);
        var before=Cursor.Position;
        bool Input(string phase, double x=.5) => pointer.Apply(new JsonObject
            { ["type"]="touch", ["phase"]=phase, ["x"]=x, ["y"]=.25 }, box,125);
        void Check(bool value) { if (!value) throw new Exception("Virtual pointer test failed: "+string.Join(",",probe.events)); }
        probe.events.Clear();
        Check(Input("began") && Input("moved",.8) && Input("ended",.9));
        Application.DoEvents();
        Check(probe.events.SequenceEqual([(0x201,50,25),(0x200,80,25),(0x202,90,25)]));
        Check(!pointer.Held && !Input("moved") && pointer.Position == (.9,.25));
        Check(Input("began") && Input("cancelled") && !pointer.Held);
        Check(Input("began"));
        pointer.Tick(Environment.TickCount64+16000);
        Check(!pointer.Held);
        Check(Input("began"));
        pointer.Reset();
        Application.DoEvents();
        Check(!pointer.Held && pointer.Position == null && probe.events.Count(x=>x.Id==0x1F)==3);
        Console.WriteLine($"Window messages PASS. Real cursor unchanged: {Cursor.Position==before}. Hit test simulated.");
    }
}
