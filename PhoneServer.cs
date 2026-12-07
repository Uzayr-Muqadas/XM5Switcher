using System.Net;
using System.Net.Sockets;
using System.Text;

namespace XM5Switcher;

/// <summary>
/// Tiny HTTP listener for iPhone Shortcuts ("Get Contents of URL").
/// Uses a raw TcpListener so it needs no admin rights or URL reservation.
///   GET /phone?token=...   hand headphones to the iPhone (replies once released)
///   GET /pc?token=...      hand back to the PC (only if you're at it)
///   GET /toggle?token=...  flip
///   GET /status?token=...  returns "pc" or "phone"
/// </summary>
internal sealed class PhoneServer
{
    readonly int _port;
    readonly string _token;
    readonly Func<string, Task> _onCommand;
    readonly Func<Target> _getState;
    readonly CancellationTokenSource _cts = new();
    TcpListener? _listener;

    public PhoneServer(int port, string token, Func<string, Task> onCommand, Func<Target> getState)
    {
        _port = port; _token = token; _onCommand = onCommand; _getState = getState;
    }

    public void Start()
    {
        _listener = new TcpListener(IPAddress.Any, _port);
        _listener.Start();
        _ = AcceptLoop(_cts.Token);
    }

    public void Stop()
    {
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
    }

    async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = Handle(client);
        }
    }

    async Task Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 3000;
                var stream = client.GetStream();
                var buf = new byte[2048];
                int n = await stream.ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
                string request = Encoding.ASCII.GetString(buf, 0, n);

                // First line: "GET /phone?token=abc HTTP/1.1"
                string[] parts = request.Split('\n')[0].Split(' ');
                if (parts.Length < 2) { await Reply(stream, 400, "bad request"); return; }

                var uri = new Uri("http://x" + parts[1]);
                string cmd = uri.AbsolutePath.Trim('/').ToLowerInvariant();
                string? token = System.Web.HttpUtility.ParseQueryString(uri.Query)["token"];

                if (token != _token) { await Reply(stream, 403, "bad token"); return; }

                switch (cmd)
                {
                    case "phone":
                    case "pc":
                    case "toggle":
                        // Reply only once the switch has actually happened (max 3s), so the
                        // Shortcut's next action (Set Playback Destination) can run immediately.
                        try { await _onCommand(cmd).WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
                        await Reply(stream, 200, "ok");
                        break;
                    case "status":
                        await Reply(stream, 200, _getState() == Target.Pc ? "pc" : "phone");
                        break;
                    default:
                        await Reply(stream, 404, "unknown command");
                        break;
                }
            }
            catch { /* ignore broken clients */ }
        }
    }

    static async Task Reply(NetworkStream s, int code, string body)
    {
        string status = code switch { 200 => "OK", 400 => "Bad Request", 403 => "Forbidden", _ => "Not Found" };
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        string head = $"HTTP/1.1 {code} {status}\r\nContent-Type: text/plain\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(head));
        await s.WriteAsync(bytes);
    }
}
