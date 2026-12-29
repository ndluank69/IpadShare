using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows.Forms;

static class Setup
{
    [STAThread]
    static int Main(string[] args)
    {
        bool verify = args.Length == 2 && args[0] == "--verify";
        try
        {
            if (!Environment.Is64BitOperatingSystem) throw new Exception("Cần Windows x64.");
            if (!verify && MessageBox.Show("Cài IpadShare cho tài khoản hiện tại?\nHãy thoát bản cũ ở khay hệ thống trước khi cài. Máy chưa có driver cần Internet và quyền quản trị.", "IpadShare", MessageBoxButtons.OKCancel) != DialogResult.OK) return 2;
            string root = verify ? Path.GetFullPath(args[1]) : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "IpadShare");
            string dir = Path.Combine(root, "app-" + Guid.NewGuid().ToString("N"));
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.zip"))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                zip.ExtractToDirectory(dir);
            string exe = Path.Combine(dir, "IpadMonitor.exe");
            var start = new ProcessStartInfo(exe, verify ? "--verify-package" : "--configure-installed");
            start.UseShellExecute = false;
            start.WorkingDirectory = dir;
            using (var app = Process.Start(start))
            {
                app.WaitForExit();
                return app.ExitCode;
            }
        }
        catch (Exception e)
        {
            if (!verify) MessageBox.Show(e.Message, "IpadShare", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
