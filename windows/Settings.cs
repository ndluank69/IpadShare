using System.Text.Json;

namespace IpadMonitor;

/// <summary>Những gì được nhớ giữa các lần chạy.</summary>
public record Settings(bool Enabled = true, string Side = "right", int Offset = 0, int Scale = 200,
                       bool Match = false)
{
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IpadMonitor");
    static readonly string File = Path.Combine(Folder, "settings.json");
    static readonly object Gate = new();
    static Settings? current;

    public static Settings Current
    {
        get { lock (Gate) return current ??= Load(); }
    }

    static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public static void Change(Func<Settings, Settings> change)
    {
        lock (Gate)
        {
            var next = change(Current);
            if (next == current) return;
            current = next;
            try
            {
                Directory.CreateDirectory(Folder);
                System.IO.File.WriteAllText(File + ".new", JsonSerializer.Serialize(next));
                System.IO.File.Move(File + ".new", File, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Write($"Không lưu được thiết lập: {e.Message}");
            }
        }
    }
}

public static class Log
{
    public static readonly string File = Path.Combine(Settings.Folder, "log.txt");
    static readonly object Gate = new();
    public static bool Verbose;

    public static void Write(string text)
    {
        lock (Gate)
            try
            {
                Directory.CreateDirectory(Settings.Folder);
                var info = new FileInfo(File);
                if (info.Exists && info.Length > 500_000) info.MoveTo(File + ".old", true);
                System.IO.File.AppendAllText(File, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {text}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }  // không đáng để dừng hình
    }
}
