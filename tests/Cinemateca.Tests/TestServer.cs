using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Collections.Concurrent;

namespace Cinemateca.Tests;

/// <summary>Servidor HTTP mínimo (TCP) que simula links do tipo http://IP/vauth/...</summary>
public class TestServer
{
    readonly string _dir; readonly TcpListener _l;
    public int Port { get; }
    public ConcurrentDictionary<string, int> Hits = new();
    public TestServer(string dir, int port = 0)
    {
        _dir = dir; _l = new TcpListener(IPAddress.Loopback, port); _l.Start();
        Port = ((IPEndPoint)_l.LocalEndpoint).Port;
        _ = Task.Run(Loop);
    }
    public string Url(string path) => $"http://127.0.0.1:{Port}{path}";

    async Task Loop() { while (true) { var c = await _l.AcceptTcpClientAsync(); _ = Task.Run(() => Handle(c)); } }

    async Task Handle(TcpClient c)
    {
        using var _ = c;
        try
        {
            var s = c.GetStream();
            var sb = new StringBuilder(); var buf = new byte[1];
            while (!sb.ToString().EndsWith("\r\n\r\n")) { if (await s.ReadAsync(buf) == 0) return; sb.Append((char)buf[0]); }
            var lines = sb.ToString().Split("\r\n");
            var path = lines[0].Split(' ')[1];
            long start = 0;
            var rangeLine = lines.FirstOrDefault(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase));
            if (rangeLine != null) start = long.Parse(rangeLine.Split('=')[1].Split('-')[0]);
            var hit = Hits.AddOrUpdate(path.Split('?')[0], 1, (_, v) => v + 1);
            async Task Send(string status, string ctype, byte[] body, string extra = "")
            {
                var h = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {ctype}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n{extra}\r\n");
                await s.WriteAsync(h); await s.WriteAsync(body);
            }
            // /vauth/expired/...
            if (path.Contains("/expired")) { await Send("403 Forbidden", "text/plain", Encoding.UTF8.GetBytes("expired")); return; }
            if (path.Contains("/html")) { await Send("200 OK", "text/html", Encoding.UTF8.GetBytes("<html>login</html>")); return; }
            // nome do arquivo: ?file=x ou último segmento
            string file = path.Contains("file=") ? path.Split("file=")[1].Split('&')[0] + ".mp4" : path.Split('?')[0].Split('/').Last();
            var fp = Path.Combine(_dir, file);
            if (!File.Exists(fp)) { await Send("404 Not Found", "text/plain", Encoding.UTF8.GetBytes("nf")); return; }
            var data = await File.ReadAllBytesAsync(fp);
            bool flaky = path.Contains("/flaky/");
            int failTimes = flaky ? int.Parse(path.Split("/flaky/")[1].Split('/')[0]) : 0;
            bool slow = path.Contains("slow=1");
            long len = data.Length - start;
            var head = start > 0
                ? $"HTTP/1.1 206 Partial Content\r\nContent-Type: video/mp4\r\nContent-Length: {len}\r\nContent-Range: bytes {start}-{data.Length - 1}/{data.Length}\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n"
                : $"HTTP/1.1 200 OK\r\nContent-Type: video/mp4\r\nContent-Length: {len}\r\nAccept-Ranges: bytes\r\nConnection: close\r\n\r\n";
            await s.WriteAsync(Encoding.ASCII.GetBytes(head));
            long sent = 0; int chunk = 64 * 1024;
            for (long off = start; off < data.Length; off += chunk)
            {
                int n = (int)Math.Min(chunk, data.Length - off);
                if (flaky && hit <= failTimes && sent > len / 3) { c.Client.Close(); return; } // derruba a conexão
                await s.WriteAsync(data.AsMemory((int)off, n));
                sent += n;
                if (slow) await Task.Delay(15);
            }
        }
        catch { }
    }
}
