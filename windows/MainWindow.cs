using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace IpadMonitor;

/// <summary>Trung tâm điều khiển; chỉ một cửa sổ, cập nhật số liệu khi hiển thị.</summary>
sealed class MainWindow : Form
{
    readonly Service service;
    readonly Action<bool> setEnabled;
    readonly System.Windows.Forms.Timer refresh = new() { Interval = 500 };
    readonly TableLayoutPanel root = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
    readonly Panel host = new() { Dock = DockStyle.Fill };
    readonly List<Panel> pages = [];
    readonly List<Button> nav = [];
    readonly List<PerformanceChart> charts = [];
    readonly Dictionary<string, Label> metrics = new();
    readonly Dictionary<string, Label> summary = new();
    readonly Font headingFont = new("Segoe UI", 19, FontStyle.Bold);
    readonly Font brandFont = new("Segoe UI", 16, FontStyle.Bold);
    readonly Font cardFont = new("Segoe UI", 12, FontStyle.Bold);
    readonly Font smallFont = new("Segoe UI", 9);
    readonly Label statusTitle = new() { AutoSize = true };
    readonly Label statusText = new() { AutoSize = true, MaximumSize = new(560, 0), Tag = "muted" };
    TableLayoutPanel details = null!;
    readonly Label resolution = ValueLabel(), speed = ValueLabel(), delay = ValueLabel();
    static Label ValueLabel() => new() { AutoSize = true, Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleRight, Tag = "muted" };
    readonly Label warning = new() { AutoSize = true, MaximumSize = new(560, 0), Tag = "muted" };
    readonly Label videoInfo = new() { AutoSize = true, MaximumSize = new(560, 0) };
    readonly Label connectedDevice = new() { AutoSize = true, MaximumSize = new(560, 0) };
    readonly Label activeDevice = new() { AutoSize = true, MaximumSize = new(560, 0) };
    readonly Label currentControl = new() { AutoSize = true, MaximumSize = new(560, 0) };
    readonly Picture picture = new() { Dock = DockStyle.Fill, Height = 145 };
    readonly Toggle toggle = new() { Anchor = AnchorStyles.Left, AccessibleName = "Chia sẻ màn hình" };
    readonly Toggle match = new() { Anchor = AnchorStyles.Left, AccessibleName = "Khớp cỡ với laptop" };
    readonly ComboBox preset = Combo(), fps = Combo(), theme = Combo();
    readonly TrackBar bitrate = new() { Minimum = 5, Maximum = 100, TickFrequency = 5, AutoSize = false, Height = 36, Dock = DockStyle.Fill };
    readonly NumericUpDown bitrateNumber = new() { Minimum = 5, Maximum = 100, Width = 84, Dock = DockStyle.Left };
    readonly ListBox devices = new() { Dock = DockStyle.Fill, Height = 160, IntegralHeight = false, DisplayMember = "Text" };
    readonly Button revokeSelected = new() { Text = "Thu hồi / xóa khỏi danh sách" };
    readonly Button revokeCurrent = new() { Text = "Ngắt và thu hồi quyền phiên hiện tại" };
    readonly CheckBox adapt = new() { Text = "Tự giảm bitrate khi đường truyền bị nghẽn", AutoSize = true };
    readonly CheckBox autoStart = new() { Text = "Tự chạy khi đăng nhập", AutoSize = true };
    int selectedPage;
    bool syncing;
    Status currentStatus = new(false);
    string lastDeviceList = "";

    static Color Background => Art.Dark ? Color.FromArgb(36,36,36) : Color.FromArgb(250,250,250);
    static Color Surface => Art.Dark ? Color.FromArgb(51,51,51) : Color.White;
    static Color Side => Art.Dark ? Color.FromArgb(52,52,52) : Color.FromArgb(239,239,239);
    static Color Fore => Art.Dark ? Color.FromArgb(238, 241, 245) : Color.FromArgb(56,56,56);
    static Color Muted => Art.Dark ? Color.FromArgb(177, 186, 199) : Color.FromArgb(101,101,101);

