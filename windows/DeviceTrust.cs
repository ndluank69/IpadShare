using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IpadMonitor;

/// <summary>A USB device from Apple Mobile Device Service or ADB. Raw serials are not persisted.</summary>
public sealed record AppleUsbDevice(int DeviceId, string? Fingerprint, string DisplayName, string? AndroidTransport = null)
{
    public string MaskedId => Fingerprint != null ? Mask(Fingerprint) : $"USB #{DeviceId} (theo phiên)";
    public string Label => $"{DisplayName} · {MaskedId}";
    public override string ToString() => Label;

    internal static string Mask(string fingerprint) =>
        fingerprint.Length == 64 ? $"•••• {fingerprint[^8..]}" : "Không khả dụng";

    internal static string SafeName(string? value)
    {
        var name = new string((value ?? "").Where(c => !char.IsControl(c)).Take(80).ToArray()).Trim();
        return name.Length > 0 ? name : "Thiết bị Apple";
    }

    // USBMux SerialNumber conventionally contains the UDID (24 or 40 hex digits).
    // Unknown formats get permission per session instead of guessing at durability.
    public static string? FingerprintOf(string? serial)
    {
        var normalized = serial?.Trim().Replace("-", "").ToUpperInvariant();
        if (normalized is not ({ Length: 24 } or { Length: 40 }) ||
            normalized.Any(c => !char.IsAsciiHexDigitUpper(c)) ||
            normalized.Distinct().Count() == 1)
            return null;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    internal static bool ValidFingerprint(string? value) =>
        value is { Length: 64 } && value.All(c => char.IsAsciiHexDigitUpper(c));
}

public enum DevicePermission { AllowOnce, AlwaysTrust, Deny }
public sealed record DeviceApproval(int DeviceId, DevicePermission Permission);

/// <summary>Application allow-list metadata only, not an Apple pairing record or cryptographic authentication.</summary>
public sealed record TrustedDeviceInfo(string Fingerprint, string DisplayName, DateTimeOffset? LastConnectedUtc)
{
    [JsonIgnore] public string MaskedId => AppleUsbDevice.Mask(Fingerprint);
    public override string ToString() => $"{DisplayName} · {MaskedId}";
}

/// <summary>Authorization for one opened session; disposal removes its active permission.</summary>
public sealed class DeviceAuthorization : IDisposable
{
    readonly DeviceTrustStore owner;
    readonly CancellationTokenSource source = new();
    readonly object gate = new();
    bool disposed;
    internal bool Connected { get; private set; }
    internal string SelectionSignature { get; }
    public AppleUsbDevice Device { get; }
    public bool IsPersistent { get; }
    public CancellationToken Revoked { get; }

    internal DeviceAuthorization(DeviceTrustStore owner, AppleUsbDevice device, bool persistent, string signature)
    {
        (this.owner, Device, IsPersistent, SelectionSignature) = (owner, device, persistent, signature);
        Revoked = source.Token;
    }

    /// <summary>Call after valid OpenDisplay handshake; updates last-connected time only for persistent permission.</summary>
    public void MarkConnected()
    {
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException(nameof(DeviceAuthorization));
            Revoked.ThrowIfCancellationRequested();
            if (Connected) return;
            Connected = true;
        }
        owner.MarkConnected(this);
    }

    internal void Revoke()
    {
        lock (gate)
        {
            if (!disposed) source.Cancel();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            source.Dispose();
        }
        owner.Release(this);
    }
}

/// <summary>
/// Fail-closed local allow-list. The USB transport trusts Apple Mobile Device Service's identity;
/// this list is not a replacement for Apple's device pairing or protocol authentication.
/// </summary>
public sealed class DeviceTrustStore
{
    const int FormatVersion = 1;
    const int MaximumRecords = 512;
    readonly string path;
    readonly object gate = new();
    readonly HashSet<DeviceAuthorization> leases = [];
    Dictionary<string, TrustedDeviceInfo> trusted;
    string? deniedSignature;
    long generation;
    bool pendingSave;

    sealed record StoredTrust(int Version, TrustedDeviceInfo[] Devices);

