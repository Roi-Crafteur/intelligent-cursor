using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace IntelligentCursor;

/// Erreur renvoyée par l'API.
internal sealed class ClaudeException : Exception
{
    public int Status { get; }
    /// `error.details.error_code` (erreurs de fil de messages, etc.).
    public string? Code { get; }
    public string Raw { get; }
    public bool IsStream { get; }

    public ClaudeException(int status, string raw, string? code = null, bool stream = false)
        : base(Describe(status, raw, stream))
    {
        Status = status;
        Raw = raw;
        Code = code;
        IsStream = stream;
    }

    private static string Describe(int status, string raw, bool stream)
    {
        if (stream) return $"Erreur pendant la réponse : {raw}";
        return status switch
        {
            401 => "Clé API invalide. Ouvre les réglages pour la corriger.",
            429 => "Limite de requêtes atteinte. Réessaie dans un instant.",
            529 => "L'API est surchargée. Réessaie dans un instant.",
            _ => $"Erreur API ({status}) : {raw}",
        };
    }
}

/// Client HTTP minimal pour l'API Messages d'Anthropic, en streaming (SSE) : POST /v1/messages.
/// Les blocs de contenu restent en JSON brut (JsonObject) pour être renvoyés tels quels dans l'historique.
internal sealed class ClaudeClient
{
    internal sealed class Result
    {
        public List<JsonObject> Content = new();
        public string? StopReason;
        public string? Model;
        /// Identifiant de la réponse (sert à continuer un fil de messages).
        public string? Id;
        /// Conteneur des outils serveur : à renvoyer après pause_turn.
        public string? Container;
    }

    private static readonly Uri Endpoint = new("https://api.anthropic.com/v1/messages");

