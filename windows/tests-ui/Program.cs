using System.Drawing.Imaging;
using System.Reflection;
using IpadMonitor;
using System.Windows.Forms;
using System.Drawing;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--test-setup", var source])
        {
            var temp = Directory.CreateTempSubdirectory("IpadShare-Test-");
            try
            {
                var programs = Path.Combine(temp.FullName,"Start Menu","Programs");
                var exe = WindowsSetup.Stage(source,temp.FullName,programs);
                if (!File.Exists(exe) || !File.Exists(Path.ChangeExtension(exe,"dll")) ||
                    !File.Exists(Path.Combine(programs,"IpadShare.lnk")) ||
                    !File.ReadAllBytes(exe).SequenceEqual(File.ReadAllBytes(Path.Combine(source,"IpadMonitor.exe"))))
                    throw new IOException("Installer verification failed");
                Console.WriteLine("PASS: isolated user install and verified Start Menu shortcut");
            }
            finally { temp.Delete(true); }
            return 0;
        }
        // Diagnostic only: never Start() a Service, attach/detach displays or connect USB.
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var type = typeof(Service).Assembly.GetType("IpadMonitor.MainWindow", true)!;
        using var window = (Form)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [new Service(false), (Action<bool>)(_ => { })], null)!;
        var navigate = type.GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var update = type.GetMethod("Update", [typeof(Status)])!;
        var pages = (IReadOnlyList<Panel>)type.GetField("pages", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        window.ShowInTaskbar = false;
        window.StartPosition = FormStartPosition.Manual;
        window.Location = new Point(-20000, -20000);
        window.Show();
        update.Invoke(window, [new Status(false)]);
        Application.DoEvents();
        Probe.Run(window);
        var original = window.ClientSize;
        foreach (var size in new[] { original, new Size(Math.Max(1, original.Width * 4 / 5), Math.Max(1, original.Height * 4 / 5)) })
        {
            window.ClientSize = size;
            for (int i = 0; i < 6; i++)
            {
                navigate.Invoke(window, [i]);
                window.PerformLayout();
                Application.DoEvents();
                var page = pages[i];
                if (page.Height > window.ClientSize.Height + 2 || page.Width > window.ClientSize.Width + 2)
                    throw new InvalidOperationException($"Page {i+1} exceeds window client size: {page.Size} vs {window.ClientSize}.");
                bool requiresScroll = page.AutoScrollMinSize.Height > page.ClientSize.Height + 2;
                if (requiresScroll && !page.VerticalScroll.Visible)
                    throw new InvalidOperationException($"Page {i+1} requires vertical scrolling but scrollbar is absent.");
                using var bmp = new Bitmap(window.Width, window.Height);
                window.DrawToBitmap(bmp, new Rectangle(Point.Empty, bmp.Size));
                if (args.Length == 1 && i is 0 or 1 or 2 or 4)
                {
                    Directory.CreateDirectory(args[0]);
                    bmp.Save(Path.Combine(args[0], $"{(size == original ? "" : "small-")}page-{i+1}.png"), ImageFormat.Png);
                }
                Console.WriteLine($"PAGE {i+1}, {window.ClientSize.Width}x{window.ClientSize.Height}, DPI {window.DeviceDpi}: rendered, scroll {page.VerticalScroll.Visible}");
            }
        }
        window.Hide();
        Console.WriteLine("UI smoke: PASS (render only; no hardware or interaction verification)");
        return 0;
    }
}