    public DeviceTrustStore(string? path = null)
    {
        this.path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "IpadMonitor", "trusted-devices.json");
        trusted = Load();
    }

    public IReadOnlyList<TrustedDeviceInfo> Snapshot()
    {
        lock (gate) return trusted.Values.OrderByDescending(d => d.LastConnectedUtc).ThenBy(d => d.DisplayName).ToArray();
    }

    public bool IsTrusted(AppleUsbDevice device)
    {
        lock (gate) return device.Fingerprint != null && trusted.ContainsKey(device.Fingerprint);
    }

    public void AllowPromptAgain()
    {
        lock (gate) deniedSignature = null;
    }

    /// <summary>
    /// Authorize before any video or touch traffic. Auto-select only a single,
    /// previously trusted device; multiple connected devices require an explicit selection.
    /// </summary>
    public DeviceAuthorization Authorize(IReadOnlyList<AppleUsbDevice> devices,
        Func<IReadOnlyList<AppleUsbDevice>, CancellationToken, DeviceApproval?> prompt,
        CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var candidates = devices.ToArray();
        if (candidates.GroupBy(d => d.DeviceId).Any(g => g.Count() > 1))
            throw new WaitException("Mã thiết bị USB không duy nhất.");
        if (candidates.Where(d => d.Fingerprint != null).GroupBy(d => d.Fingerprint).Any(g => g.Count() > 1))
            throw new WaitException("Định danh thiết bị USB không duy nhất.");
        var signature = string.Join(";", candidates.OrderBy(d => d.DeviceId)
            .Select(d => $"{d.DeviceId}:{d.Fingerprint ?? "session"}"));
        long observedGeneration;
        lock (gate)
        {
            if (signature != deniedSignature) deniedSignature = null;
            if (candidates.Length == 0)
                throw new WaitException("Cắm iPhone/iPad hoặc Android bằng cáp truyền dữ liệu và mở khóa");
            if (deniedSignature == signature)
                throw new WaitException("Thiết bị chưa được cấp quyền. Mở trang Thiết bị để thử lại.");
            if (candidates.Length == 1 && candidates[0].Fingerprint is { } fp && trusted.ContainsKey(fp))
                return Lease(candidates[0], true, signature);
            observedGeneration = generation;
        }

        // User interaction must run outside the store lock and honor cancellation.
        var decision = prompt(candidates, cancel);
        cancel.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (observedGeneration != generation)
                throw new WaitException("Quyền thiết bị đã thay đổi. Hãy thử lại.");
            var selected = candidates.FirstOrDefault(d => d.DeviceId == decision?.DeviceId);
            if (selected == null || decision == null ||
                decision.Permission is not (DevicePermission.AllowOnce or DevicePermission.AlwaysTrust))
            {
                deniedSignature = signature;
                throw new WaitException("Thiết bị không được cấp quyền. Mở trang Thiết bị để thử lại.");
            }
            bool persistent = decision.Permission == DevicePermission.AlwaysTrust;
            if (persistent)
            {
                if (!AppleUsbDevice.ValidFingerprint(selected.Fingerprint))
                    throw new WaitException("Không có định danh USB ổn định; chỉ có thể cho phép một lần.");
                var next = new Dictionary<string, TrustedDeviceInfo>(trusted, StringComparer.Ordinal);
                string fp = selected.Fingerprint!;
                next[fp] = new(fp, AppleUsbDevice.SafeName(selected.DisplayName),
                    next.TryGetValue(fp, out var previous) ? previous.LastConnectedUtc : null);
                if (next.Count > MaximumRecords)
                    throw new WaitException("Danh sách tin cậy đã đầy; hãy xóa thiết bị cũ.");
                if (!Save(next)) throw new WaitException("Không lưu được quyền thiết bị; hãy chọn cho phép một lần.");
                trusted = next;
                pendingSave = false;
            }
            return Lease(selected, persistent, signature);
        }
    }

    DeviceAuthorization Lease(AppleUsbDevice device, bool persistent, string signature)
    {
        var lease = new DeviceAuthorization(this, device, persistent, signature);
        leases.Add(lease);
        return lease;
    }

    internal void MarkConnected(DeviceAuthorization lease)
    {
        lock (gate)
        {
            if (!leases.Contains(lease) || !lease.IsPersistent || lease.Revoked.IsCancellationRequested ||
                lease.Device.Fingerprint is not { } fp || !trusted.TryGetValue(fp, out var entry)) return;
            var next = new Dictionary<string, TrustedDeviceInfo>(trusted, StringComparer.Ordinal)
            {
                [fp] = entry with { LastConnectedUtc = DateTimeOffset.UtcNow }
            };
            // Failure to save the timestamp does not restore any removed trust.
            if (Save(next))
            {
                trusted = next;
                pendingSave = false;
            }
        }
    }

    internal void Release(DeviceAuthorization lease)
    {
        lock (gate)
        {
            leases.Remove(lease);
            // A failed once-only handshake should not open a confirmation every two seconds.
            // Users can explicitly retry; disconnecting changes the selection signature.
            if (!lease.IsPersistent && !lease.Connected) deniedSignature = lease.SelectionSignature;
        }
    }

    /// <summary>Remove persistent authorization and cancel any live lease for this fingerprint.</summary>
    public void Revoke(string fingerprint) => RevokeWhere(d => d.Device.Fingerprint == fingerprint, [fingerprint]);

    /// <summary>Immediately revoke all active permissions, including an unidentified once-only device.</summary>
    public void RevokeActive() => RevokeWhere(_ => true, []);

    void RevokeWhere(Predicate<DeviceAuthorization> filter, string[] fingerprints)
    {
        DeviceAuthorization[] revoked;
        lock (gate)
        {
            generation++;
            revoked = leases.Where(d => filter(d)).ToArray();
            if (revoked.Length > 0) deniedSignature = revoked[0].SelectionSignature;
            var next = new Dictionary<string, TrustedDeviceInfo>(trusted, StringComparer.Ordinal);
            foreach (var fp in fingerprints.Concat(revoked.Select(d => d.Device.Fingerprint).OfType<string>()))
            {
                pendingSave |= next.Remove(fp);
            }
            // In-memory revocation comes first so no new session can obtain this permission.
            trusted = next;
        }
        // Do not wait for a disk write before canceling active video and control.
        foreach (var lease in revoked) lease.Revoke();
        lock (gate)
        {
            if (pendingSave && Save(trusted)) pendingSave = false;
            if (!pendingSave) return;
        }
        // The application must report a persistent revocation failure (retry is supported).
        // Other applications/processes are not controlled by this local allow-list.
            throw new WaitException("Đã ngắt quyền trong phiên hiện tại, nhưng không ghi được danh sách trên đĩa. "
                + "Không khởi động lại ứng dụng trước khi xử lý lỗi lưu cấu hình và thu hồi lại quyền.");
    }

    Dictionary<string, TrustedDeviceInfo> Load()
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > 1_000_000) return new(StringComparer.Ordinal);
            var data = JsonSerializer.Deserialize<StoredTrust>(File.ReadAllText(path));
            if (data?.Version != FormatVersion || data.Devices == null || data.Devices.Length > MaximumRecords)
                return new(StringComparer.Ordinal);
            var result = new Dictionary<string, TrustedDeviceInfo>(StringComparer.Ordinal);
            foreach (var entry in data.Devices)
            {
                if (entry == null || !AppleUsbDevice.ValidFingerprint(entry.Fingerprint) ||
                    !result.TryAdd(entry.Fingerprint, entry with { DisplayName = AppleUsbDevice.SafeName(entry.DisplayName) }))
                    return new(StringComparer.Ordinal); // fail closed for malformed/duplicate records
            }
            return result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(StringComparer.Ordinal);
        }
    }

    bool Save(Dictionary<string, TrustedDeviceInfo> data)
    {
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new StoredTrust(FormatVersion, data.Values.ToArray()));
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            try { File.Delete(tmp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* temporary cleanup only */ }
        }
    }
}
