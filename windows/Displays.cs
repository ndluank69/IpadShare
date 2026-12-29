using static IpadMonitor.Native;

namespace IpadMonitor;

public record Screen(string Name, Box Box, bool Primary, int Scale, string Path, double? RefreshHz = null)
{
    /// <summary>Màn hình ảo của Virtual Display Driver (mã EDID là MTT1337).</summary>
    public bool Virtual => Displays.IsVirtual(Path);
}

/// <summary>Gắn, gỡ, đặt chế độ và vị trí cho màn hình ảo. Không cần quyền quản trị.</summary>
public static unsafe class Displays
{
    const uint AllPaths = 1, ActivePaths = 2;
    static readonly int[] ScaleSteps = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];

    public static bool IsVirtual(string path) => path.Contains("#MTT1337#", StringComparison.OrdinalIgnoreCase);

    static (DisplayPath[] Paths, DisplayMode[] Modes) Query(uint flags)
    {
        for (int attempt = 0; attempt < 5; attempt++)  // cấu hình có thể đổi giữa hai lệnh
        {
            if (GetDisplayConfigBufferSizes(flags, out var pathCount, out var modeCount) != 0) break;
            var paths = new DisplayPath[pathCount];
            var modes = new DisplayMode[modeCount];
            fixed (DisplayPath* p = paths)
            fixed (DisplayMode* m = modes)
                if (QueryDisplayConfig(flags, ref pathCount, p, ref modeCount, m, 0) == 0)
                    return (paths[..(int)pathCount], modes[..(int)modeCount]);
        }
        return ([], []);
    }

    static string TargetPath(in DisplayPath path)
    {
        var name = new TargetName { Header = new() { Type = 2, Size = sizeof(TargetName), Adapter = path.TargetAdapter, Id = path.TargetId } };
        return DisplayConfigGetDeviceInfo(&name) == 0 ? new string(name.Path) : "";
    }

    static string SourceDevice(in DisplayPath path)
    {
        var name = new SourceName { Header = new() { Type = 1, Size = sizeof(SourceName), Adapter = path.SourceAdapter, Id = path.SourceId } };
        return DisplayConfigGetDeviceInfo(&name) == 0 ? new string(name.Device) : "";
    }

    /// <summary>Các màn hình đang nằm trên desktop.</summary>
    public static List<Screen> All()
    {
        var targets = new Dictionary<string, string>();
        // Khi nhân đôi, hai màn hình dùng chung một nguồn: nguồn đó là của màn hình thật.
        foreach (var path in Query(ActivePaths).Paths)
            if (TargetPath(path) is var target && !IsVirtual(target)) targets[SourceDevice(path)] = target;
            else targets.TryAdd(SourceDevice(path), target);
        var screens = new List<Screen>();
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(monitor, ref info)) return true;
            var r = info.Monitor;
            if (GetDpiForMonitor(monitor, 0, out var dpi, out _) != 0) dpi = 96;
            screens.Add(new(info.Device, new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top),
                (info.Flags & 1) != 0, (int)(dpi * 100 / 96), targets.GetValueOrDefault(info.Device, ""),
                Refresh(info.Device)));
            return true;
        }, 0);
        return screens;
    }

    public static Screen? Ipad() => All().FirstOrDefault(s => s.Virtual);

    /// <summary>Driver đã cài và đang có màn hình ảo, dù nó đã nằm trên desktop hay chưa.</summary>
    public static bool Installed() =>
        Query(AllPaths).Paths.Any(p => p.TargetAvailable != 0 && IsVirtual(TargetPath(p)));

    /// <summary>Đưa màn hình ảo lên desktop; các màn hình khác giữ nguyên.</summary>
    static void Attach()
    {
        var (paths, modes) = Query(AllPaths);
        var active = paths.Where(p => (p.Flags & 1) != 0 && !IsVirtual(TargetPath(p))).ToList();
        // Chọn nguồn chưa ai dùng, nếu không Windows sẽ nhân đôi thay vì mở rộng màn hình.
        var free = paths.Where(p => p.TargetAvailable != 0 && IsVirtual(TargetPath(p))
            && !active.Any(a => a.SourceAdapter == p.SourceAdapter && a.SourceId == p.SourceId)).ToList();
        if (free.Count == 0) throw new InvalidOperationException("Windows chưa thấy màn hình ảo");
        var added = free[0];
        added.Flags = 1;
        added.SourceMode = added.TargetMode = uint.MaxValue;
        active.Add(added);
        if (Apply(active, modes) is var error and not 0)
            throw new InvalidOperationException($"Windows không gắn được màn hình ảo (lỗi {error})");
    }

    static int Apply(List<DisplayPath> paths, DisplayMode[] modes)
    {
        fixed (DisplayPath* p = paths.ToArray())
        fixed (DisplayMode* m = modes)  // APPLY | USE_SUPPLIED | ALLOW_CHANGES | SAVE_TO_DATABASE
            return SetDisplayConfig((uint)paths.Count, p, (uint)modes.Length, m, 0x80 | 0x20 | 0x400 | 0x200);
    }

    static bool Change(string device, DevMode mode)
    {
        mode.Size = (ushort)sizeof(DevMode);
        return ChangeDisplaySettingsExW(device, &mode, 0, 0x2, 0) == 0 // CDS_TEST
            && ChangeDisplaySettingsExW(device, &mode, 0, 0x10000001, 0) == 0  // UPDATEREGISTRY | NORESET
            && ChangeDisplaySettingsExW(null, null, 0, 0, 0) == 0;
    }

    static T WaitFor<T>(Func<T?> probe, string error) where T : class
    {
        for (long end = Environment.TickCount64 + 5000; ; Thread.Sleep(50))
        {
            if (probe() is { } found) return found;
            if (Environment.TickCount64 > end) throw new InvalidOperationException(error);
        }
    }

    static bool Supports(string device, int width, int height)
    {
        var mode = new DevMode { Size = (ushort)sizeof(DevMode) };
        for (int i = 0; EnumDisplaySettingsW(device, i, &mode); i++)
            if (mode.Width == width && mode.Height == height) return true;
        return false;
    }

    static double? Refresh(string device)
    {
        var mode = new DevMode { Size = (ushort)sizeof(DevMode) };
        return EnumDisplaySettingsW(device, -1, &mode) && mode.Frequency > 1
            ? mode.Frequency : null; // ENUM_CURRENT_SETTINGS; 0 và 1 = mặc định không công bố.
    }

    static int[] RefreshModes(string device, int width, int height)
    {
        var mode = new DevMode { Size = (ushort)sizeof(DevMode) };
        var rates = new HashSet<int>();
        for (int i = 0; EnumDisplaySettingsW(device, i, &mode); i++)
            if (mode.Width == width && mode.Height == height && mode.Frequency > 1)
                rates.Add((int)mode.Frequency);
        return rates.Order().ToArray();
    }

    /// <summary>
    /// Gắn màn hình ảo nếu chưa có, rồi đặt kích thước, chỗ và tỉ lệ đã nhớ. Kích thước là của
    /// panel iPad, hoặc nhỏ hơn khi khớp cỡ với laptop.
    /// </summary>
    public static Screen Arrange(int width, int height, Settings place, int targetFps, System.Text.Json.Nodes.JsonObject hello)
    {
        if (Ipad() == null) Attach();
        var ipad = WaitFor(Ipad, "màn hình ảo không xuất hiện");
        if (ipad.Primary) return ipad;  // laptop đang tắt màn hình: màn hình chính không dời được
        var rest = All().Where(s => s.Name != ipad.Name).ToList();
        bool Compatible(int w, int h) => VideoRate.ReceiverFps(hello, w, h) != 0 && VideoRate.H264Ceiling(w,h) > 0;
        int scale = place.Scale;
        if (place.Match && rest.Find(s => s.Primary) is { } laptop)
        {
            var (w, h) = Placement.MatchedSize(width, height, laptop.Scale);
            if (Compatible(w,h) && Supports(ipad.Name, w, h)) (width, height, scale) = (w, h, laptop.Scale);
            else Log.Write($"Không có mode khớp cỡ {w}x{h}, giữ tỷ lệ đã lưu.");
        }
        if (!Compatible(width,height) || !Supports(ipad.Name, width, height))
        {
            var mode = new DevMode { Size = (ushort)sizeof(DevMode) };
            var modes = new List<(int Width,int Height)>();
            for (int i = 0; EnumDisplaySettingsW(ipad.Name,i,&mode); i++)
                if (mode.Width > 0 && mode.Height > 0) modes.Add(((int)mode.Width,(int)mode.Height));
            var nearest = VideoRate.NearestMode(modes.Where(m => Compatible(m.Width,m.Height)), width,height)
                ?? throw new InvalidOperationException($"Không có độ phân giải màn hình ảo phù hợp với {width}x{height}.");
            Log.Write($"Màn hình ảo: dùng mode {nearest.Width}x{nearest.Height} thay cho {width}x{height}.");
            (width,height) = nearest;
        }
        var others = Placement.Bounds(rest.Select(s => s.Box));
        var (x, y) = Placement.Position(others, width, height, place.Side, place.Offset);
        var rates = RefreshModes(ipad.Name, width, height);
        // Capture có thể chạy thấp hơn refresh; giữ mode 60 Hz hoặc mode hiện hành nếu phù hợp.
        int? rate = VideoRate.ChooseRefresh(rates, Math.Max(60, targetFps), ipad.RefreshHz);
        bool ChangeVirtual(int? hz) => Change(ipad.Name, new()
        {
            Fields = 0x180020u | (hz.HasValue ? 0x400000u : 0u),
            X = x, Y = y, Width = (uint)width, Height = (uint)height, Frequency = (uint)(hz ?? 0)
        });
        if (ipad.Box != new Box(x, y, width, height) || rate is { } chosen && Math.Abs((ipad.RefreshHz ?? 0) - chosen) > .5)
        {
            if (!ChangeVirtual(rate))
            {
                int? fallback = VideoRate.ChooseRefresh(rates.Where(r => r <= 60), 60, ipad.RefreshHz);
                if (fallback == rate || !ChangeVirtual(fallback))
                    throw new InvalidOperationException(
                        $"màn hình ảo không có mode {width}x{height} khả dụng. Hãy kiểm tra driver.");
                Log.Write($"Windows không kích hoạt được {rate} Hz; đã thử mode dự phòng {fallback?.ToString() ?? "mặc định"}.");
            }
        }
        ipad = WaitFor(() => Ipad() is { } now && now.Box.Width == width && now.Box.Height == height ? now : null,
            $"màn hình ảo không đổi được sang {width}x{height}");
        if (ipad.Scale != scale)
        {
            SetScale(ipad.Name, scale);
            for (int i = 0; i < 20 && Ipad()?.Scale != scale; i++) Thread.Sleep(50);
        }
        return Ipad() ?? ipad;
    }

    /// <summary>Gỡ khỏi desktop; cửa sổ trên đó chuyển về các màn hình còn lại.</summary>
    public static void Detach()
    {
        var (paths, modes) = Query(ActivePaths);
        var others = paths.Where(p => !IsVirtual(TargetPath(p))).ToList();
        // Không gỡ khi nó là màn hình duy nhất, nếu không người dùng chẳng còn thấy gì.
        if (others.Count == 0 || others.Count == paths.Length) return;
        if (Apply(others, modes) is var error and not 0) Log.Write($"Không gỡ được màn hình ảo (lỗi {error}).");
    }

    /// <summary>
    /// Đổi Scale như trong Settings. Windows không công bố lệnh này (loại -3 và -4), nhưng chính
    /// Settings dùng nó; hỏng thì chỉ là cỡ chữ chưa đúng, người dùng tự chỉnh được.
    /// </summary>
    static void SetScale(string device, int percent)
    {
        foreach (var path in Query(ActivePaths).Paths)
        {
            if (SourceDevice(path) != device) continue;
            var info = new ScaleInfo { Header = new() { Type = -3, Size = sizeof(ScaleInfo), Adapter = path.SourceAdapter, Id = path.SourceId } };
            if (DisplayConfigGetDeviceInfo(&info) != 0) return;
            int recommended = -info.Minimum;
            int step = Math.Min(Math.Max(0, Array.FindLastIndex(ScaleSteps, s => s <= percent)), recommended + info.Maximum);
            var change = new ScaleChange { Header = new() { Type = -4, Size = sizeof(ScaleChange), Adapter = path.SourceAdapter, Id = path.SourceId }, Relative = step - recommended };
            if (DisplayConfigSetDeviceInfo(&change) != 0) Log.Write($"Không đặt được tỉ lệ {percent}%.");
            return;
        }
    }
}
