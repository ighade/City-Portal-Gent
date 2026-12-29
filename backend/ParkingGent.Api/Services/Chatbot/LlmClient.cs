using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace ParkingGent.Api.Services.Chatbot;

/// <summary>Het taalmodel is niet bereikbaar, de limiet is bereikt of het antwoord was onbruikbaar.</summary>
public sealed class LlmUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Dunne laag over <c>POST /chat/completions</c> (OpenAI-formaat, zoals OpenRouter het spreekt). De assistent
/// werkt met berichten waarin de argumenten van een functieaanroep een object zijn; dit formaat wil er
/// tekst van, en een <c>id</c> die het functieresultaat terugverwijst. Die vertaling gebeurt hier, in beide richtingen.
/// </summary>
public sealed class LlmClient(HttpClient http, IOptions<LlmOptions> options)
{
    public async Task<JsonObject> ChatAsync(IEnumerable<JsonNode> messages, JsonArray? tools, CancellationToken ct)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.ApiKey))
            throw new LlmUnavailableException("Er is geen API-sleutel voor het taalmodel ingesteld (Llm__ApiKey).");

        var body = new JsonObject
        {
            ["model"] = o.Model,
            ["temperature"] = 0.2,
            ["messages"] = new JsonArray(messages.Select(ToWire).ToArray()),
        };
        if (!string.IsNullOrWhiteSpace(o.ReasoningEffort)) body["reasoning_effort"] = o.ReasoningEffort;
        if (tools is { Count: > 0 })
        {
            body["tools"] = tools.DeepClone();
            body["tool_choice"] = "auto";
        }

        try
        {
            using var res = await http.PostAsync("chat/completions", new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                // Het model schreef een kapotte functieaanroep; de assistent laat het dan nog eens proberen.
                if ((int)res.StatusCode == 400 && text.Contains("tool_use_failed"))
                    return new JsonObject { ["role"] = "assistant", ["content"] = "" };
                throw new LlmUnavailableException($"Het taalmodel gaf {(int)res.StatusCode}: {Truncate(text, 300)}");
            }

            return FromWire(JsonNode.Parse(text)?["choices"]?[0]?["message"] as JsonObject)
                ?? throw new LlmUnavailableException("Het taalmodel gaf een antwoord zonder bericht.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            throw new LlmUnavailableException("Het taalmodel is niet bereikbaar.", ex);
        }
    }

    /// <summary>Het antwoord zonder extra velden, met de argumenten van functieaanroepen als object.</summary>
    private static JsonObject? FromWire(JsonObject? message)
    {
        if (message is null) return null;
        var result = new JsonObject
        {
            ["role"] = "assistant",
            ["content"] = message["content"]?.GetValue<string>() ?? "",
        };
        if (message["tool_calls"] is JsonArray { Count: > 0 } calls)
        {
            result["tool_calls"] = new JsonArray(calls.Select(call =>
            {
                var function = call?["function"];
                var arguments = function?["arguments"] is JsonValue v && v.TryGetValue<string>(out var json)
                    ? TryParse(json) ?? (JsonNode?)JsonValue.Create(json)
                    : function?["arguments"]?.DeepClone();
                return (JsonNode)new JsonObject
                {
                    ["id"] = call?["id"]?.GetValue<string>(),
                    ["function"] = new JsonObject
                    {
                        ["name"] = function?["name"]?.GetValue<string>() ?? "",
                        ["arguments"] = arguments ?? new JsonObject(),
                    },
                };
            }).ToArray());
        }
        return result;
    }

    private static JsonNode ToWire(JsonNode message)
    {
        var role = message["role"]?.GetValue<string>();
        if (role == "tool")
            return new JsonObject
            {
                ["role"] = "tool",
                ["tool_call_id"] = message["tool_call_id"]?.GetValue<string>() ?? "",
                ["content"] = message["content"]?.GetValue<string>() ?? "",
            };

        var wire = new JsonObject { ["role"] = role, ["content"] = message["content"]?.GetValue<string>() ?? "" };
        if (message["tool_calls"] is JsonArray { Count: > 0 } calls)
        {
            wire["tool_calls"] = new JsonArray(calls.Select(call =>
            {
                var arguments = call?["function"]?["arguments"];
                return (JsonNode)new JsonObject
                {
                    ["id"] = call?["id"]?.GetValue<string>(),
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = call?["function"]?["name"]?.GetValue<string>() ?? "",
                        ["arguments"] = arguments is JsonValue v && v.TryGetValue<string>(out var s) ? s : (arguments ?? new JsonObject()).ToJsonString(),
                    },
                };
            }).ToArray());
        }
        return wire;
    }

    private static JsonObject? TryParse(string json)
    {
        try { return JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
