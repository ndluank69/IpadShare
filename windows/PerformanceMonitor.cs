using System.Diagnostics;

namespace IpadMonitor;

public sealed record PerformanceSnapshot
{
    public bool Active { get; init; }
    public int TargetFps { get; init; }
    public int? AppliedFps { get; init; }
    public int TargetBitrateMbps { get; init; }
    public double? RefreshHz { get; init; }
    public double? CaptureFps { get; init; }
    public double? EncodeFps { get; init; }
    public double? SendFps { get; init; }
    public double? ReceiverFps { get; init; }
    public double? ActualBitrateMbps { get; init; }
    public double? ReceiverBitrateMbps { get; init; }
    public double? CaptureMs { get; init; }
    public double? EncodeMs { get; init; }
    public double? SendMs { get; init; }
    public double? RoundTripMs { get; init; }
    public double? E2eP50Ms { get; init; }
    public double? E2eP95Ms { get; init; }
    public long DroppedFrames { get; init; }
    public double? DropPercent { get; init; }
    public long CoalescedFrames { get; init; }
    public long RepeatedFrames { get; init; }
    public long TotalBytes { get; init; }
    public double? CpuPercent { get; init; }
    public double? RamMb { get; init; }
    public double? GpuEncodePercent { get; init; }
    public TimeSpan ConnectedFor { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public string? EncoderName { get; init; }
    public string? FallbackNote { get; init; }
    public DateTimeOffset At { get; init; }
}

/// <summary>Đếm ở mỗi giai đoạn mà không khóa pipeline; lấy mẫu tối đa 4 Hz.
/// FPS trên màn hình tĩnh có thể bằng 0. Chỉ tính byte video đã gửi thành công;
/// không suy ra RTT/E2E từ thời gian gửi.</summary>
public sealed class PerformanceMonitor
{
    readonly object gate = new();
    readonly Func<long> clock;
    readonly long frequency;
    readonly Func<(double? CpuMs, double? RamMb)> processSample;
    readonly Queue<(long Tick, PerformanceSnapshot Value)> history = new(240);
    long captured, encoded, sent, bytes, submitted, dropped, coalesced, repeated;
    long captureUs, encodeUs, encodeTimed, sendUs;
    readonly record struct Counts(long Captured, long Encoded, long Sent, long Bytes,
        long Submitted, long Dropped, long Coalesced, long Repeated, long CaptureUs,
        long EncodeUs, long EncodeTimed, long SendUs);
    Counts previous, baseline;
    long started, last;
    double? previousCpu;
    PerformanceSnapshot current = new();
    sealed record ReceiverSample(long At, double? Fps, double? Mbps, double? P50, double? P95, double? Rtt);
    ReceiverSample? receiver;

    public PerformanceMonitor() : this(Stopwatch.GetTimestamp, Stopwatch.Frequency, MeasureProcess) { }
    internal PerformanceMonitor(Func<long> clock, long frequency,
        Func<(double? CpuMs, double? RamMb)> processSample)
    {
        this.clock = clock;
        this.frequency = frequency;
        this.processSample = processSample;
    }

    static (double? CpuMs, double? RamMb) MeasureProcess()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return (process.TotalProcessorTime.TotalMilliseconds, process.WorkingSet64 / 1048576.0);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        { return (null, null); }
    }

    public void Start(int targetFps, int bitrateMbps, int width, int height, double? refreshHz)
    {
        lock (gate)
        {
            if (!current.Active)
            {
                started = clock();
                baseline = ReadCounts();
                history.Clear();
            }
            last = clock();
            previous = ReadCounts();
            previousCpu = processSample().CpuMs;
            Volatile.Write(ref receiver, null);
            current = current with
            {
                Active = true, TargetFps = targetFps, TargetBitrateMbps = bitrateMbps,
                Width = width, Height = height, RefreshHz = refreshHz, AppliedFps = null,
                EncoderName = null, FallbackNote = null, At = DateTimeOffset.Now,
                CaptureFps = null, EncodeFps = null, SendFps = null, ActualBitrateMbps = null,
                CaptureMs = null, EncodeMs = null, SendMs = null, ReceiverFps = null,
                ReceiverBitrateMbps = null, RoundTripMs = null, E2eP50Ms = null, E2eP95Ms = null
            };
        }
    }

    public void SetApplied(int fps, string encoder, string? note)
    {
        lock (gate)
        {
            last = clock();
            previous = ReadCounts();
            previousCpu = processSample().CpuMs;
            current = current with
            {
                AppliedFps = fps, EncoderName = encoder, FallbackNote = note,
                CaptureFps = null, EncodeFps = null, SendFps = null, ActualBitrateMbps = null,
                CaptureMs = null, EncodeMs = null, SendMs = null
            };
        }
    }

    public void End()
    {
        lock (gate)
        {
            current = new() { At = DateTimeOffset.Now };
            Volatile.Write(ref receiver, null);
            history.Clear();
        }
    }

    public void Reset()
    {
        lock (gate)
        {
            last = clock();
            baseline = previous = ReadCounts();
            previousCpu = processSample().CpuMs;
            history.Clear();
            current = current with
            {
                CaptureFps = null, EncodeFps = null, SendFps = null, ActualBitrateMbps = null,
                CaptureMs = null, EncodeMs = null, SendMs = null, DroppedFrames = 0,
                DropPercent = null, CoalescedFrames = 0, RepeatedFrames = 0, TotalBytes = 0
            };
        }
    }

