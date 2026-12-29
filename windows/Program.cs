using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace IpadMonitor;

static class Program
{
    const string Name = @"Local\ipad-monitor";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--verify-package"])
            return System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory()
                .StartsWith(Path.Combine(AppContext.BaseDirectory, "runtime") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? 0 : 3;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);  // tọa độ phải là điểm ảnh thật
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetColorMode(SystemColorMode.System);

        if (args is ["--install-driver", var folder]) return Driver.Run(() => Driver.Install(folder), args);
        if (args is ["--uninstall-driver"]) return Driver.Run(Driver.Uninstall, args);
        if (args is ["--add-phone-modes"]) return Driver.Run(Driver.UpdatePhoneModes, args);
        if (args is ["--setup"]) return WindowsSetup.Install();
        if (args is ["--configure-installed"]) return WindowsSetup.Install(true);

        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, Name + "-show");
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, Name + "-quit");
        // Hai bản cùng chạy sẽ giành iPad của nhau mãi.
        using var single = new Mutex(false, Name);
        bool owner;
        try { owner = single.WaitOne(0); }
        catch (AbandonedMutexException) { owner = true; }
        if (args.Contains("--quit"))
        {
            if (owner) return 0;
            quit.Set();
            try { return single.WaitOne(10_000) ? 0 : 1; }
            catch (AbandonedMutexException) { return 0; }
        }
        if (!owner)
        {
            show.Set();
            return 0;
        }
        show.Reset();
        quit.Reset();
        Native.KeepFullSpeed();
        Log.Verbose = args.Contains("--verbose");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Lỗi: {e.ExceptionObject}");

        using var tray = new Tray(new Service(args.Contains("--mirror")), show, quit);
        if (!args.Contains("--background")) tray.ShowWindow();
        Application.Run();
        single.ReleaseMutex();
        return 0;
    }

    /// <summary>Tự chạy khi đăng nhập.</summary>
    public static bool AutoStart
    {
        get
        {
            return TryGetAutoStart(out var enabled) && enabled;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("IpadMonitor", $"\"{Environment.ProcessPath}\" --background");
            else key.DeleteValue("IpadMonitor", false);
        }
    }

    public static bool TryGetAutoStart(out bool enabled)
    {
        enabled = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            enabled = key?.GetValue("IpadMonitor") != null;
            return true;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        { return false; }
    }
}

/// <summary>Biểu tượng khay; sống suốt thời gian chương trình chạy.</summary>
sealed class Tray : IDisposable
{
    readonly Service service;
    readonly NotifyIcon icon = new() { Visible = true };
    readonly ToolStripMenuItem enabled = new("Dùng iPad làm màn hình phụ");
    readonly ToolStripMenuItem autoStart = new("Tự chạy khi đăng nhập");
    readonly Control ui = new();  // để chuyển việc về luồng giao diện
    readonly List<RegisteredWaitHandle> waits = [];
    readonly SemaphoreSlim transitions = new(1, 1);
    volatile bool quitting;
    MainWindow? window;
    Look? shown;

    public Tray(Service service, WaitHandle show, WaitHandle quit)
    {
        this.service = service;
        _ = ui.Handle;
        service.ApprovalPrompt = PromptDevices;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Mở cửa sổ", null, (_, _) => ShowWindow());
        menu.Items.Add(enabled);
        menu.Items.Add(autoStart);
        menu.Items.Add("Xem nhật ký", null, (_, _) => Open(Log.File));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Thoát", null, (_, _) => Quit());
        menu.Opening += (_, _) =>
        {
            enabled.Checked = Settings.Current.Enabled;
            autoStart.Enabled = Program.TryGetAutoStart(out bool on);
            autoStart.Checked = on;
        };
        enabled.Click += (_, _) => SetEnabled(!service.Status.Running);
        autoStart.Click += (_, _) =>
        {
            try { Program.AutoStart = !Program.AutoStart; }
            catch (Exception e) { MessageBox.Show(e.Message, "IpadShare", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        };
        icon.ContextMenuStrip = menu;
        icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };

        void On(WaitHandle handle, Action action) => waits.Add(ThreadPool.RegisterWaitForSingleObject(
            handle, (_, _) => ui.BeginInvoke(action), null, -1, false));
        On(show, ShowWindow);
        On(quit, Quit);
        service.Changed += () => { if (!quitting && !ui.IsDisposed) ui.BeginInvoke(Refresh); };
        // Đăng xuất hoặc tắt máy: gỡ màn hình ảo để lần sau không còn màn hình "ma".
        SystemEvents.SessionEnding += (_, _) => service.Stop();
        Refresh();
        if (Settings.Current.Enabled) service.Start();
    }

    public void ShowWindow()
    {
        if (window == null)
        {
            window = new MainWindow(service, SetEnabled);
            window.FormClosed += (_, _) => window = null;
            window.Update(service.Status);
        }
        window.Show();
        if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
        window.Activate();
    }

    async void SetEnabled(bool on)
    {
        if (quitting) return;
        Settings.Change(s => s with { Enabled = on });
        await transitions.WaitAsync();
        try
        {
            if (quitting) return;
            if (Settings.Current.Enabled) service.Start();
            else await Task.Run(service.Stop);
        }
        finally { transitions.Release(); }
    }

    DeviceApproval? PromptDevices(IReadOnlyList<AppleUsbDevice> choices, CancellationToken cancel)
    {
        var result = new TaskCompletionSource<DeviceApproval?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancel.Register(() => result.TrySetCanceled(cancel));
        if (quitting || ui.IsDisposed) return null;
        ui.BeginInvoke(() =>
        {
            if (cancel.IsCancellationRequested || quitting) { result.TrySetCanceled(); return; }
            using var dialog = new ApprovalDialog(choices);
            _ = dialog.Handle;
            using var close = cancel.Register(() =>
            {
                try { if (dialog.IsHandleCreated && !dialog.IsDisposed) dialog.BeginInvoke(dialog.Close); }
                catch (InvalidOperationException) { }
            });
            try { if (!cancel.IsCancellationRequested) dialog.ShowDialog(); result.TrySetResult(dialog.Approval); }
            catch (Exception error) { result.TrySetException(error); }
        });
        return result.Task.GetAwaiter().GetResult();
    }

    void Refresh()
    {
        var (look, heading, _) = service.Status.Describe();
        if (look != shown)
        {
            var old = icon.Icon;
            icon.Icon = Art.TrayIcon(look);
            old?.Dispose();
            shown = look;
        }
        icon.Text = $"Màn hình iPad: {heading.ToLowerInvariant()}";
        window?.Update(service.Status);
    }

    void Quit()
    {
        quitting = true;
        icon.Visible = false;
        service.Stop();
        Application.Exit();
    }

    public static void Open(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e) { MessageBox.Show(e.Message, "Màn hình iPad"); }
    }

    public void Dispose()
    {
        foreach (var wait in waits) wait.Unregister(null);
        icon.Dispose();
        ui.Dispose();
    }
}
