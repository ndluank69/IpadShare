using System.Diagnostics;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace IpadMonitor;

/// <summary>Chụp một màn hình, nén H.264 bằng GPU rồi giao từng khung cho <c>send</c>.</summary>
public sealed class Video : IDisposable
{
    public const int Fps = 60;
    const int GiveUpMs = 8000;

    readonly string display;
    readonly int width, height, targetFps, bitrateMbps;
    readonly bool androidReceiver;
    readonly double? refreshHz;
    readonly int? receiverFps;
    readonly PerformanceMonitor metrics;
    readonly Action<int, string?> configured;
    readonly Action<double, byte[]> send;
    readonly Action<string> fail;
    readonly Action<string>? recover;
    readonly Thread thread;
    volatile bool stopping, pointerDrawn;
    int keyframe;
    public volatile string AdaptiveStatus = "Đang đo tốc độ gửi";
    int captured, sent;

    /// <param name="send">Nhận (giờ chụp tính bằng ms, khung Annex B); gọi từ luồng của bộ nén.</param>
    /// <param name="fail">Báo lỗi không tự khắc phục được.</param>
    public Video(string display, int width, int height, int targetFps, int bitrateMbps,
                 double? refreshHz, int? receiverFps, PerformanceMonitor metrics,
                 Action<int, string?> configured, Action<double, byte[]> send, Action<string> fail, Action<string>? recover = null, bool androidReceiver = false)
    {
        (this.display, this.width, this.height, this.send, this.fail) = (display, width, height, send, fail);
        (this.targetFps, this.bitrateMbps, this.refreshHz, this.receiverFps) = (targetFps, bitrateMbps, refreshHz, receiverFps);
        (this.metrics, this.configured) = (metrics, configured);
        this.recover = recover;
        this.androidReceiver = androidReceiver;
        metrics.Start(targetFps, bitrateMbps, width, height, refreshHz);
        thread = new Thread(Run) { IsBackground = true, Name = "video", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    public void ForceKeyframe() => Interlocked.Exchange(ref keyframe, 1);

    /// <summary>
    /// Windows đang vẽ con trỏ thẳng vào hình (khi kéo cửa sổ chẳng hạn), nên đừng gửi con trỏ
    /// riêng nữa, nếu không iPad hiện hai con trỏ.
    /// </summary>
    public bool PointerDrawn => pointerDrawn;

    /// <summary>Số khung chụp được và đã gửi từ lần hỏi trước.</summary>
    public (int Captured, int Sent) TakeCounts() =>
        (Interlocked.Exchange(ref captured, 0), Interlocked.Exchange(ref sent, 0));

    public void Dispose()
    {
        stopping = true;
        thread.Join();
    }

    public static double NowMs() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds;

    void Run()
    {
        int fps = VideoRate.AppliedFps(targetFps, width, height, refreshHz, receiverFps, out string? note);
        if (fps <= 0)
        {
            fail($"OpenDisplay hoặc H.264 không hỗ trợ {width}x{height}; kiểm tra độ phân giải.");
            return;
        }
        long failingSince = 0;
        while (!stopping)
        {
            try
            {
                Stream(fps, note, () => Interlocked.Exchange(ref failingSince, 0));
            }
            catch (Exception e) when (e is SharpGenException or InvalidOperationException)
            {
                // Khóa máy hoặc hộp thoại UAC: Windows cấm chụp. Cứ chờ, iPad giữ nguyên kết nối.
                bool denied = (e as SharpGenException)?.ResultCode == Result.AccessDenied;
                long since = Interlocked.Read(ref failingSince);
                if (since == 0 && !stopping) recover?.Invoke("Đang thử khôi phục luồng hình ảnh.");
                if (since == 0) Log.Write($"Tạm mất hình, dựng lại: {e.Message}");
                if (since == 0 || denied) Interlocked.Exchange(ref failingSince, Environment.TickCount64);
                if (Environment.TickCount64 - Interlocked.Read(ref failingSince) > GiveUpMs)
                {
                    fail($"lỗi video: {e.Message}");
                    return;
                }
                if (!stopping) Thread.Sleep(200);
            }
            catch (Exception e)
            {
                if (!stopping) { Log.Write($"Lỗi không dự kiến trong video: {e.GetType().Name}"); fail("Pipeline video gặp lỗi: " + e.GetType().Name); }
                return;
            }
        }
    }

    /// <summary>Chạy tới khi bị dừng hoặc Windows thu hồi quyền chụp (đổi chế độ, khóa máy...).</summary>
    void Stream(int fps, string? note, Action healthy)
    {
        using var output = FindOutput(display, out var adapter);
        using var _ = adapter;
        D3D11.D3D11CreateDevice(adapter, DriverType.Unknown,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            [FeatureLevel.Level_11_0], out ID3D11Device? created).CheckError();
        using var device = created!;
        using var context = device.ImmediateContext;
        using (var threads = device.QueryInterface<ID3D11Multithread>())
            threads.SetMultithreadProtected(true);  // Media Foundation dùng chung thiết bị từ luồng khác
        using var duplication = output.DuplicateOutput(device);
        int startupTrace = 0;
        using var encoder = new Encoder(device, adapter.Description1.Luid, width, height, fps, bitrateMbps, metrics, (stamp, frame) =>
        {
            if (androidReceiver && startupTrace++ < 24) Log.Write($"Android H264 #{startupTrace}: {H264.Describe(frame)} ({frame.Length} bytes)");
            send(stamp, frame);
            Interlocked.Increment(ref sent);
            healthy();
        });

        Converter? converter = null;
        ID3D11Texture2D? latest = null;
        try
        {
            metrics.SetApplied(fps, encoder.Name, note);
            configured(fps, note); // streamConfig phải đi trước khung đầu tiên.
            var adaptive = Settings.Current.Adaptive ? new AdaptiveRate(bitrateMbps) : null;
            long sampleAt = Environment.TickCount64 + 1000;
            AdaptiveStatus = $"Mục tiêu bộ nén {bitrateMbps} Mbps";
            long firstSubmit = 0, nextSlot = 0, lastSubmit = 0;
            bool hadCapture = false;
            ForceKeyframe();
            pointerDrawn = false;
            while (!stopping)
            {
                encoder.ThrowIfFailed();
                // Chỉ chờ hình mới khi bộ nén đã rảnh. AcquireNextFrame giữ khóa của thiết bị trong
                // lúc chờ, nên gọi sớm hơn sẽ chặn chính bộ nén (thêm 100 ms khi hình ít đổi).
                // Máy chậm thì Windows tự gộp các hình bị lỡ TRƯỚC khi nén, nên độ trễ không dồn lại.
                if (!encoder.WaitForSlot(50)) continue;
                if (adaptive != null && Environment.TickCount64 >= sampleAt)
                {
                    sampleAt = Environment.TickCount64 + 1000;
                    var snapshot = metrics.Snapshot();
                    int previous = adaptive.Current;
                    int rate = adaptive.Sample(snapshot.SendMs, snapshot.SendFps, fps);
                    if (rate != previous)
                    {
                        if (encoder.TryRate(rate)) AdaptiveStatus = $"Mục tiêu bộ nén {rate} Mbps";
                        else
                        {
                            AdaptiveStatus = $"Bộ nén từ chối đổi bitrate. Mục tiêu trước đó {previous} Mbps";
                            adaptive = null;
                        }
                    }
                }
                if (nextSlot != 0)
                {
                    long remain = nextSlot - Stopwatch.GetTimestamp();
                    if (remain > 0)
                    {
                        Thread.Sleep(Math.Max(1, (int)Math.Ceiling(remain * 1000.0 / Stopwatch.Frequency)));
                        continue;
                    }
                }
                bool dirty = false;
                double stamp = 0;
                var result = duplication.AcquireNextFrame(Volatile.Read(ref keyframe) != 0 && latest != null ? 0u : 10u, out var info, out var resource);
                if (result.Success)
                {
                    long acquiredAt = Stopwatch.GetTimestamp();
                    try
                    {
                        if (info.LastMouseUpdateTime != 0) pointerDrawn = !info.PointerPosition.Visible;
                        // LastPresentTime bằng 0: chỉ con trỏ di chuyển, hình không đổi.
                        if (info.LastPresentTime != 0 || latest == null)
                        {
                            using var texture = resource!.QueryInterface<ID3D11Texture2D>();
                            var size = texture.Description;
                            if (latest == null || latest.Description.Width != size.Width
                                || latest.Description.Height != size.Height)
                            {
                                converter?.Dispose();
                                latest?.Dispose();
                                converter = null;
                                latest = null;
                                latest = device.CreateTexture2D(new Texture2DDescription(
                                    Format.B8G8R8A8_UNorm, size.Width, size.Height, 1, 1,
                                    BindFlags.RenderTarget | BindFlags.ShaderResource));
                                converter = new Converter(device, context, latest, width, height, fps);
                            }
                            context.CopyResource(latest, texture);
                            // Một lần copy thực = một khung capture; DXGI có thể gộp nhiều lần cập nhật.
                            int skipped = hadCapture ? (int)Math.Min(int.MaxValue, Math.Max(1u, info.AccumulatedFrames) - 1u) : 0;
                            metrics.RecordCapture(Stopwatch.GetElapsedTime(acquiredAt).TotalMilliseconds, skipped);
                            hadCapture = true;
                            Interlocked.Increment(ref captured);
                            dirty = true;
                            double age = info.LastPresentTime == 0 ? 0
                                : Stopwatch.GetElapsedTime(info.LastPresentTime).TotalMilliseconds;
                            stamp = NowMs() - Math.Max(0, age);
                        }
                    }
                    finally
                    {
                        resource?.Dispose();
                        duplication.ReleaseFrame();
                    }
                }
                else if (result != Vortice.DXGI.ResultCode.WaitTimeout) result.CheckError();

                if (latest == null) continue;
                bool force = Interlocked.Exchange(ref keyframe, 0) != 0;
                bool androidRefresh = androidReceiver && AndroidFrameCadence.ShouldRepeat(firstSubmit, lastSubmit, Stopwatch.GetTimestamp(), Stopwatch.Frequency);
                if (!dirty && !force && !androidRefresh) continue; // ping đảm nhiệm liveness; không nhân bản hình tĩnh.
                if (!dirty) stamp = NowMs(); // yêu cầu keyframe trên hình hiện có.
                encoder.Submit(converter!.Convert(), stamp, force, !dirty);
                long now = Stopwatch.GetTimestamp();
                lastSubmit = now;
                if (firstSubmit == 0) firstSubmit = now;
                // Deadline tuyệt đối theo QPC; sau nghẽn bỏ các slot đã quá hạn chứ không gửi bù.
                long elapsed = now - firstSubmit;
                long slot = (long)Math.Floor(elapsed * (double)fps / Stopwatch.Frequency) + 1;
                nextSlot = firstSubmit + (long)Math.Ceiling(slot * (double)Stopwatch.Frequency / fps);
            }
        }
        finally
        {
            encoder.Dispose();  // trước các texture mà nó có thể còn đang đọc
            converter?.Dispose();
            latest?.Dispose();
        }
    }

    static IDXGIOutput1 FindOutput(string display, out IDXGIAdapter1 adapter)
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out var candidate).Success; a++)
        {
            for (uint o = 0; candidate!.EnumOutputs(o, out var output).Success; o++)
                using (output)
                    if (output!.Description.DeviceName.TrimEnd('\0') == display)
                    {
                        adapter = candidate;
                        return output.QueryInterface<IDXGIOutput1>();
                    }
            candidate.Dispose();
        }
        throw new InvalidOperationException($"không thấy màn hình {display}");
    }
}