    static long Us(double ms) => double.IsFinite(ms) && ms >= 0 ? (long)(ms * 1000) : 0;
    static double? Value(double? value) => value is { } v && double.IsFinite(v) && v >= 0 ? value : null;

    public void RecordCapture(double durationMs, int coalescedFrames)
    {
        Interlocked.Add(ref captureUs, Us(durationMs));
        Interlocked.Add(ref coalesced, Math.Max(0, coalescedFrames));
        Interlocked.Increment(ref captured);
    }
    public void RecordSubmit(bool isRepeated)
    {
        Interlocked.Increment(ref submitted);
        if (isRepeated) Interlocked.Increment(ref repeated);
    }
    public void RecordEncode(double? durationMs)
    {
        if (Value(durationMs) is { } ms)
        {
            Interlocked.Add(ref encodeUs, Us(ms));
            Interlocked.Increment(ref encodeTimed);
        }
        Interlocked.Increment(ref encoded);
    }
    public void RecordDrop(int count = 1) => Interlocked.Add(ref dropped, Math.Max(0, count));
    public void RecordSend(int videoBytes, double durationMs)
    {
        if (videoBytes <= 0) return;
        Interlocked.Add(ref bytes, videoBytes);
        Interlocked.Add(ref sendUs, Us(durationMs));
        Interlocked.Increment(ref sent);
    }
    public void RecordReceiver(double? fps, double? mbps, double? e2e50, double? e2e95, double? rtt = null) =>
        Volatile.Write(ref receiver, new(clock(), Value(fps), Value(mbps), Value(e2e50), Value(e2e95), Value(rtt)));
    public void RecordRoundTrip(double? ms)
    {
        var before = Volatile.Read(ref receiver);
        if (before != null) Volatile.Write(ref receiver, before with { Rtt = Value(ms) });
    }

    Counts ReadCounts() => new(Interlocked.Read(ref captured), Interlocked.Read(ref encoded),
        Interlocked.Read(ref sent), Interlocked.Read(ref bytes), Interlocked.Read(ref submitted),
        Interlocked.Read(ref dropped), Interlocked.Read(ref coalesced), Interlocked.Read(ref repeated),
        Interlocked.Read(ref captureUs), Interlocked.Read(ref encodeUs), Interlocked.Read(ref encodeTimed),
        Interlocked.Read(ref sendUs));

    static double? Mean(long microseconds, long samples) => samples > 0 ? (double)microseconds / samples / 1000 : null;

    public PerformanceSnapshot Snapshot()
    {
        lock (gate)
        {
            if (!current.Active) return current;
            long now = clock();
            double elapsed = (double)(now - last) / frequency;
            if (elapsed < .25) return current;
            var count = ReadCounts();
            long captureCount = count.Captured - previous.Captured, encodeCount = count.Encoded - previous.Encoded,
                sendCount = count.Sent - previous.Sent;
            var reported = Volatile.Read(ref receiver);
            if (reported != null && (double)(now - reported.At) / frequency > 12) reported = null;
            var (cpu, ram) = processSample();
            long totalSubmitted = count.Submitted - baseline.Submitted, totalDropped = count.Dropped - baseline.Dropped;
            bool measuring = current.AppliedFps.HasValue;
            current = current with
            {
                At = DateTimeOffset.Now,
                ConnectedFor = TimeSpan.FromSeconds((double)(now - started) / frequency),
                CaptureFps = measuring ? captureCount / elapsed : null,
                EncodeFps = measuring ? encodeCount / elapsed : null,
                SendFps = measuring ? sendCount / elapsed : null,
                ActualBitrateMbps = measuring ? (count.Bytes - previous.Bytes) * 8.0 / elapsed / 1_000_000 : null,
                CaptureMs = Mean(count.CaptureUs - previous.CaptureUs, captureCount),
                EncodeMs = Mean(count.EncodeUs - previous.EncodeUs, count.EncodeTimed - previous.EncodeTimed),
                SendMs = Mean(count.SendUs - previous.SendUs, sendCount),
                ReceiverFps = reported?.Fps, ReceiverBitrateMbps = reported?.Mbps,
                RoundTripMs = reported?.Rtt, E2eP50Ms = reported?.P50, E2eP95Ms = reported?.P95,
                DroppedFrames = totalDropped, DropPercent = totalSubmitted > 0
                    ? Math.Min(100.0, 100.0 * totalDropped / totalSubmitted) : null,
                CoalescedFrames = count.Coalesced - baseline.Coalesced, RepeatedFrames = count.Repeated - baseline.Repeated,
                TotalBytes = count.Bytes - baseline.Bytes,
                CpuPercent = cpu is { } c && previousCpu is { } p
                    ? Math.Clamp((c - p) / elapsed / 1000 / Environment.ProcessorCount * 100, 0, 100) : null,
                RamMb = ram
            };
            previous = count;
            previousCpu = cpu;
            last = now;
            history.Enqueue((now, current));
            while (history.Count > 240 || (history.TryPeek(out var first) && (now - first.Tick) / (double)frequency > 60))
                history.Dequeue();
            return current;
        }
    }

    public PerformanceSnapshot[] History()
    {
        lock (gate) return history.Select(h => h.Value).ToArray();
    }
}
