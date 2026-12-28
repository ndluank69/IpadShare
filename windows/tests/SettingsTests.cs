using System.Text.Json;
using IpadMonitor;

static class SettingsTests
{
    static void Check(bool condition, string name) { if (!condition) throw new Exception("Settings test failed: " + name); }
    public static void Run()
    {
        var old = Settings.Parse("""{"Enabled":false,"Side":"left","Offset":-77,"Scale":175,"Match":true}""");
        Check(!old.Enabled && old.Side == "left" && old.Offset == -77 && old.Scale == 175 && old.Match, "old layout");
        Check(old.TargetFps == 60 && old.BitrateMbps == 18 && old.InputMode == InputMode.IndependentTouch && old.SettingsVersion == 2, "migration defaults");
        Check(Settings.FpsOptions.SequenceEqual([15,30,60]), "supported rates");
        foreach (int rate in new[] {90,120})
            Check(Settings.Validate(old with {TargetFps=rate}) == (old with {TargetFps=60}), "legacy fps migration");
        var invalid = Settings.Parse("""{"TargetFps":55,"BitrateMbps":999,"Scale":10,"Side":"other","InputMode":77,"Theme":77}""");
        Check(invalid.TargetFps == 60 && invalid.BitrateMbps == 100 && invalid.Scale == 100 && invalid.Side == "right", "validation");
        Check(invalid.InputMode == InputMode.ViewOnly && invalid.Theme == AppTheme.System, "invalid safety");
        Check(Settings.Parse("""{"BitrateMbps":-1}""").BitrateMbps == 5, "minimum");
        foreach (var fps in Settings.FpsOptions)
            Check(Settings.Validate(new Settings(TargetFps: fps)).TargetFps == fps, "FPS " + fps);
        foreach (var p in Settings.Presets)
            Check(Settings.Validate(new Settings(TargetFps: p.Fps, BitrateMbps: p.Bitrate)).BitrateMbps == p.Bitrate, "preset");
        bool failed = false; try { Settings.Parse("{oops"); } catch (JsonException) { failed = true; }
        Check(failed, "broken JSON rejected");
        Console.WriteLine("Settings: PASS");
    }
}