/// <summary>Đổi BGRA sang NV12 (BT.709, dải hẹp) và co giãn nếu cần, tất cả trên GPU.</summary>
sealed class Converter : IDisposable
{
    const int Ring = 4;  // bộ nén có thể còn đọc hình trước khi hình sau được ghi
    readonly ID3D11VideoContext context;
    readonly ID3D11VideoProcessorEnumerator enumerator;
    readonly ID3D11VideoProcessor processor;
    readonly ID3D11VideoProcessorInputView input;
    readonly (ID3D11Texture2D Texture, ID3D11VideoProcessorOutputView View)[] outputs;
    int next;

    public Converter(ID3D11Device device, ID3D11DeviceContext deviceContext, ID3D11Texture2D source,
                     int width, int height, int fps)
    {
        using var video = device.QueryInterface<ID3D11VideoDevice>();
        context = deviceContext.QueryInterface<ID3D11VideoContext>();
        var from = source.Description;
        enumerator = video.CreateVideoProcessorEnumerator(new VideoProcessorContentDescription
        {
            InputFrameFormat = VideoFrameFormat.Progressive,
            InputFrameRate = new((uint)fps, 1), OutputFrameRate = new((uint)fps, 1),
            InputWidth = from.Width, InputHeight = from.Height,
            OutputWidth = (uint)width, OutputHeight = (uint)height,
            Usage = VideoUsage.OptimalSpeed,
        });
        processor = video.CreateVideoProcessor(enumerator, 0);
        context.VideoProcessorSetStreamColorSpace(processor, 0, new VideoProcessorColorSpace());
        context.VideoProcessorSetOutputColorSpace(processor,
            new VideoProcessorColorSpace { YCbCr_Matrix = 1, Nominal_Range = 1 });
        context.VideoProcessorSetStreamFrameFormat(processor, 0, VideoFrameFormat.Progressive);
        // Trình điều khiển hay tự "làm đẹp" video; chữ trên màn hình cần giữ nguyên.
        context.VideoProcessorSetStreamAutoProcessingMode(processor, 0, false);
        input = video.CreateVideoProcessorInputView(source, enumerator, new VideoProcessorInputViewDescription
        { ViewDimension = VideoProcessorInputViewDimension.Texture2D });
        outputs = new (ID3D11Texture2D, ID3D11VideoProcessorOutputView)[Ring];
        for (int i = 0; i < Ring; i++)
        {
            var texture = device.CreateTexture2D(new Texture2DDescription(Format.NV12, (uint)width, (uint)height,
                1, 1, BindFlags.RenderTarget | BindFlags.VideoEncoder));
            outputs[i] = (texture, video.CreateVideoProcessorOutputView(texture, enumerator,
                new VideoProcessorOutputViewDescription { ViewDimension = VideoProcessorOutputViewDimension.Texture2D }));
        }
    }

