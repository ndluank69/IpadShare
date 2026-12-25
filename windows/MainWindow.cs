using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace IpadMonitor;

/// <summary>Cửa sổ trạng thái. Đóng cửa sổ không ngắt iPad.</summary>
sealed class MainWindow : Form
{
    readonly Picture picture = new() { Dock = DockStyle.Fill };
    readonly Label heading = Line(16, FontStyle.Bold), text = Line(10);
    readonly Toggle toggle = new() { Anchor = AnchorStyles.Right, AccessibleName = "Dùng iPad làm màn hình phụ" };
    readonly Toggle match = new() { Anchor = AnchorStyles.Right, AccessibleName = "Khớp cỡ với laptop" };
    readonly Label size = Value(), latency = Value();
    readonly TableLayoutPanel details = Rows();
    readonly Action<bool> setEnabled;

    public MainWindow(Action<bool> setEnabled)
    {
        this.setEnabled = setEnabled;
        SuspendLayout();
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Màn hình iPad";
        Font = new Font("Segoe UI", 10);
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        ClientSize = new(440, 570);
        MinimumSize = new(400, 610);
        StartPosition = FormStartPosition.CenterScreen;

        var control = Rows();
        AddRow(control, Stack("Dùng iPad làm màn hình phụ", "Lần sau chỉ cần cắm cáp và mở OpenDisplay"), toggle);
        toggle.Click += (_, _) => setEnabled(toggle.Checked);

        AddRow(control, Stack("Khớp cỡ với laptop", "Kéo cửa sổ qua lại không bị to lên, nhưng kém nét hơn"), match);
        match.Checked = Settings.Current.Match;
        match.Click += (_, _) => Settings.Change(s => s with { Match = match.Checked });

        AddRow(details, Caption("Độ phân giải"), size);
        AddRow(details, Caption("Độ trễ hình ảnh"), latency);
        var link = new LinkLabel { Text = "Mở Cài đặt", AutoSize = true, Anchor = AnchorStyles.Right,
                                   LinkBehavior = LinkBehavior.HoverUnderline };
        link.LinkColor = link.ActiveLinkColor = Art.Accent;
        link.LinkClicked += (_, _) => Tray.Open("ms-settings:display");
        AddRow(details, Caption("Vị trí và cỡ chữ trên iPad"), link);

        var page = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(24, 16, 24, 16), ColumnCount = 1 };
        page.ColumnStyles.Add(new(SizeType.Percent, 100));
        page.RowStyles.Add(new(SizeType.Absolute, 150));
        foreach (var part in new Control[] { picture, heading, text, control, details })
            page.Controls.Add(part);
        Controls.Add(page);
        ResumeLayout(true);
    }

    static Label Line(float points, FontStyle style = FontStyle.Regular) => new()
    {
        Font = new Font("Segoe UI", points, style), AutoSize = false, Dock = DockStyle.Top,
        Height = points > 12 ? 40 : 52, TextAlign = points > 12 ? ContentAlignment.MiddleCenter : ContentAlignment.TopCenter,
    };

    static Label Value() => new() { AutoSize = true, Anchor = AnchorStyles.Right, ForeColor = SystemColors.GrayText };
    static Label Caption(string caption) => new() { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left };

    static Control Stack(string title, string subtitle)
    {
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false,
                                          Anchor = AnchorStyles.Left, Margin = Padding.Empty };
        stack.Controls.Add(Caption(title));
        stack.Controls.Add(new Label { Text = subtitle, AutoSize = true, Font = new Font("Segoe UI", 8.5f),
                                       ForeColor = SystemColors.GrayText });
        return stack;
    }

    static TableLayoutPanel Rows()
    {
        var rows = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new(0, 6, 0, 6) };
        rows.ColumnStyles.Add(new(SizeType.Percent, 100));
        rows.ColumnStyles.Add(new(SizeType.AutoSize));
        return rows;
    }

    static void AddRow(TableLayoutPanel rows, Control left, Control right)
    {
        (left.Margin, right.Margin) = (new(0, 7, 0, 7), new(0, 7, 0, 7));
        rows.Controls.Add(left);
        rows.Controls.Add(right);
    }

    public void Update(Status status)
    {
        var (look, title, explanation) = status.Describe();
        picture.Show(look, status);
        heading.Text = title;
        text.Text = explanation;
        toggle.Checked = look != Look.Off;
        details.Visible = look == Look.Connected;
        size.Text = $"{status.Width} × {status.Height}";
        latency.Text = status.Latency is { } ms ? $"{ms:F0} ms" : "đang đo…";
    }
}

