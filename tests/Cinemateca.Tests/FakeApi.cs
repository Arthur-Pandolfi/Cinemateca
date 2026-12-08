using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Cinemateca.Core;

namespace Cinemateca.Tests;

/// <summary>Simula a API do TMDB (/3/...) e uma IA compatível com OpenAI (/v1/...).</summary>
public class FakeApi
{
    public record FakeMovie(int Id, string Title, string Original, int Year, int Runtime, string[] Genres, int? ColId = null, string? ColName = null);

    public static readonly FakeMovie[] Db =
    {
        new(671, "Harry Potter e a Pedra Filosofal", "Harry Potter and the Philosopher's Stone", 2001, 152, new[] { "Aventura", "Fantasia" }, 1241, "Harry Potter: Coleção"),
        new(672, "Harry Potter e a Câmara Secreta", "Harry Potter and the Chamber of Secrets", 2002, 161, new[] { "Aventura", "Fantasia" }, 1241, "Harry Potter: Coleção"),
        new(8587, "O Rei Leão", "The Lion King", 1994, 89, new[] { "Família", "Animação" }),
        new(420818, "O Rei Leão", "The Lion King", 2019, 118, new[] { "Aventura", "Família" }),
        new(603, "Matrix", "The Matrix", 1999, 136, new[] { "Ação", "Ficção científica" }, 2344, "Matrix: Coleção"),
        new(808, "Shrek", "Shrek", 2001, 90, new[] { "Animação", "Comédia" }, 2150, "Shrek: Coleção"),
        new(809, "Shrek 2", "Shrek 2", 2004, 93, new[] { "Animação", "Comédia" }, 2150, "Shrek: Coleção"),
    };

    readonly TcpListener _l;
    readonly byte[] _image;
    public int Port { get; }
    public ConcurrentQueue<string> AiPrompts = new();
    public int SearchCalls, AiCalls;
    public string ValidAiKey = "chave-ia";
    bool _sent429;

    public FakeApi(byte[] image)
    {
        _image = image;
        _l = new TcpListener(IPAddress.Loopback, 0); _l.Start();
        Port = ((IPEndPoint)_l.LocalEndpoint).Port;
        _ = Task.Run(async () => { while (true) { var c = await _l.AcceptTcpClientAsync(); _ = Task.Run(() => Handle(c)); } });
    }

    public string Base => $"http://127.0.0.1:{Port}";

    static string N(string s) => TextUtil.Normalize(s.Replace(":", " ").Replace("-", " "));

    async Task Handle(TcpClient c)
    {
        using var _ = c;
        try
        {
            var s = c.GetStream();
            var head = new StringBuilder(); var one = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n")) { if (await s.ReadAsync(one) == 0) return; head.Append((char)one[0]); }
            var lines = head.ToString().Split("\r\n");
            var parts = lines[0].Split(' ');
            var method = parts[0]; var url = parts[1];
            int len = lines.Where(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Select(l => int.Parse(l.Split(':')[1])).FirstOrDefault();
            var auth = lines.FirstOrDefault(l => l.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))?.Split(' ').Last();
            var body = new byte[len]; int got = 0;
            while (got < len) { int n = await s.ReadAsync(body.AsMemory(got)); if (n == 0) break; got += n; }
            var bodyText = Encoding.UTF8.GetString(body);

            async Task Send(int code, string ctype, byte[] data, string extra = "")
            {
                var h = $"HTTP/1.1 {code} X\r\nContent-Type: {ctype}\r\nContent-Length: {data.Length}\r\nConnection: close\r\n{extra}\r\n";
                await s.WriteAsync(Encoding.ASCII.GetBytes(h)); await s.WriteAsync(data);
            }
            Task Json(object o, int code = 200) => Send(code, "application/json", JsonSerializer.SerializeToUtf8Bytes(o));

            var path = url.Split('?')[0];
            var q = System.Web.HttpUtility.ParseQueryString(url.Contains('?') ? url[(url.IndexOf('?') + 1)..] : "");

            if (path.StartsWith("/t/p/")) { await Send(200, "image/jpeg", _image); return; }
            if (path == "/3/configuration") { await Json(new { images = new { } }); return; }
            if (path == "/3/search/movie")
            {
                Interlocked.Increment(ref SearchCalls);
                if (!_sent429) { _sent429 = true; await Send(429, "application/json", Encoding.UTF8.GetBytes("{}"), "Retry-After: 1\r\n"); return; }
                var query = N(q["query"] ?? "");
                int? year = int.TryParse(q["year"], out var y) ? y : null;
                var res = Db.Where(m => (N(m.Title).Contains(query) || N(m.Original).Contains(query) || query.Contains(N(m.Title))) && (year == null || m.Year == year))
                            .Select(m => new { id = m.Id, title = m.Title, original_title = m.Original, release_date = $"{m.Year}-06-01", overview = "Sinopse de " + m.Title, poster_path = $"/p{m.Id}.jpg", popularity = 50.0 });
                await Json(new { results = res });
                return;
            }
            if (path.StartsWith("/3/movie/"))
            {
                var m = Db.FirstOrDefault(x => x.Id.ToString() == path.Split('/').Last());
                if (m == null) { await Json(new { }, 404); return; }
                await Json(new
                {
                    id = m.Id, title = m.Title, original_title = m.Original, release_date = $"{m.Year}-06-01", runtime = m.Runtime,
                    overview = "Sinopse de " + m.Title, poster_path = $"/p{m.Id}.jpg",
                    genres = m.Genres.Select((g, i) => new { id = i, name = g }),
                    belongs_to_collection = m.ColId != null ? new { id = m.ColId, name = m.ColName, poster_path = $"/c{m.ColId}.jpg" } : null
                });
                return;
            }
            if (path == "/v1/models") { await Json(new { data = new[] { new { id = "modelo-pago" }, new { id = "modelo-free" } } }); return; }
            if (path == "/v1/chat/completions")
            {
                if (auth != ValidAiKey) { await Json(new { error = "unauthorized" }, 401); return; }
                Interlocked.Increment(ref AiCalls);
                using var doc = JsonDocument.Parse(bodyText);
                var user = doc.RootElement.GetProperty("messages")[1].GetProperty("content").GetString() ?? "";
                AiPrompts.Enqueue(user);
                string answer;
                if (user.Contains("{\"ok\": true}")) answer = "Claro! {\"ok\": true}";
                else if (user.Contains("Qual filme é este"))
                {
                    answer = user.Contains("hp.pdf")
                        ? "<think>hp = Harry Potter, pdf = Pedra Filosofal</think>```json\n{\"titulo\": \"Harry Potter e a Pedra Filosofal\", \"titulo_original\": \"Harry Potter and the Philosopher's Stone\", \"ano\": 2001, \"confianca\": 0.9, \"eh_filme\": true}\n```"
                        : "{\"titulo\": null, \"confianca\": 0}";
                }
                else if (user.Contains("Candidatos do TMDB"))
                {
                    // escolhe o de 1994 quando a pasta fala dos anos 90
                    var cand = user.Split('\n').Where(l => l.Length > 2 && char.IsDigit(l[0]) && l[1] == '.').ToList();
                    int pick = 0;
                    if (user.Contains("anos 90")) pick = cand.FindIndex(l => l.Contains("ano: 1994")) + 1;
                    answer = $"{{\"escolha\": {pick}, \"confianca\": 0.85}}";
                }
                else answer = "não sei";
                await Json(new { choices = new[] { new { message = new { role = "assistant", content = answer } } } });
                return;
            }
            await Json(new { }, 404);
        }
        catch { }
    }
}
