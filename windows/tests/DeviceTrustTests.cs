using System.Xml.Linq;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using IpadMonitor;

internal static class DeviceTrustTests
{
    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception($"DeviceTrust FAIL: {name}");
    }

    static bool Waits(Action action)
    {
        try { action(); return false; }
        catch (WaitException) { return true; }
    }

    const string StableOne = "A1B2C3D4-E5F60718293A4B5C"; // synthetic fixture, no live device
    const string StableTwo = "A1B2C3D4-E5F60718293A4B5D";

    static XElement Listing(params (int Id, string Kind, string? Identity)[] devices)
    {
        return new XElement("dict", new XElement("key", "DeviceList"), new XElement("array",
            devices.Select(d => new XElement("dict", new XElement("key", "DeviceID"), new XElement("integer", d.Id),
                new XElement("key", "Properties"), new XElement("dict",
                    new XElement("key", "ConnectionType"), new XElement("string", d.Kind),
                    d.Identity == null ? null : new object[] { new XElement("key", "SerialNumber"), new XElement("string", d.Identity) })))));
    }

    // The fake service accepts only loopback connections; no real device is accessed.
    static void CheckTunnel(AppleUsbDevice approved, bool replaceAfterConnect)
    {
        using var server = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        server.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        server.Listen(4);
        int oldPort = Usbmux.ServicePort;
        Usbmux.ServicePort = ((IPEndPoint)server.LocalEndPoint!).Port;
        var expected = Listing((1, "USB", StableTwo), (approved.DeviceId, "USB", StableOne));
        var after = replaceAfterConnect ? Listing((approved.DeviceId, "USB", StableTwo)) : expected;
        string? connectRequest = null;
        var serving = Task.Run(() =>
        {
            Socket? tunnel = null;
            try
            {
                for (int i = 0; i < 3; i++)
                {
                    var client = server.Accept();
                    try
                    {
                        client.ReceiveTimeout = 5000;
                        int size = BinaryPrimitives.ReadInt32LittleEndian(Framing.ReceiveExact(client, 4));
                        string request = Encoding.UTF8.GetString(Framing.ReceiveExact(client, size - 4).AsSpan(12));
                        XElement reply;
                        if (i == 1)
                        {
                            connectRequest = request;
                            reply = new XElement("dict", new XElement("key", "Number"), new XElement("integer", 0));
                            tunnel = client;
                        }
                        else reply = i == 0 ? expected : after;
                        byte[] body = Encoding.UTF8.GetBytes(new XElement("plist", reply).ToString());
                        byte[] head = new byte[16];
                        BinaryPrimitives.WriteInt32LittleEndian(head, body.Length + 16);
                        Framing.SendAll(client, head);
                        Framing.SendAll(client, body);
                    }
                    finally
                    {
                        if (!ReferenceEquals(tunnel, client)) client.Dispose();
                    }
                }
            }
            finally { tunnel?.Dispose(); }
        });
        try
        {
            bool denied = Waits(() => Usbmux.ConnectApp(approved).Dispose());
            Check(denied == replaceAfterConnect, "recheck selected identity after opening tunnel");
            Check(serving.Wait(TimeSpan.FromSeconds(5)), "fake service completed");
            string compact = string.Concat((connectRequest ?? "").Where(c => !char.IsWhiteSpace(c)));
            Check(compact.Contains($"<key>DeviceID</key><integer>{approved.DeviceId}</integer>"),
                "USB connect uses explicitly selected handle, not first");
        }
        finally { Usbmux.ServicePort = oldPort; }
    }

    public static void Run()
    {
        var fp = AppleUsbDevice.FingerprintOf(StableOne)!;
        var otherFp = AppleUsbDevice.FingerprintOf(StableTwo)!;
        Check(fp.Length == 64 && fp != StableOne && fp != otherFp, "hash identity");
        Check(fp == AppleUsbDevice.FingerprintOf(StableOne.Replace("-", "").ToLowerInvariant()), "normalize UDID");
        Check(AppleUsbDevice.FingerprintOf("invalid") == null, "reject invalid stable identity");
        Check(AppleUsbDevice.FingerprintOf("00000000") == null, "reject all-zero placeholder");
        var candidates = Usbmux.ParseDevices(Listing((1, "Network", StableOne), (2, "USB", StableOne), (3, "USB", null)));
        Check(candidates.Count == 2 && candidates[0].DeviceId == 2 && candidates[0].Fingerprint == fp, "USB only");
        Check(candidates[1].Fingerprint == null && !candidates[0].MaskedId.Contains(StableOne), "unknown/masked identity");
        var ambiguous = Usbmux.ParseDevices(Listing((1, "USB", StableOne), (2, "USB", StableOne)));
        Check(ambiguous.All(d => d.Fingerprint == null), "ambiguous stable identity is session-only");
        Check(Waits(() => Usbmux.ParseDevices(Listing((1, "USB", StableOne), (1, "USB", StableTwo)))), "duplicate handles denied");
        CheckTunnel(candidates[0], replaceAfterConnect: false);
        CheckTunnel(candidates[0], replaceAfterConnect: true);

        // All writes use an isolated, temporary fixture, never the real device list.
        var path = Path.Combine(Path.GetTempPath(), $"ipad-share-trust-test-{Guid.NewGuid():N}.json");
        try
        {
            var device = candidates[0];
            var unknown = candidates[1];
            var store = new DeviceTrustStore(path);
            int prompts = 0;
            DeviceApproval? Deny(IReadOnlyList<AppleUsbDevice> _, CancellationToken cancel) { prompts++; return null; }
            DeviceApproval? Approve(IReadOnlyList<AppleUsbDevice> list, CancellationToken cancel) =>
                new(list[0].DeviceId, DevicePermission.AlwaysTrust);

            Check(Waits(() => store.Authorize([device], Deny, default)), "new devices denied without approval");
            Check(Waits(() => store.Authorize([device], Deny, default)) && prompts == 1, "denial suppression");
            Check(Waits(() => store.Authorize([], Deny, default)), "device detached");
            Check(Waits(() => store.Authorize([device], Deny, default)) && prompts == 2, "replug reprompts");
            store.AllowPromptAgain();
            using (var authorization = store.Authorize([device], Approve, default))
            {
                Check(authorization.IsPersistent && authorization.Device == device, "explicit always trust");
                Check(store.Snapshot().Single().LastConnectedUtc == null, "not marked connected before handshake");
                authorization.MarkConnected();
                Check(store.Snapshot().Single().LastConnectedUtc != null, "real connection timestamp");
                Check(!File.ReadAllText(path).Contains(StableOne), "no raw identifier persisted");
            }

            store = new DeviceTrustStore(path);
            using (var authorization = store.Authorize([device with { DeviceId = 10 }], Deny, default))
            {
                Check(authorization.IsPersistent && prompts == 2, "stable trusted ID across reconnect");
                store.Revoke(fp);
                Check(authorization.Revoked.IsCancellationRequested && store.Snapshot().Count == 0, "revoke live and remove persistent");
            }
            Check(new DeviceTrustStore(path).Snapshot().Count == 0, "revoke persisted");
            store.AllowPromptAgain();
            Check(Waits(() => store.Authorize([unknown], Approve, default)), "unknown cannot be persistently trusted");
            using (var authorization = store.Authorize([device, unknown], (list, _) =>
                new DeviceApproval(unknown.DeviceId, DevicePermission.AllowOnce), default))
            {
                Check(!authorization.IsPersistent && authorization.Device == unknown, "explicit multi-device choice");
                authorization.MarkConnected();
                store.RevokeActive();
                Check(authorization.Revoked.IsCancellationRequested, "revoke unidentified active device");
            }
            Check(new DeviceTrustStore(path).Snapshot().Count == 0, "once-only not persisted");
            store.AllowPromptAgain();
            using (var authorization = store.Authorize([device], (list, _) =>
                new DeviceApproval(device.DeviceId, DevicePermission.AllowOnce), default))
            {
                Check(!authorization.IsPersistent, "once-only known device");
            }
            Check(Waits(() => store.Authorize([device], Deny, default)) && prompts == 2, "failed handshake suppresses prompt flood");

            File.WriteAllText(path, "{malformed");
            store = new DeviceTrustStore(path);
            Check(store.Snapshot().Count == 0 && Waits(() => store.Authorize([device], Deny, default)), "corruption fail closed");
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            bool cancelled = false;
            try { store.Authorize([device], (_, _) => throw new Exception("prompt should not run"), cts.Token); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "authorization cancellation");
        }
        finally { File.Delete(path); }
        Console.WriteLine("DeviceTrust: PASS");
    }
}
