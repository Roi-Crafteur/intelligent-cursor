using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace IntelligentCursor;

/// Fournisseur d'IA pour les questions (Réglages › Intelligence).
/// Claude passe par l'API Messages d'Anthropic (toutes les fonctions) ; les autres par une API
/// « compatible OpenAI » (/v1/chat/completions) : texte et capture d'écran, sans recherche web ni mode Agent.
internal enum Provider { Anthropic, OpenAI, Gemini, Nvidia, Mistral, Groq, DeepSeek, XAI, OpenRouter, Local, Custom }

internal static class ProviderInfo
{
    public static readonly Provider[] All = Enum.GetValues<Provider>();

    public static string Id(this Provider p) => p.ToString().ToLowerInvariant();

    public static Provider FromId(string? id) =>
        All.FirstOrDefault(p => p.Id() == id, Provider.Anthropic);

    public static string Label(this Provider p) => p switch
    {
        Provider.Anthropic => "Claude (Anthropic)",
        Provider.OpenAI => "ChatGPT (OpenAI)",
        Provider.Gemini => "Gemini (Google)",
        Provider.Nvidia => "NVIDIA NIM",
        Provider.Mistral => "Mistral AI",
        Provider.Groq => "Groq",
        Provider.DeepSeek => "DeepSeek",
        Provider.XAI => "Grok (xAI)",
        Provider.OpenRouter => "OpenRouter",
        Provider.Local => "Local (Ollama, LM Studio…)",
        _ => "Autre (compatible OpenAI)",
    };

    public static string ShortName(this Provider p) => p switch
    {
        Provider.Anthropic => "Claude",
        Provider.OpenAI => "ChatGPT",
        Provider.Gemini => "Gemini",
        Provider.Nvidia => "NVIDIA",
        Provider.Mistral => "Mistral",
        Provider.Groq => "Groq",
        Provider.DeepSeek => "DeepSeek",
        Provider.XAI => "Grok",
        Provider.OpenRouter => "OpenRouter",
        Provider.Local => "Local",
        _ => "API",
    };

    /// Adresse de l'API compatible OpenAI (modifiable dans les réglages).
    public static string DefaultUrl(this Provider p) => p switch
    {
        Provider.OpenAI => "https://api.openai.com/v1",
        Provider.Gemini => "https://generativelanguage.googleapis.com/v1beta/openai",
        Provider.Nvidia => "https://integrate.api.nvidia.com/v1",
        Provider.Mistral => "https://api.mistral.ai/v1",
        Provider.Groq => "https://api.groq.com/openai/v1",
        Provider.DeepSeek => "https://api.deepseek.com/v1",
        Provider.XAI => "https://api.x.ai/v1",
        Provider.OpenRouter => "https://openrouter.ai/api/v1",
        Provider.Local => "http://localhost:11434/v1",
        _ => "",
    };

    /// Modèle proposé par défaut (« Charger la liste » donne les modèles réellement disponibles).
    public static string DefaultModel(this Provider p) => p switch
    {
        Provider.OpenAI => "gpt-5",
        Provider.Gemini => "gemini-3.5-flash-lite",
        Provider.Nvidia => "nvidia/nemotron-nano-12b-v2-vl",
        Provider.Mistral => "mistral-medium-latest",
        Provider.Groq => "meta-llama/llama-4-scout-17b-16e-instruct",
        Provider.DeepSeek => "deepseek-chat",
        Provider.XAI => "grok-4",
        Provider.OpenRouter => "openai/gpt-5",
        Provider.Local => "gemma3",
        _ => "",
    };

    /// Page où créer une clé.
    public static string? KeyUrl(this Provider p) => p switch
    {
        Provider.Anthropic => "https://platform.claude.com/settings/keys",
        Provider.OpenAI => "https://platform.openai.com/api-keys",
        Provider.Gemini => "https://aistudio.google.com/apikey",
        Provider.Nvidia => "https://build.nvidia.com/settings/api-keys",
        Provider.Mistral => "https://console.mistral.ai/api-keys",
        Provider.Groq => "https://console.groq.com/keys",
        Provider.DeepSeek => "https://platform.deepseek.com/api_keys",
        Provider.XAI => "https://console.x.ai",
        Provider.OpenRouter => "https://openrouter.ai/settings/keys",
        Provider.Local => "https://ollama.com/download",
        _ => null,
    };

    /// Un modèle local (ou un serveur maison) peut fonctionner sans clé.
    public static bool NeedsKey(this Provider p) => p is not (Provider.Local or Provider.Custom);

