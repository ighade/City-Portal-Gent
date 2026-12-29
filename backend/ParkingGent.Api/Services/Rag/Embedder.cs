using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using ParkingGent.Api.Services.Chatbot;
using Pgvector;

namespace ParkingGent.Api.Services.Rag;

/// <summary>Dunne laag over <c>POST /api/embed</c> van Ollama: tekst in, vectoren uit.</summary>
public sealed class EmbeddingClient(HttpClient http, IOptions<OllamaOptions> options)
{
    public const int Dimensions = 1024;

    public async Task<IReadOnlyList<Vector>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        if (texts.Count == 0) return [];
        var o = options.Value;
        var body = new JsonObject
        {
            ["model"] = o.EmbeddingModel,
            ["input"] = new JsonArray(texts.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
            ["truncate"] = true,
            ["keep_alive"] = "30m",
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(o.EmbeddingTimeoutSeconds));
        try
        {
            using var res = await http.PostAsync("api/embed", new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), timeout.Token);
            var text = await res.Content.ReadAsStringAsync(timeout.Token);
            if (!res.IsSuccessStatusCode)
                throw new LlmUnavailableException($"Ollama gaf {(int)res.StatusCode} bij het omzetten van tekst: {(text.Length <= 200 ? text : text[..200] + "…")}");

            var vectors = (JsonNode.Parse(text)?["embeddings"] as JsonArray)?
                .Select(e => (e as JsonArray)?.Select(v => v!.GetValue<float>()).ToArray())
                .ToList();
            if (vectors is null || vectors.Count != texts.Count || vectors.Any(v => v is null || v.Length != Dimensions))
                throw new LlmUnavailableException("Ollama gaf geen bruikbare vectoren terug.");
            return vectors.Select(v => new Vector(v!)).ToList();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LlmUnavailableException("Het omzetten van tekst deed er te lang over.");
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            throw new LlmUnavailableException("Ollama is niet bereikbaar voor vectoren.", ex);
        }
    }
}

/// <summary>
/// Zoeken op betekenis is een extra: valt het model weg, dan geeft dit <c>null</c> en werkt alles
/// gewoon op trefwoorden, zoals vóór de vectoren. Een mislukte poging wordt even onthouden zodat een
/// onbereikbare server niet bij elke aanvraag een time-out kost.
/// </summary>
public sealed class Embedder(EmbeddingClient client, ILogger<Embedder> log)
{
    private static readonly TimeSpan Backoff = TimeSpan.FromSeconds(30);
    private long failedUntilTicks;

    public async Task<Vector?> TryEmbedAsync(string text, CancellationToken ct) =>
        (await TryEmbedManyAsync([text], ct))?[0];

    public async Task<IReadOnlyList<Vector>?> TryEmbedManyAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        if (texts.Count == 0) return [];
        if (DateTime.UtcNow.Ticks < Interlocked.Read(ref failedUntilTicks)) return null;
        try
        {
            return await client.EmbedAsync(texts, ct);
        }
        catch (LlmUnavailableException ex)
        {
            log.LogWarning(ex, "Vectoren zijn niet beschikbaar; ik zoek zonder.");
            Interlocked.Exchange(ref failedUntilTicks, (DateTime.UtcNow + Backoff).Ticks);
            return null;
        }
    }

    /// <summary>Vergeet de onthouden storing; voor tests die het model laten falen en daarna weer laten werken.</summary>
    public void ResetBackoff() => Interlocked.Exchange(ref failedUntilTicks, 0);
}
