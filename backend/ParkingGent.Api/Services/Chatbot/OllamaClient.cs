using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace ParkingGent.Api.Services.Chatbot;

/// <summary>Ollama is niet bereikbaar, het model ontbreekt of het antwoord was onbruikbaar.</summary>
public sealed class OllamaUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Dunne laag over <c>POST /api/chat</c> van Ollama. Berichten en functies blijven JSON-knopen: het
/// formaat is dat van Ollama zelf en een eigen model ervoor zou alleen ruimte laten om het te laten afwijken.
/// </summary>
public sealed class OllamaClient(HttpClient http, IOptions<OllamaOptions> options)
{
    public async Task<JsonObject> ChatAsync(IEnumerable<JsonNode> messages, JsonArray? tools, CancellationToken ct)
    {
        var o = options.Value;
        var body = new JsonObject
        {
            ["model"] = o.Model,
            ["stream"] = false,
            ["keep_alive"] = "30m",
            ["options"] = new JsonObject { ["temperature"] = 0.2, ["num_ctx"] = o.NumCtx },
            ["messages"] = new JsonArray(messages.Select(m => m.DeepClone()).ToArray()),
        };
        if (tools is { Count: > 0 }) body["tools"] = tools.DeepClone();

        try
        {
            using var res = await http.PostAsync("api/chat", new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
                throw new OllamaUnavailableException($"Ollama gaf {(int)res.StatusCode}: {Truncate(text, 300)}");

            // Los van het antwoord, zodat het bericht in de gespreksgeschiedenis kan.
            return JsonNode.Parse(text)?["message"]?.DeepClone() as JsonObject
                ?? throw new OllamaUnavailableException("Ollama gaf een antwoord zonder bericht.");
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
        {
            throw new OllamaUnavailableException("Ollama is niet bereikbaar.", ex);
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