    /// L'adresse de l'API est à renseigner (ou souvent à changer).
    public static bool EditableUrl(this Provider p) => p is Provider.Local or Provider.Custom;

    /// Variable d'environnement lue si aucune clé n'est enregistrée.
    private static string? EnvVar(this Provider p) => p switch
    {
        Provider.OpenAI => "OPENAI_API_KEY",
        Provider.Gemini => "GEMINI_API_KEY",
        Provider.Nvidia => "NVIDIA_API_KEY",
        Provider.Mistral => "MISTRAL_API_KEY",
        Provider.Groq => "GROQ_API_KEY",
        Provider.DeepSeek => "DEEPSEEK_API_KEY",
        Provider.XAI => "XAI_API_KEY",
        Provider.OpenRouter => "OPENROUTER_API_KEY",
        _ => null,
    };

    // MARK: Réglages par fournisseur

    public const string ProviderKey = "provider";

    /// Fournisseur des questions.
    public static Provider Current
    {
        get => FromId(Prefs.GetString(ProviderKey));
        set => Prefs.Set(ProviderKey, value.Id());
    }

    /// Anciens modèles par défaut retirés par leur fournisseur : remplacés par le défaut actuel.
    private static readonly HashSet<string> RetiredDefaults =
        ["meta/llama-4-maverick-17b-128e-instruct", "gemini-2.5-flash"];

    public static string Model(this Provider p) =>
        Prefs.GetString($"providerModel.{p.Id()}").Trim() is { Length: > 0 } m && !RetiredDefaults.Contains(m) ? m : p.DefaultModel();

    public static void SetModel(this Provider p, string model) => Prefs.Set($"providerModel.{p.Id()}", model.Trim());

    public static string Url(this Provider p) =>
        (Prefs.GetString($"providerUrl.{p.Id()}").Trim() is { Length: > 0 } u ? u : p.DefaultUrl()).TrimEnd('/');

    public static void SetUrl(this Provider p, string url) => Prefs.Set($"providerUrl.{p.Id()}", url.Trim());

    /// Nom affiché dans la bulle et l'historique.
    public static string ModelLabel(this Provider p)
    {
        var m = p.Model();
        var tail = m.Contains('/') ? m[(m.LastIndexOf('/') + 1)..] : m;
        return tail.Length > 0 ? tail : p.ShortName();
    }

    private static readonly Dictionary<Provider, string> cache = new();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("app.intelligentcursor.windows");
    private static string KeyPath(Provider p) => Path.Combine(Prefs.Dir, $"apikey-{p.Id()}.bin");

    /// Clé du fournisseur (chiffrée avec DPAPI pour la session Windows), sinon sa variable d'environnement.
    public static string? Key(this Provider p)
    {
        if (p == Provider.Anthropic) return Prefs.ApiKey;
        lock (cache)
        {
            if (!cache.TryGetValue(p, out var k))
            {
                k = "";
                try
                {
                    if (File.Exists(KeyPath(p)))
                        k = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(KeyPath(p)), Entropy, DataProtectionScope.CurrentUser));
                }
                catch (Exception e) { Log.Error($"Lecture de la clé {p.ShortName()}", e); }
                cache[p] = k;
            }
            if (k.Length > 0) return k;
        }
        var env = p.EnvVar() is string v ? Environment.GetEnvironmentVariable(v) : null;
        return string.IsNullOrWhiteSpace(env) ? null : env.Trim();
    }

    public static void SaveKey(this Provider p, string key)
    {
        if (p == Provider.Anthropic) { Prefs.SaveApiKey(key); return; }
        try
        {
            Directory.CreateDirectory(Prefs.Dir);
            if (string.IsNullOrEmpty(key)) { if (File.Exists(KeyPath(p))) File.Delete(KeyPath(p)); }
            else File.WriteAllBytes(KeyPath(p), ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.CurrentUser));
            lock (cache) cache[p] = key;
            Prefs.Set($"providerKeySaved.{p.Id()}", DateTime.UtcNow.ToString("o"));   // prévient les écrans ouverts
        }
        catch (Exception e) { Log.Error($"Enregistrement de la clé {p.ShortName()}", e); }
    }

    /// Le fournisseur choisi est prêt (clé présente, ou serveur sans clé).
    public static bool IsReady(this Provider p) => p.Key() != null || (!p.NeedsKey() && p.Url().Length > 0);

    public static bool HasCredentials => Current.IsReady();
}

/// Erreur d'un fournisseur compatible OpenAI.
internal sealed class ProviderException(string message, bool imagesRejected = false) : Exception(message)
{
    /// Le modèle ne lit pas les images : on peut réessayer sans la capture d'écran.
    public bool ImagesRejected { get; } = imagesRejected;
}

