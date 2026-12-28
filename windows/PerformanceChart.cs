using System.Drawing.Drawing2D;

namespace IpadMonitor;

/// <summary>Vẽ dữ liệu lịch sử thật, không tạo bitmap hoặc control mới sau mỗi mẫu.</summary>
sealed class PerformanceChart(string unit, (string Name, Func<PerformanceSnapshot,double?> Value)[] series) : Control
{
    static readonly Color[] Colors = [Color.FromArgb(42, 125, 220), Color.FromArgb(2, 160, 120), Color.FromArgb(218, 143, 30), Color.FromArgb(150, 98, 220)];
    readonly ToolTip tooltip = new();
    PerformanceSnapshot[] data = [];
    int lastHover = -1;
    const int LeftPad = 48, RightPad = 12, TopPad = 12, BottomPad = 25;
    protected override void OnHandleCreated(EventArgs e)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        base.OnHandleCreated(e);
    }
    public void SetHistory(PerformanceSnapshot[] history)
    {
        data = history; lastHover = -1; Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        var w = Width - LeftPad - RightPad; var h = Height - TopPad - BottomPad;
        if (w < 40 || h < 30) return;
        var values = data.SelectMany(s => series.Select(x => x.Value(s))).Where(v => v.HasValue && double.IsFinite(v.Value)).Select(v => v!.Value).ToArray();
        var fore = Art.Dark ? Color.FromArgb(175, 183, 195) : Color.FromArgb(98, 112, 130);
        using var line = new Pen(Art.Dark ? Color.FromArgb(64, 71, 84) : Color.FromArgb(226, 231, 238));
        if (values.Length == 0)
        {
            g.DrawLine(line, LeftPad, TopPad + h, LeftPad + w, TopPad + h);
            TextRenderer.DrawText(g, "Chưa có dữ liệu", Font, new Rectangle(LeftPad, TopPad, w, h), fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        double max = Math.Max(1, values.Length == 0 ? 1 : Math.Ceiling(values.Max() * 1.1));
        for (int i = 0; i <= 3; i++)
        {
            float y = TopPad + h * i / 3f;
            g.DrawLine(line, LeftPad, y, LeftPad + w, y);
            TextRenderer.DrawText(g, $"{max * (3-i) / 3:0.#}", Font, new Rectangle(0, (int)y - 9, LeftPad - 4, 18), fore, TextFormatFlags.Right);
        }
        TextRenderer.DrawText(g, "−60 s", Font, new Point(LeftPad, Height - 20), fore);
        TextRenderer.DrawText(g, "Hiện tại", Font, new Rectangle(LeftPad + w - 80, Height - 20, 80, 18), fore, TextFormatFlags.Right);
        var end = data[^1].At;
        for (int j = 0; j < series.Length; j++)
        {
            using var p = new Pen(Colors[j % Colors.Length], 1.8f);
            PointF? previous = null;
            DateTimeOffset prevTime = default;
            foreach (var item in data)
            {
                var v = series[j].Value(item);
                if (v is not double val || !double.IsFinite(val)) { previous = null; continue; }
                var age = (end - item.At).TotalSeconds;
                if (age is < 0 or > 60) continue;
                var point = new PointF(LeftPad + (float)((60 - age) / 60 * w), TopPad + h - (float)(Math.Clamp(val / max, 0, 1) * h));
                if (previous is PointF start && (item.At - prevTime).TotalSeconds < 3) g.DrawLine(p, start, point);
                else g.DrawEllipse(p, point.X - 1, point.Y - 1, 2, 2);
                previous = point; prevTime = item.At;
            }
        }
        // Chú giải nằm sát vùng trục dưới, gợi ý số liệu min/max/avg qua tooltip.
        int x = LeftPad + 60;
        for (int i = 0; i < series.Length; i++)
        {
            using var b = new SolidBrush(Colors[i % Colors.Length]);
            var caption = series[i].Name;
            int length = TextRenderer.MeasureText(caption, Font).Width + 16;
            if (x + length > LeftPad + w - 85) break;
            g.FillRectangle(b, x, Height - 16, 8, 8);
            TextRenderer.DrawText(g, caption, Font, new Point(x + 10, Height - 21), fore);
            x += length;
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (data.Length == 0 || Width <= LeftPad + RightPad || e.X < LeftPad || e.X > Width - RightPad) return;
        double age = 60 * (1 - (e.X - LeftPad) / (double)(Width - LeftPad - RightPad));
        var target = data[^1].At.AddSeconds(-age);
        int index = 0;
        for (int i = 1; i < data.Length; i++)
            if (Math.Abs((data[i].At - target).TotalSeconds) < Math.Abs((data[index].At - target).TotalSeconds)) index = i;
        if (lastHover == index) return;
        lastHover = index;
        var lines = series.Select(s =>
        {
            var v = s.Value(data[index]);
            var all = data.Select(s.Value).Where(m => m.HasValue && double.IsFinite(m.Value)).Select(m => m!.Value).ToArray();
            return $"{s.Name}: {(v is double n ? $"{n:F1} {unit}" : "—")}" + (all.Length == 0 ? "" : $"\n  Min {all.Min():F1} · Max {all.Max():F1} · TB {all.Average():F1}");
        });
        tooltip.SetToolTip(this, $"{data[index].At.ToLocalTime():HH:mm:ss}\n" + string.Join("\n", lines));
    }
    protected override void Dispose(bool disposing) { if (disposing) tooltip.Dispose(); base.Dispose(disposing); }
}