static class Art
{
    public static bool Dark => SystemColors.Window.GetBrightness() < .5;
    public static Color Accent => Dark ? Color.FromArgb(120, 174, 237) : Color.FromArgb(28, 113, 216);

    public static Color For(Look look) => look switch
    {
        Look.Connected => Dark ? Color.FromArgb(87, 200, 120) : Color.FromArgb(38, 145, 80),
        Look.Waiting => Dark ? Color.FromArgb(255, 170, 70) : Color.FromArgb(200, 96, 0),
        _ => Color.FromArgb(140, 140, 140),
    };

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32")] static extern bool DestroyIcon(IntPtr icon);

    public static Icon TrayIcon(Look look)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var outline = Rounded(new(2.5f, 5.5f, 27, 21), 5);
            using var pen = new Pen(For(look), 4);
            using var fill = new SolidBrush(Color.FromArgb(look == Look.Connected ? 255 : 60, For(look)));
            g.FillPath(fill, outline);
            g.DrawPath(pen, outline);
        }
        var handle = bitmap.GetHicon();
        using var borrowed = Icon.FromHandle(handle);
        var icon = (Icon)borrowed.Clone();
        DestroyIcon(handle);
        return icon;
    }
}

/// <summary>Hình vẽ laptop, dây cáp và iPad; màu và chiều theo trạng thái thật.</summary>
sealed class Picture : Control
{
    readonly System.Windows.Forms.Timer pulse = new() { Interval = 50 };
    Look look;
    bool portrait;

    public Picture()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.Graphic;
        pulse.Tick += (_, _) => Invalidate();
    }

    public void Show(Look look, Status status)
    {
        (this.look, portrait) = (look, status.Height > status.Width);
        pulse.Enabled = look == Look.Waiting && SystemInformation.IsMenuAnimationEnabled;
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) pulse.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = DeviceDpi / 96f;
        g.TranslateTransform(Width / 2f, Height / 2f);
        g.ScaleTransform(s, s);
        var color = Art.For(look);
        int cable = look != Look.Waiting ? 255
            : (int)(155 + 100 * Math.Cos(Environment.TickCount64 % 1400 / 1400.0 * 2 * Math.PI));
        var rest = look == Look.Connected ? color : Color.FromArgb(140, 140, 140);
        using var line = new Pen(rest, 5);
        using var solid = new SolidBrush(rest);
        using var tint = new SolidBrush(Color.FromArgb(30, rest));
        using var wire = new SolidBrush(Color.FromArgb(look == Look.Off ? 90 : cable, color));

        g.FillRectangle(wire, -30, 0, 60, 5);
        void ScreenAt(RectangleF r)
        {
            using var path = Art.Rounded(r, 10);
            g.FillPath(tint, path);
            g.DrawPath(line, path);
        }
        ScreenAt(new(-165, -48, 130, 86));
        using (var foot = Art.Rounded(new(-182, 43, 164, 9), 4)) g.FillPath(solid, foot);
        var ipad = portrait ? new RectangleF(37, -51, 71, 104) : new RectangleF(37, -34, 104, 71);
        ScreenAt(ipad);
        if (look != Look.Connected) return;
        using var check = new Pen(rest, 5) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float x = ipad.X + ipad.Width / 2, y = ipad.Y + ipad.Height / 2;
        g.DrawLines(check, new PointF[] { new(x - 13, y), new(x - 4, y + 9), new(x + 13, y - 9) });
    }
}

/// <summary>Công tắc gạt; là CheckBox nên phím cách và trình đọc màn hình vẫn dùng được.</summary>
sealed class Toggle : CheckBox
{
    public Toggle()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        AutoSize = false;
        Size = new(46, 26);
        Cursor = Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent!.BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var track = new RectangleF(1.5f, 1.5f, Width - 4, Height - 4);
        using var path = Art.Rounded(track, track.Height / 2);
        using var fill = new SolidBrush(Checked ? Art.Accent : Color.FromArgb(140, 140, 140));
        g.FillPath(fill, path);
        float knob = track.Height - 6;
        g.FillEllipse(Brushes.White, Checked ? track.Right - knob - 3 : track.X + 3, track.Y + 3, knob, knob);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle);
    }
}