    public MainWindow(Service service, Action<bool> setEnabled)
    {
        (this.service, this.setEnabled) = (service, setEnabled);
        SuspendLayout();
        AutoScaleDimensions = new(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10);
        Text = "Màn hình iPad";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        ClientSize = new(570, 650);
        MinimumSize = new(490, 480);
        StartPosition = FormStartPosition.CenterScreen;

        root.ColumnStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.Absolute, 54));
        root.RowStyles.Add(new(SizeType.Percent, 100));
        var tabs = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1,
            Padding = new(8, 5, 8, 5), Margin = Padding.Empty };
        tabs.RowStyles.Add(new(SizeType.Percent, 100));
        string[] names = ["Tổng quan", "Hình ảnh", "Điều khiển", "Thiết bị", "Hiệu năng", "Cài đặt"];
        for (int i = 0; i < names.Length; i++)
        {
            int index = i;
            tabs.ColumnStyles.Add(new(SizeType.Percent, 100f / names.Length));
            var button = ButtonOf(names[i], () => ShowPage(index));
            button.Font = smallFont;
            button.Dock = DockStyle.Fill;
            button.Margin = new(2, 3, 2, 3);
            button.Tag = "nav";
            nav.Add(button);
            tabs.Controls.Add(button, i, 0);
        }
        root.Controls.Add(tabs, 0, 0); root.Controls.Add(host, 0, 1);
        Controls.Add(root);

        OverviewPage();
        VideoPage();
        InputPage();
        DevicesPage();
        PerformancePage();
        SettingsPage();

        toggle.Click += (_, _) => setEnabled(toggle.Checked);
        match.Checked = Settings.Current.Match;
        match.Click += (_, _) => Settings.Change(s => s with { Match = match.Checked });
        refresh.Tick += (_, _) => RefreshData();
        VisibleChanged += (_, _) => { SetTimer(); if (Visible) RefreshData(); };
        Resize += (_, _) => SetTimer();
        ShowPage(0);
        ResumeLayout(true);
    }

    static ComboBox Combo() => new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    static Button ButtonOf(string text, Action action) { var b = new Button { Text = text }; PrepareButton(b, action); return b; }
    static void PrepareButton(Button b, Action action)
    {
        b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
        b.AutoSize = false; b.Height = 36; b.MinimumSize = new(0, 36); b.Dock = DockStyle.Top; b.Margin = new(0, 4, 6, 4);
        b.Cursor = Cursors.Hand; b.Click += (_, _) => action(); b.Tag = "button";
    }
    static Label LabelOf(string text, bool muted = false) => new()
    { Text = text, AutoSize = true, Dock = DockStyle.Fill, Margin = new(0, 4, 0, 6), Tag = muted ? "muted" : null };
    static TableLayoutPanel Rows()
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1 };
        t.ColumnStyles.Add(new(SizeType.Percent, 100)); return t;
    }
    static void Add(TableLayoutPanel p, Control control)
    {
        int row = p.RowCount++; p.RowStyles.Add(new(SizeType.AutoSize)); p.Controls.Add(control, 0, row);
    }
    TableLayoutPanel Page(string name, string subtitle)
    {
        var shell = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Visible = false, Padding = new(16, 6, 16, 14) };
        var rows = Rows();
        if (name.Length != 0) Add(rows, new Label { Text = name, Font = headingFont, Dock = DockStyle.Fill, AutoSize = true, Margin = new(0, 0, 0, 4) });
        if (subtitle.Length != 0) Add(rows, LabelOf(subtitle, true));
        shell.Controls.Add(rows);
        void UpdateScroll()
        {
            var minimum = new Size(0, rows.Height + shell.Padding.Vertical);
            if (shell.AutoScrollMinSize != minimum) shell.AutoScrollMinSize = minimum;
        }
        rows.SizeChanged += (_, _) => UpdateScroll();
        shell.Resize += (_, _) => UpdateScroll();
        UpdateScroll();
        host.Controls.Add(shell); pages.Add(shell); return rows;
    }
    TableLayoutPanel Card(TableLayoutPanel parent, string title)
    {
        var card = Rows(); card.Tag = "card"; card.Padding = new(18, 12, 18, 14); card.Margin = new(0, 10, 0, 4);
        card.Paint += (_, e) =>
        {
            using var pen = new Pen(Art.Dark ? Color.FromArgb(70,70,70) : Color.FromArgb(225,225,225));
            using var path = Art.Rounded(new RectangleF(.5f, .5f, Math.Max(1, card.Width - 1), Math.Max(1, card.Height - 1)), 8);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.Clear(Background);
            using var fill = new SolidBrush(Surface);
            e.Graphics.FillPath(fill, path);
            e.Graphics.DrawPath(pen, path);
        };
        if (title.Length != 0) Add(card, new Label { Text = title, Font = cardFont, AutoSize = true, Dock = DockStyle.Fill, Margin = new(0, 0, 0, 8) });
        Add(parent, card); return card;
    }
    static TableLayoutPanel Pair(Control left, Control right, int rightWidth = 180)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Margin = new(0, 3, 0, 3), Padding = Padding.Empty };
        row.ColumnStyles.Add(new(SizeType.Percent, 100)); row.ColumnStyles.Add(new(SizeType.Absolute, rightWidth));
        row.RowStyles.Add(new(SizeType.AutoSize)); row.Controls.Add(left, 0, 0); row.Controls.Add(right, 1, 0); return row;
    }

    void OverviewPage()
    {
        var page = Page("", "");
        Add(page, picture);
        statusTitle.Font = headingFont;
        foreach (var label in new[] { statusTitle, statusText, warning })
        {
            label.Dock = DockStyle.Fill;
            label.TextAlign = ContentAlignment.MiddleCenter;
            label.MaximumSize = Size.Empty;
            label.Margin = new(0, 2, 0, 6);
            Add(page, label);
        }
        var share = Card(page, "");
        var info = Rows();
        Add(info, LabelOf("Dùng thiết bị làm màn hình phụ"));
        currentControl.Font = smallFont;
        currentControl.Tag = "muted";
        Add(info, currentControl);
        Add(share, Pair(info, toggle, 56));
        details = Card(page, "");
        details.Visible = false;
        Add(details, connectedDevice);
        Add(details, Pair(LabelOf("Độ phân giải"), resolution, 170));
        Add(details, Pair(LabelOf("Tốc độ gửi"), speed, 215));
        Add(details, Pair(LabelOf("Độ trễ hình ảnh (P50)"), delay, 128));
        Add(details, ButtonOf("Vị trí và cỡ chữ   ›", () => Tray.Open("ms-settings:display")));
    }

    void VideoPage()
    {
        var page = Page("Hình ảnh", "");
        var card = Card(page, "Chất lượng video");
        foreach (var p in Settings.Presets) preset.Items.Add($"{p.Name} — {p.Fps} FPS / {p.Bitrate} Mbps");
        preset.Items.Add("Tùy chỉnh");
        foreach (var n in Settings.FpsOptions) fps.Items.Add($"{n} FPS");
        Add(card, preset);
        Add(card, Pair(LabelOf("Tốc độ khung hình"), fps, 130));
        Add(card, LabelOf("Bitrate mục tiêu (Mbps)"));
        Add(card, Pair(bitrate, bitrateNumber, 94));
        adapt.Checked = Settings.Current.Adaptive;
        Add(card, adapt);
        var apply = ButtonOf("Áp dụng", ApplyQuality); apply.Tag = "primary";
        Add(card, Pair(ButtonOf("Khôi phục mặc định", () => { LoadQuality(60, 18); adapt.Checked = false; }), apply, 132));
        preset.SelectedIndexChanged += (_, _) => { if (!syncing && preset.SelectedIndex >= 0 && preset.SelectedIndex < Settings.Presets.Length)
        { var p = Settings.Presets[preset.SelectedIndex]; LoadQuality(p.Fps, p.Bitrate); } };
        fps.SelectedIndexChanged += (_, _) => UpdatePreset();
        bitrate.ValueChanged += (_, _) => { if (!syncing) { syncing = true; bitrateNumber.Value = bitrate.Value; syncing = false; UpdatePreset(); } };
        bitrateNumber.ValueChanged += (_, _) => { if (!syncing) { syncing = true; bitrate.Value = (int)bitrateNumber.Value; syncing = false; UpdatePreset(); } };
        LoadQuality(Settings.Current.TargetFps, Settings.Current.BitrateMbps);
        var live = Card(page, "Đang áp dụng");
        Add(live, videoInfo);
        Add(live, Pair(LabelOf("Khớp cỡ với laptop"), match, 70));
    }
    void LoadQuality(int frameRate, int mbps)
    {
        syncing = true;
        fps.SelectedIndex = Math.Max(0, Array.IndexOf(Settings.FpsOptions, frameRate));
        bitrate.Value = (int)(bitrateNumber.Value = Math.Clamp(mbps, 5, 100));
        syncing = false;
        UpdatePreset();
    }
    void UpdatePreset()
    {
        if (syncing || fps.SelectedIndex < 0) return;
        syncing = true;
        int i = Array.FindIndex(Settings.Presets, p => p.Fps == Settings.FpsOptions[fps.SelectedIndex] && p.Bitrate == bitrate.Value);
        preset.SelectedIndex = i < 0 ? Settings.Presets.Length : i;
        syncing = false;
    }
    void ApplyQuality()
    {
        if (fps.SelectedIndex < 0) return;
        Settings.Change(s => s with { TargetFps = Settings.FpsOptions[fps.SelectedIndex], BitrateMbps = bitrate.Value, Adaptive = adapt.Checked });
        videoInfo.Text = "Đã lưu. Phiên hình ảnh sẽ áp dụng cấu hình mới khi sẵn sàng.";
    }

    void InputPage()
    {
        var page = Page("Điều khiển", "Chọn cách xử lý thao tác chạm trên thiết bị.");
        var card = Card(page, "Chế độ đầu vào");
        foreach (var (mode, title, desc) in new[]
        {
            (InputMode.IndependentTouch, "Cảm ứng độc lập", "Chạm để chọn vùng. Vuốt hai ngón lên, xuống hoặc sang ngang để cuộn vùng đó. Nếu chưa chạm, ứng dụng chọn giữa màn hình phụ."),
            (InputMode.VirtualCursor, "Con trỏ ảo (thử nghiệm)", "Một số ứng dụng không nhận thao tác chạm hoặc kéo. Nếu gặp lỗi, hãy chọn Cảm ứng độc lập."),
            (InputMode.LegacyMouse, "Giả lập chuột truyền thống", "Tương thích với ứng dụng chuột; con trỏ laptop có thể di chuyển theo thiết bị."),
            (InputMode.ViewOnly, "Chỉ xem", "Không tiếp nhận thao tác điều khiển từ thiết bị.")
        })
        {
            var radio = new RadioButton { Text = title, Font = cardFont, AutoSize = true, Checked = Settings.Current.InputMode == mode, Dock = DockStyle.Fill, Margin = new(0, 8, 0, 0) };
            radio.CheckedChanged += (_, _) => { if (radio.Checked) Settings.Change(s => s with { InputMode = mode }); };
            Add(card, radio); Add(card, LabelOf(desc, true));
        }
        Add(card, LabelOf("Một số ứng dụng có thể bỏ qua lệnh cuộn hoặc chuyển cảm ứng thành thao tác chuột.", true));
    }

    sealed record DeviceRow(string Fingerprint, string Text);
    void DevicesPage()
    {
        var page = Page("Thiết bị", "Quản lý quyền cấp riêng cho thiết bị USB.");
        var live = Card(page, "Phiên hiện tại");
        Add(live, activeDevice);
        PrepareButton(revokeCurrent, () => { try { service.Trust.RevokeActive(); } catch (Exception e) { Error(e); } RefreshDevices(true); });
        Add(live, revokeCurrent);
        Add(live, ButtonOf("Cho phép hỏi lại khi có thiết bị", () => service.Trust.AllowPromptAgain()));
        var card = Card(page, "Danh sách luôn tin cậy");
        Add(card, LabelOf("Định danh đã được che; danh sách này là quyền ứng dụng, không thay thế ghép đôi Apple.", true));
        Add(card, devices);
        PrepareButton(revokeSelected, () =>
        {
            if (devices.SelectedItem is not DeviceRow row) return;
            if (MessageBox.Show(this, "Thu hồi quyền thiết bị đã chọn?", "Thu hồi quyền", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try { service.Trust.Revoke(row.Fingerprint); } catch (Exception e) { Error(e); }
            RefreshDevices(true);
        });
        Add(card, revokeSelected);
        devices.SelectedIndexChanged += (_, _) => revokeSelected.Enabled = devices.SelectedItem != null;
    }
    void RefreshDevices(bool force = false)
    {
        var rows = service.Trust.Snapshot().Select(d => new DeviceRow(d.Fingerprint,
            $"{d.DisplayName}  •  {d.MaskedId}  •  {(currentStatus.Connected && currentStatus.DeviceMaskedId == d.MaskedId ? "Đang kết nối" : "Đã tin cậy")}  •  {d.LastConnectedUtc?.ToLocalTime():g}")).ToArray();
        var signature = string.Join("|", rows.Select(r => r.Text));
        if (!force && signature == lastDeviceList) return;
        lastDeviceList = signature;
        var previous = (devices.SelectedItem as DeviceRow)?.Fingerprint;
        devices.BeginUpdate();
        devices.Items.Clear(); devices.Items.AddRange(rows.Cast<object>().ToArray());
        devices.SelectedIndex = Array.FindIndex(rows, row => row.Fingerprint == previous);
        devices.EndUpdate();
        revokeSelected.Enabled = devices.SelectedItem != null;
    }

    void PerformancePage()
    {
        var page = Page("Hiệu năng", "Số liệu từ pipeline Windows và báo cáo thực tế của thiết bị.");
        var live = Card(page, "Thông số trực tiếp");
        var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 2 };
        grid.ColumnStyles.Add(new(SizeType.Percent,50)); grid.ColumnStyles.Add(new(SizeType.Percent,50));
        grid.RowStyles.Add(new(SizeType.AutoSize)); grid.RowStyles.Add(new(SizeType.AutoSize));
        string[] summaryKeys = ["FPS gửi", "Bitrate gửi", "E2E P50", "CPU ứng dụng"];
        for (int i = 0; i < summaryKeys.Length; i++)
        {
            var tile = Rows(); tile.Margin = new(0, 3, 8, 6); tile.Padding = new(12,8,12,8); tile.Tag = "tile";
            Add(tile, LabelOf(summaryKeys[i], true));
            var value = new Label { Text = "—", AutoSize = true, Font = brandFont, Dock = DockStyle.Fill };
            summary[summaryKeys[i]] = value; Add(tile, value); grid.Controls.Add(tile,i % 2,i / 2);
        }
        Add(live, grid);
        var trending = Card(page, "Tốc độ truyền — 60 giây");
        AddChart(trending, "FPS", "FPS", ("Capture", s => s.CaptureFps), ("Encode", s => s.EncodeFps), ("Gửi", s => s.SendFps), ("Thiết bị", s => s.ReceiverFps));
        AddChart(trending, "Bitrate", "Mbps", ("Gửi", s => s.ActualBitrateMbps), ("Thiết bị", s => s.ReceiverBitrateMbps));
        var card = Card(page, "Số liệu phiên");
        foreach (var name in new[] { "FPS mục tiêu / áp dụng", "FPS capture", "FPS encode", "FPS gửi", "FPS thiết bị báo", "Refresh màn hình", "Bitrate mục tiêu", "Bitrate video gửi", "Bitrate thiết bị báo", "Capture", "Encode", "Gửi dữ liệu", "RTT (thiết bị báo)", "E2E P50 / P95 (thiết bị báo)", "Frame bỏ đã xác nhận", "Frame gộp DXGI", "Tỷ lệ frame bỏ", "Tổng video gửi", "CPU ứng dụng", "RAM ứng dụng", "GPU Video Encode", "Thời gian kết nối", "Độ phân giải", "Bộ mã hóa", "Trạng thái" })
        {
            var value = new Label { AutoSize = true, Dock = DockStyle.Fill, Text = "—", TextAlign = ContentAlignment.MiddleRight, Margin = new(0, 4, 0, 6) };
            metrics[name] = value; Add(card, Pair(LabelOf(name, true), value, 225));
        }
        Add(card, ButtonOf("Đặt lại thống kê", () => { service.Monitor?.Reset(); RefreshData(); }));
        var history = Card(page, "Lịch sử 60 giây");
        Add(history, LabelOf("FPS thấp khi hình ảnh tĩnh không nhất thiết là lỗi; số khung gộp DXGI có thể do giới hạn FPS chủ động.", true));
        AddChart(history, "Độ trễ hình ảnh", "ms", ("E2E P50", s => s.E2eP50Ms), ("E2E P95", s => s.E2eP95Ms));
        AddChart(history, "Tỷ lệ bỏ khung", "%", ("Bỏ", s => s.DropPercent));
        AddChart(history, "CPU ứng dụng", "%", ("CPU", s => s.CpuPercent));
        AddChart(history, "RAM ứng dụng", "MB", ("RAM", s => s.RamMb));
    }
    void AddChart(TableLayoutPanel p, string title, string unit, params (string Name, Func<PerformanceSnapshot,double?> Value)[] series)
    {
        Add(p, LabelOf(title));
        var chart = new PerformanceChart(unit, series) { Height = 136, Dock = DockStyle.Fill, Margin = new(0, 0, 0, 8) };
        charts.Add(chart); Add(p, chart);
    }
    void SettingsPage()
    {
        var page = Page("Cài đặt", "Tùy chọn ứng dụng và bảo trì.");
        var card = Card(page, "Cá nhân hóa");
        autoStart.Enabled = Program.TryGetAutoStart(out bool autoStartOn);
        autoStart.Checked = autoStartOn;
        if (!autoStart.Enabled) autoStart.Text += " (không có quyền truy cập)";
        autoStart.CheckedChanged += (_, _) => { try { Program.AutoStart = autoStart.Checked; } catch (Exception e) { Error(e); } };
        Add(card, autoStart);
        theme.Items.AddRange(new object[] { "Theo hệ thống", "Sáng", "Tối" });
        theme.SelectedIndex = (int)Settings.Current.Theme;
        theme.SelectedIndexChanged += (_, _) => { Settings.Change(s => s with { Theme = (AppTheme)theme.SelectedIndex }); ApplyTheme(); };
        Add(card, Pair(LabelOf("Giao diện"), theme));
        var maintain = Card(page, "Bảo trì");
        Add(maintain, ButtonOf("Mở nhật ký", () => Tray.Open(Log.File)));
        Add(maintain, ButtonOf("Khôi phục mặc định", () =>
        {
            if (MessageBox.Show(this, "Đưa chất lượng, chế độ điều khiển và giao diện về mặc định? Vị trí và tỷ lệ màn hình được giữ nguyên.",
                "Khôi phục cài đặt", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Settings.Change(s => s with { TargetFps = 60, BitrateMbps = 18, Adaptive = false, InputMode = InputMode.IndependentTouch, Theme = AppTheme.System });
            LoadQuality(60, 18); adapt.Checked = false; theme.SelectedIndex = 0;
            // Cập nhật lựa chọn hiện có mà không tái tạo cửa sổ.
            var radio = FindControls(pages[2]).OfType<RadioButton>().FirstOrDefault();
            if (radio != null) radio.Checked = true;
            ApplyTheme();
        }));
        Add(maintain, LabelOf("Phiên bản " + (typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "—") + " • .NET 9 / Windows", true));
    }
    static IEnumerable<Control> FindControls(Control control) => control.Controls.Cast<Control>().SelectMany(c => FindControls(c).Prepend(c));
    void Error(Exception e) => MessageBox.Show(this, e.Message, "IpadShare", MessageBoxButtons.OK, MessageBoxIcon.Error);
    void ShowPage(int index)
    {
        selectedPage = index;
        refresh.Interval = index == 4 ? 500 : 1000;
        for (int i = 0; i < pages.Count; i++) pages[i].Visible = i == index;
        pages[index].BringToFront();
        ApplyTheme();
        SetTimer();
        RefreshData();
    }
    void ApplyTheme()
    {
        BackColor = Background; ForeColor = Fore;
        void Recolor(Control c, Color parent)
        {
            var bg = (c.Tag as string) switch { "card" => Surface, "sidebar" => Side, "tile" => Background, _ => parent };
            c.ForeColor = c.Tag as string == "muted" ? Muted : Fore;
            c.BackColor = bg;
            if (c is Button b)
            {
                bool active = nav.IndexOf(b) == selectedPage || b.Tag as string == "primary";
                b.BackColor = b.Tag as string == "nav" ? (active ? Side : Background) : active ? Art.Accent : Background;
                if (b.Tag as string == "nav") b.AccessibleDescription = active ? "Đang chọn" : "";
                b.ForeColor = active && b.Tag as string != "nav" ? (Art.Dark ? Color.FromArgb(20, 30, 44) : Color.White) : Fore;
                b.FlatAppearance.MouseOverBackColor = Art.Dark ? Color.FromArgb(75, 84, 100) : Color.FromArgb(208, 224, 247);
                b.FlatAppearance.MouseDownBackColor = Art.Accent;
            }
            if (c is ComboBox or NumericUpDown or ListBox) c.BackColor = Surface;
            foreach (Control child in c.Controls) Recolor(child, bg);
        }
        Recolor(root, Background);
        foreach (var c in charts) c.Invalidate();
        picture.Invalidate();
    }
    void SetTimer() => refresh.Enabled = Visible && WindowState != FormWindowState.Minimized && selectedPage is 0 or 1 or 4;
    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        if (pages.Count != 0 && Settings.Current.Theme == AppTheme.System) ApplyTheme();
    }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }
    public void Update(Status status)
    {
        currentStatus = status;
        var (look, title, explanation) = status.Describe();
        picture.Show(look, status);
        statusTitle.Text = title; statusTitle.ForeColor = Fore; statusText.Text = explanation;
        toggle.Checked = status.Running;
        details.Visible = status.Connected;
        connectedDevice.Text = "Thiết bị: " + (status.Device == "" ? "—" : status.Device + " · " + status.DeviceMaskedId)
            + (status.Connected ? status.Trusted ? " · Luôn tin cậy" : " · Cho phép một lần" : "");
        activeDevice.Text = connectedDevice.Text + "\n" + title;
        currentControl.Text = "Chế độ: " + InputName(Settings.Current.InputMode);
        warning.Text = status.InputWarning ?? "";
        warning.Visible = warning.Text.Length != 0;
        revokeCurrent.Enabled = status.Connected || status.Phase is ConnectionPhase.Connecting or ConnectionPhase.Recovering;
        if (Visible) RefreshData();
    }
    static string InputName(InputMode m) => m switch { InputMode.IndependentTouch => "Cảm ứng độc lập", InputMode.VirtualCursor => "Con trỏ ảo", InputMode.LegacyMouse => "Giả lập chuột", _ => "Chỉ xem" };
    static string Number(double? n, string unit = "", string format = "F1") => n is { } v ? $"{v.ToString(format)}{(unit == "" ? "" : " " + unit)}" : "—";
    void RefreshData()
    {
        if (selectedPage == 3) { RefreshDevices(); return; }
        if (selectedPage is not (0 or 1 or 4)) return;
        var monitor = service.Monitor;
        var s = monitor?.Snapshot();
        bool live = s?.Active == true;
        var settings = Settings.Current;
        currentControl.Text = "Chế độ: " + InputName(settings.InputMode);
        if (selectedPage == 0 && currentStatus.Connected)
        {
            resolution.Text = $"{currentStatus.Width} × {currentStatus.Height}";
            speed.Text = Number(live ? s!.SendFps : null, "FPS") + "  ·  " + Number(live ? s!.ActualBitrateMbps : null, "Mbps");
            delay.Text = Number(live ? s!.E2eP50Ms : null, "ms");
        }
        if (selectedPage == 1) videoInfo.Text = $"Yêu cầu: {settings.TargetFps} FPS / {settings.BitrateMbps} Mbps\nÁp dụng: {(live && s!.AppliedFps != null ? s.AppliedFps + " FPS" : "—")}\nTần số quét: {Number(live ? s!.RefreshHz : null, "Hz")}\nBộ mã hóa: {(live ? s!.EncoderName ?? "—" : "—")}" + (live && settings.Adaptive ? "\n" + service.AdaptiveStatus : "") + (live && !string.IsNullOrEmpty(s!.FallbackNote) ? "\n" + s.FallbackNote : "");

        if (selectedPage != 4) return;
        void Set(string k, string val) { if (metrics[k].Text != val) metrics[k].Text = val; }
        summary["FPS gửi"].Text = Number(live ? s!.SendFps : null, "FPS");
        summary["Bitrate gửi"].Text = Number(live ? s!.ActualBitrateMbps : null, "Mbps");
        summary["E2E P50"].Text = Number(live ? s!.E2eP50Ms : null, "ms");
        summary["CPU ứng dụng"].Text = Number(live ? s!.CpuPercent : null, "%");
        foreach (var k in metrics.Keys) if (!live) Set(k, "—");
        Set("FPS mục tiêu / áp dụng", $"{settings.TargetFps} / {(live ? s!.AppliedFps?.ToString() ?? "—" : "—")}");
        Set("Bitrate mục tiêu", $"{settings.BitrateMbps} Mbps");
        Set("Trạng thái", currentStatus.Describe().Heading);
        if (live && s != null)
        {
            Set("FPS capture", Number(s.CaptureFps)); Set("FPS encode", Number(s.EncodeFps)); Set("FPS gửi", Number(s.SendFps)); Set("FPS thiết bị báo", Number(s.ReceiverFps));
            Set("Refresh màn hình", Number(s.RefreshHz, "Hz")); Set("Bitrate video gửi", Number(s.ActualBitrateMbps, "Mbps")); Set("Bitrate thiết bị báo", Number(s.ReceiverBitrateMbps, "Mbps"));
            Set("Capture", Number(s.CaptureMs, "ms")); Set("Encode", Number(s.EncodeMs, "ms")); Set("Gửi dữ liệu", Number(s.SendMs, "ms"));
            Set("RTT (thiết bị báo)", Number(s.RoundTripMs, "ms")); Set("E2E P50 / P95 (thiết bị báo)", Number(s.E2eP50Ms, "ms") + " / " + Number(s.E2eP95Ms, "ms"));
            Set("Frame bỏ đã xác nhận", s.DroppedFrames.ToString()); Set("Frame gộp DXGI", s.CoalescedFrames.ToString()); Set("Tỷ lệ frame bỏ", Number(s.DropPercent, "%"));
            Set("Tổng video gửi", Number(s.TotalBytes / 1_000_000d, "MB")); Set("CPU ứng dụng", Number(s.CpuPercent, "%")); Set("RAM ứng dụng", Number(s.RamMb, "MB")); Set("GPU Video Encode", Number(s.GpuEncodePercent, "%"));
            Set("Thời gian kết nối", s.ConnectedFor.ToString(@"hh\:mm\:ss")); Set("Độ phân giải", $"{s.Width} × {s.Height}"); Set("Bộ mã hóa", s.EncoderName ?? "—");
        }
        if (!Visible || WindowState == FormWindowState.Minimized) return;
        var history = live ? monitor!.History() : [];
        foreach (var chart in charts) chart.SetHistory(history);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { refresh.Dispose(); headingFont.Dispose(); brandFont.Dispose(); cardFont.Dispose(); smallFont.Dispose(); Icon?.Dispose(); Font.Dispose(); }
        base.Dispose(disposing);
    }
}

