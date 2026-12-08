using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cinemateca.Core;

/// <summary>
/// Cliente opcional de IA para qualquer API compatível com a da OpenAI
/// (OpenCode Zen, OpenRouter, Groq, Ollama local...). Só ajuda a interpretar nomes
/// e escolher entre candidatos do TMDB; nunca é a fonte dos dados.
/// </summary>
public class AiClient
{
    public const string DefaultBaseUrl = "https://opencode.ai/zen/v1";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };
    static readonly SemaphoreSlim Gate = new(1, 1);
    static DateTime _lastCall = DateTime.MinValue;
    static ConcurrentDictionary<string, string>? _cache;
    static readonly object CacheLock = new();

    readonly string _base, _key, _model;
    public AiClient(string? baseUrl, string? key, string model)
    {
        _base = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl.Trim()).TrimEnd('/');
        _key = key?.Trim() ?? "";
        _model = model.Trim();
    }

    public static AiClient? FromSettings(AppSettings s) =>
        s.AiEnabled && !string.IsNullOrWhiteSpace(s.AiModel) ? new AiClient(s.AiBaseUrl, s.AiApiKey, s.AiModel!) : null;

    HttpRequestMessage Req(HttpMethod m, string path)
    {
        var r = new HttpRequestMessage(m, _base + path);
        if (_key.Length > 0) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        return r;
    }

    public record ModelInfo(string Id, bool Free);

    /// <summary>Lista os modelos disponíveis (se o serviço tiver /models), gratuitos primeiro.</summary>
    public async Task<List<ModelInfo>> ListModelsAsync()
    {
        try
        {
            using var resp = await Http.SendAsync(Req(HttpMethod.Get, "/models"));
            if (!resp.IsSuccessStatusCode) return new();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("data", out var data)) return new();
            var list = new List<ModelInfo>();
            foreach (var d in data.EnumerateArray())
            {
                if (!d.TryGetProperty("id", out var idEl) || idEl.GetString() is not { Length: > 0 } id) continue;
                // só modelos de texto/chat
                if (d.TryGetProperty("type", out var ty) && ty.ValueKind == JsonValueKind.String && ty.GetString() != "chat") continue;
                bool free = id.Contains("free", StringComparison.OrdinalIgnoreCase);
                try
                {
                    // OpenCode Zen: cost.text.input.price / output.price; OpenRouter: pricing.prompt / completion
                    if (d.TryGetProperty("cost", out var cost) && cost.TryGetProperty("text", out var tx))
                        free |= tx.GetProperty("input").GetProperty("price").GetDouble() == 0 && tx.GetProperty("output").GetProperty("price").GetDouble() == 0;
                    else if (d.TryGetProperty("pricing", out var pr))
                        free |= pr.GetProperty("prompt").GetString() == "0" && pr.GetProperty("completion").GetString() == "0";
                }
                catch { }
                list.Add(new ModelInfo(id, free));
            }
            return list.OrderByDescending(m => m.Free).ThenBy(m => m.Id).ToList();
        }
        catch { return new(); }
    }

    /// <summary>Testa a conexão com uma pergunta simples. Retorna mensagem de erro ou null se ok.</summary>
    public async Task<string?> TestAsync()
    {
        try
        {
            var (text, err) = await SendAsync("Responda apenas com JSON.", "Responda {\"ok\": true}", useCache: false);
            if (err != null) return err;
            return Json(text) is { } j && j.TryGetProperty("ok", out _) ? null : "O modelo respondeu, mas não em JSON: " + Trunc(text, 120);
        }
        catch (Exception ex) { return ex.Message; }
    }

    public async Task<JsonElement?> AskJsonAsync(string system, string user)
    {
        try
        {
            var (text, err) = await SendAsync(system, user, useCache: true);
            if (err != null) { AppPaths.Log("IA: " + err); return null; }
            return Json(text);
        }
        catch (Exception ex) { AppPaths.Log("IA: " + ex.Message); return null; }
    }

    async Task<(string? Text, string? Error)> SendAsync(string system, string user, bool useCache)
    {
        var cacheKey = Hash(_base + "\n" + _model + "\n" + system + "\n" + user);
        var cache = LoadCache();
        if (useCache && cache.TryGetValue(cacheKey, out var cached)) return (cached, null);

        await Gate.WaitAsync();
        try
        {
            // planos gratuitos costumam limitar requisições: no máximo uma a cada 1,5 s
            var wait = TimeSpan.FromMilliseconds(1500) - (DateTime.Now - _lastCall);
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            for (int attempt = 0; ; attempt++)
            {
                _lastCall = DateTime.Now;
                var body = new
                {
                    model = _model,
                    temperature = 0,
                    messages = new object[] { new { role = "system", content = system }, new { role = "user", content = user } }
                };
                var req = Req(HttpMethod.Post, "/chat/completions");
                req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                using var resp = await Http.SendAsync(req);
                var txt = await resp.Content.ReadAsStringAsync();
                if ((int)resp.StatusCode == 429 && attempt < 2) { await Task.Delay(TimeSpan.FromSeconds(5 * (attempt + 1))); continue; }
                if (!resp.IsSuccessStatusCode)
                    return (null, (int)resp.StatusCode switch
                    {
                        401 or 403 => "Chave da IA recusada (HTTP " + (int)resp.StatusCode + ").",
                        404 => "Endereço ou modelo não encontrado (HTTP 404). Confira a URL e o nome do modelo.",
                        429 => "Limite de uso da IA atingido. Tente mais tarde.",
                        _ => $"HTTP {(int)resp.StatusCode}: {Trunc(txt, 160)}"
                    });
                using var doc = JsonDocument.Parse(txt);
                var content = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
                if (useCache) { cache[cacheKey] = content; SaveCache(); }
                return (content, null);
            }
        }
        finally { Gate.Release(); }
    }

    /// <summary>Extrai o primeiro objeto JSON do texto (modelos às vezes cercam com ```json ou explicações).</summary>
    public static JsonElement? Json(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        // remove raciocínio exposto por alguns modelos
        var end = text.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (end >= 0) text = text[(end + 8)..];
        int start = text.IndexOf('{');
        while (start >= 0)
        {
            int depth = 0; bool inStr = false, esc = false;
            for (int i = start; i < text.Length; i++)
            {
                char c = text[i];
                if (inStr) { if (esc) esc = false; else if (c == '\\') esc = true; else if (c == '"') inStr = false; continue; }
                if (c == '"') inStr = true;
                else if (c == '{') depth++;
                else if (c == '}' && --depth == 0)
                {
                    try { using var d = JsonDocument.Parse(text[start..(i + 1)]); return d.RootElement.Clone(); }
                    catch { break; }
                }
            }
            start = text.IndexOf('{', start + 1);
        }
        return null;
    }

    static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)));
    static string Trunc(string? s, int n) => s == null ? "" : s.Length <= n ? s : s[..n] + "…";

    static string CacheFile => Path.Combine(AppPaths.DataDir, "ia_cache.json");

    static ConcurrentDictionary<string, string> LoadCache()
    {
        lock (CacheLock)
        {
            if (_cache != null) return _cache;
            try
            {
                if (File.Exists(CacheFile))
                    _cache = new(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(CacheFile)) ?? new());
            }
            catch { }
            return _cache ??= new();
        }
    }

    static void SaveCache()
    {
        lock (CacheLock)
        {
            try
            {
                var tmp = CacheFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_cache));
                File.Move(tmp, CacheFile, true);
            }
            catch { }
        }
    }

    /// <summary>Para testes: descarta o cache em memória (o AppPaths pode ter mudado).</summary>
    public static void ResetCache() { lock (CacheLock) _cache = null; }
}