    /// Connexions HTTP/2 gardées ouvertes entre les requêtes (la suivante part sans nouvelle poignée de main TLS).
    public static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
        EnableMultipleHttp2Connections = true,
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
        DefaultRequestVersion = System.Net.HttpVersion.Version20,
        DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
    };

    /// Appelé sur le thread de l'interface (les `await` y reviennent).
    public async Task<Result> StreamAsync(string apiKey, ModelChoice model, string effort, string system,
        IReadOnlyList<JsonObject> messages, JsonArray? tools, CancellationToken ct,
        Action<string> onText, Action<JsonObject>? onBlockStart = null,
        string? container = null, JsonObject? thread = null, string? speed = null)
    {
        await RateLimiter.AcquireAsync(ct);
        // Fil de messages : une requête « continue » n'envoie que les nouveaux messages, sans system ni tools.
        bool continuing = thread?["type"]?.GetValue<string>() == "continue";
        var body = new JsonObject
        {
            ["model"] = model.Id(),
            ["max_tokens"] = 16000,
            ["stream"] = true,
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode)m.DeepClone()).ToArray()),
            // Mise en cache automatique du préfixe : les questions de suivi coûtent bien moins cher.
            ["cache_control"] = new JsonObject { ["type"] = "ephemeral" },
            ["output_config"] = new JsonObject { ["effort"] = effort },
        };
        if (!continuing)
        {
            body["system"] = system;
            if (tools != null) body["tools"] = tools.DeepClone();
        }
        if (container != null) body["container"] = container;
        if (thread != null) body["thread"] = thread.DeepClone();
        if (speed != null) body["speed"] = speed;

        var betas = new List<string>();
        if (thread != null) betas.Add("message-threads-2026-08-12");
        if (model != ModelChoice.Haiku)
        {
            // Si le modèle refuse une requête par excès de prudence, l'API relance sur un modèle de repli.
            betas.Add("server-side-fallback-2026-07-01");
            body["fallbacks"] = "default";
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        req.Headers.Add("x-api-key", apiKey);
        req.Headers.Add("anthropic-version", "2026-10-21");
        if (betas.Count > 0) req.Headers.Add("anthropic-beta", string.Join(",", betas));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(300));
        var sent = DateTime.Now;
        Log.Debug($"API Claude : requête {model} (effort {effort}{(speed != null ? ", rapide" : "")})");
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        int status = (int)resp.StatusCode;
        Log.Debug($"API Claude : HTTP {status} en {(DateTime.Now - sent).TotalSeconds:0.0} s");
        if (status != 200)
        {
            var raw = await resp.Content.ReadAsStringAsync(timeout.Token);
            Log.Error($"API Claude : HTTP {status} — {ErrorInfo(raw).Item1 ?? raw[..Math.Min(300, raw.Length)]}");
            // Mode rapide saturé (il a sa propre limite) : on refait la requête à vitesse normale.
            if (status == 429 && speed != null)
            {
                Log.Info("Mode rapide saturé → vitesse normale");
                return await StreamAsync(apiKey, model, effort, system, messages, tools, ct, onText, onBlockStart,
                    container, thread, null);
            }
            var (message, code) = ErrorInfo(raw);
            throw new ClaudeException(status, message ?? raw, code);
        }

        var blocks = new SortedDictionary<int, JsonObject>();
        var json = new Dictionary<int, StringBuilder>();
        var result = new Result { Container = container };

        using var stream = await resp.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (true)
        {
            var line = await reader.ReadLineAsync(timeout.Token);
            if (line == null) break;
            ct.ThrowIfCancellationRequested();
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            JsonObject? ev;
            try { ev = JsonNode.Parse(line[5..].Trim()) as JsonObject; } catch { continue; }
            var type = ev?["type"]?.GetValue<string>();
            if (ev == null || type == null) continue;

            switch (type)
            {
                case "message_start":
                {
                    var message = ev["message"] as JsonObject;
                    result.Model = Str(message?["model"]);
                    result.Id = Str(message?["id"]);
                    if (ContainerId(message?["container"]) is string c) result.Container = c;
                    break;
                }
                case "content_block_start":
                {
                    if (Int(ev["index"]) is int i && ev["content_block"] is JsonObject block)
                    {
                        var b = (JsonObject)block.DeepClone();
                        blocks[i] = b;
                        onBlockStart?.Invoke(b);
                    }
                    break;
                }
                case "content_block_delta":
                {
                    if (Int(ev["index"]) is not int i || ev["delta"] is not JsonObject delta ||
                        !blocks.TryGetValue(i, out var block)) break;
                    switch (Str(delta["type"]))
                    {
                        case "text_delta":
                            var t = Str(delta["text"]) ?? "";
                            block["text"] = (Str(block["text"]) ?? "") + t;
                            onText(t);
                            break;
                        case "thinking_delta":
                            block["thinking"] = (Str(block["thinking"]) ?? "") + (Str(delta["thinking"]) ?? "");
                            break;
                        case "input_json_delta":
                            if (!json.TryGetValue(i, out var sb)) json[i] = sb = new StringBuilder();
                            sb.Append(Str(delta["partial_json"]) ?? "");
                            break;
                        case "citations_delta":
                            if (delta["citation"] is JsonNode cit)
                            {
                                if (block["citations"] is not JsonArray arr) block["citations"] = arr = new JsonArray();
                                arr.Add(cit.DeepClone());
                            }
                            break;
                        case "signature_delta":
                            block["signature"] = (Str(block["signature"]) ?? "") + (Str(delta["signature"]) ?? "");
                            break;
                    }
                    break;
                }
                case "content_block_stop":
                {
                    // Entrée d'un appel d'outil : JSON reçu par morceaux, analysé à la fin du bloc.
                    if (Int(ev["index"]) is int i && blocks.TryGetValue(i, out var block) && json.TryGetValue(i, out var sb))
                    {
                        var text = sb.ToString();
                        JsonObject? parsed = null;
                        if (text.Length == 0) parsed = new JsonObject();
                        else try { parsed = JsonNode.Parse(text) as JsonObject; } catch { }
                        block["input"] = parsed ?? new JsonObject();
                        if (parsed == null) block["_invalid"] = true;
                        json.Remove(i);
                    }
                    break;
                }
                case "message_delta":
                {
                    if (ev["delta"] is JsonObject d)
                    {
                        if (Str(d["stop_reason"]) is string r) result.StopReason = r;
                        if (ContainerId(d["container"]) is string c) result.Container = c;
                    }
                    break;
                }
                case "error":
                    throw new ClaudeException(0, Str(ev["error"]?["message"]) ?? "inconnue", stream: true);
            }
        }

        // Blocs d'outil sans fin de bloc reçue : entrée vide.
        foreach (var (i, sb) in json)
            if (blocks.TryGetValue(i, out var b)) { b["input"] = new JsonObject(); b["_invalid"] = true; }

        result.Content = blocks.Values.ToList();
        return result;
    }

    public static string? Str(JsonNode? n)
    {
        try { return n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null; } catch { return null; }
    }

    public static int? Int(JsonNode? n)
    {
        try
        {
            if (n is not JsonValue v) return null;
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<long>(out var l)) return (int)l;
            if (v.TryGetValue<double>(out var d)) return (int)d;
        }
        catch { }
        return null;
    }

    public static double? Num(JsonNode? n)
    {
        try
        {
            if (n is not JsonValue v) return null;
            if (v.TryGetValue<double>(out var d)) return d;
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<long>(out var l)) return l;
            if (v.TryGetValue<string>(out var s) && double.TryParse(s, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var p)) return p;
        }
        catch { }
        return null;
    }

    private static string? ContainerId(JsonNode? v) => Str(v) ?? Str(v?["id"]);

    private static (string?, string?) ErrorInfo(string raw)
    {
        try
        {
            if (JsonNode.Parse(raw)?["error"] is JsonObject err)
                return (Str(err["message"]), Str(err["details"]?["error_code"]));
        }
        catch { }
        return (null, null);
    }

    /// Ouvre la connexion HTTPS à l'avance (TLS + HTTP/2) pendant que l'utilisateur parle ou écrit.
    private static DateTime lastWarmUp = DateTime.MinValue;
    public static void WarmUp()
    {
        if ((DateTime.UtcNow - lastWarmUp).TotalSeconds < 20) return;
        lastWarmUp = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var req = new HttpRequestMessage(HttpMethod.Head, "https://api.anthropic.com/");
                using var _ = await Http.SendAsync(req, cts.Token);
            }
            catch { }
        });
    }
}
