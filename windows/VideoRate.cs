using System.Text.Json.Nodes;

namespace IpadMonitor;

/// <summary>Giới hạn cấu hình truyền H.264; không đồng nghĩa với FPS đã đo.</summary>
public static class VideoRate
{
    public static readonly int[] Choices = [15, 30, 60];

    // Trong nhóm lệch tỷ lệ dưới 1%, ưu tiên nhiều điểm ảnh hơn.
    internal static (int Width,int Height)? NearestMode(IEnumerable<(int Width,int Height)> modes, int width,int height)
    {
        if (width <= 0 || height <= 0) return null;
        var fitting = modes.Distinct().Where(m => m.Width > 0 && m.Height > 0 &&
            (m.Width | m.Height) % 2 == 0 && H264Ceiling(m.Width, m.Height) > 0 &&
            m.Width <= width && m.Height <= height && (m.Width >= m.Height) == (width >= height));
        return fitting.OrderBy(m => Math.Max(Math.Log(1.01), Math.Abs(Math.Log((double)m.Width/m.Height / ((double)width/height)))))
            .ThenByDescending(m => (long)m.Width*m.Height).Select(m => ((int Width,int Height)?)m).FirstOrDefault();
    }

    // H.264 High@L5.2: tối đa 36864 macroblocks/hình và 2073600 macroblocks/giây.
    public static int H264Ceiling(int width, int height)
    {
        if (width <= 0 || height <= 0) return 0;
        long blocks = ((width + 15L) / 16) * ((height + 15L) / 16);
        return blocks > 36864 ? 0 : (int)Math.Min(120, 2073600 / blocks);
    }

    static long? Positive(JsonNode? item)
    {
        if (item is JsonValue value && value.TryGetValue<long>(out var number) && number > 0)
            return number;
        if (item is JsonValue intValue && intValue.TryGetValue<int>(out var integer) && integer > 0)
            return integer;
        return null;
    }

    /// <summary>Giới hạn từ từng capability H.264 (các entry là những lựa chọn riêng).
    /// Null = receiver cũ/không công bố; 0 = không có kích thước H.264 tương thích.</summary>
    public static int? ReceiverFps(JsonObject hello, int width, int height)
    {
        if (width <= 0 || height <= 0) return 0;
        if (hello["videoCaps"] is not JsonArray caps || caps.Count == 0)
        {
            if (Positive(hello["maxEncodeWide"]) is { } w && width > w ||
                Positive(hello["maxEncodeHigh"]) is { } h && height > h) return 0;
            return null;
        }
        int best = 0;
        bool known = false;
        foreach (var item in caps.OfType<JsonObject>())
        {
            if (item["codec"] is not JsonValue codec || !codec.TryGetValue<string>(out var name)) continue;
            known = true;
            if (!string.Equals(name, "h264", StringComparison.OrdinalIgnoreCase)) continue;
            if (Positive(item["maxWidth"]) is { } maxWidth && width > maxWidth ||
                Positive(item["maxHeight"]) is { } maxHeight && height > maxHeight) continue;
            // Khi thiết bị không công bố giới hạn, mặc định 60 FPS.
            long rate = Positive(item["maxFrameRate"]) ?? 60;
            if (Positive(item["maxPixelsPerSecond"]) is { } pixels)
                rate = Math.Min(rate, pixels / ((long)width * height));
            best = Math.Max(best, (int)Math.Min(rate, 120));
        }
        return known ? best : null;
    }

    public static int AppliedFps(int requested, int width, int height, double? refreshHz,
                                 int? receiverFps, out string? note)
    {
        int fps = Math.Max(1, requested);
        var reasons = new List<string>();
        if (fps > 60) { fps = 60; reasons.Add("giới hạn truyền 60 FPS"); }
        if (receiverFps is int limit && fps > limit)
        {
            fps = limit;
            reasons.Add($"OpenDisplay công bố tối đa {receiverFps} FPS ở độ phân giải này");
        }
        if (refreshHz is { } hz && double.IsFinite(hz) && hz > 1 && fps > Math.Round(hz))
        {
            fps = (int)Math.Round(hz);
            reasons.Add($"màn hình đang chạy {hz:F1} Hz");
        }
        var h264 = H264Ceiling(width, height);
        if (fps > h264)
        {
            fps = h264;
            reasons.Add("giới hạn macroblock H.264 High@L5.2");
        }
        note = reasons.Count == 0 ? null : string.Join("; ", reasons);
        return fps;
    }

    /// <summary>Ưu tiên mode hiện hành nếu đủ nhanh, nếu không chọn mode hợp lệ nhỏ nhất đủ,
    /// hay mode nhanh nhất có sẵn. Không tự tạo display mode.</summary>
    public static int? ChooseRefresh(IEnumerable<int> available, int requested, double? current)
    {
        var rates = available.Where(r => r > 1).Distinct().Order().ToArray();
        if (rates.Length == 0) return null;
        if (current is { } hz && hz >= requested - .5 && rates.Contains((int)Math.Round(hz)))
            return (int)Math.Round(hz);
        return rates.FirstOrDefault(r => r >= requested, rates[^1]);
    }
}

/// <summary>PTS 100ns theo thời gian monotonic, không cộng dồn sai số do chia nguyên FPS.</summary>
public static class FrameTiming
{
    public static long NominalTime(long index, int fps) =>
        checked(index / fps * 10_000_000 + index % fps * 10_000_000 / fps);
    public static long NominalDuration(long index, int fps) =>
        NominalTime(index + 1, fps) - NominalTime(index, fps);
    public static long MonotonicPts(long timestamp, long start, long frequency) =>
        checked((timestamp - start) / frequency * 10_000_000 +
            (timestamp - start) % frequency * 10_000_000 / frequency);
}

// Chỉ giảm sau ba mẫu nghẽn liên tiếp, tăng chậm sau năm mẫu tốt.
// Không suy diễn nghẽn từ FPS thấp khi nội dung tĩnh.
internal sealed class AdaptiveRate
{
    readonly int ceiling;
    public AdaptiveRate(int limit) { Current = ceiling = Math.Clamp(limit,5,100); }
    int busy, clear;
    public int Current { get; private set; }
    public int Sample(double? sendMs, double? sentFps, int fps)
    {
        if (sendMs is null || sentFps is not >= 3 || fps <= 0)
        {
            busy = clear = 0;
            return Current;
        }
        double fraction = sendMs.Value * fps / 1000;
        busy = fraction >= .45 ? busy + 1 : 0;
        clear = fraction <= .15 ? clear + 1 : 0;
        if (busy >= 3)
        {
            Current = Math.Max(Math.Max(5,ceiling/3), Current*4/5);
            busy = 0;
        }
        if (clear >= 5)
        {
            Current = Math.Min(ceiling,Current+Math.Max(1,ceiling/10));
            clear = 0;
        }
        return Current;
    }
}

/// <summary>Feed Android hardware decoders even when the desktop has not changed.
/// Full cadence during startup; a low-rate refresh thereafter avoids starving buffered output.</summary>
internal static class AndroidFrameCadence
{
    public static bool ShouldRepeat(long first, long last, long now, long frequency)
    {
        if (first == 0 || last == 0) return false;
        return now - first < 2 * frequency || now - last >= frequency / 10;
    }
}