/// Client minimal pour les API « compatibles OpenAI » (Chat Completions), en streaming (SSE).
internal static class CompatClient
{
    internal sealed class Result
    {
        public string Text = "";
        public string? FinishReason;
        public string? Model;
    }

    /// Appelé sur le thread de l'interface (les `await` y reviennent, `onText` aussi).
    public static async Task<Result> StreamAsync(Provider provider, string? key, string model, string system,
        IReadOnlyList<JsonObject> messages, CancellationToken ct, Action<string> onText)
    {
        await RateLimiter.AcquireAsync(ct);
        var url = provider.Url();
        if (url.Length == 0) throw new ProviderException("Indique l'adresse de l'API dans Réglages › Intelligence.");
        var all = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = system } };
        foreach (var m in messages) all.Add(m.DeepClone());
        if (provider.InlineImageLimit() is int limit) FitImages(all, limit);
        var body = new JsonObject { ["model"] = model, ["stream"] = true, ["messages"] = all };

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{url}/chat/completions");
        if (!string.IsNullOrEmpty(key)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (provider == Provider.OpenRouter)
        {
            req.Headers.Add("X-Title", "Intelligent Cursor");
            req.Headers.Add("HTTP-Referer", "https://github.com/Roi-Crafteur/intelligent-cursor");
        }
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(300));
        HttpResponseMessage resp;
        try { resp = await ClaudeClient.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token); }
        catch (HttpRequestException e) when (provider == Provider.Local)
        {
            throw new ProviderException($"Serveur local injoignable ({url}). Lance Ollama ou LM Studio, ou corrige l'adresse dans Réglages › Intelligence. ({e.Message})");
        }
        using var _ = resp;
        int status = (int)resp.StatusCode;
        Log.Debug($"API {provider.ShortName()} : HTTP {status}");
        if (status != 200)
        {
            var raw = await resp.Content.ReadAsStringAsync(timeout.Token);
            Log.Error($"API {provider.ShortName()} : HTTP {status} — {raw[..Math.Min(300, raw.Length)]}");
            throw Describe(provider, model, status, raw);
        }

        var result = new Result();
        using var stream = await resp.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(timeout.Token) is string line)
        {
            if (!line.StartsWith("data:")) continue;
            var data = line[5..].Trim();
            if (data == "[DONE]") break;
            JsonNode? json;
            try { json = JsonNode.Parse(data); } catch { continue; }
            if (json?["error"] is JsonNode err)
                throw Describe(provider, model, 0, json.ToJsonString());
            result.Model ??= ClaudeClient.Str(json?["model"]);
            if (json?["choices"] is not JsonArray choices || choices.Count == 0) continue;
            var choice = choices[0];
            if (ClaudeClient.Str(choice?["finish_reason"]) is string fr) result.FinishReason = fr;
            if (choice?["delta"]?["content"] is JsonValue v && v.TryGetValue<string>(out var text) && text.Length > 0)
            {
                result.Text += text;
                onText(text);
            }
        }
        return result;
    }

    /// Traduit une erreur du fournisseur en message clair (`status` 0 : erreur reçue dans le flux).
    private static ProviderException Describe(Provider p, string? model, int status, string raw)
    {
        string detail = raw;
        try
        {
            var j = JsonNode.Parse(raw);
            var e = j?["error"] ?? (j is JsonArray a && a.Count > 0 ? a[0]?["error"] : null);
            detail = ClaudeClient.Str(e?["message"]) ?? ClaudeClient.Str(j?["message"]) ?? ClaudeClient.Str(j?["detail"]) ?? raw;
        }
        catch { }
        detail = detail.Trim();
        var lower = detail.ToLowerInvariant();
        if (detail.Length > 300) detail = detail[..300] + "…";
        var name = p.ShortName();
        var which = string.IsNullOrEmpty(model) ? "Ce modèle" : $"Le modèle « {model} »";
        const string Pick = "Choisis-en un autre dans Réglages › Intelligence (le bouton Tester vérifie qu'il marche).";

        if (status is 401 or 403) return new ProviderException($"Clé {name} refusée. Vérifie-la dans Réglages › Intelligence.");
        if (status == 429) return new ProviderException($"Limite de requêtes {name} atteinte (ou crédit épuisé). Réessaie dans un instant.");

        // Requête trop lourde : la capture d'écran dépasse la limite du fournisseur.
        if (status == 413 || lower.Contains("exceeds byte limit") || lower.Contains("payload too large") || lower.Contains("request too large"))
            return new ProviderException($"La capture d'écran est trop lourde pour {name}. Essaie un autre modèle ou fournisseur.");

        // Modèle retiré, réservé, ou qui n'est pas un modèle de conversation.
        if (status == 410 || lower.Contains("end of life") || lower.Contains("deprecated") || lower.Contains("no longer available")
            || lower.Contains("has been retired") || lower.Contains("decommissioned"))
        {
            var suggestion = System.Text.RegularExpressions.Regex.Match(detail, @"\buse (?:models/)?([A-Za-z0-9][\w.\-/]*[\w])");
            return new ProviderException($"{which} n'est plus proposé par {name}."
                + (suggestion.Success ? $" {name} conseille « {suggestion.Groups[1].Value} »." : "") + " " + Pick);
        }
        if (lower.Contains("not found for account"))
            return new ProviderException($"{which} figure dans la liste {name} mais n'est pas activé pour ton compte. {Pick}");
        if (lower.Contains("websocket") || lower.Contains("bidigeneratecontent") || lower.Contains("interactions api")
            || lower.Contains("not a chat model") || lower.Contains("not supported for generatecontent") || lower.Contains("does not support chat"))
            return new ProviderException($"{which} n'est pas un modèle de conversation (audio, temps réel, image…). {Pick}");

        bool images = status is 0 or 400 or 404 or 415 or 422 or 500
            && (lower.Contains("image") || lower.Contains("vision") || lower.Contains("multimodal") || lower.Contains("multi-modal")
                || lower.Contains("image_url") || lower.Contains("content must be a string") || lower.Contains("unsupported content"));
        if (images)
            return new ProviderException($"{which} ne lit pas les images : il ne peut pas voir ton écran. Choisis un modèle « vision » dans Réglages › Intelligence.", imagesRejected: true);

        var message = status switch
        {
            404 => $"{which} est introuvable chez {name} ({detail}). {Pick}",
            >= 500 => $"{name} est indisponible pour le moment ({status}). Réessaie dans un instant.",
            0 => $"Erreur {name} : {detail}",
            _ => $"Erreur {name} ({status}) : {detail}",
        };
        return new ProviderException(message);
    }

    /// Taille maximale d'une image envoyée dans la requête (en caractères base64), si le fournisseur en impose une.
    /// NVIDIA refuse les images de plus de ~180 ko en ligne (au-delà, il faut leur API d'envoi de fichiers).
    private static int? InlineImageLimit(this Provider p) => p == Provider.Nvidia ? 175_000 : null;

    /// Réduit les captures trop lourdes pour le fournisseur.
    private static void FitImages(JsonArray messages, int limit)
    {
        foreach (var m in messages)
        {
            if (m?["content"] is not JsonArray parts) continue;
            foreach (var part in parts)
            {
                if (part is not JsonObject o || ClaudeClient.Str(o["type"]) != "image_url") continue;
                var node = o["image_url"];
                var url = node is JsonObject io ? ClaudeClient.Str(io["url"]) : ClaudeClient.Str(node);
                if (url == null || url.Length <= limit || !url.StartsWith("data:image/")) continue;
                int comma = url.IndexOf(',');
                if (comma < 0) continue;
                byte[] bytes;
                try { bytes = Convert.FromBase64String(url[(comma + 1)..]); } catch { continue; }
                var small = ScreenCapturer.Shrink(bytes, limit / 4 * 3 - 64);
                if (small == null) continue;
                var shrunk = "data:image/jpeg;base64," + Convert.ToBase64String(small);
                if (node is JsonObject obj) obj["url"] = shrunk; else o["image_url"] = shrunk;
                Log.Debug($"Capture réduite pour le fournisseur : {bytes.Length / 1024} → {small.Length / 1024} ko");
            }
        }
    }

    /// Petite image de test (carré bleu sur fond blanc) pour vérifier qu'un modèle lit les images.
    private const string TestImage = "iVBORw0KGgoAAAANSUhEUgAAAEAAAABACAIAAAAlC+aJAAAAWUlEQVR42u3ZQQ0AIAwEwUqpNKTjpKigKWQua2DeF/X4AgAAAAAAAAAAAACgDZBrXw0AAAAAAAAAAAAAAAAAAAAAAAAAAAAAYB7AQwMAAAAAAAAAAADwDeAAKm1eaMo5G3UAAAAASUVORK5CYII=";

    /// Résultat du bouton Tester des réglages.
    public enum TestOutcome { Vision, TextOnly, Failed }

    /// Pose une mini-question au modèle (avec une image) : marche-t-il, et voit-il les images ?
    public static async Task<(TestOutcome Outcome, string Message)> TestModel(Provider provider, string model, CancellationToken ct = default)
    {
        model = model.Trim();
        if (model.Length == 0) return (TestOutcome.Failed, "Indique d'abord un modèle.");
        if (provider.NeedsKey() && provider.Key() == null) return (TestOutcome.Failed, $"Enregistre d'abord ta clé {provider.ShortName()}.");
        const string Probe = "You are a test probe. Answer with a single word.";
        var dataUrl = "data:image/png;base64," + TestImage;
        JsonNode image = provider == Provider.Mistral ? JsonValue.Create(dataUrl) : new JsonObject { ["url"] = dataUrl };
        var withImage = new JsonObject
        {
            ["role"] = "user",
            ["content"] = new JsonArray
            {
                new JsonObject { ["type"] = "image_url", ["image_url"] = image },
                new JsonObject { ["type"] = "text", ["text"] = "What color is the square in this image? One word." },
            },
        };
        try
        {
            var r = await StreamAsync(provider, provider.Key(), model, Probe, [withImage], ct, _ => { });
            var answer = r.Text.Trim().ToLowerInvariant();
            if (answer.Length == 0) return (TestOutcome.Failed, $"Le modèle n'a rien répondu ({r.FinishReason ?? "réponse vide"}). Essaie-en un autre.");
            if (answer.Contains("blue") || answer.Contains("bleu") || answer.Contains("azul") || answer.Contains("blau"))
                return (TestOutcome.Vision, "✓ Ce modèle marche et voit ton écran.");
            return (TestOutcome.TextOnly, "Ce modèle répond, mais ne semble pas lire les images : il répondra sans voir ton écran. Choisis plutôt un modèle « vision ».");
        }
        catch (ProviderException e) when (e.ImagesRejected && !ct.IsCancellationRequested)
        {
            try
            {
                var r = await StreamAsync(provider, provider.Key(), model, Probe,
                    [new JsonObject { ["role"] = "user", ["content"] = "Say OK." }], ct, _ => { });
                if (r.Text.Trim().Length > 0)
                    return (TestOutcome.TextOnly, "Ce modèle répond, mais ne lit pas les images : il répondra sans voir ton écran (et la question silencieuse ne marchera pas). Choisis plutôt un modèle « vision ».");
                return (TestOutcome.Failed, "Le modèle n'a rien répondu. Essaie-en un autre.");
            }
            catch (Exception e2) when (e2 is ProviderException or HttpRequestException or TaskCanceledException)
            {
                return (TestOutcome.Failed, e2 is ProviderException ? e2.Message : $"Connexion impossible : {e2.Message}");
            }
        }
        catch (Exception e) when (e is ProviderException or HttpRequestException or TaskCanceledException)
        {
            return (TestOutcome.Failed, e is ProviderException ? e.Message : $"Connexion impossible : {e.Message}");
        }
    }

    /// Modèles qui ne servent pas à la conversation (audio, temps réel, images, vecteurs…) : retirés de la liste.
    private static readonly string[] NonChat =
    [
        "embed", "tts", "-live", "live-", "realtime", "lyria", "imagen", "veo-", "whisper", "transcribe", "audio",
        "rerank", "moderation", "guard", "dall-e", "sora", "image-generation", "-image-preview", "aqa", "genie",
        "computer-use", "clip", "nv-embed", "retriever", "parakeet", "canary", "fastpitch", "riva", "safety",
    ];

    /// Modèles proposés par le fournisseur (GET /models).
    public static async Task<List<string>> ListModels(Provider provider, string? key, CancellationToken ct = default)
    {
        var url = provider.Url();
        if (url.Length == 0) throw new ProviderException("Indique d'abord l'adresse de l'API.");
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{url}/models");
        if (!string.IsNullOrEmpty(key)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var resp = await ClaudeClient.Http.SendAsync(req, timeout.Token);
        var raw = await resp.Content.ReadAsStringAsync(timeout.Token);
        if (!resp.IsSuccessStatusCode) throw Describe(provider, null, (int)resp.StatusCode, raw);
        var json = JsonNode.Parse(raw);
        var list = (json?["data"] as JsonArray ?? json?["models"] as JsonArray ?? json as JsonArray ?? new JsonArray())
            .Select(m => ClaudeClient.Str(m?["id"]) ?? ClaudeClient.Str(m?["name"]) ?? "")
            .Select(id => id.StartsWith("models/") ? id[7..] : id)
            .Where(id => id.Length > 0)
            .Where(id => !NonChat.Any(w => id.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Distinct()
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return list;
    }
}
