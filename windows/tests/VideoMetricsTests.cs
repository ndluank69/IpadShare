using System.Text.Json.Nodes;
using IpadMonitor;

static class VideoMetricsTests
{
    static void Assert(bool condition, string name)
    {
        if (!condition) throw new Exception("VideoMetrics: " + name);
    }
    static bool Near(double? actual, double expected) => actual is { } value && Math.Abs(value - expected) < .001;

    public static void Run()
    {
        foreach (int fps in VideoRate.Choices)
        {
            long total = 0;
            for (int i = 0; i < fps * 10; i++) total += FrameTiming.NominalDuration(i, fps);
            Assert(total == 100_000_000, $"PTS duration không trôi ở {fps} FPS");
        }
        Assert(FrameTiming.MonotonicPts(1125, 1000, 1000) == 1_250_000, "QPC -> PTS");
        Assert(VideoRate.H264Ceiling(2556, 1178) == 120, "macroblock 2556x1178");
        Assert(VideoRate.H264Ceiling(2732, 2048) == 94, "macroblock 2732x2048");
        Assert(VideoRate.H264Ceiling(8192, 8192) == 0, "raster vượt L5.2");
        Assert(VideoRate.ChooseRefresh([60, 90, 120], 90, 60) == 90, "select 90 Hz");
        Assert(VideoRate.ChooseRefresh([60], 120, 60) == 60, "driver chỉ 60 Hz");
        Assert(VideoRate.ChooseRefresh([60, 120], 30, 120) == 120, "giữ refresh hiện hành đủ nhanh");
        Assert(VideoRate.ChooseRefresh([], 120, null) == null, "không tự tạo mode");
        Assert(VideoRate.ReceiverFps(new(), 1920, 1080) == null, "receiver legacy");
        Assert(VideoRate.ReceiverFps(new() { ["maxEncodeWide"] = 1920 }, 2560, 1440) == 0, "legacy raster ceiling");
        var hello = JsonNode.Parse("""
            {"videoCaps":[
            {"codec":"h264","maxWidth":1920,"maxHeight":1080,"maxFrameRate":120},
            {"codec":"h264","maxWidth":2560,"maxHeight":1440,"maxFrameRate":60},
            {"codec":"hevc","maxFrameRate":240}]}
            """)!.AsObject();
        Assert(VideoRate.ReceiverFps(hello, 2560, 1440) == 60, "không trộn capability");
        Assert(VideoRate.ReceiverFps(hello, 1920, 1080) == 120, "nhận đúng entry");
        var budget = JsonNode.Parse("""{"videoCaps":[{"codec":"h264","maxFrameRate":120,"maxPixelsPerSecond":124416000}]}""")!.AsObject();
        Assert(VideoRate.ReceiverFps(budget, 1920, 1080) == 60, "pixel budget");
        Assert(VideoRate.AppliedFps(120, 1920, 1080, 60, 120, out var note) == 60 && note != null, "giới hạn refresh");
        Assert(VideoRate.AppliedFps(120, 1920, 1080, 120, null, out note) == 60 && note != null, "không giả receiver");
        Assert(VideoRate.AppliedFps(120, 1920, 1080, 120, 120, out note) == 60 && note != null, "Giới hạn 60 kể cả khi thiết bị báo 120");

        var rate = new AdaptiveRate(18);
        for(int i=0;i<10;i++) Assert(rate.Sample(20,0,60)==18,"static");
        Assert(rate.Sample(10,55,60)==18 && rate.Sample(10,55,60)==18 && rate.Sample(10,55,60)==14,"congestion");
        for(int i=0;i<100;i++) rate.Sample(14,30,60);
        Assert(rate.Current==6,"floor");
        for(int i=0;i<100;i++) rate.Sample(1,50,60);
        Assert(rate.Current==18,"recovery");
        Assert(VideoRate.NearestMode([(1080,2400),(820,1180),(2360,1640)],1080,2400)==(1080,2400),"android native");
        Assert(VideoRate.NearestMode([(820,1180),(1024,1366),(1180,820)],1080,2400)==(820,1180),"android portrait fallback");
        Assert(VideoRate.NearestMode([(2360,1640)],1080,2400)==null,"avoid oversized");
        (int Width,int Height)[] phones = [(736,1596),(1178,2556),(2556,1178),(1596,736),(1290,2795)];
        Assert(VideoRate.NearestMode(phones,1290,2796)==(1178,2556),"14 Pro Max portrait");
        Assert(VideoRate.NearestMode(phones,2796,1290)==(2556,1178),"14 Pro Max landscape");
        Assert(VideoRate.NearestMode(phones.Append((1290,2796)),1290,2796)==(1290,2796),"Pro Max native");
        Assert(VideoRate.NearestMode(phones,1178,2556)==(1178,2556),"14 Pro unchanged");
        Assert(AndroidUsb.TransportId("List of devices attached\nabc device product:x transport_id:7\nxyz unauthorized transport_id:8","abc")=="7","adb transport");
        Assert(AndroidUsb.TransportId("abc unauthorized transport_id:7","abc")==null,"adb unauthorized");
        Assert(AndroidUsb.Fingerprint("abc")!=AndroidUsb.Fingerprint("ABC"),"serial fingerprint exact");
        long tick = 0;
        var metrics = new PerformanceMonitor(() => tick, 1000, () => (tick / 4.0, 123.0));
        metrics.Start(120, 45, 1920, 1080, 60);
        metrics.SetApplied(60, "encoder-test", "driver 60 Hz");
        Assert(metrics.Snapshot().CaptureFps == null, "chưa có sample");
        for (int i = 0; i < 15; i++)
        {
            metrics.RecordCapture(2, 1);
            metrics.RecordSubmit(false);
            metrics.RecordEncode(4);
            metrics.RecordSend(25000, 1);
        }
        metrics.RecordReceiver(28, 5.7, 13, 22, 4);
        tick += 500;
        var s = metrics.Snapshot();
        Assert(s.Active && s.TargetFps == 120 && s.AppliedFps == 60 && s.TargetBitrateMbps == 45, "requested/applied");
        Assert(Near(s.CaptureFps, 30) && Near(s.EncodeFps, 30) && Near(s.SendFps, 30), "FPS thời gian thực");
        Assert(Near(s.ActualBitrateMbps, 6) && s.TotalBytes == 375000, "bitrate payload");
        Assert(Near(s.CaptureMs, 2) && Near(s.EncodeMs, 4) && Near(s.SendMs, 1), "stage timings");
        Assert(s.CoalescedFrames == 15 && s.DroppedFrames == 0 && Near(s.DropPercent, 0), "phân biệt coalesced/drop");
        Assert(Near(s.ReceiverFps, 28) && Near(s.E2eP50Ms, 13) && Near(s.E2eP95Ms, 22) && Near(s.RoundTripMs, 4), "receiver report");
        Assert(s.GpuEncodePercent == null && Near(s.RamMb, 123), "GPU không đo giả");
        metrics.RecordSubmit(true);
        metrics.RecordDrop();
        tick += 500;
        s = metrics.Snapshot();
        Assert(Near(s.CaptureFps, 0) && s.CaptureMs == null && s.SendMs == null, "màn hình tĩnh");
        Assert(s.RepeatedFrames == 1 && s.DroppedFrames == 1 && Near(s.DropPercent, 6.25), "drop thực");
        tick += 13000;
        Assert(metrics.Snapshot().ReceiverFps == null, "không hiển thị stats cũ");
        for (int i = 0; i < 500; i++) { tick += 250; metrics.Snapshot(); }
        Assert(metrics.History().Length == 240, "ring buffer 60 s");
        metrics.Reset();
        Assert(metrics.History().Length == 0 && metrics.Snapshot().TotalBytes == 0, "reset");
        tick += 250;
        Assert(metrics.Snapshot().ConnectedFor.TotalSeconds > 100, "reset không làm mất uptime");
        metrics.End();
        Assert(!metrics.Snapshot().Active && metrics.Snapshot().SendFps == null, "ngắt kết nối");
        Console.WriteLine("OK VideoMetricsTests (timing, limits, metrics, history)");
    }
}
