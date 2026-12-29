using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Vortice.DXGI;

namespace IpadMonitor;

/// <summary>
/// Cài và gỡ Virtual Display Driver (https://github.com/VirtualDrivers/Virtual-Display-Driver).
/// Cách tạo thiết bị phỏng theo bản Windows của OpenDisplay (GPL-3.0).
/// </summary>
static unsafe class Driver
{
    const string HardwareId = @"Root\MttVDD";
    const string Folder = @"C:\VirtualDisplayDriver";  // driver đọc cứng thư mục này
    static readonly string Config = Path.Combine(Folder, "vdd_settings.xml");
    static readonly string Marker = Path.Combine(Folder, "ipad-monitor.device");
    static readonly string[] Files = ["MttVDD.inf", "MttVDD.dll", "mttvdd.cat"];

    /// <summary>Panel của các đời iPad. Driver không tạo màn hình nào nếu có quá khoảng 85 chế độ.</summary>
    static readonly (int, int)[] Panels =
    [
        (2752, 2064), (2732, 2048), (2420, 1668), (2388, 1668), (2360, 1640),
        (2266, 1488), (2224, 1668), (2160, 1620), (2048, 1536),
    ];

    /// <summary>Chạy một việc cần quyền quản trị: tự xin quyền nếu chưa có, báo lỗi bằng hộp thoại.</summary>
    public static int Run(Action work, string[] args)
    {
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
            {
                work();
                return 0;
            }
            using var elevated = Process.Start(new ProcessStartInfo(Environment.ProcessPath!,
                string.Join(' ', args.Select(a => $"\"{a}\""))) { UseShellExecute = true, Verb = "runas" })!;
            elevated.WaitForExit();
            return elevated.ExitCode;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return 2; }  // người dùng từ chối UAC
        catch (Exception e)
        {
            Log.Write($"Driver: {e}");
            MessageBox.Show(e.Message, "Màn hình iPad", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    public static void Install(string source)
    {
        string? device = File.Exists(Marker) ? File.ReadAllText(Marker).Trim() : null;
        if (device != null && CM_Locate_DevNodeW(out _, device, 0) != 0) device = null;
        if (device == null && Displays.Installed())
            return;  // chương trình khác đã cài driver này: dùng chung, không đụng vào thiết lập của họ
        Directory.CreateDirectory(Folder);
        foreach (var file in Files) File.Copy(Path.Combine(source, file), Path.Combine(Folder, file), true);
        if (device != null && File.Exists(Config)) UpdatePhoneModes();
        else
        {
            if (File.Exists(Config)) File.Copy(Config, Config + ".bak", true);
            File.WriteAllText(Config, ConfigXml(), new UTF8Encoding(false));
        }
        if (device == null) File.WriteAllText(Marker, Create(Path.Combine(Folder, Files[0])));
        else Pnputil("/restart-device", device);  // để driver đọc lại danh sách chế độ
        for (int i = 0; i < 100 && !Displays.Installed(); i++) Thread.Sleep(100);
        if (!Displays.Installed()) throw new InvalidOperationException("Đã cài driver nhưng Windows không tạo màn hình ảo.");
        Thread.Sleep(1500);  // Windows tự bật màn hình mới; chờ xong rồi gỡ, tới khi iPad nối mới cần
        Displays.Detach();
    }

    public static void Uninstall()
    {
        if (!File.Exists(Marker)) return;  // không phải do chương trình này cài
        Pnputil("/remove-device", File.ReadAllText(Marker).Trim());
        if (!DiUninstallDriverW(0, Path.Combine(Folder, Files[0]), 0, out _))
            Log.Write($"Driver: không gỡ được gói cài ({new Win32Exception().Message}).");
        foreach (var file in Files.Append("vdd_settings.xml").Append("ipad-monitor.device"))
            File.Delete(Path.Combine(Folder, file));
        if (!Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder);
    }

    public static void UpdatePhoneModes()
    {
        var id = File.ReadAllText(Marker).Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"^ROOT\\DISPLAY\\[0-9]{4}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            || CM_Locate_DevNodeW(out _, id, 0) != 0 ||
            Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + id) is not { } key)
            throw new InvalidOperationException("Không xác minh được driver của IpadShare.");
        using (key)
            if (key.GetValue("HardwareID") is not string[] ids || !ids.Contains(HardwareId, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("Sai thiết bị màn hình ảo. Không sửa driver.");
        var xml = XElement.Load(Config);
        if (!PhoneModes.AddMissing(xml)) return;
        string temp = Config + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                xml.Save(stream);
            File.Replace(temp, Config, Config + $".{DateTime.Now:yyyyMMdd-HHmmss-fff}.bak");
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    static string ConfigXml()
    {
        var sizes = Panels.Concat(PhoneModes.Panels).ToList();
        var matched = new List<(int Width, int Height)>();
        void Matched((int Width, int Height) panel, params int[] scales) =>
            matched.AddRange(scales.Select(s => Placement.MatchedSize(panel.Width, panel.Height, s)));
        foreach (var panel in Panels) Matched(panel, 100);
        try
        {
            // Khi tạo danh sách mode lúc cài, không chọn nhầm thiết bị USB đầu tiên.
            // Chỉ đọc hello của thiết bị duy nhất, không gửi hình hay nhận điều khiển.
            var devices = Usbmux.ListDevices();
            if (devices.Count != 1) throw new WaitException("Cần đúng một iPhone/iPad để đọc kích thước panel.");
            using var socket = Usbmux.ConnectApp(devices[0]);
            var panel = Touch.PanelSize(Framing.Read(socket));
            if (panel.Width < panel.Height) panel = (panel.Height, panel.Width);
            Matched(panel, 100, 125, 150, 175);  // cho chế độ khớp cỡ với laptop
            if (!sizes.Contains(panel)) sizes.Insert(0, panel);
        }
        catch (Exception e) when (e is WaitException or System.Net.Sockets.SocketException) { }  // dùng danh sách có sẵn
        XElement Flag(string name, bool on = false) => new(name, on ? "true" : "false");
        return new XElement("vdd_settings",
            new XElement("monitors", new XElement("count", 1)),
            new XElement("gpu", new XElement("friendlyname", PowerSavingGpu())),
            new XElement("global"),  // tần số chung sẽ nhân số chế độ lên
            new XElement("resolutions", sizes.Concat(matched).SelectMany(s => new[] { s, (s.Item2, s.Item1) }).Distinct().Select(s =>
                new XElement("resolution", new XElement("width", s.Item1), new XElement("height", s.Item2),
                    new XElement("refresh_rate", Video.Fps)))),
            // HardwareCursor: con trỏ không bị vẽ vào hình, vì nó được gửi riêng.
            new XElement("options", Flag("CustomEdid"), Flag("PreventSpoof"), Flag("EdidCeaOverride"),
                Flag("HardwareCursor", true), Flag("SDR10bit"), Flag("HDRPlus"), Flag("logging"), Flag("debuglogging")))
            .ToString();
    }

    /// <summary>GPU tích hợp nếu máy có hai GPU, để GPU rời được ngủ.</summary>
    static string PowerSavingGpu()
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        var found = new List<(ulong Memory, string Name)>();
        for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
            using (adapter)
            {
                var info = adapter!.Description1;
                if (info.VendorId != 0x1414)  // Microsoft: bộ dựng hình bằng CPU
                    found.Add(((ulong)info.DedicatedVideoMemory, info.Description.TrimEnd('\0').Trim()));
            }
        return found.Count < 2 ? "default" : found.Min().Name;
    }

    static void Pnputil(params string[] args)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"), args)
        { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit();
        if (process.ExitCode is not (0 or 3010)) Log.Write($"Driver: pnputil {string.Join(' ', args)} báo mã {process.ExitCode}.");
    }

    /// <summary>Tạo thiết bị gốc rồi gắn driver vào, như "devcon install"; trả về mã thiết bị.</summary>
    static string Create(string inf)
    {
        static void Check(bool ok, string what)
        {
            if (ok) return;
            var error = new Win32Exception();
            throw new InvalidOperationException($"Không cài được driver ({what}): {error.Message}");
        }

        var name = new StringBuilder(64);
        Check(SetupDiGetINFClassW(inf, out var guid, name, name.Capacity, 0), "đọc tệp INF");
        var set = SetupDiCreateDeviceInfoList(ref guid, 0);
        Check(set != -1, "tạo danh sách thiết bị");
        try
        {
            var data = new DeviceData { Size = sizeof(DeviceData) };
            Check(SetupDiCreateDeviceInfoW(set, name.ToString(), ref guid, null, 0, 1, ref data), "tạo thiết bị");
            var ids = Encoding.Unicode.GetBytes(HardwareId + "\0\0");
            Check(SetupDiSetDeviceRegistryPropertyW(set, ref data, 1, ids, ids.Length), "ghi mã phần cứng");
            Check(SetupDiCallClassInstaller(0x19, set, ref data), "đăng ký thiết bị");
            try
            {
                Check(UpdateDriverForPlugAndPlayDevicesW(0, HardwareId, inf, 1, out _), "gắn driver");
                var id = new StringBuilder(256);
                Check(SetupDiGetDeviceInstanceIdW(set, ref data, id, id.Capacity, 0), "đọc mã thiết bị");
                return id.ToString();
            }
            catch
            {
                SetupDiCallClassInstaller(5, set, ref data);  // DIF_REMOVE: không để lại thiết bị hỏng
                throw;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DeviceData { public int Size; public Guid Class; public int Instance; public IntPtr Reserved; }

    [DllImport("setupapi", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetINFClassW(string inf, out Guid guid, StringBuilder name, int size, IntPtr required);
    [DllImport("setupapi", SetLastError = true)] static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid guid, IntPtr window);
    [DllImport("setupapi", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiCreateDeviceInfoW(IntPtr set, string name, ref Guid guid, string? description, IntPtr window, int flags, ref DeviceData data);
    [DllImport("setupapi", SetLastError = true)] static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref DeviceData data, int property, byte[] value, int size);
    [DllImport("setupapi", SetLastError = true)] static extern bool SetupDiCallClassInstaller(int function, IntPtr set, ref DeviceData data);
    [DllImport("setupapi", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref DeviceData data, StringBuilder id, int size, IntPtr required);
    [DllImport("setupapi")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("newdev", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr window, string hardwareId, string inf, int flags, out bool reboot);
    [DllImport("newdev", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool DiUninstallDriverW(IntPtr window, string inf, int flags, out bool reboot);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint node, string id, int flags);
}
