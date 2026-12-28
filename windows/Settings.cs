using System.Text.Json;
using System.Text.Json.Serialization;

namespace IpadMonitor;

/// <summary>Những gì được nhớ giữa các lần chạy.</summary>
public enum AppTheme { System, Light, Dark }

public record QualityPreset(string Name, int Fps, int Bitrate);

public record Settings(bool Enabled = true, string Side = "right", int Offset = 0, int Scale = 200,
                       bool Match = false, int TargetFps = 60, int BitrateMbps = 18,
                       InputMode InputMode = InputMode.IndependentTouch, AppTheme Theme = AppTheme.System,
                       int SettingsVersion = 2, bool Adaptive = false)
{
    public static readonly int[] FpsOptions = VideoRate.Choices;
    public static readonly QualityPreset[] Presets = [new("Tiết kiệm",15,5), new("Văn phòng",30,12),
        new("Cân bằng",60,18), new("Chất lượng cao",60,30)];
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true,
        Converters = { new JsonStringEnumConverter() } };
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IpadMonitor");
    static readonly string File = Path.Combine(Folder, "settings.json");
    static readonly object Gate = new();
    static Settings? current;

    public static Settings Current
    {
        get { lock (Gate) return current ??= Load(); }
    }

    public static Settings Validate(Settings s) => s with
    {
        Side = s.Side is "left" or "right" or "above" or "below" ? s.Side : "right",
        Scale = Math.Clamp(s.Scale, 100, 500),
        TargetFps = FpsOptions.Contains(s.TargetFps) ? s.TargetFps : 60,
        BitrateMbps = Math.Clamp(s.BitrateMbps, 5, 100),
        InputMode = Enum.IsDefined(s.InputMode) ? s.InputMode : InputMode.ViewOnly,
        Theme = Enum.IsDefined(s.Theme) ? s.Theme : AppTheme.System,
        SettingsVersion = 2
    };

    public static Settings Parse(string json) => Validate(JsonSerializer.Deserialize<Settings>(json, JsonOptions)
        ?? throw new JsonException("Cấu hình rỗng"));

    static Settings Load()
    {
        if (!System.IO.File.Exists(File)) return new();
        try { return Parse(System.IO.File.ReadAllText(File)); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Write($"Không đọc được cấu hình: {e.GetType().Name}. Chia sẻ đã tắt để an toàn.");
            return new(Enabled: false, InputMode: InputMode.ViewOnly);
        }
    }

    public static void Change(Func<Settings, Settings> change)
    {
        lock (Gate)
        {
            var next = Validate(change(Current));
            if (next == current) return;
            current = next;
            try
            {
                Directory.CreateDirectory(Folder);
                System.IO.File.WriteAllText(File + ".new", JsonSerializer.Serialize(next, JsonOptions));
                if (System.IO.File.Exists(File))
                    System.IO.File.Replace(File + ".new", File, File + ".bak", true);
                else System.IO.File.Move(File + ".new", File);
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