static class Art
{
    public static bool Dark => Settings.Current.Theme switch
    { AppTheme.Light => false, AppTheme.Dark => true, _ => SystemColors.Window.GetBrightness() < .5 };
    public static Color Accent => Dark ? Color.FromArgb(120, 174, 237) : Color.FromArgb(0,112,226);

    public static Color For(Look look) => look switch
    {
        Look.Connected => Dark ? Color.FromArgb(87, 200, 120) : Color.FromArgb(0,128,0),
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
    Look look;
    bool portrait;

    public Picture()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        AccessibleRole = AccessibleRole.Graphic;
    }

    public void Show(Look look, Status status)
    {
        (this.look, portrait) = (look, status.Height > status.Width);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float s = DeviceDpi / 96f;
        g.TranslateTransform(Width / 2f + (portrait ? 37 : 20) * s, Height / 2f);
        g.ScaleTransform(s, s);
        var color = Art.For(look);
        const int cable = 220;
        var rest = look == Look.Connected ? color : Color.FromArgb(140, 140, 140);
        using var line = new Pen(rest, 5);
        using var solid = new SolidBrush(rest);
        using var tint = new SolidBrush(Color.FromArgb(30, rest));
        using var wire = new SolidBrush(Color.FromArgb(look == Look.Off ? 90 : cable, color));

        g.FillRectangle(wire, -35, 0, 72, 5);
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
