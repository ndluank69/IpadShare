namespace IpadMonitor;

/// <summary>Chỉ mở khi quyền thiết bị cần người dùng quyết định. Đóng hộp thoại = từ chối.</summary>
sealed class ApprovalDialog : Form
{
    readonly ListBox choices = new() { Dock = DockStyle.Fill, IntegralHeight = false, Height = 130 };
    readonly Button always = new() { Text = "Luôn tin cậy", AutoSize = true };
    readonly Button once = new() { Text = "Cho phép một lần", AutoSize = true };
    readonly IReadOnlyList<AppleUsbDevice> devices;
    public DeviceApproval? Approval { get; private set; }

    public ApprovalDialog(IReadOnlyList<AppleUsbDevice> devices)
    {
        this.devices = devices;
        Text = "IpadShare — Xác nhận thiết bị USB";
        AutoScaleDimensions = new(96,96); AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen; FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false; ShowInTaskbar = true; TopMost = true;
        ClientSize = new(520, 290);
        Font = new Font("Segoe UI", 10);
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(18), ColumnCount = 1, RowCount = 4 };
        table.ColumnStyles.Add(new(SizeType.Percent,100));
        table.RowStyles.Add(new(SizeType.Absolute, 42));
        table.RowStyles.Add(new(SizeType.Percent,100));
        table.RowStyles.Add(new(SizeType.Absolute,42));
        table.RowStyles.Add(new(SizeType.Absolute,44));
        table.Controls.Add(new Label { Text = "Chọn thiết bị được phép nhận hình ảnh và điều khiển máy tính.", Dock = DockStyle.Fill }, 0,0);
        foreach (var d in devices) choices.Items.Add($"{d.DisplayName} • {d.MaskedId}");
        if (devices.Count == 1) choices.SelectedIndex = 0;
        table.Controls.Add(choices,0,1);
        table.Controls.Add(new Label { Text = "Thiết bị chưa được xác nhận sẽ không nhận bất kỳ frame màn hình nào.", Dock = DockStyle.Fill },0,2);
        var deny = new Button { Text = "Từ chối", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        foreach (var button in new[] { deny, always, once }) { button.Height = 32; buttons.Controls.Add(button); }
        CancelButton = deny;
        once.Click += (_,_) => Approve(DevicePermission.AllowOnce);
        always.Click += (_,_) => Approve(DevicePermission.AlwaysTrust);
        deny.Click += (_,_) => { if (choices.SelectedIndex >= 0) Approval = new(devices[choices.SelectedIndex].DeviceId, DevicePermission.Deny); };
        choices.SelectedIndexChanged += (_,_) => UpdateButtons();
        table.Controls.Add(buttons,0,3); Controls.Add(table);
        UpdateButtons();
    }
    void UpdateButtons()
    {
        once.Enabled = choices.SelectedIndex >= 0;
        always.Enabled = choices.SelectedIndex >= 0 && devices[choices.SelectedIndex].Fingerprint != null;
    }
    void Approve(DevicePermission permission)
    {
        if (choices.SelectedIndex < 0) return;
        Approval = new(devices[choices.SelectedIndex].DeviceId, permission);
        DialogResult = DialogResult.OK; Close();
    }
    protected override void Dispose(bool disposing) { if (disposing) Font.Dispose(); base.Dispose(disposing); }
}
