using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace IpadMonitor;

/// <summary>USB-only ADB. One Android device at a time; no shell, app installation or Wi-Fi ADB.</summary>
internal static class AndroidUsb
{
    internal const int SelectionId = -1;
    const int Port = 9000;

    static string? Executable()
    {
        var candidates = new List<string> {
            Path.Combine(AppContext.BaseDirectory, "platform-tools", "adb.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk", "platform-tools", "adb.exe")
        };
        foreach (var root in new[] { Environment.GetEnvironmentVariable("ANDROID_HOME"), Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT") })
            if (!string.IsNullOrWhiteSpace(root)) candidates.Add(Path.Combine(root, "platform-tools", "adb.exe"));
        foreach (string root in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (!string.IsNullOrWhiteSpace(root) && Path.IsPathFullyQualified(root.Trim('"')))
                candidates.Add(Path.Combine(root.Trim('"'), "adb.exe"));
        return candidates.FirstOrDefault(File.Exists);
    }

    static string Run(string executable, CancellationToken cancel, params string[] args)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        // Use the local ADB server, with no inherited remote-server override.
        info.Environment.Remove("ADB_SERVER_SOCKET");
        info.Environment.Remove("ANDROID_ADB_SERVER_ADDRESS");
        info.Environment.Remove("ANDROID_ADB_SERVER_PORT");
        info.Environment.Remove("ANDROID_SERIAL");
        info.Environment.Remove("ADB_SERVER_PORT");
        // Do not pass -H: ADB treats it as a remote server and will not start the local daemon.
        foreach (string arg in args) info.ArgumentList.Add(arg);
        using var proc = Process.Start(info) ?? throw new WaitException("Không mở được ADB.");
        try
        {
            var stdout = proc.StandardOutput.ReadToEndAsync(limit.Token);
            var stderr = proc.StandardError.ReadToEndAsync(limit.Token);
            proc.WaitForExitAsync(limit.Token).GetAwaiter().GetResult();
            string output = stdout.GetAwaiter().GetResult().Trim();
            string error = stderr.GetAwaiter().GetResult();
            if (proc.ExitCode != 0)
            {
                if (error.Contains("unauthorized", StringComparison.OrdinalIgnoreCase))
                    throw new WaitException("Mở khóa Android và xác nhận Cho phép gỡ lỗi USB.");
                if (error.Contains("more than one", StringComparison.OrdinalIgnoreCase))
                    throw new WaitException("Chỉ cắm một thiết bị Android để chia sẻ.");
                throw new WaitException("Không thấy Android qua ADB USB. Kiểm tra cáp, gỡ lỗi USB và OpenDisplay.");
            }
            return output;
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(); } catch (InvalidOperationException) { }
            cancel.ThrowIfCancellationRequested();
            throw new WaitException("ADB không phản hồi. Kiểm tra kết nối USB.");
        }
    }

    internal static string? TransportId(string listing, string serial)
    {
        foreach (string line in listing.Split('\n'))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || parts[0] != serial || parts[1] != "device") continue;
            var id = parts.FirstOrDefault(p => p.StartsWith("transport_id:", StringComparison.Ordinal));
            if (id != null && int.TryParse(id.AsSpan(13), out int value) && value > 0)
                return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return null;
    }

    internal static string Fingerprint(string serial) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("android-adb:" + serial)));

    internal static AppleUsbDevice Discover(CancellationToken cancel)
    {
        string exe = Executable() ?? throw new WaitException("Android: chưa có Android SDK Platform-Tools (adb.exe).");
        // -d exclusively selects a physical USB device. It rejects multiple devices.
        string serial = Run(exe, cancel, "-d", "get-serialno");
        if (serial.Length is < 1 or > 200 || !serial.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            throw new WaitException("Không có định danh USB Android hợp lệ.");
        string id = TransportId(Run(exe, cancel, "devices", "-l"), serial)
            ?? throw new WaitException("Thiết bị Android chưa sẵn sàng.");
        return new(SelectionId, Fingerprint(serial), "Android (USB)", id);
    }

    internal static (Socket Socket, IDisposable? Tunnel) Connect(AppleUsbDevice selected, CancellationToken cancel)
    {
        string exe = Executable() ?? throw new WaitException("Không tìm thấy ADB.");
        return OpenTunnel(selected, cancel, Discover, (ct,args) => Run(exe,ct,args));
    }

    internal static (Socket Socket, IDisposable? Tunnel) OpenTunnel(AppleUsbDevice selected, CancellationToken cancel,
        Func<CancellationToken,AppleUsbDevice> discover, Func<CancellationToken,string[],string> run)
    {
        if (discover(cancel) != selected || selected.AndroidTransport is not { } id)
            throw new WaitException("Android đã thay đổi. Hãy xác nhận lại.");
        string port = run(cancel, ["-t", id, "forward", "tcp:0", $"tcp:{Port}"]);
        if (!int.TryParse(port, out int local) || local is < 1024 or > 65535)
            throw new WaitException("ADB không cấp được cổng USB.");
        var lease = new Forward(run, id, local);
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            using var registration = cancel.Register(socket.Dispose);
            if (discover(cancel) != selected) throw new WaitException("Android đã thay đổi.");
            socket.Connect(IPAddress.Loopback, local);
            cancel.ThrowIfCancellationRequested();
            return (socket, lease);
        }
        catch
        {
            socket.Dispose(); lease.Dispose(); cancel.ThrowIfCancellationRequested(); throw;
        }
    }

    sealed class Forward(Func<CancellationToken,string[],string> run, string id, int port) : IDisposable
    {
        int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { run(CancellationToken.None, ["-t", id, "forward", "--remove", $"tcp:{port}"]); }
            catch (Exception e) when (e is WaitException or IOException or System.ComponentModel.Win32Exception) { }
        }
    }
}

internal static class UsbDevices
{
    internal static IReadOnlyList<AppleUsbDevice> List(CancellationToken cancel)
    {
        var devices = new List<AppleUsbDevice>();
        string? appleError = null, androidError = null;
        try { devices.AddRange(Usbmux.ListDevices(cancel)); }
        catch (WaitException e) { appleError = e.Message; }
        try { devices.Add(AndroidUsb.Discover(cancel)); }
        catch (WaitException e) { androidError = e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { androidError = "ADB không khởi động được. Kiểm tra Platform-Tools."; }
        if (devices.Count == 0)
            throw new WaitException("Cắm iPhone/iPad hoặc Android qua USB. " + (androidError ?? appleError ?? ""));
        return devices;
    }

    internal static (Socket Socket, IDisposable? Tunnel) Connect(AppleUsbDevice device, CancellationToken cancel) =>
        device.AndroidTransport == null ? (Usbmux.ConnectApp(device,cancel), null) : AndroidUsb.Connect(device,cancel);
}
