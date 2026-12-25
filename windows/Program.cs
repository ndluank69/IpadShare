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
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);  // tọa độ phải là điểm ảnh thật
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetColorMode(SystemColorMode.System);

        if (args is ["--install-driver", var folder]) return Driver.Run(() => Driver.Install(folder), args);
        if (args is ["--uninstall-driver"]) return Driver.Run(Driver.Uninstall, args);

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
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("IpadMonitor") != null;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("IpadMonitor", $"\"{Environment.ProcessPath}\" --background");
            else key.DeleteValue("IpadMonitor", false);
        }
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
    MainWindow? window;
    Look? shown;

    public Tray(Service service, WaitHandle show, WaitHandle quit)
    {
        this.service = service;
        _ = ui.Handle;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Mở cửa sổ", null, (_, _) => ShowWindow());
        menu.Items.Add(enabled);
        menu.Items.Add(autoStart);
        menu.Items.Add("Xem nhật ký", null, (_, _) => Open(Log.File));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Thoát", null, (_, _) => Quit());
        menu.Opening += (_, _) => (enabled.Checked, autoStart.Checked) = (service.Status.Running, Program.AutoStart);
        enabled.Click += (_, _) => SetEnabled(!service.Status.Running);
        autoStart.Click += (_, _) => Program.AutoStart = !Program.AutoStart;
        icon.ContextMenuStrip = menu;
        icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };

        void On(WaitHandle handle, Action action) => waits.Add(ThreadPool.RegisterWaitForSingleObject(
            handle, (_, _) => ui.BeginInvoke(action), null, -1, false));
        On(show, ShowWindow);
        On(quit, Quit);
        service.Changed += () => ui.BeginInvoke(Refresh);
        // Đăng xuất hoặc tắt máy: gỡ màn hình ảo để lần sau không còn màn hình "ma".
        SystemEvents.SessionEnding += (_, _) => service.Stop();
        Refresh();
        if (Settings.Current.Enabled) service.Start();
    }

    public void ShowWindow()
    {
        if (window == null)
        {
            window = new MainWindow(SetEnabled);
            window.FormClosed += (_, _) => window = null;
            window.Update(service.Status);
        }
        window.Show();
        if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
        window.Activate();
    }

    void SetEnabled(bool on)
    {
        Settings.Change(s => s with { Enabled = on });
        if (on) service.Start();
        else Task.Run(service.Stop);  // gỡ màn hình mất chừng một giây, đừng làm đứng cửa sổ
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