    public ID3D11Texture2D Convert()
    {
        var (texture, view) = outputs[next];
        next = (next + 1) % Ring;
        context.VideoProcessorBlt(processor, view, 0, 1,
            [new VideoProcessorStream { Enable = true, InputSurface = input }]).CheckError();
        return texture;
    }

    public void Dispose()
    {
        foreach (var (texture, view) in outputs)
        {
            view.Dispose();
            texture.Dispose();
        }
        input.Dispose();
        processor.Dispose();
        enumerator.Dispose();
        context.Dispose();
    }
}

/// <summary>Bộ nén H.264 phần cứng của Media Foundation, chạy bất đồng bộ.</summary>
sealed unsafe class Encoder : IDisposable
{
    const int StuckMs = 3000;
    static readonly Guid AdapterLuid = new("1d39518c-e220-4da8-a07f-ba172552d6b1");
    static readonly Guid CodecApi = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    static readonly Guid RateControl = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    static readonly Guid MeanBitrate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    static readonly Guid MaxBitrate = new("9651eae4-39b9-4ebf-85ef-d7f444ec7465");
    static readonly Guid BFrames = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    static readonly Guid GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    static readonly Guid ForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");

    readonly IMFTransform transform;
    readonly IMFMediaEventGenerator events;
    readonly IMFDXGIDeviceManager manager;
    readonly IMFShutdown? shutdown;
    readonly Action<double, byte[]> output;
    readonly PerformanceMonitor metrics;
    readonly int fps;
    readonly uint bitrate;
    readonly Thread thread;
    readonly object gate = new();
    sealed record Pending(double Stamp, long Start, long Pts);
    Pending? pending;
    bool sending;
    readonly bool providesSamples;
    readonly int outputSize;
    IntPtr codec;
    byte[] header = [];
    int wanted;          // số khung bộ nén đang xin
    long firstSubmit = -1, index, lastPts = -1;
    volatile bool closed;
    volatile string? error;

