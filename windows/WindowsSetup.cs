using Microsoft.Win32;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace IpadMonitor;

internal static class WindowsSetup
{
    internal static string Stage(string source, string local, string programs, bool installed = false)
    {
        string dir = installed ? source : Path.Combine(local, "Programs", "IpadShare", "PhoneModes");
        string exe = Path.Combine(dir, "IpadMonitor.exe");
        if (!File.Exists(Path.Combine(source, "IpadMonitor.exe"))) throw new FileNotFoundException("Thiếu IpadMonitor.exe");
        if (!string.Equals(Environment.ProcessPath, exe, StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(dir);
            foreach (var file in Directory.EnumerateFiles(source))
            {
                if (Path.GetExtension(file) is not (".dll" or ".exe" or ".json" or ".pdb")) continue;
                File.Copy(file, Path.Combine(dir, Path.GetFileName(file)), true);
            }
            string tools = Path.Combine(source, "platform-tools");
            if (Directory.Exists(tools))
            {
                Directory.CreateDirectory(Path.Combine(dir, "platform-tools"));
                foreach (var file in Directory.EnumerateFiles(tools))
                    File.Copy(file, Path.Combine(dir,"platform-tools",Path.GetFileName(file)),true);
            }
        }
        Directory.CreateDirectory(programs);
        string path = Path.Combine(programs,"IpadShare.lnk");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = exe;
        link.Arguments = "";
        link.Description = "IpadShare – Màn hình phụ qua USB";
        link.WorkingDirectory = dir;
        link.IconLocation = exe + ",0";
        link.Save();
        if (!File.Exists(path) || !string.Equals((string)shell.CreateShortcut(path).TargetPath, exe, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Không xác minh được lối tắt IpadShare.");
        return exe;
    }

    static ProcessStartInfo DriverSetup(string exe)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        if (Displays.Installed())
        {
            start.ArgumentList.Add("--add-phone-modes");
            return start;
        }
        const string url = "https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/download/25.7.23/VirtualDisplayDriver-x86.Driver.Only.zip";
        const string expected = "E24210692B442B39AF763536330CE78B423F19342B7A7792C26DE3944E418B3A";
        using var http = new System.Net.Http.HttpClient { MaxResponseContentBufferSize = 32 * 1024 * 1024 };
        var bytes = http.GetByteArrayAsync(url).GetAwaiter().GetResult();
        if (Convert.ToHexString(SHA256.HashData(bytes)) != expected)
            throw new InvalidDataException("Sai mã SHA-256 của gói driver. Đã dừng cài đặt.");
        string folder = Path.Combine(Path.GetDirectoryName(exe)!, "driver-" + Guid.NewGuid().ToString("N"));
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        archive.ExtractToDirectory(folder);
        start.ArgumentList.Add("--install-driver");
        start.ArgumentList.Add(Path.Combine(folder,"VirtualDisplayDriver"));
        return start;
    }

    internal static int Install(bool installed = false)
    {
        const string title = "Cài IpadShare";
        try
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(programs) || string.IsNullOrEmpty(local))
                throw new IOException("Không tìm được thư mục Start Menu của tài khoản hiện tại.");
            string exe = Stage(AppContext.BaseDirectory, local, programs, installed);
            // Giữ nguyên lựa chọn tự khởi động, tránh bản cũ chiếm mutex sau đăng nhập.
            if (Program.AutoStart)
            {
                using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                run?.SetValue("IpadMonitor", $"\"{exe}\" --background");
            }
            var result = Process.Start(DriverSetup(exe))
                ?? throw new IOException("Không mở được bước cập nhật màn hình ảo.");
            using (result)
            {
                result.WaitForExit();
                string note = result.ExitCode == 0
                    ? "Đã chuẩn bị độ phân giải gốc. Khởi động lại Windows khi thuận tiện để driver đọc cấu hình."
                    : "Bước cài hoặc cập nhật driver chưa thành công. Cần driver màn hình ảo để chia sẻ.";
                MessageBox.Show($"Đã cài IpadShare vào Start Menu.\n{note}\n\nNếu bản cũ còn chạy, hãy thoát từ khay hệ thống rồi nhấn Win và tìm IpadShare.", title);
                return result.ExitCode;
            }
        }
        catch (Exception e)
        {
            MessageBox.Show(e.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
