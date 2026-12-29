using System.Net;
using System.Net.Sockets;
using IpadMonitor;

static class AndroidUsbTests
{
    public static void Run()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var approved = new AppleUsbDevice(-1, AndroidUsb.Fingerprint("test"), "Android", "7");
            var calls = new List<string>();
            string Run(CancellationToken ct, string[] args)
            {
                calls.Add(string.Join(" ",args));
                return port.ToString();
            }
            var opened = AndroidUsb.OpenTunnel(approved, default, _=>approved, Run);
            using (opened.Socket)
            using (opened.Tunnel)
            using (var accepted = listener.AcceptSocket())
            {
                opened.Socket.Send(new byte[]{42});
                var data = new byte[1];
                if (accepted.Receive(data)!=1 || data[0]!=42) throw new Exception("Android tunnel bytes");
            }
            if (!calls.SequenceEqual(["-t 7 forward tcp:0 tcp:9000",$"-t 7 forward --remove tcp:{port}"]))
                throw new Exception("Android forward lifecycle");
            int count=0;
            calls.Clear();
            try
            {
                AndroidUsb.OpenTunnel(approved, default, _ => ++count==1 ? approved : approved with { AndroidTransport = "8" }, Run);
                throw new Exception("Android device changed accepted");
            }
            catch (WaitException) {}
            if (calls.Count!=2 || !calls[1].Contains("--remove")) throw new Exception("Android failed handshake cleanup");
            Console.WriteLine("Android USB: PASS (ADB command mock + loopback TCP, revoke/change cleanup)");
        }
        finally { listener.Stop(); }
    }
}