    public string Name { get; private set; } = "";

    static Encoder() => MediaFactory.MFStartup(false).CheckError();

    public Encoder(ID3D11Device device, Vortice.Luid luid, int width, int height, int fps, int bitrateMbps,
                   PerformanceMonitor metrics, Action<double, byte[]> output)
    {
        this.output = output;
        this.metrics = metrics;
        this.fps = fps;
        bitrate = checked((uint)Math.Clamp(bitrateMbps, 5, 100) * 1_000_000u);
        manager = MediaFactory.MFCreateDXGIDeviceManager();
        IMFTransform? created = null;
        IMFMediaEventGenerator? generator = null;
        IMFShutdown? stopper = null;
        try
        {
            manager.ResetDevice(device).CheckError();
            transform = created = Activate(luid, width, height);
            events = generator = transform.QueryInterface<IMFMediaEventGenerator>();
            shutdown = stopper = transform.QueryInterfaceOrNull<IMFShutdown>();
            var info = transform.GetOutputStreamInfo(0);
            providesSamples = (info.Flags & 0x300) != 0; // PROVIDES_SAMPLES | CAN_PROVIDE_SAMPLES
            outputSize = Math.Max(info.Size, width * height * 3 / 2);
            transform.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, 0);
            transform.ProcessMessage(TMessageType.MessageNotifyStartOfStream, 0);
            thread = new Thread(Pump) { IsBackground = true, Name = "encoder", Priority = ThreadPriority.AboveNormal };
            thread.Start();
        }
        catch
        {
            stopper?.Dispose();
            generator?.Dispose();
            ReleaseCodec();
            created?.Dispose();
            manager.Dispose();
            throw;
        }
    }

    IMFTransform Activate(Vortice.Luid luid, int width, int height)
    {
        using var attributes = MediaFactory.MFCreateAttributes(1);
        attributes.SetBlob(AdapterLuid, new Span<byte>(&luid, sizeof(Vortice.Luid))).CheckError();
        MediaFactory.MFTEnum2(TransformCategoryGuids.VideoEncoder,
            (uint)(EnumFlag.EnumFlagHardware | EnumFlag.EnumFlagSortandfilter),
            new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.NV12 },
            new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = VideoFormatGuids.H264 },
            attributes, out var array, out var count);
        var candidates = Enumerable.Range(0, (int)count)
            .Select(i => new IMFActivate(Marshal.ReadIntPtr(array, i * IntPtr.Size))).ToList();
        Marshal.FreeCoTaskMem(array);
        IMFTransform? chosen = null;
        string reason = "card đồ họa không có bộ nén H.264";
        foreach (var candidate in candidates)
            using (candidate)
            {
                if (chosen != null) continue;
                try
                {
                    var name = candidate.GetAllocatedString(TransformAttributeKeys.MftFriendlyNameAttribute);
                    chosen = Configure(candidate.ActivateObject<IMFTransform>(), width, height);
                    Name = name ?? "H.264 hardware MFT";
                    Log.Write($"Bộ nén: {name}, {width}x{height}, {fps} FPS, {bitrate / 1_000_000} Mbps");
                }
                catch (SharpGenException e)
                {
                    reason = $"bộ nén không nhận {width}x{height} @ {fps} FPS: {e.Message}";
                    candidate.ShutdownObject();
                }
            }
        return chosen ?? throw new InvalidOperationException(reason);
    }

    IMFTransform Configure(IMFTransform candidate, int width, int height)
    {
        try
        {
            using (var attributes = candidate.Attributes)
                attributes.Set(TransformAttributeKeys.TransformAsyncUnlock, 1u).CheckError();
            candidate.ProcessMessage(TMessageType.MessageSetD3DManager, (UIntPtr)(nint)manager.NativePointer);
            codec = candidate.QueryInterfaceOrNull(CodecApi);
            SetCodec(LowLatency, true);    // nếu không, bộ nén giữ lại vài khung
            SetCodec(RateControl, 1u);     // VBR có trần
            SetCodec(MeanBitrate, bitrate);
            SetCodec(MaxBitrate, bitrate * 2);
            SetCodec(BFrames, 0u);
            SetCodec(GopSize, (uint)fps * 2); // keyframe định kỳ + yêu cầu của receiver.
            using var to = MediaType(VideoFormatGuids.H264, width, height);
            to.Set(MediaTypeAttributeKeys.AvgBitrate, bitrate).CheckError();
            to.Set(MediaTypeAttributeKeys.Mpeg2Profile, 100u).CheckError();  // High
            candidate.SetOutputType(0, to, 0);
            using var from = MediaType(VideoFormatGuids.NV12, width, height);
            candidate.SetInputType(0, from, 0);
            return candidate;
        }
        catch
        {
            ReleaseCodec();
            candidate.Dispose();
            throw;
        }
    }

    IMFMediaType MediaType(Guid format, int width, int height)
    {
        var type = MediaFactory.MFCreateMediaType();
        type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
        type.Set(MediaTypeAttributeKeys.Subtype, format).CheckError();
        type.Set(MediaTypeAttributeKeys.FrameSize, (ulong)width << 32 | (uint)height).CheckError();
        type.Set(MediaTypeAttributeKeys.FrameRate, (ulong)fps << 32 | 1).CheckError();
        type.Set(MediaTypeAttributeKeys.PixelAspectRatio, 1UL << 32 | 1).CheckError();
        type.Set(MediaTypeAttributeKeys.InterlaceMode, 2u).CheckError();      // progressive
        type.Set(MediaTypeAttributeKeys.VideoPrimaries, 2u).CheckError();     // BT.709
        type.Set(MediaTypeAttributeKeys.TransferFunction, 5u).CheckError();   // BT.709
        type.Set(MediaTypeAttributeKeys.YuvMatrix, 1u).CheckError();          // BT.709
        type.Set(MediaTypeAttributeKeys.VideoNominalRange, 2u).CheckError();  // 16-235
        return type;
    }

    /// <summary>ICodecAPI::SetValue; thư viện không bọc sẵn giao diện này.</summary>
    public bool TryRate(int mbps) => SetCodec(MeanBitrate, checked((uint)mbps * 1_000_000u));

    bool SetCodec(Guid key, object value)
    {
        if (codec == 0) return false;
        long* variant = stackalloc long[3] { 0, 0, 0 };
        (*(ushort*)variant, variant[1]) = value is uint number ? ((ushort)19, number) : ((ushort)11, 0xFFFF);
        var set = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, void*, int>)(*(void***)codec)[9];
        int result = set(codec, &key, variant);
        if (result < 0) Log.Write($"Bộ nén bỏ qua thiết lập {key}: 0x{result:X8}");
        return result >= 0;
    }

    public void ThrowIfFailed()
    {
        if (error != null) throw new InvalidOperationException(error);
    }

    /// <summary>Chờ tới khi nén tiếp được: mỗi lúc chỉ một khung nằm trong bộ nén hoặc đang gửi.</summary>
    public bool WaitForSlot(int milliseconds)
    {
        lock (gate)
        {
            bool Ready() => wanted > 0 && pending == null && !sending && !closed;
            if (!Ready()) Monitor.Wait(gate, milliseconds);
            if (pending is { } frame && !sending && Stopwatch.GetElapsedTime(frame.Start).TotalMilliseconds > StuckMs)
            {
                error = $"bộ nén không xuất khung sau {StuckMs} ms";
                throw new InvalidOperationException(error);
            }
            return Ready();
        }
    }

    public void Submit(ID3D11Texture2D picture, double stamp, bool key, bool repeated)
    {
        if (key) SetCodec(ForceKeyFrame, 1u);
        using var buffer = MediaFactory.MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, picture, 0, false);
        using (var plane = buffer.QueryInterface<IMF2DBuffer>())
            buffer.CurrentLength = plane.ContiguousLength;
        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        long now = Stopwatch.GetTimestamp();
        if (firstSubmit < 0) firstSubmit = now;
        long pts = Math.Max(lastPts + 1, FrameTiming.MonotonicPts(now, firstSubmit, Stopwatch.Frequency));
        sample.SampleTime = lastPts = pts;
        sample.SampleDuration = FrameTiming.NominalDuration(index++, fps);
        lock (gate)
        {
            wanted--;
            pending = new(stamp, now, pts);
        }
        metrics.RecordSubmit(repeated);
        try { transform.ProcessInput(0, sample, 0); }
        catch
        {
            lock (gate) pending = null;
            metrics.RecordDrop();
            throw;
        }
    }

    void Pump()
    {
        try
        {
            while (!closed)
            {
                IMFMediaEvent e;
                // MFT hỗ trợ IMFShutdown: GetEvent chặn thật sự; fallback NO_WAIT chỉ cho driver
                // không hỗ trợ shutdown, để có thể kết thúc thread an toàn.
                try { e = events.GetEvent(shutdown != null ? 0 : 1); }
                catch (SharpGenException unavailable) when (shutdown == null &&
                    unavailable.ResultCode == Vortice.MediaFoundation.ResultCode.NoEventsAvailable)
                {
                    Thread.Sleep(2);
                    continue;
                }
                using var ownedEvent = e;
                e.Status.CheckError();
                if (e.EventType == MediaEventTypes.TransformNeedInput)
                    lock (gate)
                    {
                        wanted++;
                        Monitor.PulseAll(gate);
                    }
                else if (e.EventType == MediaEventTypes.TransformHaveOutput && TakeOutput() is { } frame)
                {
                    if (frame.Bytes.Length == 0) continue;
                    Pending input;
                    lock (gate)
                    {
                        input = pending ?? throw new InvalidOperationException("bộ nén xuất khung không có đầu vào");
                        // Với một khung đang chờ, phép ghép là duy nhất ngay cả khi MFT không trả timestamp.
                        if (frame.Pts is { } pts && pts != input.Pts)
                            throw new InvalidOperationException("timestamp đầu ra bộ nén không khớp đầu vào");
                        pending = null;
                        sending = true;
                    }
                    metrics.RecordEncode(Stopwatch.GetElapsedTime(input.Start).TotalMilliseconds);
                    try { if (!closed) output(input.Stamp, frame.Bytes); }
                    finally
                    {
                        lock (gate)
                        {
                            sending = false;
                            Monitor.PulseAll(gate);
                        }
                    }
                }
            }
        }
        catch (Exception e)
        {
            if (!closed) error = $"bộ nén dừng: {e.Message}";
            lock (gate) Monitor.PulseAll(gate);
        }
    }

    (byte[] Bytes, long? Pts)? TakeOutput()
    {
        var data = new OutputDataBuffer();
        if (!providesSamples)
        {
            data.Sample = MediaFactory.MFCreateSample();
            using var memory = MediaFactory.MFCreateMemoryBuffer(outputSize);
            data.Sample.AddBuffer(memory);
        }
        var result = transform.ProcessOutput(ProcessOutputFlags.None, 1, ref data, out _);
        data.Events?.Dispose();
        using var sample = data.Sample;
        if (result == Vortice.MediaFoundation.ResultCode.TransformStreamChange)
        {
            using var type = transform.GetOutputAvailableType(0, 0);
            transform.SetOutputType(0, type, 0);
            header = [];
            return null;
        }
        result.CheckError();
        if (header.Length == 0) header = SequenceHeader();
        long? pts = null;
        try { pts = sample!.SampleTime; }
        catch (SharpGenException) { } // Một pending frame duy nhất vẫn ghép được nếu MFT không trả PTS.
        using var buffer = sample!.ConvertToContiguousBuffer();
        buffer.Lock(out var pointer, out _, out var length);
        try { return (H264.Normalize(new ReadOnlySpan<byte>((void*)pointer, length), header), pts); }
        finally { buffer.Unlock(); }
    }

    byte[] SequenceHeader()
    {
        try
        {
            using var type = transform.GetOutputCurrentType(0);
            return type.GetBlob(MediaTypeAttributeKeys.MpegSequenceHeader) ?? [];
        }
        catch (SharpGenException) { return []; }  // bộ nén tự kèm SPS/PPS trong hình
    }

    void ReleaseCodec()
    {
        if (codec != 0) Marshal.Release(codec);
        codec = 0;
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        try { transform.ProcessMessage(TMessageType.MessageNotifyEndOfStream, 0); }
        catch (SharpGenException) { }  // GPU đã mất thiết bị
        // Shutdown làm GetEvent đang chờ trả về lỗi, nên luồng Pump thoát.
        shutdown?.Shutdown();
        thread.Join(); // socket có send timeout; không giải phóng COM khi Pump còn dùng.
        lock (gate)
        {
            if (error != null && pending != null) metrics.RecordDrop();
            pending = null;
        }
        shutdown?.Dispose();
        ReleaseCodec();
        events.Dispose();
        transform.Dispose();
        manager.Dispose();
    }
}
